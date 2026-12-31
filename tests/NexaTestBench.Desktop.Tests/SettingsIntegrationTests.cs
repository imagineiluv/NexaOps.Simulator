using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class SettingsIntegrationTests
    {
        /// <summary>예전 판의 네 번째 탭(시뮬레이터 설정)을 보다가 닫았으면, 새 판에서는 연결 화면 안의 같은 설정이 열린다.</summary>
        [Theory]
        [InlineData(3,null,0,"plc")]
        [InlineData(0,null,0,"status")]
        [InlineData(1,"secs",1,"secs")]
        [InlineData(0,"tcp-from-a-newer-version",0,"status")]
        public void Main_window_restores_the_place_without_connecting(int tab,string? section,int shownTab,string shownSection) => PreviewTests.OnSta(() =>
        {
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                Assert.Null(new WindowPrefs { Tab = tab, ConnectionSection = section }.Save(Path.Combine(folder, "window-wpf.json")));
                var model = new BenchViewModel(Path.Combine(AppContext.BaseDirectory, "profiles"), folder,
                    _ => throw new InvalidOperationException("settings must never connect"), action => action());
                var window = new MainWindow(model);
                var tabs = Assert.IsType<TabControl>(window.FindName("Tabs"));
                Assert.Equal(new object[] { "연결", "워크플로우", "결과" }, tabs.Items.Cast<TabItem>().Select(item => item.Header));
                Assert.Equal(shownTab, tabs.SelectedIndex);
                var page = Assert.IsType<ConnectionPage>(Assert.IsType<ContentControl>(window.FindName("ConnectionHost")).Content);
                Assert.Equal(shownSection, page.Current);
                model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                window.Close();
            }
            finally { Directory.Delete(folder, true); }
        });
    }
}
