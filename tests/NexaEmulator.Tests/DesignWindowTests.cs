using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexaEmulator.Desktop;
using NexaEmulator.Desktop.ViewModels;
using NexaEmulator.Logs;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaEmulator.Workflows;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaOps.Common.Wpf;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>NexaFramework.Design.Wpf로 옮긴 작은 창들: 태그 값 넣기, 이름 바꾸기, 닫기 확인.</summary>
    [Collection(WpfCollection.Name)]
    public class DesignWindowTests
    {
        private readonly WpfThread _wpf;

        public DesignWindowTests(WpfThread wpf) => _wpf = wpf;

        private static TagCatalog Catalog() => TagCatalog.Load(TestSupport.Sample("EQ01_PLC_MAP.xml"), null, null);

        private static void Show(Window window, Action test)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -5000;
            window.Top = -5000;
            window.ShowActivated = false;
            window.Show();
            try
            {
                WpfThread.Settle();
                test();
            }
            finally
            {
                window.Close();
            }
        }

        private static T Part<T>(Window window, string name) => (T)window.FindName(name);

        private static IEnumerable<T> Below<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var deeper in Below<T>(child)) yield return deeper;
            }
        }

        /// <summary>연한 강조 바탕 위의 작은 글자(HEX, 노드 종류)는 두 테마에서, 그리고 메인 창이 쓰는 라이브러리의 바탕 위에서도 4.5:1을 넘는다.</summary>
        [Fact]
        public void Small_text_on_the_soft_accent_is_readable() => _wpf.Run(() =>
        {
            static double Light(Color color)
            {
                static double Linear(byte channel) => channel / 255d <= 0.03928 ? channel / 255d / 12.92 : Math.Pow((channel / 255d + 0.055) / 1.055, 2.4);
                return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
            }

            static void Reads(object text, object soft, string where)
            {
                var a = Light(((SolidColorBrush)text).Color);
                var b = Light(((SolidColorBrush)soft).Color);
                var contrast = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
                Assert.True(contrast >= 4.5, where + ": " + contrast.ToString("0.00"));
            }

            foreach (var name in new[] { "Light", "Dark" })
            {
                var colors = (ResourceDictionary)Application.LoadComponent(new Uri("/NexaOps.Common.Wpf;component/Themes/" + name + ".xaml", UriKind.Relative));
                Reads(colors["Nx.AccentOnSoft"], colors["Nx.AccentSoft"], name);
                if (SystemParameters.HighContrast) continue;
                var theme = new NexaTheme { Profile = "nexa-default", Mode = name == "Dark" ? NexaThemeMode.Dark : NexaThemeMode.Light };
                Reads(colors["Nx.AccentOnSoft"], theme[ThemeKeys.InfoSoft], "메인 창 " + name);
            }
        });

        /// <summary>넣을 값 석 줄: 바꿈, 같음, 건너뜀.</summary>
        private static TagImportPlan Plan()
        {
            var catalog = Catalog();
            var device = new PlcDevice("EQ01", IPAddress.Loopback, 0, catalog);
            const string head = "블록\t항목\t값\r\n";
            // 장치는 처음에 모두 0이라 1을 넣을 수 있는 항목이면 바뀐다.
            var names = catalog.Blocks.SelectMany(b => b.Items.Select(i => b.Name + "\t" + i.Name + "\t"))
                .Where(n => TagValueList.Plan(device, head + n + "1").Changes == 1).Take(2).ToList();
            var same = TagValueList.Plan(device, head + names[1] + "1").Rows[0].Current;
            return TagValueList.Plan(device, head + string.Join("\r\n",
                names[0] + "1",
                names[1] + same,
                "NO_SUCH_BLOCK\tX\t1"));
        }

        [Fact]
        public void Import_window_shows_each_state_as_a_badge_and_hides_equal_rows_until_asked() => _wpf.Run(() =>
        {
            var plan = Plan();
            Assert.Equal((1, 1, 1), (plan.Changes, plan.Same, plan.Skipped));
            var window = new TagImportWindow(plan, "tags.csv", new LayoutStore());
            Show(window, () =>
            {
                Assert.Equal("1개 쓰기", Part<Button>(window, "ApplyButton").Content);
                Assert.True(Part<Button>(window, "ApplyButton").IsEnabled);
                Assert.Equal(new[] { ("바꿈", VisualTone.Info), ("건너뜀", VisualTone.Danger) }, Badges());

                Part<CheckBox>(window, "ShowSameBox").IsChecked = true;
                WpfThread.Settle();
                Assert.Equal(new[] { ("바꿈", VisualTone.Info), ("같음", VisualTone.Neutral), ("건너뜀", VisualTone.Danger) }, Badges());
            });

            (string, VisualTone)[] Badges() =>
                Below<StatusBadgeWidget>(Part<DataGrid>(window, "RowsGrid")).Where(b => b.IsVisible).OrderBy(b => ((TagImportRow)b.DataContext).Line).Select(b => (b.Text, b.Tone)).ToArray();
        });

        [Fact]
        public void Fixing_names_marks_a_name_that_is_not_in_the_map() => _wpf.Run(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "nexaemulator-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var catalog = Catalog();
                var file = Path.Combine(folder, "a.workflow");
                var source = Directory.GetFiles(Path.GetDirectoryName(TestSupport.Sample("EQ01_PLC_MAP.xml"))!, "*.workflow", SearchOption.AllDirectories)
                    .First(f => catalog.Blocks.Any(b => File.ReadAllText(f).Contains("\"" + b.Name + "\"")));
                var used = catalog.Blocks.First(b => File.ReadAllText(source).Contains("\"" + b.Name + "\"")).Name;
                File.WriteAllText(file, File.ReadAllText(source).Replace("\"" + used + "\"", "\"" + used + "_OLD\""));
                var missing = new MissingNameList(new NameFixes(new[] { file }, Array.Empty<string>(), d => true, catalog), catalog);
                Assert.NotEmpty(missing.Rows);

                var window = new RenameWindow("이름 고치기", "도움말", missing, folder, new LayoutStore());
                Show(window, () =>
                {
                    var input = Below<TextBox>(Part<ItemsControl>(window, "MissingRows")).First();
                    Assert.False(Appearance.GetIsInvalid(input));
                    missing.Rows[0].Chosen = "NO_SUCH_BLOCK";
                    WpfThread.Settle();
                    Assert.True(Appearance.GetIsInvalid(input));
                    Assert.False(Part<Button>(window, "ApplyButton").IsEnabled);

                    missing.Rows[0].Chosen = used;
                    WpfThread.Settle();
                    Assert.False(Appearance.GetIsInvalid(input));
                    Assert.Equal("파일 1개 바꾸기", Part<Button>(window, "ApplyButton").Content);

                    // Tab은 위의 목록에서 시작해 아래 버튼으로 간다.
                    Part<DialogWidget>(window, "Frame").MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                    Assert.Same(input, FocusManager.GetFocusedElement(window));
                });
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        });

        [Fact]
        public void A_log_is_previewed_and_only_the_chosen_tags_are_made() => _wpf.Run(() =>
        {
            var formats = PlcLogFormat.LoadAll(new[] { TestSupport.Sample("log-formats") }, new List<string>());
            var window = new FromLogWindow("EQ01_PLC", Catalog(), Array.Empty<WorkflowModel?>(), "log-1", "로그 재현 1", formats, new LayoutStore());
            Show(window, () =>
            {
                var make = Part<Button>(window, "MakeButton");
                Assert.False(make.IsEnabled);
                WpfThread.Wait(window.LoadFileAsync(TestSupport.Sample("client-example.log")));
                Assert.True(make.IsEnabled);
                Assert.Equal((7, 2), (window.Made!.WriteCount, window.Made.WaitCount));
                Assert.Contains("노드 9개", Part<DialogWidget>(window, "Frame").Note?.ToString() ?? string.Empty);
                Assert.Equal(new[] { "값 쓰기", "값 쓰기", "기다리기" }, Lines().Take(3).Select(l => l.Kind));

                // 끈 태그는 빠지고, 모두 끄면 만들 수 없다.
                Tag("LOT_START_REQ").IsOn = false;
                Assert.Equal(0, window.Made!.WaitCount);
                Assert.Null(Part<CheckBox>(window, "AllBox").IsChecked);
                foreach (var row in Rows()) row.IsOn = false;
                Assert.False(make.IsEnabled);
                foreach (var row in Rows()) row.IsOn = true;

                Part<TextBox>(window, "FromBox").Text = "10:00:05";
                Assert.Equal(2, window.Made!.WriteCount);
                Part<TextBox>(window, "FromBox").Text = "다섯 시";
                Assert.False(make.IsEnabled);
                Part<TextBox>(window, "FromBox").Text = string.Empty;

                // 남긴 쪽을 바꾸면 쓰기와 기다리기가 뒤집힌다.
                Part<ComboBox>(window, "WriterBox").SelectedIndex = 1;
                Assert.Equal(2, window.Made!.WriteCount);
                Part<ComboBox>(window, "WriterBox").SelectedIndex = 0;

                // 드라이버가 여럿이면 이 장치의 것만, 같은 이름이 없으면 고를 때까지 만들지 않는다.
                Quick(window.LoadTextAsync("SEND Driver: A, Tag: LOT_START_REQ = 1\nSEND Driver: B, Tag: NOPE = 1"));
                Assert.False(make.IsEnabled);
                Part<ComboBox>(window, "DriverBox").SelectedItem = "A";
                Assert.True(make.IsEnabled);
                Part<ComboBox>(window, "DriverBox").SelectedItem = "B";
                Assert.Equal("MAP에 없는 태그", Assert.Single(Lines()).Text);
                Quick(window.LoadTextAsync(string.Empty));
                Assert.Empty(Lines());
            });

            // 짧은 글은 돌아오기 전에 다 읽는다.
            void Quick(Task task) => Assert.True(task.IsCompleted);
            IEnumerable<LogTagRow> Rows() => (IEnumerable<LogTagRow>)Part<DataGrid>(window, "TagGrid").ItemsSource;
            LogTagRow Tag(string name) => Rows().Single(r => r.Name == name);
            IEnumerable<LogLineRow> Lines() => (IEnumerable<LogLineRow>)Part<DataGrid>(window, "LineGrid").ItemsSource;
        });

        /// <summary>긴 로그는 다른 스레드에서 읽는다: 그동안 만들 수 없고, 다른 로그를 넣거나 창을 닫으면 앞의 읽기를 그만둔다.</summary>
        [Fact]
        public void A_long_log_is_read_while_the_window_stays_alive() => _wpf.Run(() =>
        {
            var path = Path.GetTempFileName();
            var window = new FromLogWindow("EQ01_PLC", Catalog(), Array.Empty<WorkflowModel?>(), "log-1", "로그 재현 1", new[] { PlcLogFormat.Auto }, new LayoutStore());
            Task? closed = null;
            try
            {
                File.WriteAllLines(path, Enumerable.Range(0, 20000).Select(i => "10:00:01 RECV EQ_STATUS.MODE = " + i % 2));
                Show(window, () =>
                {
                    var (make, bar, tags) = (Part<Button>(window, "MakeButton"), Part<ProgressBar>(window, "ReadingBar"), Part<Grid>(window, "TagPanel"));
                    Assert.True(window.LoadTextAsync("SEND LOT_START_REQ.REQ = 1").IsCompleted);
                    Assert.True(make.IsEnabled);

                    var reading = window.LoadFileAsync(path);
                    Assert.False(reading.IsCompleted);
                    Assert.Equal((false, Visibility.Visible, false), (make.IsEnabled, bar.Visibility, tags.IsEnabled));
                    Assert.Null(window.Made);
                    WpfThread.Wait(reading);
                    Assert.Equal((Visibility.Collapsed, true, true), (bar.Visibility, tags.IsEnabled, Part<DataGrid>(window, "TagGrid").IsEnabled));
                    Assert.Equal(20000, Lines().Count());
                    Assert.Contains("개를 넘음", Note());

                    // 열지 못한 파일은 알리기만 하고 앞의 로그를 그대로 둔다.
                    WpfThread.Wait(window.LoadFileAsync(path + ".없음"));
                    Assert.StartsWith("로그 파일 열기 실패", Note());
                    Assert.Equal((Visibility.Collapsed, 20000), (bar.Visibility, Lines().Count()));

                    // 읽는 중에 다른 로그를 넣으면 나중 것만 남는다.
                    var first = window.LoadFileAsync(path);
                    var second = window.LoadFileAsync(TestSupport.Sample("client-example.log"));
                    WpfThread.Wait(Task.WhenAll(first, second));
                    Assert.Equal("client-example.log", Part<TextBlock>(window, "SourceText").Text);
                    Assert.True(make.IsEnabled);
                    Assert.Equal(Visibility.Collapsed, bar.Visibility);

                    closed = window.LoadFileAsync(path);
                });
                WpfThread.Wait(closed!);
                Assert.Null(window.Made);
            }
            finally
            {
                File.Delete(path);
            }

            IEnumerable<LogLineRow> Lines() => (IEnumerable<LogLineRow>)Part<DataGrid>(window, "LineGrid").ItemsSource;
            string Note() => Part<DialogWidget>(window, "Frame").Note?.ToString() ?? string.Empty;
        });

        [Fact]
        public void Moved_windows_follow_light_and_dark() => _wpf.Run(() =>
        {
            var before = ThemeManager.IsDark;
            Follows(new CloseWindow("장치 1대"));
            Follows(new HelpWindow("시험", HelpText.Load(typeof(MainWindow).Assembly)));

            void Follows(Window window)
            {
                try
                {
                    Show(window, () =>
                    {
                        foreach (var dark in new[] { true, false })
                        {
                            ThemeManager.Apply(dark, false);
                            WpfThread.Settle();
                            Assert.Equal(dark, (bool)window.FindResource(ThemeKeys.IsDark));
                        }
                    });
                }
                finally
                {
                    ThemeManager.Apply(before, false);
                }
            }
        });
    }
}
