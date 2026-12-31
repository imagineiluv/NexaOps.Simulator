using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    public sealed class LinkDeskTests
    {
        private readonly List<FakeLink> _made = new();

        [Fact]
        public async Task States_signals_and_messages_reach_the_item_that_owns_the_connection()
        {
            await using LinkDesk desk = Desk();
            LinkItem plc = ItemOf(desk, Lab.Indexer, "all", "plc"), eqp = ItemOf(desk, Lab.Indexer, "all", "eqp");
            desk.Connect(plc);
            desk.Connect(eqp);
            Assert.Equal(ConnectionState.Waiting, plc.Status.State);
            Assert.Equal("17000 포트에서 CIM의 접속을 기다립니다.", desk.LogOf(Lab.Indexer).First().Text);

            _made[0].Report(ConnectionState.Connected);
            _made[0].Signal("Alive", true);
            Assert.True(plc.Signals!["Alive"]);
            Assert.Equal(ConnectionState.Waiting, eqp.Status.State);
            _made[1].Get(new FrameMessage(new Frame("REQ", 0, "CTL", "0000", "RGET", "C-1")));
            Assert.Equal(("설비 명령", "받음: RGET REQ C-1 (시험 중이 아니어서 답하지 않았습니다)"), (desk.LogOf(Lab.Indexer).First().Who, desk.LogOf(Lab.Indexer).First().Text));

            _made[0].Report(ConnectionState.Waiting, "CIM이 연결을 끊었습니다.");
            Assert.Null(plc.Signals);
            Assert.Equal("CIM이 연결을 끊었습니다.", desk.LogOf(Lab.Indexer).First().Text);
            desk.Disconnect(plc);
            Assert.True(_made[0].Closed);
            // 끊은 뒤에 늦게 온 일은 버린다.
            _made[0].Report(ConnectionState.Connected);
            Assert.Equal(ConnectionState.Off, plc.Status.State);
        }

        [Fact]
        public async Task A_run_that_listens_hears_everything_in_order()
        {
            await using LinkDesk desk = Desk();
            LinkItem plc = ItemOf(desk, Lab.Indexer, "all", "plc"), eqp = ItemOf(desk, Lab.Indexer, "all", "eqp");
            var heard = new List<LinkHappening>();
            desk.Connect(plc);
            desk.Connect(eqp);
            _made[0].ReadAway("Alive");
            desk.Happened += heard.Add;
            desk.IsAwaited = (_,_)=>true; // actual ScenarioRun sets/clears this together with Hear
            _made[0].Report(ConnectionState.Connected);
            _made[0].Signal("Alive", true);
            _made[0].Signal("Alive", false);
            _made[0].ReadAway("Alive");
            _made[1].Get(new FrameMessage(new Frame("REQ", 0, "CTL", "0000", "RGET", "C-1")));

            Assert.Equal(new[] { typeof(StatusHappened), typeof(LevelsCame), typeof(LevelsCame), typeof(SignalsWereRead), typeof(MessageCame) }, heard.Select(item => item.GetType()));
            Assert.Null(((LevelsCame)heard[1]).Before);
            Assert.True(((LevelsCame)heard[2]).Before!["Alive"]);
            Assert.Equal(new[] { plc, plc, plc, plc, eqp }, heard.Select(item => item.Item));
            Assert.Equal(heard.Select(item => item.Stamp).Order(), heard.Select(item => item.Stamp));
            Assert.Equal("받음: RGET REQ C-1", desk.LogOf(Lab.Indexer).First().Text);
        }

        [Fact]
        public async Task Passive_observer_does_not_hide_unanswered_no_run_or_change_active_awaited_behavior()
        {
            await using LinkDesk desk=Desk();
            LinkItem eqp=ItemOf(desk,Lab.Indexer,"all","eqp");
            var heard=new List<LinkHappening>();
            desk.Happened+=heard.Add; // UI, not a running scenario
            desk.Connect(eqp);
            var request=new FrameMessage(new Frame("REQ",0,"CTL","0000","RGET","C-1"));
            _made[0].Get(request);
            string inactive=desk.LogOf(Lab.Indexer).First().Text;
            Assert.Contains("RGET REQ C-1 (",inactive);
            desk.IsAwaited=(_,_)=>true;
            _made[0].Get(request);
            Assert.EndsWith("RGET REQ C-1",desk.LogOf(Lab.Indexer).First().Text);
            desk.IsAwaited=null;
            _made[0].Get(request);
            Assert.Equal(inactive,desk.LogOf(Lab.Indexer).First().Text);
            Assert.Equal(3,heard.OfType<MessageCame>().Count());
        }
        [Fact]
        public async Task Passive_traffic_observer_accepts_partial_snapshots_without_fabricated_initial_edges()
        {
            await using LinkDesk desk=Desk();
            LinkItem plc=ItemOf(desk,Lab.Indexer,"all","plc");
            var turns=new List<LinkTraffic>();
            desk.Passed+=turns.Add;
            desk.Connect(plc);_made[0].Report(ConnectionState.Connected);
            _made[0].Signal("Alive",true);
            _made[0].Signal("SendAble",false); // previously unobserved key; no edge and no KeyNotFoundException
            Assert.Empty(turns);Assert.False(plc.Signals!["SendAble"]);
            _made[0].Signal("SendAble",true);
            var edge=Assert.IsType<SignalTurned>(Assert.Single(turns));
            Assert.Equal("SendAble",edge.Signal);Assert.True(edge.On);
        }
        [Fact]
        public async Task What_the_equipment_turns_is_written_down_once()
        {
            await using LinkDesk desk = Desk();
            LinkItem plc = ItemOf(desk, Lab.Indexer, "all", "plc");
            string[] Turns() => desk.LogOf(Lab.Indexer).Select(entry => entry.Text).Where(text => text.Contains("Alive", StringComparison.Ordinal)).Reverse().ToArray();
            desk.Connect(plc);
            _made[0].Report(ConnectionState.Connected);
            // 처음 읽은 값은 바뀐 것이 아니다.
            _made[0].Signal("Alive", false);
            Assert.Empty(Turns());
            _made[0].Signal("Alive", true);
            _made[0].Signal("Alive", true);
            Assert.Equal(new[] { "받음: Alive ON" }, Turns());
            // 테스터가 쓴 것이 바뀌어 돌아오면 다시 적지 않는다.
            await desk.SetAsync(plc, "Alive", false);
            _made[0].Signal("Alive", false);
            Assert.Equal(new[] { "받음: Alive ON", "보냄: Alive OFF" }, Turns());
            _made[0].Signal("Alive", true);
            Assert.Equal("받음: Alive ON", Turns().Last());
            // 이미 그 값이면 바뀌지 않으므로, 그 뒤에 설비가 바꾼 것을 놓치지 않는다.
            await desk.SetAsync(plc, "Alive", true);
            _made[0].Signal("Alive", false);
            _made[0].Signal("Alive", true);
            Assert.Equal(new[] { "보냄: Alive ON", "받음: Alive OFF", "받음: Alive ON" }, Turns().Skip(Turns().Length - 3));
        }

        [Fact]
        public async Task What_the_tester_sends_is_written_down()
        {
            await using LinkDesk desk = Desk();
            LinkItem plc = ItemOf(desk, Lab.Indexer, "all", "plc");
            await Assert.ThrowsAsync<InvalidOperationException>(() => desk.SetAsync(plc, "Alive", true));
            desk.Connect(plc);
            await desk.SetAsync(plc, "Alive", true);
            Assert.Equal("보냄: Alive ON", desk.LogOf(Lab.Indexer).First().Text);
            await desk.SendAsync(plc, new FrameMessage(new Frame("REP", 48, "CTL", "0000", "RGET", new string('x', 500))));
            Assert.Equal(205, desk.LogOf(Lab.Indexer).First().Text.Length);
            Assert.True(await desk.ReadAsync(plc, "Alive"));
        }

        [Fact]
        public async Task A_link_with_a_problem_or_without_a_peer_is_not_opened()
        {
            await using LinkDesk desk = Desk();
            LinkItem eqp = ItemOf(desk, Lab.Indexer, "all", "eqp");
            eqp.Setup.Set(LinkSetup.PortField, "99999");
            desk.Edited(eqp);
            desk.Connect(eqp);
            desk.Connect(ItemOf(desk, Lab.Indexer, "all", "mes"));
            Assert.Empty(_made);
        }

        [Fact]
        public async Task A_port_waiting_in_another_program_is_named()
        {
            await using LinkDesk desk = Desk();
            LinkItem eqp = ItemOf(desk, Lab.Indexer, "all", "eqp"), other = ItemOf(desk, Lab.Pair, "wait", "frame");
            other.Setup.Set(LinkSetup.PortField, "17000");
            desk.Connect(eqp);
            desk.Connect(other);
            Assert.Equal(new LinkStatus(ConnectionState.Failed, "17000 포트를 NexaMachine.Indexer 통합 시험의 설비 명령이 쓰고 있습니다. 그 연결을 먼저 끊으세요."), other.Status);
            desk.Disconnect(eqp);
            desk.Connect(other);
            Assert.Equal(ConnectionState.Waiting, other.Status.State);
        }

        [Fact]
        public async Task Reopening_a_profile_keeps_unchanged_connections_and_tells_about_changed_ones()
        {
            await using LinkDesk desk = Desk();
            string text = File.ReadAllText(Path.Combine("profiles", "indexer.json"));
            Profile old = ProfileFile.Read(text).Profile!, next = ProfileFile.Read(text.Replace("127.0.0.1:15000", "127.0.0.1:15009", StringComparison.Ordinal)).Profile!;
            foreach (string id in (string[])new[] { "eqp", "plc" }) desk.Connect(ItemOf(desk, old, "all", id));
            _made[0].Report(ConnectionState.Connected);

            Assert.Equal("통합 시험의 설비 신호: 주소가 127.0.0.1:15000에서 바뀌었습니다. 지금은 127.0.0.1:15009입니다. 연결을 끊었습니다.", Assert.Single(desk.Replace(old, next)));
            Assert.Equal(ConnectionState.Connected, ItemOf(desk, next, "all", "eqp").Status.State);
            Assert.Equal((false, true), (_made[0].Closed, _made[1].Closed));
            _made[0].Report(ConnectionState.Waiting, "끊김");
            Assert.Equal(ConnectionState.Waiting, ItemOf(desk, next, "all", "eqp").Status.State);
        }

        [Fact]
        public async Task Edited_addresses_come_back_the_next_time()
        {
            string path = TempFile();
            await using (LinkDesk desk = Desk(path))
            {
                LinkItem eqp = ItemOf(desk, Lab.Indexer, "vendor", "eqp");
                eqp.Setup.Set(LinkSetup.HostField, "198.51.100.11");
                Assert.Null(desk.Edited(eqp));
            }

            await using LinkDesk again = Desk(path);
            Assert.Equal("198.51.100.11:7000", ItemOf(again, Lab.Indexer, "vendor", "eqp").Setup.Address);
        }

        [Fact]
        public async Task Connecting_again_right_after_disconnecting_gets_the_same_port()
        {
            var gate = new object();
            await using var desk = new LinkDesk(new LinkChanges(TempFile()), run => { lock (gate) run(); });
            LinkItem frame = ItemOf(desk, Lab.Pair, "wait", "frame"), plc = ItemOf(desk, Lab.Pair, "wait", "plc");
            int port = Lab.FreePort();
            frame.Setup.Set(LinkSetup.PortField, port.ToString());
            plc.Setup.Set(LinkSetup.PortField, Lab.FreePort().ToString());
            int round = 0;
            try
            {
                for (; round < 5; round++)
                {
                    lock (gate) { desk.Connect(frame); desk.Connect(plc); }
                    // 닫히는 중인 앞의 접속 대기에 걸린 접속은 끊기므로, 실제 CIM처럼 다시 접속한다.
                    for (int attempt = 0; frame.Status.State != ConnectionState.Connected; attempt++)
                    {
                        Assert.True(attempt < 20, "접속하지 못했습니다.");
                        using TcpClient client = await TcpLinkTests.DialAsync(port);
                        for (int wait = 0; wait < 40 && frame.Status.State != ConnectionState.Connected; wait++) await Task.Delay(5);
                    }

                    lock (gate) Assert.DoesNotContain(desk.LogOf(Lab.Pair), entry => entry.Text.Contains("다른 프로그램", StringComparison.Ordinal));
                    lock (gate) { desk.Disconnect(frame); desk.Disconnect(plc); }
                }
            }
            catch (Exception error)
            {
                // 가끔만 실패한 적이 있어, 그때의 연결 상태와 기록을 메시지에 적는다.
                string log;
                lock (gate) log = string.Join("\n", desk.LogOf(Lab.Pair).Select(entry => $"{entry.At:HH:mm:ss.fff} {entry.Who} {entry.Text}"));
                throw new InvalidOperationException($"{error.Message}\n연결 {round}, 포트 {port}과 {plc.Setup.Port}, {frame.Status}, {plc.Status}\n{log}", error);
            }
        }

        [Fact]
        public async Task An_mqtt_link_without_a_broker_says_to_check_the_broker()
        {
            await using var desk = new LinkDesk(new LinkChanges(TempFile()), run => run());
            string text = File.ReadAllText("pair.json").Replace("\"kind\":\"tcp\",\"address\":\"127.0.0.1:2\"", "\"kind\":\"mqtt\",\"via\":\"중계 서버\",\"address\":\"127.0.0.1:2\"", StringComparison.Ordinal)
                .Replace("\"kind\":\"json\",", "\"kind\":\"json\",\"topic\":\"job\",", StringComparison.Ordinal);
            ProfileReadResult result = ProfileFile.Read(text);
            Assert.Empty(result.Problems);
            LinkItem item = ItemOf(desk, result.Profile!, "wait", "json");
            desk.Connect(item);
            await Lab.UntilAsync(() => item.Status.State == ConnectionState.Failed, "실패");
            Assert.Equal("127.0.0.1:2에서 접속을 받지 않습니다. 중계 서버가 실행 중인지, 포트가 맞는지 확인하세요.", item.Status.Reason);
        }

        private LinkDesk Desk(string? path = null)
        {
            var changes = new LinkChanges(path ?? TempFile());
            changes.Load();
            return new(changes, run => run(), _ =>
            {
                _made.Add(new FakeLink());
                return _made[^1];
            });
        }

        private static LinkItem ItemOf(LinkDesk desk, Profile profile, string mode, string link) =>
            desk.ItemsOf(profile, profile.Modes.Single(item => item.Id == mode)).Single(item => item.Setup.Link.Id == link);

        private static string TempFile() => Path.Combine(TestBcl.TempFolder("nexatestbench-").FullName, "links.json");

        private sealed class FakeLink : IMessageLink, ISignalLink
        {
            public event Action<LinkStatus>? StatusChanged;
            public event Action<string>? Noted;
            public event Action<LinkMessage>? Received;
            public event Action<IReadOnlyDictionary<string, bool>>? SignalsChanged;
            public event Action<IReadOnlyList<string>>? SignalsRead;

            public bool Closed { get; private set; }

            public void Report(ConnectionState state, string? reason = null) => StatusChanged?.Invoke(new(state, reason));
            public void Signal(string name, bool on) => SignalsChanged?.Invoke(new Dictionary<string, bool> { [name] = on });
            public void Get(LinkMessage message) => Received?.Invoke(message);
            public void ReadAway(params string[] signals) => SignalsRead?.Invoke(signals);
            public void Start() => Noted?.GetInvocationList();
            public Task SendAsync(LinkMessage message, CancellationToken cancellationToken) => Task.CompletedTask;
            public Task SetAsync(string signal, bool on, CancellationToken cancellationToken) => Task.CompletedTask;
            public Task<bool> ReadAsync(string signal, CancellationToken cancellationToken) => Task.FromResult(true);

            public ValueTask DisposeAsync()
            {
                Closed = true;
                return default;
            }
        }
    }
}
