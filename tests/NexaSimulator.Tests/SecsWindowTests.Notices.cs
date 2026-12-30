using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaGEM.Abstractions;
using NexaOps.Common;
using NexaOps.Common.Wpf;
using NexaSimulator.Desktop;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    public sealed partial class SecsWindowTests
    {
        [Fact]
        public async Task A_peer_that_drops_the_link_is_warned_and_stays_in_the_lists()
        {
            var port = FreePort();
            var window = On(() =>
            {
                var w = Open();
                ((TextBox)w.FindName("PortBox")).Text = port.ToString();
                Assert.True(w.StartSession());
                return w;
            });
            SecsSession Host() => new SecsSession(new SecsSessionSettings { Role = EquipmentRole.Host, Mode = ConnectionMode.Active, Port = port, T5 = 1 });
            var host = Host();
            try
            {
                host.Start();
                await TestSupport.EventuallyAsync(() => On(() => window.IsConnected), "연결되지 않았다");
                // 메시지를 받은 뒤의 끊김이다. 받기 전이면 Device ID를 보라는 알림이 따로 뜬다.
                await Within(host.SendAsync(1, 1, true, null));
                await TestSupport.EventuallyAsync(() => On(() => window.LiveCount) == 2, "주고받은 메시지가 보이지 않는다");
                await Within(host.DisposeAsync().AsTask());
                await TestSupport.EventuallyAsync(() => On(() => Rows(window).Any(r => r.IsEvent)), "끊긴 줄이 없다");
                _wpf.Run(() =>
                {
                    var bar = (NoticeBarWidget)window.FindName("NoticeBar");
                    Assert.True(bar.IsOpen);
                    Assert.Equal(VisualTone.Warning, bar.Tone);
                    Assert.Equal("연결 끊김. 다시 접속 대기.", bar.Title);
                    var log = ((NoticeCenter)window.FindName("Notices")).Log;
                    Assert.Equal("경고 1", log.BadgeText());

                    // 메시지가 아니라서 다시 보내거나 SMD, 시나리오로 만들 수 없다.
                    var row = Assert.Single(Rows(window), r => r.IsEvent);
                    Assert.Equal(("끊김", "연결 끊김. 다시 접속 대기.", string.Empty), (row.DirectionText, row.Preview, row.SxFy));
                    Assert.Equal(Rows(window).Length - 1, window.LiveCount);
                    Grid(window, "LiveGrid").SelectedItem = row;
                    Assert.False(((Button)window.FindName("LiveToSmdButton")).IsEnabled);
                    Assert.False(((Button)window.FindName("LiveToScenarioButton")).IsEnabled);
                    Assert.False(window.MakeScenarioFromLive());
                });

                // 다시 연결되면 막대는 닫히고 목록에는 남는다. 이쪽이 끊은 것은 경고하지 않는다.
                host = Host();
                host.Start();
                await TestSupport.EventuallyAsync(() => On(() => window.IsConnected), "다시 연결되지 않았다");
                _wpf.Run(() =>
                {
                    Assert.False(((NoticeBarWidget)window.FindName("NoticeBar")).IsOpen);
                    Assert.True(window.DropConnection());
                });
                await TestSupport.EventuallyAsync(() => On(() => Rows(window).Count(r => r.IsEvent)) == 2, "이쪽이 끊은 줄이 없다");
                _wpf.Run(() =>
                {
                    var notices = (NoticeCenter)window.FindName("Notices");
                    Assert.Equal(1, notices.Log.Problems);
                    Assert.Contains(notices.Log.Items, n => n.Title == "연결 끊김. 다시 접속 대기." && n.Level == NoticeLevel.Warning);
                    notices.Open();
                    Assert.Equal(string.Empty, notices.Log.BadgeText());
                });
            }
            finally
            {
                await Within(host.DisposeAsync().AsTask());
                _wpf.Run(() => window.Close());
            }
        }

        private static SecsLogRow[] Rows(SecsWindow window) => Grid(window, "LiveGrid").Items.Cast<SecsLogRow>().ToArray();
    }
}
