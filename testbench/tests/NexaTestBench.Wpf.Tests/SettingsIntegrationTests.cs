using System.IO;
using System.Windows.Controls;
using Xunit;

namespace NexaTestBench.Wpf.Tests;

public sealed class SettingsIntegrationTests
{
    [Fact]
    public void Main_window_restores_fourth_tab_without_connecting() => PreviewTests.OnSta(() =>
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Null(new WindowPrefs { Tab = 3 }.Save(Path.Combine(folder, "window-wpf.json")));
            var model = new BenchViewModel(Path.Combine(AppContext.BaseDirectory, "profiles"), folder,
                _ => throw new InvalidOperationException("settings must never connect"), action => action());
            var window = new MainWindow(model);
            var tabs = Assert.IsType<TabControl>(window.FindName("Tabs"));
            Assert.Equal(4, tabs.Items.Count);
            Assert.Equal(3, tabs.SelectedIndex);
            var host = Assert.IsType<ContentControl>(window.FindName("SimulatorSettingsHost"));
            var page = Assert.IsType<SimulatorSettingsPage>(host.Content);
            window.SetDark(true);
            var inner = Assert.IsType<TabControl>(page.FindName("WorkspaceTabs"));
            Assert.Equal(window.FindResource("Panel"), inner.Background);
            model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            window.Close();
        }
        finally { Directory.Delete(folder, true); }
    });
}
