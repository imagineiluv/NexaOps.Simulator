using System.Reflection;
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
        public void Offline_launch_uses_only_settings_window_and_never_exposes_apply() => WithWindow((_, path) =>
        {
            var factory = typeof(App).GetMethod("CreateInitialWindow", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(factory);
            var editor = Assert.IsType<SettingsWindow>(factory!.Invoke(null, new object[] { new[] { "--edit-only", path } }));
            editor.Left = -5000;
            editor.Top = -5000;
            editor.WindowStartupLocation = WindowStartupLocation.Manual;
            editor.ShowActivated = false;
            editor.Show();
            try
            {
                WpfThread.Settle();
                Assert.False(Find<FrameworkElement>(editor, "ApplyButton").IsEnabled);
                Assert.Equal(Visibility.Collapsed, Find<FrameworkElement>(editor, "ApplyButton").Visibility);
                Assert.Null(editor.AppliedPath);
            }
            finally { editor.Close(); }
        });

        [Fact]
        public void Offline_arguments_fail_closed_without_remembered_fallback() => WithWindow((_, path) =>
        {
            var parse = typeof(App).GetMethod("OfflineSettingsPath", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(parse);
            object? Parse(params string[] args) => parse!.Invoke(null, new object[] { args });
            Assert.NotNull(typeof(SettingsWindow).GetConstructor(new[] { typeof(string), typeof(string) }));
            Assert.Null(Parse());
            Assert.Null(Parse(path));
            Assert.Equal(path, Parse("--edit-only", path));
            foreach (var invalid in new[] { new[] { "--edit-only" }, new[] { "--edit-only", "relative.yaml" },
                new[] { "--edit-only", Path.Combine(_folder, "missing.yaml") }, new[] { "--edit-only", path, "extra" },
                new[] { path, "--edit-only" }, new[] { "--edit-onyl", path }, new[] { "-edit-only", path } })
                Assert.IsType<ArgumentException>(Assert.Throws<TargetInvocationException>(() => Parse(invalid)).InnerException);
        });
        [Fact]
        public void Offline_mode_does_not_bind_configured_ports_or_create_logs() => _wpf.Run(() =>
        {
            int FreePort()
            {
                var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                listener.Start();
                int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                return port;
            }
            int port = FreePort(), remotePort = FreePort();
            while (remotePort == port) remotePort = FreePort();
            string path = Path.Combine(_folder, "offline.yaml"), logFolder = Path.Combine(_folder, "must-not-create");
            new EmulatorSettings
            {
                BaseDirectory = _folder,
                Devices = { new DeviceSettings { Name = "PLC", ListenAddress = "127.0.0.1", Port = port, MapFile = "map.xml", Enabled = true } },
                Logs = new LogSettings { Enabled = true, Folder = logFolder },
                Remote = new RemoteSettings { Enabled = true, Port = remotePort },
            }.Save(path);
            var factory = typeof(App).GetMethod("CreateInitialWindow", BindingFlags.Static | BindingFlags.NonPublic)!;
            var editor = Assert.IsType<SettingsWindow>(factory.Invoke(null, new object[] { new[] { "--edit-only", path } }));
            editor.Left = -5000; editor.Top = -5000; editor.WindowStartupLocation = WindowStartupLocation.Manual;
            editor.Show();
            try
            {
                WpfThread.Settle();
                Assert.True(editor.IsOffline);
                Assert.False(Directory.Exists(logFolder));
                Assert.Equal(Visibility.Visible, Find<FrameworkElement>(editor, "OfflineTools").Visibility);
                Click(editor, "ApplyButton"); // Even direct event dispatch is blocked in offline mode.
                Assert.Null(editor.AppliedPath);
                Assert.True(editor.IsVisible);
                foreach (int current in new[] { port, remotePort })
                {
                    var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, current);
                    try { probe.Start(); }
                    finally { probe.Stop(); }
                }
            }
            finally { editor.Close(); }
            Assert.False(Directory.Exists(logFolder));
        });

        [Fact]
        public void Offline_source_editor_checks_existing_formats_without_running()
        {
            var path = TestSupport.Sample("workflows/EQ01_PLC/lot-start-reply.workflow");
            OfflineTextEditorWindow.ValidateText(path, File.ReadAllText(path));
            OfflineTextEditorWindow.ValidateText("map.xml", File.ReadAllText(Path.Combine(_folder, "map.xml")));
            OfflineTextEditorWindow.ValidateText("io.json", "{\"drivers\":[]}");
            Assert.ThrowsAny<Exception>(() => OfflineTextEditorWindow.ValidateText("bad.workflow", "{}"));
            Assert.ThrowsAny<Exception>(() => OfflineTextEditorWindow.ValidateText("bad.xml", "<!DOCTYPE a SYSTEM 'http://127.0.0.1/a'><a/>"));
            Assert.ThrowsAny<Exception>(() => OfflineTextEditorWindow.ValidateText("bad.json", "{broken"));
        }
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
