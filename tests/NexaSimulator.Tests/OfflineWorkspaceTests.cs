using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using NexaGEM.Abstractions;
using NexaSimulator.Desktop;
using Xunit;

namespace NexaSimulator.Tests
{
    [Collection(WpfCollection.Name)]
    public sealed class OfflineWorkspaceTests : IDisposable
    {
        private readonly WpfThread _wpf;
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "nexa-secs-edit-" + Guid.NewGuid().ToString("N"));
        public OfflineWorkspaceTests(WpfThread wpf) { _wpf = wpf; Directory.CreateDirectory(_folder); }
        public void Dispose() => Directory.Delete(_folder, true);

        private string CreateSettings(bool two = true)
        {
            Directory.CreateDirectory(Path.Combine(_folder, "scenarios"));
            File.Copy(TestSupport.Sample("secs", "example.smd"), Path.Combine(_folder, "example.smd"), true);
            File.Copy(TestSupport.Sample("secs", "scenarios", "alive.scenario.yaml"), Path.Combine(_folder, "scenarios", "alive.scenario.yaml"), true);
            string path = Path.Combine(_folder, "simulator.yaml");
            File.WriteAllText(path, string.Join("\n", new[]
            {
                "secs:", "  - name: Selected", "    role: host", "    mode: active",
                "    address: 127.0.0.1", "    port: 7001", "    deviceId: 12",
                "    smdFile: example.smd", "    scenarioFolder: scenarios", "    autoReply: marked",
                "    t3: 11", "    t5: 12", "    t6: 13", "    t7: 14", "    t8: 15",
                "    linkTest: 16", "    sendS1F13: true", "    enabled: true",
                two ? "  - name: Other\n    role: equipment\n    mode: passive\n    address: 127.0.0.1\n    port: 7002\n    t3: 31\n    enabled: false" : "",
                "logs:", "  enabled: false", "  keepDays: 7",
                "remote:", "  enabled: false", "  port: 8791"
            }));
            return path;
        }

        [Fact]
        public void Workspace_requires_explicit_link_for_multiple_and_rejects_runtime_flags()
        {
            string path = CreateSettings();
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "--edit-only", path }));
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "--edit-only", path, "--link", "missing" }));
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "--edit-only", path, "--link", "Selected", "--connect" }));
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "--edit-only", path, "--link", "Selected", "--profile", "old" }));
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "--edit-only", "relative.yaml" }));
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "--edit-only", @"\\server\share\simulator.yaml" }));
            string invalid = Path.Combine(_folder, "invalid.yaml");
            File.WriteAllText(invalid, "secs: [broken");
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "--edit-only", invalid }));
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "--link", "Selected" }));
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "--edit-only", path + ".missing" }));
        }

        [Fact]
        public void Workspace_loads_one_link_without_overrides_and_keeps_yaml_unchanged()
        {
            string path = CreateSettings(false);
            string before = File.ReadAllText(path);
            var options = StartupOptions.Parse(new[] { "--edit-only", path });
            Assert.True(options.IsEditOnly);
            Assert.False(options.Connect);
            Assert.Equal("Selected", options.Workspace!.Link.Name);
            Assert.Equal(EquipmentRole.Host, options.Workspace.Link.ToSession().Role);
            Assert.Equal(ConnectionMode.Active, options.Workspace.Link.ToSession().Mode);
            Assert.Equal(11, options.Workspace.Link.T3);
            Assert.Equal("marked", options.Workspace.Link.AutoReply);
            Assert.Equal(16, options.Workspace.Link.LinkTest);
            Assert.Equal(Path.Combine(_folder, "example.smd"), options.Workspace.SmdPath);
            Assert.Equal(Path.Combine(_folder, "scenarios"), options.Workspace.ScenarioFolder);
            Assert.Equal(before, File.ReadAllText(path));
        }

        [Fact]
        public void Native_editor_imports_full_settings_is_offline_and_never_writes_layout_or_yaml() => _wpf.Run(() =>
        {
            string path = CreateSettings();
            byte[] before = File.ReadAllBytes(path);
            string layout = Path.Combine(_folder, "remembered.txt");
            File.WriteAllText(layout, "secs.port=9999\nsecs.role=equipment\n");
            string remembered = File.ReadAllText(layout);
            var options = StartupOptions.Parse(new[] { "--edit-only", path, "--link", "Selected" });
            var window = SimulatorStartup.Open(options, layout, legacyLayoutFile: layout);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -5000;
            window.Top = -5000;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Show();
            try
            {
                WpfThread.Settle();
                Assert.True(window.IsEditOnly);
                Assert.False(window.IsStarted);
                Assert.False(window.IsConnected);
                Assert.False(((FrameworkElement)window.FindName("ConnectButton")).IsEnabled);
                Assert.False(((TextBox)window.FindName("PortBox")).IsEnabled);
                Assert.Equal("7001", ((TextBox)window.FindName("PortBox")).Text);
                Assert.Equal("12", ((TextBox)window.FindName("DeviceIdBox")).Text);
                Assert.Equal("11", ((TextBox)window.FindName("T3Box")).Text);
                Assert.Equal("12", ((TextBox)window.FindName("T5Box")).Text);
                Assert.Equal("13", ((TextBox)window.FindName("T6Box")).Text);
                Assert.Equal("14", ((TextBox)window.FindName("T7Box")).Text);
                Assert.Equal("15", ((TextBox)window.FindName("T8Box")).Text);
                Assert.Equal("16", ((TextBox)window.FindName("LinkTestBox")).Text);
                Assert.Equal(1, ((ComboBox)window.FindName("AutoReplyBox")).SelectedIndex);
                Assert.True(((CheckBox)window.FindName("S1F13Box")).IsChecked);
                Assert.NotEmpty(window.Smd.Messages);
                Assert.False(window.StartSession());
                Assert.False(window.IsStarted);
                Assert.Equal(1, ((ComboBox)window.FindName("RoleBox")).SelectedIndex);
                Assert.Equal(1, ((ComboBox)window.FindName("ModeBox")).SelectedIndex);
                var scenarios = (ScenarioPanel)window.FindName("ScenarioPane");
                Assert.Equal(Path.Combine(_folder, "scenarios"), scenarios.Folder);
                Assert.Single(scenarios.Rows);
                Assert.False(scenarios.Run());
            }
            finally { window.Close(); }
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Equal(remembered, File.ReadAllText(layout));
        });
    }
}
