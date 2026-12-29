using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NexaEmulator.Configuration;
using NexaEmulator.Desktop;
using NexaEmulator.Desktop.ViewModels;
using NexaFramework.Design;
using NexaFramework.Design.ViewModels;
using NexaFramework.Design.Wpf;
using NexaOps.Common.Wpf;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>설정 창을 실제로 띄워 장치 추가, 포트 오류 고치기, 저장하고 적용을 해 본다.</summary>
    [Collection(WpfCollection.Name)]
    public sealed class SettingsWindowTests : IDisposable
    {
        private readonly WpfThread _wpf;
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "nexa-settings-" + Guid.NewGuid().ToString("N"));

        public SettingsWindowTests(WpfThread wpf)
        {
            _wpf = wpf;
            Directory.CreateDirectory(_folder);
            File.Copy(Path.Combine(TestSupport.RepoRoot(), "samples", "EQ01_PLC_MAP.xml"), Path.Combine(_folder, "map.xml"));
        }

        public void Dispose() => Directory.Delete(_folder, true);

        [Fact]
        public void A_wrong_port_is_shown_under_the_field_and_stops_saving() => WithWindow((window, path) =>
        {
            Click(window, "AddDeviceButton");
            Find<TextBox>(window, "MapBox").Text = "map.xml";
            var port = Find<TextBox>(window, "PortBox");
            Assert.Equal("5001", port.Text);
            port.Text = "70000";

            var field = Above<FormFieldWidget>(port);
            Assert.Equal("0~65535 사이 숫자만 가능.", field.Error);
            Assert.Contains(field.Error!, AutomationProperties.GetItemStatus(port));

            Click(window, "SaveButton");
            Assert.Null(window.SavedPath);
            Assert.True(Find<NoticeBarWidget>(window, "NoticeBar").IsOpen);
            Assert.Single(EmulatorSettings.Load(path).Devices);

            port.Text = "5002";
            Assert.Null(field.Error);
            Click(window, "ApplyButton");
            Assert.Equal(path, window.AppliedPath);
            Assert.Equal(new[] { 5000, 5002 }, EmulatorSettings.Load(path).Devices.Select(d => d.Port));
        });

        /// <summary>오류가 남은 설정은 묻고, 취소하면 파일을 건드리지 않는다.</summary>
        [Fact]
        public void Saving_with_errors_asks_first() => WithWindow((window, path) =>
        {
            var before = File.ReadAllText(path);
            var answers = new Answers(DialogAnswer.Cancel);
            window.Dialogs = answers;
            Find<TextBox>(window, "MapBox").Text = "없는파일.xml";
            Click(window, "SaveButton");
            Assert.StartsWith("설정 오류 1개", Assert.Single(answers.Asked).Title);
            Assert.Null(window.SavedPath);
            Assert.Equal(before, File.ReadAllText(path));

            answers.Next = DialogAnswer.Accept;
            Click(window, "SaveButton");
            Assert.Equal(path, window.SavedPath);
            Assert.Equal("없는파일.xml", EmulatorSettings.Load(path).Devices[0].MapFile);
        });

        /// <summary>고친 것이 남은 채 닫으면 묻는다. 취소는 창을 남기고, 저장 안 함은 파일을 두고 닫는다.</summary>
        [Fact]
        public void Closing_with_changes_asks_first() => WithWindow((window, path) =>
        {
            var before = File.ReadAllText(path);
            var answers = new Answers(DialogAnswer.Cancel);
            window.Dialogs = answers;
            Find<TextBox>(window, "PortBox").Text = "5009";
            window.Close();
            Assert.Single(answers.Asked);
            Assert.True(window.IsVisible);

            answers.Next = DialogAnswer.Alternative;
            window.Close();
            Assert.False(window.IsVisible);
            Assert.Null(window.SavedPath);
            Assert.Equal(before, File.ReadAllText(path));
        });

        [Fact]
        public void Every_input_and_icon_button_has_a_name_for_a_screen_reader() => WithWindow((window, _) =>
        {
            Find<Expander>(window, "IoConfigExpander").IsExpanded = true;
            WpfThread.Settle();
            var nameless = Below(window)
                .Where(e => e is TextBox || e is ComboBox || e is ButtonBase)
                .Cast<FrameworkElement>()
                .Where(e => e.TemplatedParent is null && e.IsVisible)
                .Where(e => string.IsNullOrEmpty(System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(e).GetName()))
                .Select(e => e.Name)
                .ToList();
            Assert.Empty(nameless);
        });

        /// <summary>Tab은 화면에 적힌 차례대로 간다. 오른쪽에 붙인 단추를 먼저 적으면 글 상자보다 먼저 잡힌다.</summary>
        [Fact]
        public void Tab_reaches_the_path_before_its_browse_button() => WithWindow((window, _) =>
        {
            Find<Expander>(window, "IoConfigExpander").IsExpanded = true;
            WpfThread.Settle();
            foreach (var (box, button) in new[]
            {
                ("MapBox", "BrowseMapButton"), ("SnapshotBox", "BrowseSnapshotButton"),
                ("WorkflowFolderBox", "BrowseWorkflowFolderButton"), ("IoConfigBox", "BrowseIoConfigButton"),
            })
            {
                Find<TextBox>(window, box).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                Assert.Equal(button, (FocusManager.GetFocusedElement(window) as FrameworkElement)?.Name);
            }
        });

        [Fact]
        public void The_window_follows_the_theme_of_the_product() => WithWindow((window, _) =>
        {
            var light = ((SolidColorBrush)window.Background).Color;
            try
            {
                ThemeManager.Apply(true, false);
                WpfThread.Settle();
                Assert.NotEqual(light, ((SolidColorBrush)window.Background).Color);
            }
            finally
            {
                ThemeManager.Apply(false, false);
            }

            WpfThread.Settle();
            Assert.Equal(light, ((SolidColorBrush)window.Background).Color);
        });

        [Fact]
        public void A_device_shows_its_worst_finding_and_a_disabled_one_stays_gray()
        {
            var row = new DeviceEditRow(new DeviceSettings { Name = "A", Port = 5000, Enabled = true });
            Assert.Equal("정상", row.StateText);

            row.SetFindings(new[] { new FindingRow(CheckLevel.Warning, "w"), new FindingRow(CheckLevel.Error, "e") });
            Assert.Equal("오류 1", row.StateText);
            Assert.Equal(VisualTone.Danger, row.Tone);

            row.Enabled = false;
            Assert.Equal("꺼짐, 오류 1", row.StateText);
            Assert.Equal(VisualTone.Neutral, row.Tone);
        }

        [Fact]
        public void Only_what_a_person_changes_counts_as_an_edit()
        {
            var row = new DeviceEditRow(new DeviceSettings { Name = "A", Port = 5000, WorkflowFolder = "workflows/A", Enabled = true });
            var edits = 0;
            row.Edited += (s, e) => edits++;
            row.SetFindings(Array.Empty<FindingRow>());
            Assert.Equal(0, edits);

            row.PortText = "5001";
            row.PortText = "5001";
            Assert.Equal(1, edits);
            row.Name = "B";
            Assert.Equal("workflows/B", row.WorkflowFolder);
        }

        private void WithWindow(Action<SettingsWindow, string> test) => _wpf.Run(() =>
        {
            var path = Path.Combine(_folder, "emulator.yaml");
            new EmulatorSettings
            {
                BaseDirectory = _folder,
                Devices = { new DeviceSettings { Name = "EQ01_PLC", ListenAddress = "127.0.0.1", Port = 5000, MapFile = "map.xml", WorkflowFolder = "workflows/EQ01_PLC", Enabled = true } },
            }.Save(path);
            var window = new SettingsWindow(path)
            {
                Left = -5000,
                Top = -5000,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
            };
            window.Show();
            try
            {
                WpfThread.Settle();
                test(window, path);
            }
            finally
            {
                // 고친 것이 남아 있으면 닫을 때 저장할지 묻는 상자가 뜬다. 시험은 답할 사람이 없으므로 묻지 않고 닫게 한다.
                typeof(SettingsWindow).GetField("_closeConfirmed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(window, true);
                window.Close();
            }
        });

        /// <summary>묻는 창 대신 정한 답을 하고, 무엇을 물었는지 적어 둔다.</summary>
        private sealed class Answers : IDialogs
        {
            public Answers(DialogAnswer next) => Next = next;

            public DialogAnswer Next { get; set; }

            public List<DialogQuestion> Asked { get; } = new List<DialogQuestion>();

            public DialogAnswer Ask(DialogQuestion question)
            {
                Asked.Add(question);
                return Next;
            }
        }

        private static T Find<T>(Window window, string name) where T : class => Assert.IsAssignableFrom<T>(window.FindName(name));

        private static void Click(Window window, string name)
        {
            Find<ButtonBase>(window, name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WpfThread.Settle();
        }

        private static T Above<T>(DependencyObject element) where T : DependencyObject
        {
            DependencyObject? at = element;
            while (at != null && !(at is T)) at = VisualTreeHelper.GetParent(at);
            return Assert.IsType<T>(at);
        }

        private static System.Collections.Generic.IEnumerable<DependencyObject> Below(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var deeper in Below(child)) yield return deeper;
            }
        }
    }
}
