using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using NexaGEM.Abstractions;
using NexaSimulator.Desktop;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>로그로 보내기 창: 로그에 방향이 없는 메시지와, 시나리오에서 빠지면 안 되는 메시지.</summary>
    public sealed partial class SecsWindowTests
    {
        /// <summary>방향도 거래 번호도 없는 로그.</summary>
        private const string NoDirectionLog =
            "S1F13 W <L [0]>\n" +
            "S1F14 <L [2] <B 0x00> <L [2] <A 'M'> <A '1'>>>\n" +
            "S6F11 W <L [3] <U4 1> <U4 2> <L [0]>>\n" +
            "S6F12 <B 0x00>\n" +
            "S99F1 W <A 'X'>\n";

        [Fact]
        public void Messages_without_a_direction_can_be_sent() => _wpf.Run(() =>
        {
            var window = Open(); // 장비
            try
            {
                var send = window.CreateSendLog(false);
                send.LoadText(NoDirectionLog);

                // 보낸 쪽이 비지 않는다. 모르는 메시지는 이쪽이 보낼 요청으로 본다.
                Assert.Equal(new[] { "호스트 (추정)", "장비 (추정)", "장비 (추정)", "호스트 (추정)", "장비 (추정)" }, send.Rows.Select(r => r.Sender));
                Assert.All(send.Rows, r => Assert.StartsWith("로그에 방향 없음", r.SenderTip));
                Assert.Equal(new[] { false, false, true, false, true }, send.Rows.Select(r => r.IsPicked));
                Assert.Equal(new[] { true, false, true, false, true }, send.Rows.Select(r => r.CanSend));
                Assert.Contains("제외: 상대 쪽 추정 1, 응답 2", TextOf(send, "NotesText"));
                Assert.Contains("방향 없는 5건은 보낸 쪽 추정, 체크하면 전송 대상", TextOf(send, "NotesText"));
                Assert.False(((StackPanel)send.FindName("SenderPicker")).IsEnabled); // SEND도 RECV도 없어 고를 것이 없다.
                Assert.Equal("통신 시작 요청", send.Rows[0].Title); // 호스트가 보낸 것에 "장비가 보냄"을 붙이지 않는다.
                ((DataGrid)send.FindName("RowGrid")).SelectedIndex = 0;
                Assert.Contains("체크하면 전송 대상", TextOf(send, "EditHint"));

                // 상대가 보낸 것으로 보여도 체크하면 이쪽이 보낸다. 그 응답은 반대편 것이 된다.
                send.Rows[0].IsPicked = true;
                Assert.Equal("장비 (직접)", send.Rows[0].Sender);
                Assert.Equal("통신 시작 요청(장비가 보냄)", send.Rows[0].Title);
                Assert.Equal("호스트 (추정)", send.Rows[1].Sender);
                Assert.Equal("보내기 (3건)", TextOf(send, "SendButtonText"));

                // 역할이 바뀌면 다시 추정한다. 사람이 고른 것은 그대로 둔다.
                ((ComboBox)window.FindName("RoleBox")).SelectedIndex = 1;
                send.SmdChanged();
                send.Recheck();
                Assert.Equal(new[] { "호스트 (추정)", "장비 (추정)", "장비 (추정)", "호스트 (추정)", "호스트 (추정)" }, send.Rows.Select(r => r.Sender));
                Assert.Equal(new[] { true, false, false, false, true }, send.Rows.Select(r => r.IsPicked));

                // 방향이 적힌 로그는 전과 같다.
                send.LoadText("SEND S5F1 W\nRECV S1F3 W");
                Assert.True(((StackPanel)send.FindName("SenderPicker")).IsEnabled);
                Assert.Equal(new[] { "장비", "호스트" }, send.Rows.Select(r => r.Sender));
                Assert.All(send.Rows, r => Assert.Null(r.SenderTip));
                Assert.DoesNotContain("추정", TextOf(send, "NotesText"));
                send.Close();
            }
            finally { window.Close(); }
        });

        /// <summary>S1F13은 양쪽이 다른 본문으로 보낸다. 호스트 것을 장비용 정의와 비교해 형식이 다르다고 하면 안 된다.</summary>
        [Fact]
        public void A_message_without_a_direction_is_checked_against_its_senders_definition() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                ((ComboBox)window.FindName("RoleBox")).SelectedIndex = 1;
                var send = window.CreateSendLog(false);
                send.LoadText("S1F13 W <L [0]>\nS1F13 W <L [2] <A 'EXAMPLE'> <A '1.0.0'>>");
                Assert.Equal(new[] { SecsCheck.Unknown, SecsCheck.Same }, send.Rows.Select(r => r.Format));
                Assert.Equal(new[] { true, false }, send.Rows.Select(r => r.IsPicked));
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public async Task A_picked_message_without_a_direction_goes_out()
        {
            var port = FreePort();
            SecsWindow window = null!;
            SendLogWindow send = null!;
            _wpf.Run(() =>
            {
                window = Open();
                window.AskOverride = _ => MessageBoxResult.Yes;
                Box(window, "PortBox").Text = port.ToString();
                Box(window, "DeviceIdBox").Text = "3";
                send = window.CreateSendLog(fromViewer: false);
                send.LoadText("S1F13 W SB=1 <L [0]>\nS1F14 SB=1 <L [2] <B 0x00> <L [0]>>\nS5F1 W <L [3] <B 0x81> <U4 7> <A 'HOT'>>");
                Assert.Equal(new[] { false, false, true }, send.Rows.Select(r => r.IsPicked));
                Assert.NotNull(send.Rows[0].Recorded); // 거래 번호가 같으면 기존 응답과 비교한다.
                send.Rows[0].IsPicked = true;
                Press(send, "ConnectButton");
            });

            var received = new List<string>();
            var host = new SecsSession(new SecsSessionSettings { Role = EquipmentRole.Host, Mode = ConnectionMode.Active, Port = port, DeviceId = 3, T3 = 3, T5 = 1 })
            {
                ReplyPicker = request =>
                {
                    lock (received) received.Add("S" + request.Stream + "F" + request.Function);
                    return Task.FromResult<SecsMessage?>(request.CreateReply(request.Function == 13 ? Item.L(Item.B(0), Item.L()) : Item.B(0)));
                },
            };
            try
            {
                host.Start();
                await TestSupport.EventuallyAsync(() => On(() => ((Button)send.FindName("SendButton")).IsEnabled), "연결돼도 보내기가 켜지지 않는다", 15000);
                Task run = Task.CompletedTask;
                _wpf.Run(() => run = send.SendPickedAsync());
                await Within(run);
                await TestSupport.EventuallyAsync(() => { lock (received) return received.Count == 2; }, "고른 메시지가 다 가지 않았다");
                lock (received) Assert.Equal(new[] { "S1F13", "S5F1" }, received);
                _wpf.Run(() =>
                {
                    Assert.StartsWith("S1F14 받음", send.Rows[0].ResultText);
                    Assert.StartsWith("S5F2 받음", send.Rows[2].ResultText);
                });
            }
            finally
            {
                await Within(host.DisposeAsync().AsTask());
                _wpf.Run(() =>
                {
                    send.Close();
                    window.Close();
                });
            }
        }

        /// <summary>방향이 없거나 SMD 정의와 모양이 달라도 시나리오에서 빠지지 않는다. 빠지는 것은 까닭을 알린다.</summary>
        [Theory]
        [InlineData(0, "받기 S1F13 > S1F14_EstablishCommAck_2|보내기 S6F11_EventReport|보내기 S99F1_Log")]
        [InlineData(1, "보내기 S1F13_EstablishComm_2|받기 S6F11 > S6F12_EventReportAck|보내기 S99F1_Log")]
        public void A_scenario_keeps_every_request_of_the_log(int role, string expected) => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd())); // S6F11의 정의는 모두 로그와 모양이 다르다.
                ((ComboBox)window.FindName("RoleBox")).SelectedIndex = role;
                var asked = string.Empty;
                window.AskOverride = message =>
                {
                    asked = message;
                    return MessageBoxResult.Yes;
                };
                var send = window.CreateSendLog(false);
                send.LoadText(NoDirectionLog);
                Press(send, "ScenarioButton");
                var steps = Steps(ShowScenarios(window)).Select(r => r.Step).ToList();
                Assert.Equal(expected, string.Join("|", steps.Select(s => s.Send != null ? "보내기 " + s.Send : "받기 " + s.Receive + (s.Answer == null ? "" : " > " + s.Answer))));
                Assert.DoesNotContain("제외 ", asked); // 빠진 것이 없으면 "제외 n건" 줄도 없다.
                Assert.Equal(role == 0, asked.Contains("형식이 다른 송신 1건"));
                foreach (var step in steps.Where(s => s.Send != null)) Assert.Contains(window.Smd.Messages, m => m.Name == step.Send);
                send.Close();
            }
            finally
            {
                window.AskOverride = _ => MessageBoxResult.No;
                window.Close();
            }
        });

        /// <summary>SMD를 열지 않고 만들어도 바로 실행할 수 있다. 새 정의의 이름이 S6F12뿐이면 번호로 읽혀 실행이 막힌다.</summary>
        [Fact]
        public void A_scenario_made_without_an_smd_can_run() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                window.AskOverride = _ => MessageBoxResult.Yes;
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S6F11 W SB=5 <U4 1>\nRECV S6F12 SB=5 <B 0>");
                Press(send, "ScenarioButton");
                var step = Assert.Single(Steps(ShowScenarios(window))).Step;
                Assert.Equal("S6F11_EventReport", step.Send);
                Assert.Equal("S6F12_EventReportAck", step.Reply);
                Assert.True(step.Values);
                var scenario = new NexaSimulator.Scenarios.Scenario { Steps = { step } };
                scenario.Validate();
                Assert.Empty(scenario.Problems(window.Smd));
                send.Close();
            }
            finally
            {
                window.AskOverride = _ => MessageBoxResult.No;
                window.Close();
            }
        });

        [Fact]
        public void A_scenario_says_what_it_leaves_out() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var asked = string.Empty;
                window.AskOverride = message =>
                {
                    asked = message;
                    return MessageBoxResult.Yes;
                };
                var send = window.CreateSendLog(false);
                send.LoadText(
                    "RECV S2F41 W SB=1 <L [2] <A 'STA\n" +        // 잘렸지만 번호로 기다릴 수 있다
                    "SEND S5F1 W SB=2 <L [3] <B 0x81>\n" +        // 잘려서 보낼 수 없다
                    "RECV S5F2 SB=2 <B 0x00>\n" +
                    "SEND S5F1 W SB=3 <L [3] <B 1> <U4 1>>\n" +   // 적힌 개수와 다르다
                    "SEND S1F1 W SB=4\n" +
                    "RECV S6F12 SB=9 <B 0x00>\n" +
                    "SEND S6F11 W SB=5 <U4 1>");
                send.Rows[4].IsPicked = false;
                Press(send, "ScenarioButton");
                Assert.StartsWith("송신 1건 · 수신 대기 1건", asked);
                Assert.Contains("제외 5건: 읽지 못한 송신 1, 제외한 요청의 응답 1, 본문이 잘못된 송신 1, 직접 끔 1, 짝 없는 응답 1\n", asked);
                Assert.Equal(new[] { "S2F41", null }, Steps(ShowScenarios(window)).Select(r => r.Step.Receive));
                send.Close();
            }
            finally
            {
                window.AskOverride = _ => MessageBoxResult.No;
                window.Close();
            }
        });
    }
}
