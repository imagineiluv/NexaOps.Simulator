using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;
using ConnectionState = NexaTestBench.Links.ConnectionState;

namespace NexaTestBench.Runs.Tests
{
    public sealed class ScenarioRunTests
    {
        private const string Indexer = "indexer.json", Get = "S02-1", Command = "FLD-0009|L|P01:01|ARM:L|LOT-7|GL-77";

        private static readonly (string, bool)[] Ready = new[] { ("Alive", true), ("NetReady", true), ("Emergency", true), ("TransferPermit", true) };

        private static Stage Cim(string scenario) => new Stage(Indexer, "all", scenario).Connected().Start();

        private static Stage Equipment(string scenario) => new Stage(Indexer, "vendor", scenario).Connected(Ready).Start();

        private static SecsMessage Completed(string work, string glass, string lot, ushort ceid = 81, bool ask = true, uint systemBytes = 5) => new(6, 13, ask, systemBytes,
            Item.L(Item.U1(0), Item.U2(ceid), Item.L(Item.L(Item.U1(10), Item.L(Item.A(work), Item.A("GlassCompleted"), Item.A(glass), Item.A(lot))))));

        [Fact]
        public void A_cim_that_does_everything_right_gets_ok()
        {
            Stage stage = Cim(Get);
            Assert.Equal("Indexer의 수동 조작에서 GET P01:01 → Lower Arm을 검토하고 현장 EQP 송신을 누르세요.", stage.Run.Todo);
            stage.Pass(4);
            stage.Eqp.Frame("REQ", "RGET", Command);
            stage.Pass(0.4);
            Assert.Equal("FLD-0009|ACK", stage.Eqp.LastBody);
            Assert.Equal(RunPrompt.Answer, stage.Run.Prompt);
            stage.Pass(20);
            stage.Run.Answer(StepResult.Pass);
            stage.Drain();
            stage.Tc.Secs(Completed("FLD-0009", "GL-77", "LOT-7"));
            stage.Pass(1);
            RunRecord record = stage.End();

            Assert.Equal((RunVerdict.Pass, 3), (record.Verdict, record.JudgedCount));
            Assert.All(record.Steps, step => Assert.Null(step.Mark));
            Assert.Equal(new (string, ValueState)[] { ("명령 번호", ValueState.Taken), ("암", ValueState.Same), ("출발", ValueState.Same), ("도착", ValueState.Same), ("LOT", ValueState.Taken), ("글라스", ValueState.Taken) },
                stage.Of(3)!.Checks.Select(check => (check.Name, check.State)));
            Assert.Equal(("FLD-0009", ValueState.Same), (stage.Of(7)!.Checks.Single(check => check.Name == "작업 번호").Expected, stage.Of(7)!.Checks.Single(check => check.Name == "작업 번호").State));
            SecsMessage answer = Assert.IsType<HsmsMessage>(Assert.Single(stage.Tc.Sent)).Message;
            Assert.Equal((6, 14, 5u, (byte)0), (answer.Stream, answer.Function, answer.SystemBytes, answer.Root!.GetValue<byte>()));
            Assert.Equal(20, stage.Of(5)!.Used!.Value, 3);
            Assert.Equal(new[] { "S02-1 글라스 꺼내기 (GET) 시험이 끝났습니다. OK.", "보냄: S6F14 <U1[1] 0>" }, stage.Desk.LogOf(stage.Profile).Take(2).Select(entry => entry.Text));
        }

        /// <summary>보고 확인과 알람 확인에 저절로 답하게 정한 프로필.</summary>
        private static string Answering(string text) => text.Replace("\"S6F14\":{\"kind\":\"secs\",\"title\":\"보고 확인\",\"body\":\"ACKC6:U1\"}",
            "\"S6F14\":{\"kind\":\"secs\",\"title\":\"보고 확인\",\"body\":\"ACKC6:U1\",\"answer\":[[\"ACKC6\",\"0 (수락)\"]]},\"S5F2\":{\"kind\":\"secs\",\"title\":\"알람 확인\",\"body\":\"ACKC5:B\",\"answer\":[[\"ACKC5\",\"0\"]]},\"S9F2\":{\"kind\":\"secs\",\"title\":\"빈 답\",\"answer\":[]}",
            StringComparison.Ordinal);

        [Fact]
        public void Requests_outside_the_scenario_are_answered_as_the_profile_says()
        {
            Stage stage = new Stage(Indexer, "all", Get, Answering).Connected();
            SecsMessage Sent(int index) => ((HsmsMessage)stage.Tc.Sent[index]).Message;

            // 시험 중이 아닐 때.
            stage.Tc.Secs(new(5, 1, true, 11, Item.L(Item.U1(1))));
            stage.Tc.Secs(new(5, 1, false, 12, Item.L(Item.U1(1))));
            stage.Tc.Secs(new(9, 1, true, 13));
            stage.Tc.Secs(new(7, 1, true, 14));
            stage.Drain();
            Assert.Equal(2, stage.Tc.Sent.Count);
            Assert.Equal((5, 2, 11u), (Sent(0).Stream, Sent(0).Function, Sent(0).SystemBytes));
            Assert.Equal(Item.B(0), Sent(0).Root);
            Assert.Equal((9, 2, 13u, null), (Sent(1).Stream, Sent(1).Function, Sent(1).SystemBytes, Sent(1).Root));
            string[] told = stage.Desk.LogOf(stage.Profile).Select(entry => entry.Text).ToArray();
            Assert.Contains(told, text => text.StartsWith("보냄: S5F2 ", StringComparison.Ordinal) && text.EndsWith("(프로필에 정한 답)", StringComparison.Ordinal));
            Assert.Contains("(시험 중이 아니어서 답하지 않았습니다)", told[0], StringComparison.Ordinal);

            // 시험 중에 온 알람에는 답하고, 시나리오에 있는 보고에는 단계에서 한 번만 답한다.
            stage.Start();
            stage.Eqp.Frame("REQ", "RGET", Command);
            stage.Pass(1);
            stage.Tc.Secs(new(5, 1, true, 21, Item.L(Item.U1(1))));
            stage.Tc.Secs(new(7, 1, true, 22));
            stage.Tc.Secs(Completed("FLD-0009", "GL-77", "LOT-7"));
            stage.Drain();
            Assert.Equal((3, 21u), (stage.Tc.Sent.Count, Sent(2).SystemBytes));
            Assert.Contains(stage.Desk.LogOf(stage.Profile), entry => entry.Text.EndsWith("(시나리오에 없는 요청이라 답하지 않았습니다)", StringComparison.Ordinal));
            stage.Run.Answer(StepResult.Pass);
            stage.Pass(1);
            Assert.Equal(RunVerdict.Pass, stage.End().Verdict);
            Assert.Equal((4, 6, 5u), (stage.Tc.Sent.Count, Sent(3).Stream, Sent(3).SystemBytes));

            // 시험이 끝난 뒤에 늦게 온 보고에는 다시 저절로 답한다.
            stage.Tc.Secs(Completed("FLD-0010", "GL-78", "LOT-7"));
            stage.Drain();
            Assert.Equal(5, stage.Tc.Sent.Count);
        }

        [Fact]
        public void A_value_that_differs_is_named_and_stops_the_run()
        {
            Stage stage = Cim(Get);
            stage.Eqp.Frame("REQ", "RGET", "FLD-1|L|P02:01|ARM:L|LOT-7|GL-77");
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Fail, "내용 다름"), (record.Verdict, stage.Of(3)!.Mark));
            Assert.Equal(new ValueCheck("출발", "P01:01", "P02:01", ValueState.Different), Assert.Single(stage.Of(3)!.Checks, check => check.State == ValueState.Different));
            Assert.Empty(stage.Eqp.Sent);
            Assert.Null(stage.Of(4));
        }

        /// <summary>되돌리기는 두 번 옮긴다. 두 번째에는 앞에서 옮긴 글라스를 원래 슬롯에 놓아야 한다.</summary>
        [Theory]
        [InlineData("GL-77", RunVerdict.Pass)]
        [InlineData("GL-78", RunVerdict.Fail)]
        public void A_glass_is_returned_to_the_first_slot(string glass, RunVerdict verdict)
        {
            Stage stage = Cim("S02-3");
            stage.Eqp.Frame("REQ", "RGET", "FLD-0003|L|ST01|ARM:L|LOT-7|GL-77");
            stage.Pass(1);
            Assert.Equal("FLD-0003|ACK", stage.Eqp.LastBody);
            stage.Run.Answer(StepResult.Pass);
            stage.Drain();
            stage.Tc.Secs(Completed("FLD-0003", "GL-77", "LOT-7"));
            stage.Pass(1);
            Assert.Contains("PUT Lower Arm → P01:01", stage.Run.Todo, StringComparison.Ordinal);
            stage.Eqp.Frame("REQ", "RPUT", $"FLD-0004|L|ARM:L|P01:01|LOT-7|{glass}");
            stage.Pass(1);
            if (verdict == RunVerdict.Pass)
            {
                Assert.Equal("FLD-0004|ACK", stage.Eqp.LastBody);
                stage.Run.Answer(StepResult.Pass);
                stage.Drain();
                stage.Tc.Secs(Completed("FLD-0004", "GL-77", "LOT-7", systemBytes: 6));
                stage.Pass(1);
            }

            Assert.Equal(verdict, stage.End().Verdict);
            // 실제 설비에 명령을 더 보내지 않게 설비 검증에는 넣지 않는다.
            Assert.DoesNotContain(stage.Profile.ScenariosOf(stage.Profile.Modes.Single(mode => mode.Id == "vendor")), scenario => scenario.Id == "S02-3");
        }

        [Fact]
        public void A_report_about_another_glass_fails()
        {
            Stage stage = Cim(Get);
            stage.Eqp.Frame("REQ", "RGET", Command);
            stage.Pass(1);
            stage.Run.Answer(StepResult.Pass);
            stage.Drain();
            stage.Tc.Secs(Completed("FLD-0009", "GL-78", "LOT-7"));
            stage.End();
            Assert.Equal(new ValueCheck("글라스", "GL-77", "GL-78", ValueState.Different), Assert.Single(stage.Of(7)!.Checks, check => check.State == ValueState.Different));
        }

        [Theory]
        [InlineData("구조", "본문의 구조", "[U1, U2, [[U1, [A, A, A, A]]]]", "[U1, [A]]")]
        [InlineData("형식", "CEID", "81 · U2", "81 · U4")]
        [InlineData("답", "답 요청(W-bit)", "있음", "없음")]
        public void A_report_of_another_shape_fails(string what, string name, string expected, string actual)
        {
            Stage stage = Cim(Get);
            stage.Eqp.Frame("REQ", "RGET", Command);
            stage.Pass(1);
            stage.Run.Answer(StepResult.Pass);
            stage.Drain();
            SecsMessage right = Completed("FLD-0009", "GL-77", "LOT-7");
            stage.Tc.Secs(what switch
            {
                "구조" => new(6, 13, true, 5, Item.L(Item.U1(0), Item.L(Item.A("x")))),
                "형식" => new(6, 13, true, 5, Item.L(Item.U1(0), Item.U4(81), right.Root!.Items[2])),
                _ => Completed("FLD-0009", "GL-77", "LOT-7", ask: false),
            });
            stage.End();
            Assert.Equal(new ValueCheck(name, expected, actual, ValueState.Different), Assert.Single(stage.Of(7)!.Checks, check => check.State == ValueState.Different));
        }

        [Fact]
        public void Nothing_is_sent_to_equipment_that_is_not_ready()
        {
            Stage stage = new Stage(Indexer, "vendor", Get).Connected(("Emergency", true)).Start();
            stage.Pass(3.2);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Fail, "신호 다름", 3.0), (record.Verdict, stage.Of(1)!.Mark, stage.Of(1)!.Used));
            Assert.Equal("3초 안에 신호가 기대한 값이 되지 않았습니다.", stage.Of(1)!.Why);
            Assert.Equal(new[] { ValueState.Same, ValueState.Different }, stage.Of(1)!.Checks.Select(check => check.State));
            Assert.Empty(stage.Eqp.Sent);
        }

        [Fact]
        public void Equipment_gets_a_new_command_number_each_time_and_must_answer_with_it()
        {
            var bodies = new List<string>();
            Stage stage = new Stage(Indexer, "vendor", Get).Connected(Ready);
            for (int round = 0; round < 2; round++)
            {
                stage.Start();
                stage.Pass(0.3);
                string body = stage.Eqp.LastBody;
                Assert.Matches(@"^CMD-\d{4}\|L\|P01:01\|ARM:L\|LOT-A\|GLS-0001$", body);
                bodies.Add(body);
                stage.Pass(0.5);
                stage.Eqp.Frame("REP", "RGET", $"{body[..8]}|ACK", 48);
                stage.Drain();
                Assert.Equal(0.6, stage.Of(4)!.Used!.Value, 2);
                stage.Run.Stop();
                stage.Drain();
            }

            stage.End();
            Assert.NotEqual(bodies[0], bodies[1]);
        }

        [Theory]
        [InlineData("REP", "CMD-0000|ACK", 48, "명령 번호")]
        [InlineData("REP", "{0}|NAK", 49, "결과", "표시")]
        [InlineData("REP", "{0}", 0, "본문의 칸 수", "표시")]
        public void A_wrong_answer_from_equipment_fails(string direction, string body, byte result, params string[] different)
        {
            Stage stage = Equipment(Get);
            stage.Pass(0.3);
            stage.Eqp.Frame(direction, "RGET", string.Format(body, stage.Eqp.LastBody[..8]), result);
            Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
            Assert.Equal(different, stage.Of(4)!.Checks.Where(check => check.State == ValueState.Different).Select(check => check.Name));
        }

        [Fact]
        public void An_answer_that_does_not_come_in_time_fails_with_what_came_instead()
        {
            Stage stage = Equipment(Get);
            stage.Pass(0.2);
            stage.Eqp.Frame("RSP", "RPUT", "X|ACK", 48);
            stage.Pass(3.05);
            Assert.False(stage.Running.IsCompleted);
            stage.Pass(0.1);
            stage.End();
            StepRecord step = stage.Of(4)!;
            Assert.Equal((StepResult.Fail, "오지 않음", "3초 안에 오지 않았습니다. 대신 온 메시지: RPUT RSP X|ACK", 3.0, 3.2), (step.Result, step.Mark, step.Why, step.Used, Math.Round(step.Time, 3)));
            Assert.Equal(new[] { "RPUT RSP X|ACK" }, stage.Run.Record.Others);
        }

        [Fact]
        public void What_came_in_time_counts_even_if_the_screen_was_busy()
        {
            Stage stage = Equipment(Get);
            stage.Pass(3.15);
            // 제한 시간 2.95초에 왔지만 화면이 바빠 이제야 전해진다.
            stage.Eqp.Frame("REP", "RGET", $"{stage.Eqp.LastBody[..8]}|ACK", 48);
            stage.Drain();
            Assert.Equal(StepResult.Pass, stage.Of(4)!.Result);
            stage.Run.Stop();
            stage.End();
        }

        [Fact]
        public void A_lost_connection_stops_the_run_without_blaming_the_target()
        {
            Stage stage = Equipment(Get);
            stage.Pass(1);
            stage.Eqp.Report(ConnectionState.Lost, "설비가 연결을 끊었습니다.");
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Stopped, "연결 끊김", "설비 명령 연결이 끊겨 시험을 중단했습니다. 시험 대상의 NG로 세지 않습니다."), (record.Verdict, stage.Of(4)!.Mark, stage.Of(4)!.Why));
        }

        [Fact]
        public void A_connection_that_the_step_does_not_need_may_drop()
        {
            Stage stage = Cim(Get);
            stage.Tc.Report(ConnectionState.Waiting);
            stage.Eqp.Frame("REQ", "RGET", Command);
            stage.Pass(1);
            Assert.Equal(StepResult.Pass, stage.Of(3)!.Result);
            stage.Run.Answer(StepResult.Pass);
            stage.End();
            Assert.Equal("연결 끊김", stage.Of(7)!.Mark);
        }

        [Theory]
        [InlineData(StepResult.Fail, "글라스가 기울었음", RunVerdict.Fail, "다름", "글라스가 기울었음")]
        [InlineData(StepResult.Fail, " ", RunVerdict.Fail, "다름", "내용을 적지 않음")]
        [InlineData(StepResult.Unchecked, null, RunVerdict.Unchecked, "확인 못 함", null)]
        public void What_a_person_answers_is_recorded(StepResult answer, string? note, RunVerdict verdict, string mark, string? kept)
        {
            Stage stage = Equipment(Get);
            stage.Pass(0.3);
            stage.Eqp.Frame("REP", "RGET", $"{stage.Eqp.LastBody[..8]}|ACK", 48);
            stage.Pass(1);
            stage.Run.Finish();
            stage.Run.Miss();
            Assert.Equal(RunPrompt.Answer, stage.Run.Prompt);
            stage.Run.Answer(answer, note);
            Assert.Equal(verdict, stage.End().Verdict);
            Assert.Equal((mark, kept), (stage.Of(6)!.Mark, stage.Of(6)!.Note));
        }

        [Fact]
        public void Waiting_longer_than_the_limit_is_noted_but_not_judged()
        {
            Stage stage = Equipment(Get);
            stage.Pass(0.3);
            stage.Eqp.Frame("REP", "RGET", $"{stage.Eqp.LastBody[..8]}|ACK", 48);
            stage.Pass(75);
            stage.Run.Answer(StepResult.Pass);
            Assert.Equal(RunVerdict.Pass, stage.End().Verdict);
            Assert.Equal((true, "60초 넘김"), (stage.Of(5)!.Slow, stage.Of(5)!.Mark));
        }

        [Fact]
        public void A_person_can_stop_at_any_time()
        {
            Stage stage = Cim(Get);
            stage.Pass(600);
            stage.Run.Stop();
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Stopped, "중지함"), (record.Verdict, stage.Of(3)!.Mark));
            Assert.Null(stage.Run.Position);
        }

        [Fact]
        public void Without_a_limit_a_person_says_that_nothing_came()
        {
            Stage stage = Cim(Get);
            stage.Pass(600);
            Assert.Equal(RunPrompt.Miss, stage.Run.Prompt);
            stage.Run.Miss();
            Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
            Assert.Equal(("오지 않음", "사람이 오지 않음으로 기록했습니다.", (double?)null), (stage.Of(3)!.Mark, stage.Of(3)!.Why, stage.Of(3)!.Used));
        }

        // ---- 연결부터 다시 하는 시나리오 ----

        [Fact]
        public void Startup_is_followed_from_the_first_connection()
        {
            Stage stage = new Stage(Indexer, "all", "S01").Connected().Start();
            Assert.Equal(ConnectionState.Waiting, stage.Items[0].Status.State);
            stage.Pass(5);
            stage.Eqp.Report(ConnectionState.Connected);
            stage.Pass(0.1);
            stage.Plc.Report(ConnectionState.Connected);
            // 테스터가 TC로 접속하는 연결은 쓸 때 연다. Indexer는 TC가 연결돼야 기동을 마치고 신호를 읽는다.
            stage.Tc.Report(ConnectionState.Connected);
            stage.Pass(0.3);
            SecsMessage ask = ((HsmsMessage)Assert.Single(stage.Tc.Sent)).Message;
            Assert.Equal(("S1F17 W", "<L[2] <A \"A2LRS51C_LRSU               \"> <U1[1] 3>>"), (ask.ToSxFy(), ask.Root!.ToString()));
            stage.Tc.Secs(new(1, 18, false, 0, Item.L(Item.A("A2LRS51C_LRSU".PadRight(28)), Item.U1(3), Item.U1(1))));
            stage.Pass(0.3);
            stage.Plc.ReadAway("Alive", "NetReady");
            stage.Pass(0.1);
            Assert.Null(stage.Of(6));
            stage.Plc.ReadAway("Emergency", "TransferPermit");
            stage.Pass(1);
            Assert.Equal(RunPrompt.Answer, stage.Run.Prompt);
            stage.Run.Answer(StepResult.Pass);
            RunRecord record = stage.End();
            Assert.Equal(RunVerdict.Pass, record.Verdict);
            Assert.Equal("0 (수락) 또는 1 (이미 같은 모드)", stage.Of(4)!.Checks[^1].Expected);
            Assert.Equal((5.0, 5.8), (Math.Round(stage.Of(1)!.Time, 3), Math.Round(stage.Of(6)!.Time, 3)));
        }

        [Fact]
        public void A_refused_online_request_fails()
        {
            Stage stage = new Stage(Indexer, "all", "S06").Connected().Start();
            stage.Run.Answer(StepResult.Pass);
            stage.Drain();
            stage.Tc.Report(ConnectionState.Connected);
            stage.Pass(1);
            stage.Tc.Secs(new(1, 0, false, 0));
            stage.End();
            Assert.Equal(new ValueCheck("메시지", "S1F18", "S1F0 (요청을 처리하지 못함)", ValueState.Different), Assert.Single(stage.Of(5)!.Checks));
        }

        [Fact]
        public void Equipment_that_cannot_be_reached_fails_the_connection_step()
        {
            Stage stage = new Stage(Indexer, "vendor", "S01").Start();
            stage.Eqp.Report(ConnectionState.Failed, "192.0.2.20:7000에서 응답이 없습니다.");
            Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
            Assert.Equal(("오지 않음", "접속하지 않았습니다. 192.0.2.20:7000에서 응답이 없습니다."), (stage.Of(1)!.Mark, stage.Of(1)!.Why));
        }

        [Fact]
        public void A_plc_that_the_tester_needs_but_cannot_reach_stops_the_run()
        {
            Stage stage = new Stage(Indexer, "vendor", "S01").Start();
            stage.Eqp.Report(ConnectionState.Connected);
            stage.Pass(1);
            stage.Plc.Report(ConnectionState.Failed, "응답이 없습니다.");
            Assert.Equal(RunVerdict.Stopped, stage.End().Verdict);
            Assert.Equal(("접속 못 함", "설비 신호에 연결되지 않아 시험을 중단했습니다. 시험 대상의 NG로 세지 않습니다. 응답이 없습니다."), (stage.Of(6)!.Mark, stage.Of(6)!.Why));
        }

        [Fact]
        public void Connections_still_waiting_are_closed_when_a_startup_run_ends()
        {
            Stage stage = new Stage(Indexer, "all", "S01").Start();
            stage.Run.Stop();
            stage.End();
            Assert.All(stage.Items, item => Assert.Equal(ConnectionState.Off, item.Status.State));
            Assert.True(stage.Eqp.Closed);
        }

        [Fact]
        public void The_tester_cuts_the_link_and_the_kept_report_comes_after_it_returns()
        {
            Stage stage = new Stage(Indexer, "all", "S06").Connected();
            StageLink first = stage.Tc;
            stage.Start();
            Assert.True(first.Closed);
            Assert.Equal(RunPrompt.Answer, stage.Run.Prompt);
            stage.Pass(10);
            stage.Run.Answer(StepResult.Pass);
            stage.Drain();
            Assert.NotSame(first, stage.Tc);
            stage.Tc.Report(ConnectionState.Connected);
            stage.Pass(0.3);
            stage.Tc.Secs(new(1, 18, false, 0, Item.L(Item.A("A2LRS51C_LRSU".PadRight(28)), Item.U1(3), Item.U1(0))));
            stage.Tc.Secs(Completed("FLD-1", "GL-1", "LOT-1"));
            stage.Pass(1);
            Assert.Equal(RunVerdict.Pass, stage.End().Verdict);
        }

        // ---- 이상 상황 ----

        [Theory]
        [InlineData(1, RunVerdict.Pass, null)]
        [InlineData(2, RunVerdict.Fail, "횟수 다름")]
        public void A_rejected_command_must_not_be_sent_again(int times, RunVerdict verdict, string? mark)
        {
            Stage stage = Cim("S04-1");
            stage.Eqp.Frame("REQ", "RGET", "FLD-1|L|P01:01|ARM:L|LOT-1|GL-1");
            stage.Pass(1);
            Assert.Equal((byte)49, ((FrameMessage)Assert.Single(stage.Eqp.Sent)).Frame.Result);
            stage.Run.Answer(StepResult.Pass);
            stage.Pass(2);
            for (int again = 1; again < times; again++) stage.Eqp.Frame("REQ", "RGET", "FLD-1|L|P01:01|ARM:L|LOT-1|GL-1");
            stage.Pass(3.1);
            Assert.Equal((verdict, mark), (stage.End().Verdict, stage.Of(5)!.Mark));
            Assert.Equal($"{times}건", stage.Of(5)!.Checks[^1].Actual);
        }

        [Fact]
        public void Silence_makes_the_cim_close_the_connection_and_reconnect_without_resending()
        {
            Stage stage = Cim("S04-3");
            stage.Eqp.Frame("REQ", "RGET", "FLD-1|L|P01:01|ARM:L|LOT-1|GL-1");
            stage.Pass(3);
            Assert.Equal(2, stage.Run.Position);
            stage.Eqp.Report(ConnectionState.Waiting, "CIM이 연결을 끊었습니다.");
            stage.Drain();
            Assert.Equal((RunPrompt.Answer, 3.0), (stage.Run.Prompt, Math.Round(stage.Of(3)!.Time, 3)));
            stage.Run.Answer(StepResult.Pass);
            stage.Pass(8);
            Assert.Equal("Indexer에서 설비를 다시 연결하고 글라스 위치를 확인하세요.", stage.Run.Todo);
            stage.Eqp.Report(ConnectionState.Connected);
            stage.Pass(4.9);
            Assert.False(stage.Running.IsCompleted);
            stage.Pass(0.2);
            Assert.Equal(RunVerdict.Pass, stage.End().Verdict);
            Assert.Empty(stage.Eqp.Sent);
        }

        // ---- 신호 ----

        [Fact]
        public void A_handshake_in_the_right_order_gets_ok()
        {
            Stage stage = Equipment("S05-1");
            // 설비는 테스터보다 먼저 받을 준비를 알려도 된다.
            stage.Pass(0.3);
            stage.Plc.Turn(("ReceiveAble", true));
            stage.Pass(1);
            Assert.Equal(new List<string> { "SendAble ON" }, stage.Plc.Written);
            Turn("ReceiveStart", true);
            Assert.Equal("SendStart ON", stage.Plc.Written[^1]);
            stage.Pass(11);
            // 완료는 로봇이 빠져나온 것을 사람이 보고 답한 뒤에만 켠다.
            Assert.Equal("SendStart ON", stage.Plc.Written[^1]);
            stage.Run.Finish();
            stage.Drain();
            Assert.Equal("SendComplete ON", stage.Plc.Written[^1]);
            Turn("ReceiveComplete", true);
            Assert.Equal("SendComplete OFF", stage.Plc.Written[^1]);
            Turn("ReceiveComplete", false);
            stage.Run.Answer(StepResult.Pass);
            RunRecord record = stage.End();
            Assert.Equal(RunVerdict.Pass, record.Verdict);
            Assert.Equal((0.3, 0.6), (Math.Round(stage.Of(3)!.Time, 2), Math.Round(stage.Of(2)!.Time, 2)));
            Assert.Equal(new[] { "SendAble", "SendStart" }, record.LeftOn);

            void Turn(string signal, bool on)
            {
                stage.Pass(0.5);
                stage.Plc.Turn((signal, on));
                stage.Pass(1);
            }
        }

        [Fact]
        public void A_signal_that_comes_before_its_turn_fails()
        {
            Stage stage = Equipment("S05-1");
            stage.Pass(0.2);
            stage.Plc.Turn(("ReceiveStart", true));
            stage.Pass(1);
            stage.Plc.Turn(("ReceiveAble", true));
            Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
            Assert.Equal(("순서 다름", "앞 단계 ReceiveAble ON보다 먼저 왔습니다."), (stage.Of(4)!.Mark, stage.Of(4)!.Why));
            Assert.Equal(new[] { "SendAble" }, stage.Run.Record.LeftOn);
        }

        [Fact]
        public void Signals_still_on_from_before_keep_the_handshake_from_starting()
        {
            Stage stage = new Stage(Indexer, "vendor", "S05-1").Connected(Ready.Select(item => ((string Signal, bool On))item).Concat(new (string Signal, bool On)[] { ("ReceiveComplete", true) }).ToArray()).Start();
            stage.Pass(4);
            Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
            Assert.Equal("ReceiveComplete M109", Assert.Single(stage.Of(1)!.Checks, check => check.State == ValueState.Different).Name);
            Assert.Empty(stage.Plc.Written);
        }

        [Fact]
        public void A_signal_that_does_not_change_when_written_stops_the_run_and_counts_as_left_on()
        {
            Stage stage = new Stage(Indexer, "vendor", "S05-1").Connected(Ready);
            stage.Plc.Stuck.Add("SendAble");
            stage.Start();
            stage.Pass(2);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Stopped, "아직 OFF"), (record.Verdict, stage.Of(2)!.Mark));
            Assert.Equal(new[] { "SendAble" }, record.LeftOn);
        }

        [Fact]
        public void Turning_off_waits_for_the_signals_of_the_equipment_too()
        {
            Stage stage = new Stage("sample-minimal.json", "vendor", "T2").Connected().Start();
            stage.Pass(0.1);
            stage.Plc.Turn(("LoadReady", true));
            stage.Drain();
            stage.Run.Answer(StepResult.Pass);
            stage.Pass(1.5);
            Assert.Equal(new List<string> { "LoadRequest ON", "LoadRequest OFF" }, stage.Plc.Written);
            Assert.False(stage.Running.IsCompleted);
            stage.Plc.Turn(("LoadReady", false));
            RunRecord record = stage.End();
            Assert.Equal(RunVerdict.Pass, record.Verdict);
            Assert.Empty(record.LeftOn);
        }

        [Fact]
        public void A_signal_that_stays_on_after_it_was_turned_off_stops_the_run()
        {
            Stage stage = new Stage("sample-minimal.json", "vendor", "T2").Connected().Start();
            stage.Plc.Turn(("LoadReady", true));
            stage.Drain();
            stage.Plc.Stuck.Add("LoadRequest");
            stage.Run.Answer(StepResult.Pass);
            stage.Pass(3);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Stopped, "아직 ON"), (record.Verdict, stage.Of(4)!.Mark));
            Assert.Equal(new[] { "LoadRequest" }, record.LeftOn);
        }

        [Fact]
        public void A_tester_that_stands_in_for_the_plc_starts_every_run_from_the_same_levels()
        {
            Stage stage = Cim("S05-1");
            stage.Pass(3);
            Assert.True(stage.Plc.Levels["SendAble"]);
            stage.Run.Stop();
            stage.Drain();
            Assert.Empty(stage.Run.Record.LeftOn);
            stage.Plc.Written.Clear();
            stage.Start();
            Assert.Equal("SendAble OFF", stage.Plc.Written[0]);
            stage.Run.Stop();
            stage.End();
        }

        // ---- JSON ----

        [Fact]
        public void Json_is_compared_by_the_written_names_only()
        {
            Stage stage = new Stage("sample-conveyor.json", "all", "E01").Connected().Start();
            stage.Pass(0.2);
            Assert.Equal("{\"moveId\":\"MV-01\",\"from\":\"A1\",\"to\":\"B2\"}", ((JsonMessage)Assert.Single(stage.Made["up"].Sent)).Text);
            stage.Made["conv"].Json("{\"to\":\"B2\",\"from\":\"A1\",\"moveId\":\"MV-01\",\"speed\":3}");
            stage.Pass(9);
            Assert.Equal(2, stage.Made["conv"].Sent.Count);
            stage.Made["up"].Json("{\"moveId\":\"MV-01\",\"at\":\"B3\"}");
            Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
            Assert.Equal(new ValueCheck("at", "B2", "B3", ValueState.Different), stage.Of(6)!.Checks[^1]);
        }

        [Fact]
        public void Mqtt_json_is_taken_only_from_the_topic_of_the_step()
        {
            Stage stage = new Stage("sample-conveyor.json", "vendor", "E01").Connected().Start();
            Assert.Equal(new JsonMessage("{\"moveId\":\"MV-01\",\"from\":\"A1\",\"to\":\"B2\"}", "conv/move"), Assert.Single(stage.Made["conv"].Sent));
            stage.Made["conv"].Json("{\"moveId\":\"MV-01\",\"state\":\"busy\"}", "conv/state");
            stage.Made["conv"].Json("{\"moveId\":\"MV-01\",\"accepted\":true}", "conv/move/ack");
            stage.Made["conv"].Json("{\"moveId\":\"MV-01\",\"at\":\"B2\"}", "conv/move/done");
            stage.Pass(2.1);
            RunRecord record = stage.End();
            Assert.Equal(RunVerdict.Pass, record.Verdict);
            Assert.Equal(new[]{"conv/state {\"moveId\":\"MV-01\",\"state\":\"busy\"}"}, record.Others);
        }

        [Fact]
        public void Mqtt_json_on_another_topic_is_shown_when_the_step_misses()
        {
            Stage stage = new Stage("sample-conveyor.json", "vendor", "E01").Connected().Start();
            stage.Made["conv"].Json("{\"moveId\":\"MV-01\",\"accepted\":true}", "conv/move/ACK");
            stage.Pass(3);
            RunRecord record = stage.End();
            Assert.Equal(RunVerdict.Fail, record.Verdict);
            Assert.Contains("대신 온 메시지: conv/move/ACK {\"moveId\":\"MV-01\",\"accepted\":true}", stage.Of(4)!.Why, StringComparison.Ordinal);
        }

        [Fact]
        public void Text_that_is_not_json_fails()
        {
            Stage stage = new Stage("sample-conveyor.json", "all", "E02").Connected().Start();
            stage.Made["conv"].Json("MOVE MV-02");
            stage.End();
            Assert.Equal(("내용 다름", "MOVE MV-02"), (stage.Of(1)!.Mark, stage.Of(1)!.Checks[0].Actual));
        }

        // ---- 이름이 같은 다른 메시지 ----

        private static string KeyedReport(string text) => text.Replace("\"vary\":[\"작업 번호\",\"글라스\",\"LOT\"]", "\"vary\":[\"작업 번호\",\"글라스\",\"LOT\"],\"key\":[\"CEID\"]", StringComparison.Ordinal);

        private static Stage UntilReport(Func<string, string> edit)
        {
            Stage stage = new Stage(Indexer, "all", Get, edit).Connected().Start();
            stage.Eqp.Frame("REQ", "RGET", Command);
            stage.Pass(1);
            stage.Run.Answer(StepResult.Pass);
            stage.Drain();
            return stage;
        }

        [Fact]
        public void Another_report_with_the_same_number_is_passed_over_when_the_message_has_a_key()
        {
            Stage stage = UntilReport(KeyedReport);
            // 하나는 구조가 같고, 하나는 다르다. 뒤의 것이 나중에 와도 답은 기다리던 보고에 한다.
            stage.Tc.Secs(Completed("FLD-0001", "GL-01", "LOT-1", ceid: 82, systemBytes: 6));
            stage.Tc.Secs(Completed("FLD-0009", "GL-77", "LOT-7"));
            stage.Tc.Secs(new(6, 13, true, 9, Item.L(Item.U1(0), Item.U2(90), Item.L())));
            stage.Pass(1);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Pass, 2), (record.Verdict, record.Others.Count));
            Assert.Equal(5u, Assert.IsType<HsmsMessage>(Assert.Single(stage.Tc.Sent)).Message.SystemBytes);
        }

        [Fact]
        public void Without_a_key_the_first_report_with_the_number_is_judged()
        {
            Stage stage = UntilReport(text => text);
            stage.Tc.Secs(Completed("FLD-0009", "GL-77", "LOT-7", ceid: 82));
            Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_report_whose_key_cannot_be_read_or_has_another_type_still_fails(bool broken)
        {
            Stage stage = UntilReport(KeyedReport);
            stage.Tc.Secs(new(6, 13, true, 5, broken ? Item.L(Item.A("x")) : Item.L(Item.U1(0), Item.U4(81), Completed("FLD-0009", "GL-77", "LOT-7").Root!.Items[2])));
            Assert.Equal((RunVerdict.Fail, "내용 다름"), (stage.End().Verdict, stage.Of(7)!.Mark));
        }

        private static string KeyedAck(string text) => text.Replace("\"title\":\"지시 확인\"", "\"title\":\"지시 확인\",\"key\":[\"moveId\"]", StringComparison.Ordinal);

        [Fact]
        public void Json_about_something_else_is_passed_over_when_the_message_has_a_key()
        {
            Stage stage = new Stage("sample-conveyor.json", "vendor", "E01", KeyedAck).Connected().Start();
            stage.Made["conv"].Json("{\"alive\":true}", "conv/move/ack");
            stage.Made["conv"].Json("{\"moveId\":\"MV-00\",\"accepted\":true}", "conv/move/ack");
            stage.Made["conv"].Json("{\"moveId\":\"MV-01\",\"accepted\":true}", "conv/move/ack");
            stage.Made["conv"].Json("{\"moveId\":\"MV-01\",\"at\":\"B2\"}", "conv/move/done");
            stage.Pass(2.1);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Pass, 2), (record.Verdict, record.Others.Count));
            Assert.Equal(new[] { "1건", "1건" }, stage.Of(8)!.Checks.Select(check => check.Actual));
        }

        /// <summary>수락과 완료를 한 번씩 보내, 더 오는지 지켜보는 단계까지 간 시험.</summary>
        private static Stage UntilWatching(Func<string, string>? edit = null, bool topics = true)
        {
            Stage stage = new Stage("sample-conveyor.json", "vendor", "E01", edit).Connected().Start();
            stage.Made["conv"].Json("{\"moveId\":\"MV-01\",\"accepted\":true}", topics ? "conv/move/ack" : null);
            stage.Made["conv"].Json("{\"moveId\":\"MV-01\",\"at\":\"B2\"}", topics ? "conv/move/done" : null);
            stage.Pass(1);
            Assert.False(stage.Running.IsCompleted);
            return stage;
        }

        [Fact]
        public void Json_sent_twice_is_found_and_stops_the_watch_at_once()
        {
            Stage stage = UntilWatching();
            stage.Made["conv"].Json("{\"moveId\":\"MV-01\",\"at\":\"B2\"}", "conv/move/done");
            Assert.Equal((RunVerdict.Fail, "횟수 다름"), (stage.End().Verdict, stage.Of(8)!.Mark));
            Assert.Equal(new ValueCheck[] { new("받은 MOVE_ACK", "1건", "1건", ValueState.Same), new("받은 MOVE_DONE", "1건", "2건", ValueState.Different) }, stage.Of(8)!.Checks);
        }

        [Fact]
        public void Json_that_should_come_twice_but_comes_once_is_found()
        {
            Stage stage = UntilWatching(text => text.Replace("\"MOVE_DONE\":1}", "\"MOVE_DONE\":2}", StringComparison.Ordinal));
            stage.Pass(1.2);
            Assert.Equal((RunVerdict.Fail, "횟수 다름"), (stage.End().Verdict, stage.Of(8)!.Mark));
            Assert.Equal("1건", stage.Of(8)!.Checks[^1].Actual);
        }

        /// <summary>지시하지 않고 수락이 오지 않는지만 보는 시나리오를 더한다.</summary>
        private static string NeverComes(string text) => text.Insert(text.IndexOf("  {\"id\":\"E02\"", StringComparison.Ordinal),
            "{\"id\":\"E03\",\"name\":\"지시 없음\",\"goal\":\"지시하지 않으면 답하지 않는지 봅니다.\",\"modes\":[\"vendor\"],\"fresh\":true,\"steps\":[{\"t\":0,\"at\":\"conv\",\"check\":\"manual\",\"label\":\"설비 보기\",\"text\":\"봅니다.\",\"ask\":\"멈춰 있음\"},{\"t\":1,\"at\":\"conv\",\"label\":\"지켜보기\",\"see\":{\"count\":{\"MOVE_ACK\":0},\"for\":2},\"check\":\"auto\",\"text\":\"지켜봅니다.\",\"expect\":\"오지 않음\"}]},");

        [Theory]
        [InlineData(null, false, RunVerdict.Pass)]
        [InlineData("conv/move/done", false, RunVerdict.Pass)]
        [InlineData("conv/move/ack", false, RunVerdict.Fail)]
        [InlineData("conv/move/ack", true, RunVerdict.Fail)]
        public void Json_that_must_never_come_is_found_even_before_the_watch(string? topic, bool early, RunVerdict verdict)
        {
            Stage stage = new Stage("sample-conveyor.json", "vendor", "E03", NeverComes).Start();
            // 셀 단계가 아니라 시작할 때부터 듣고 있어야 한다.
            Assert.Null(stage.Run.Position);
            stage.Made["conv"].Report(ConnectionState.Connected);
            stage.Pass(0.1);
            Assert.Equal(RunPrompt.Answer, stage.Run.Prompt);
            void Come()
            {
                if (topic is not null) stage.Made["conv"].Json("{\"moveId\":\"MV-07\",\"accepted\":true}", topic);
            }

            if (early) Come();
            stage.Run.Answer(StepResult.Pass);
            stage.Pass(0.5);
            if (!early) Come();
            stage.Pass(2.1);
            Assert.Equal(verdict, stage.End().Verdict);
            Assert.Equal(new ValueCheck("받은 MOVE_ACK", "0건", verdict == RunVerdict.Pass ? "0건" : "1건", verdict == RunVerdict.Pass ? ValueState.Same : ValueState.Different), Assert.Single(stage.Of(2)!.Checks));
        }

        [Fact]
        public void Never_hearing_the_broker_is_not_ok()
        {
            Stage stage = new Stage("sample-conveyor.json", "vendor", "E03", NeverComes).Start();
            stage.Made["conv"].Report(ConnectionState.Lost, "접속 못 함");
            stage.Pass(7);
            stage.Run.Answer(StepResult.Pass);
            stage.Pass(7);
            Assert.Equal(RunVerdict.Stopped, stage.End().Verdict);
        }

        [Fact]
        public void Losing_the_broker_while_watching_is_not_ok()
        {
            Stage stage = UntilWatching();
            stage.Made["conv"].Report(ConnectionState.Lost, "끊김");
            stage.Pass(3);
            Assert.Equal((StepResult.Stopped, "연결 끊김"), (stage.Of(8)!.Result, stage.Of(8)!.Mark));
            Assert.NotEqual(RunVerdict.Pass, stage.End().Verdict);
        }

        /// <summary>토픽이 없는 TCP로 바꾼다. 내용에 있는 값의 이름으로만 구별할 수 있다.</summary>
        private static string OverTcp(string text) => text
            .Replace("\"server\":\"conv\",\"kind\":\"mqtt\",\"kindName\":\"MQTT\",\"via\":\"중계 서버\",\"topic\":\"conv\"", "\"server\":\"conv\",\"kind\":\"tcp\"", StringComparison.Ordinal)
            .Replace("\"title\":\"지시 확인\"", "\"title\":\"지시 확인\",\"key\":[\"accepted\"]", StringComparison.Ordinal)
            .Replace("\"title\":\"반송 완료\"", "\"title\":\"반송 완료\",\"key\":[\"at\"]", StringComparison.Ordinal);

        [Theory]
        [InlineData("{\"moveId\":\"MV-01\",\"state\":\"idle\"}", RunVerdict.Pass)]
        [InlineData("읽을 수 없는 글자", RunVerdict.Pass)]
        [InlineData("{\"moveId\":\"MV-01\",\"accepted\":true}", RunVerdict.Fail)]
        public void Json_without_a_topic_is_counted_by_its_key(string more, RunVerdict verdict)
        {
            Stage stage = UntilWatching(OverTcp, topics: false);
            stage.Made["conv"].Json(more);
            stage.Pass(1.2);
            Assert.Equal(verdict, stage.End().Verdict);
            Assert.Equal(verdict == RunVerdict.Pass ? "1건" : "2건", stage.Of(8)!.Checks[0].Actual);
            Assert.Equal("1건", stage.Of(8)!.Checks[1].Actual);
        }

        [Fact]
        public void When_only_others_came_the_difference_is_shown()
        {
            Stage stage = new Stage("sample-conveyor.json", "vendor", "E01", KeyedAck).Connected().Start();
            stage.Made["conv"].Json("{\"moveId\":\"MV-00\",\"accepted\":true}", "conv/move/ack");
            stage.Pass(3);
            Assert.Equal((RunVerdict.Fail, "오지 않음"), (stage.End().Verdict, stage.Of(4)!.Mark));
            Assert.Equal(new ValueCheck("moveId", "MV-01", "MV-00", ValueState.Different), stage.Of(4)!.Checks[0]);
        }

        [Fact]
        public void A_frame_with_another_key_is_passed_over()
        {
            Stage stage = new Stage(Indexer, "all", Get, text => text.Replace("\"renew\":[\"명령 번호\"]}", "\"renew\":[\"명령 번호\"],\"key\":[\"출발\"]}", StringComparison.Ordinal)).Connected().Start();
            stage.Eqp.Frame("REQ", "RGET", "FLD-0008|L|P01:09|ARM:L|LOT-7|GL-70");
            stage.Pass(0.1);
            Assert.Null(stage.Of(3));
            stage.Eqp.Frame("REQ", "RGET", Command);
            stage.Pass(1);
            Assert.Equal(StepResult.Pass, stage.Of(3)!.Result);
            stage.Run.Stop();
            stage.End();
        }

        // ---- 제한 시간 뒤에 온 것 ----

        [Fact]
        public void Equipment_that_becomes_ready_too_late_is_told_when_and_still_gets_nothing()
        {
            Stage stage = new Stage(Indexer, "vendor", Get).Connected(("Emergency", true)).Start();
            stage.Pass(4);
            stage.Plc.Turn(("TransferPermit", true));
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Fail, "늦게 바뀜", "4.0초에 기대한 값이 됨. 제한 3초 넘김."), (record.Verdict, stage.Of(1)!.Mark, stage.Of(1)!.Why));
            Assert.All(stage.Of(1)!.Checks, check => Assert.Equal(ValueState.Same, check.State));
            Assert.Empty(stage.Eqp.Sent);
            // 설비가 바꾼 신호는 연결 기록에 남는다.
            Assert.Contains(stage.Desk.LogOf(stage.Profile), entry => entry.Text == "받음: TransferPermit ON");
        }

        [Fact]
        public void An_answer_that_comes_too_late_stays_ng_and_tells_when_it_came()
        {
            Stage stage = Equipment(Get);
            stage.Pass(0.2);
            stage.Pass(3.15);
            // NG는 제한 시간이 지나면 바로 적고, 그 뒤에 온 것은 때만 적는다.
            Assert.Equal((StepResult.Fail, "오지 않음", true), (stage.Of(4)!.Result, stage.Of(4)!.Mark, stage.Run.IsListeningOn));
            stage.Pass(0.45);
            stage.Eqp.Frame("REP", "RGET", $"{stage.Eqp.LastBody[..8]}|ACK", 48);
            RunRecord record = stage.End();
            StepRecord step = stage.Of(4)!;
            Assert.Equal((StepResult.Fail, "늦게 옴", "3.6초에 옴. 제한 3초 넘김.", 3.6), (step.Result, step.Mark, step.Why, Math.Round(step.Used!.Value, 2)));
            Assert.Equal((true, false, RunVerdict.Fail), (step.Late, step.Missed, record.Verdict));
            Assert.All(step.Checks, check => Assert.NotEqual(ValueState.Different, check.State));
            Assert.Empty(record.Others);
            Assert.EndsWith("늦게 받음 RGET (3.6초에 옴. 제한 3초 넘김)", ResultTable.TalkOf(record).Last(), StringComparison.Ordinal);
            Assert.False(stage.Run.IsListeningOn);

            // 기록 파일과 결과 표에도 늦은 것으로 남는다.
            var session = new RunSession(stage.Profile, stage.Mode, DateTimeOffset.Now);
            session.Add(record);
            Assert.Equal("3단계 RGET 꺼내기 · 수락 · 늦게 옴", ResultTable.RowsOf(session, ResultFilter.Fail)[0].Trouble);
            string file = Path.Combine(Path.GetTempPath(), $"late-{Guid.NewGuid():N}.json");
            try
            {
                RecordFile.Write(session, file);
                StepRecord read = RecordFile.Read(file, _ => stage.Profile).Session!.Runs[0].Of(3)!;
                Assert.Equal((true, step.Used, step.Why), (read.Late, read.Used, read.Why));
            }
            finally { File.Delete(file); }
        }

        [Fact]
        public void A_little_too_late_does_not_look_like_in_time()
        {
            Stage stage = Equipment(Get);
            stage.Pass(3.23);
            stage.Eqp.Frame("REP", "RGET", "CMD-0000|ACK", 48);
            stage.Pass(0.1);
            stage.End();
            Assert.Equal("3.03초에 옴. 제한 3초 넘김. 내용도 다름.", stage.Of(4)!.Why);
        }

        [Fact]
        public void A_person_who_stops_while_listening_for_late_ones_keeps_the_ng()
        {
            Stage stage = Equipment(Get);
            stage.Pass(3.4);
            Assert.True(stage.Run.IsListeningOn);
            stage.Run.Stop();
            stage.Drain();
            Assert.True(stage.Running.IsCompleted);
            Assert.Equal((RunVerdict.Fail, "오지 않음"), (stage.End().Verdict, stage.Of(4)!.Mark));
        }

        // ---- 켜 둔 신호 ----

        [Fact]
        public async Task Signals_left_on_are_turned_off_and_read_again()
        {
            Stage stage = new Stage(Indexer, "vendor", "S05-1").Connected(Ready.Select(item => ((string Signal, bool On))item).Concat(new (string Signal, bool On)[] { ("SendAble", true), ("SendStart", true) }).ToArray());
            stage.Plc.Stuck.Add("SendStart");
            LinkItem plc = stage.Items.Single(item => item.Setup.Link.Id == "plc");
            stage.Desk.KeepLeftOn(plc, new[] { "SendAble", "SendStart" });
            Task<IReadOnlyList<string>> off = SignalWriter.TurnOffAsync(stage.Desk, plc);
            stage.Pass(2);
            Assert.Equal(new[] { "SendStart" }, await off);
            Assert.Equal(new[] { "SendStart" }, plc.LeftOn);
            Assert.Equal("OFF를 확인하지 못했습니다. SendStart", stage.Desk.LogOf(stage.Profile).First().Text);
        }
    }
}
