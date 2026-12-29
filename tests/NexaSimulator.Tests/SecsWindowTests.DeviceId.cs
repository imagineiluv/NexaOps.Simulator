using System;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaGEM.Abstractions;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>상대의 Device ID가 다를 때 창이 알리고, 알림의 단추로 맞춰 다시 연결하는지.</summary>
    public sealed partial class SecsWindowTests
    {
        [Fact]
        public async Task A_different_device_id_is_told_and_the_notice_button_matches_it()
        {
            var port = FreePort();
            Desktop.SecsWindow window = null!;
            _wpf.Run(() =>
            {
                window = Open();
                Assert.True(window.OpenSmd(SampleSmd()));
                Box(window, "PortBox").Text = port.ToString();
                Box(window, "DeviceIdBox").Text = "3";
                Box(window, "T3Box").Text = "1";
                Assert.True(window.StartSession());
            });
            TcpClient peer = null!;
            try
            {
                peer = await Within(SecsSessionTests.SelectFromRawPeerAsync(port));
                await TestSupport.EventuallyAsync(() => On(() => window.IsConnected), "창이 연결되지 않았다");
                await SecsSessionTests.WriteRawFrameAsync(peer.GetStream(), 5, 1, 1, 0, 901, new byte[0]);
                await TestSupport.EventuallyAsync(() => On(() => Notice(window).IsOpen), "알리지 않았다");
                _wpf.Run(() =>
                {
                    Assert.Equal(VisualTone.Warning, Notice(window).Tone);
                    Assert.Equal("Device ID 다름: 상대 5, 이쪽 설정 3", Notice(window).Title);
                    Assert.Equal("상대 값으로 다시 연결", Notice(window).ActionText);
                });

                // 상대가 답하지 않아 다른 알림으로 바뀌어도 까닭과 단추가 남는다.
                Task send = Task.CompletedTask;
                _wpf.Run(() =>
                {
                    Grid(window, "MessageGrid").SelectedItem = window.Smd.Messages.First(m => m.Name == "S6F11_LotStarted");
                    send = window.SendSelectedAsync();
                });
                await Within(send);
                _wpf.Run(() =>
                {
                    Assert.Contains("답 없음", Notice(window).Title);
                    Assert.Contains("Device ID 다름: 상대 5, 이쪽 설정 3", Notice(window).Detail);
                    Assert.Equal("상대 값으로 다시 연결", Notice(window).ActionText);
                    Notice(window).ActionCommand!.Execute(null);
                    Assert.Equal("5", Box(window, "DeviceIdBox").Text);
                });

                while ((await Within(SecsSessionTests.ReadRawFrameAsync(peer.GetStream())))[5] != 9) { } // Separate.req를 받으면 닫는다.
                peer.Close();
                peer = await Within(SecsSessionTests.SelectFromRawPeerAsync(port));
                await SecsSessionTests.WriteRawFrameAsync(peer.GetStream(), 5, 0x81, 1, 0, 902, new byte[0]);
                Assert.Equal(new byte[] { 0, 5, 1, 2 }, (await Within(SecsSessionTests.ReadRawFrameAsync(peer.GetStream()))).Take(4).ToArray());
                _wpf.Run(() => Assert.False(Notice(window).IsOpen)); // 포트를 놓기 전에 열어 "다른 프로그램"이라고 하지도 않는다.

                // 다른 알림에는 단추가 남지 않는다.
                _wpf.Run(() =>
                {
                    window.StopSession();
                    Box(window, "DeviceIdBox").Text = "40000";
                    Assert.False(window.StartSession());
                    Assert.Contains("0~32767", Notice(window).Detail);
                    Assert.True(string.IsNullOrEmpty(Notice(window).ActionText));
                    Box(window, "DeviceIdBox").Text = "70000";
                    Assert.False(window.StartSession());
                    Assert.Contains("0~32767", Notice(window).Detail);
                });
            }
            finally
            {
                peer?.Close();
                _wpf.Run(() =>
                {
                    window.StopSession();
                    window.Close();
                });
            }
        }

        [Fact]
        public void A_discarded_reply_is_labelled_apart_from_an_unreadable_message()
        {
            var entry = SecsLog.Read("RECV S1F2 SB=0x00000001 SID=7 PROBLEM64=" + Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes("Device ID가 달라 응답으로 쓰지 않음: 상대 7, 이쪽 설정 3")) + "\n<L [0]>", LogFormat.Auto).Single();
            var row = new SecsLogRow(entry, null, EquipmentRole.Host);
            Assert.Equal("버림", row.CheckText);
            Assert.StartsWith("! Device ID가 달라", row.BodyText);
            Assert.Contains("L", row.BodyText.Split('\n').Last());
        }

        private static NoticeBarWidget Notice(Desktop.SecsWindow window) => (NoticeBarWidget)window.FindName("NoticeBar");
    }
}
