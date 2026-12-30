using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexaGEM.Abstractions;
using NexaSimulator.Desktop;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    // 보내기 전에 묻는 일: 이 PC 밖의 상대, 답이 없던 요청.
    public sealed partial class SecsWindowTests
    {
        private static (IPEndPoint, IPEndPoint) Tcp(string local, int localPort, string remote, int remotePort) =>
            (new IPEndPoint(IPAddress.Parse(local), localPort), new IPEndPoint(IPAddress.Parse(remote), remotePort));

        private static SecsPeer Elsewhere(SecsSessionSettings settings) =>
            SecsPeer.From(settings, new[] { Tcp("192.0.2.1", settings.Port, "192.0.2.7", 50001) });

        [Fact]
        public void The_peer_is_on_this_pc_only_when_every_connection_is()
        {
            var passive = new SecsSessionSettings { Mode = ConnectionMode.Passive, Address = "0.0.0.0", Port = 5000 };
            SecsPeer Find(SecsSessionSettings settings, params (IPEndPoint, IPEndPoint)[] open) => SecsPeer.From(settings, open);

            Assert.True(Find(passive, Tcp("127.0.0.1", 5000, "127.0.0.1", 50001)).IsThisPc);
            Assert.True(Find(passive, Tcp("::ffff:127.0.0.1", 5000, "::ffff:127.0.0.1", 50001)).IsThisPc);
            // 이 PC의 자기 주소로 붙은 것도 이 PC다.
            Assert.True(Find(passive, Tcp("192.0.2.1", 5000, "192.0.2.1", 50001)).IsThisPc);
            var far = Find(passive, Tcp("192.0.2.1", 5000, "192.0.2.7", 50001), Tcp("127.0.0.1", 5000, "127.0.0.1", 50002));
            Assert.False(far.IsThisPc);
            Assert.Contains("192.0.2.7", far.Address);
            // 못 찾으면 이 PC로 보지 않는다. 다른 포트의 연결은 상관없다.
            var unknown = Find(passive, Tcp("127.0.0.1", 6000, "127.0.0.1", 5000));
            Assert.False(unknown.IsThisPc);
            Assert.Equal("주소 확인 안 됨", unknown.Address);

            var active = new SecsSessionSettings { Mode = ConnectionMode.Active, Address = "192.0.2.7", Port = 5000 };
            var there = Find(active, Tcp("192.0.2.1", 50001, "192.0.2.7", 5000), Tcp("127.0.0.1", 50002, "127.0.0.1", 5000));
            Assert.False(there.IsThisPc);
            Assert.Equal("192.0.2.7:5000", there.Address);
            active.Address = "localhost";
            Assert.True(Find(active, Tcp("127.0.0.1", 50001, "127.0.0.1", 5000)).IsThisPc);
        }

        [Fact]
        public async Task Sending_outside_this_pc_asks_first_and_the_list_only_edits()
        {
            var questions = new List<string>();
            var answer = MessageBoxResult.Cancel;
            var got = 0;
            await WithHost(request => { got++; return request.CreateReply(Item.B(0)); }, async window =>
            {
                _wpf.Run(() => window.AskOverride = text => { questions.Add(text); return answer; });

                // 이 PC 안의 상대: 실제 연결 목록에서 찾고, 묻지 않는다.
                Assert.True(On(() => SecsPeer.Find(new SecsSessionSettings { Mode = ConnectionMode.Passive, Port = int.Parse(Box(window, "PortBox").Text) }).IsThisPc));
                await SendAsync(window);
                Assert.Empty(questions);
                Assert.Equal(1, got);

                // 보낸 줄은 세션 스레드에서 와서 보내기가 끝난 뒤에 목록에 들어올 수 있다.
                await TestSupport.EventuallyAsync(() => On(() => Grid(window, "LiveGrid").Items.Cast<SecsLogRow>().Any(r => r.Name == "S6F11_LotStarted")), "보낸 줄 표시");

                // 이 PC 밖의 상대: 취소하면 어느 키로도 나가지 않는다.
                _wpf.Run(() => window.FindPeer = Elsewhere);
                await SendAsync(window);
                _wpf.Run(() =>
                {
                    Assert.True(window.HandleKey(Key.F5, ModifierKeys.None, null));
                    Assert.True(window.HandleKey(Key.Enter, ModifierKeys.Control, Box(window, "NameBox")));
                    var live = Grid(window, "LiveGrid");
                    live.SelectedItem = live.Items.Cast<SecsLogRow>().First(row => row.Name == "S6F11_LotStarted");
                    Assert.True(window.HandleKey(Key.R, ModifierKeys.Control, null));
                });
                Assert.Equal(4, questions.Count);
                Assert.All(questions, text =>
                {
                    Assert.Contains("S6F11 S6F11_LotStarted 보내기", text);
                    Assert.Contains("상대: 호스트 · 192.0.2.7 · Device ID 3", text);
                    Assert.Contains("<L [3]", text);
                });
                Assert.Equal(1, got);

                // 목록의 Enter는 묻지도 보내지도 않고 값 칸으로 간다.
                _wpf.Run(() =>
                {
                    Assert.True(window.HandleKey(Key.Enter, ModifierKeys.None, Grid(window, "MessageGrid")));
                    Assert.False(((SecsItemRow)Grid(window, "ItemGrid").SelectedItem).Item.IsList);
                });
                Assert.Equal(4, questions.Count);

                answer = MessageBoxResult.Yes;
                await SendAsync(window);
                Assert.Equal(2, got);

                // 묻는 사이에 연결이 끝나면 예를 눌러도 보내지 않는다.
                _wpf.Run(() => window.AskOverride = _ => { window.StopSession(); return MessageBoxResult.Yes; });
                await SendAsync(window);
                Assert.Equal(2, got);
                Assert.Contains("보내지 않음", On(() => ((TextBlock)window.FindName("StatusText")).Text));
            });
        }

        [Fact]
        public async Task A_scenario_asks_once_before_it_sends_outside_this_pc()
        {
            var questions = new List<string>();
            var answer = MessageBoxResult.Cancel;
            var got = 0;
            await WithHost(request => { got++; return request.CreateReply(Item.B(0)); }, async window =>
            {
                async Task<Scenarios.ScenarioRun> RunAsync()
                {
                    var run = On(() => window.Scenarios.Start(Scenarios.Scenario.Parse("steps:\n  - send: S6F11_LotStarted\n  - send: S6F11_LotStarted\n"))!);
                    await TestSupport.EventuallyAsync(() => On(() => run.State) != Scenarios.ScenarioRunState.Running, "시나리오가 끝나야 한다");
                    return run;
                }

                _wpf.Run(() =>
                {
                    window.AskOverride = text => { questions.Add(text); return answer; };
                    window.FindPeer = Elsewhere;
                });
                Assert.Equal(Scenarios.ScenarioRunState.Stopped, (await RunAsync()).State);
                Assert.Equal(0, got);
                Assert.Contains("상대: 호스트 · 192.0.2.7", Assert.Single(questions));

                answer = MessageBoxResult.Yes;
                Assert.Equal(Scenarios.ScenarioRunState.Done, (await RunAsync()).State);
                Assert.Equal(Scenarios.ScenarioRunState.Done, (await RunAsync()).State);
                Assert.Equal(4, got);
                Assert.Equal(2, questions.Count);
            });
        }

        [Fact]
        public async Task A_request_without_an_answer_is_not_repeated_without_asking()
        {
            var questions = new List<string>();
            var got = 0;
            await WithHost(_ => { got++; return null; }, async window =>
            {
                _wpf.Run(() => window.AskOverride = text => { questions.Add(text); return MessageBoxResult.Cancel; });
                await SendAsync(window);
                Assert.Empty(questions);
                await TestSupport.EventuallyAsync(() => On(() => Grid(window, "LiveGrid").Items.Cast<SecsLogRow>().Any(r => r.IsUnanswered)), "답 없음 표시");

                await SendAsync(window);
                Task resend = null!;
                _wpf.Run(() =>
                {
                    var live = Grid(window, "LiveGrid");
                    live.SelectedItem = live.Items.Cast<SecsLogRow>().First(row => row.IsUnanswered);
                    resend = window.ResendSelectedAsync();
                });
                await Within(resend);
                Assert.Equal(2, questions.Count);
                Assert.All(questions, text => Assert.Contains("같은 요청에 답 없었음", text));
                Assert.Equal(1, got);
            });
        }

        private async Task SendAsync(SecsWindow window)
        {
            Task send = null!;
            _wpf.Run(() => send = window.SendSelectedAsync());
            await Within(send);
        }

        /// <summary>예제 SMD를 연 장비 창에 호스트를 붙이고 S6F11을 고른 채로 시험한다.</summary>
        private async Task WithHost(Func<SecsMessage, SecsMessage?> reply, Func<SecsWindow, Task> test)
        {
            var port = FreePort();
            SecsWindow window = null!;
            _wpf.Run(() =>
            {
                window = Open();
                Assert.True(window.OpenSmd(SampleSmd()));
                Box(window, "PortBox").Text = port.ToString();
                Box(window, "DeviceIdBox").Text = "3";
                Box(window, "T3Box").Text = "1";
                Grid(window, "MessageGrid").SelectedItem = window.Smd.Messages.First(m => m.Name == "S6F11_LotStarted");
                Assert.True(window.StartSession());
            });
            var host = new SecsSession(new SecsSessionSettings { Role = EquipmentRole.Host, Mode = ConnectionMode.Active, Port = port, DeviceId = 3, T3 = 3, T5 = 1 })
            {
                ReplyPicker = request => Task.FromResult(reply(request)),
            };
            try
            {
                host.Start();
                await TestSupport.EventuallyAsync(() => host.IsConnected && On(() => window.IsConnected), "창이 연결되지 않았다", 15000);
                await test(window);
            }
            finally
            {
                await Within(host.DisposeAsync().AsTask());
                _wpf.Run(() =>
                {
                    window.StopSession();
                    window.Close();
                });
            }
        }
    }
}
