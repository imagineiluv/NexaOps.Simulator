using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;
using ConnectionState = NexaTestBench.Links.ConnectionState;

namespace NexaTestBench.Runs.Tests
{
    /// <summary>실제 설비에는 비상이 아니고 이송이 허가됐을 때만 보낸다. 설비와 PLC는 모두 흉내 낸 것이다.</summary>
    public sealed class SafeSendingTests
    {
        private const string Indexer = "indexer.json", Get = "S02-1", Loading = "S05-1", Unloading = "S05-2";

        private static readonly (string, bool)[] Ready = new[] { ("Alive", true), ("NetReady", true), ("Emergency", true), ("TransferPermit", true) };

        private static Stage Equipment(string scenario, double? alone = null) => new Stage(Indexer, "vendor", scenario).Connected(Ready).Start(alone: alone);

        /// <summary>시작할 때의 확인을 빼서, 보내기 직전의 확인만 남긴다.</summary>
        private static string WithoutFirstCheck(string text) => text.Replace("\"on\":[\"Emergency\",\"TransferPermit\"]", "\"on\":[\"Alive\"]", StringComparison.Ordinal);

        // ---- 명령 ----

        [Theory]
        [InlineData("Emergency", "Emergency M102", true)]
        [InlineData("Emergency", "Emergency M102", false)]
        [InlineData("TransferPermit", "TransferPermit M103", true)]
        [InlineData("TransferPermit", "TransferPermit M103", false)]
        public void A_command_is_not_sent_when_the_equipment_changed_after_the_check(string signal, string name, bool noticed)
        {
            Stage stage = Equipment(Get);
            stage.Pass(0.1);
            Assert.Equal(StepResult.Pass, stage.Of(1)!.Result);
            // 정한 간격으로 읽는 값에 아직 나타나지 않은 변화도 보내기 직전에 알아야 한다.
            if (noticed) stage.Plc.Turn((signal, false));
            else stage.Plc.TurnQuietly((signal, false));
            stage.Pass(1);
            Assert.Empty(stage.Eqp.Sent);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Stopped, "보내지 않음"), (record.Verdict, stage.Of(3)!.Mark));
            Assert.Contains(name, stage.Of(3)!.Why, StringComparison.Ordinal);
        }

        [Fact]
        public void A_command_is_not_sent_when_the_plc_is_lost_after_the_check()
        {
            Stage stage = Equipment(Get);
            stage.Pass(0.1);
            stage.Plc.Report(ConnectionState.Lost, "PLC가 연결을 끊었습니다.");
            stage.Pass(1);
            Assert.Empty(stage.Eqp.Sent);
            Assert.Equal((RunVerdict.Stopped, "연결 끊김"), (stage.End().Verdict, stage.Of(3)!.Mark));
        }

        [Fact]
        public void A_command_is_not_sent_when_the_signals_cannot_be_read()
        {
            Stage stage = Equipment(Get);
            stage.Pass(0.1);
            stage.Plc.Unreadable = "PLC가 답하지 않습니다.";
            stage.Pass(1);
            Assert.Empty(stage.Eqp.Sent);
            Assert.Equal((RunVerdict.Stopped, "안전 확인 못 함"), (stage.End().Verdict, stage.Of(3)!.Mark));
            Assert.Contains("PLC가 답하지 않습니다.", stage.Of(3)!.Why, StringComparison.Ordinal);
        }

        [Fact]
        public void A_scenario_that_forgot_the_check_reads_the_signals_before_sending()
        {
            Stage stage = new Stage(Indexer, "vendor", Get, WithoutFirstCheck).Connected(("Alive", true), ("Emergency", true)).Start();
            stage.Pass(1);
            Assert.Empty(stage.Eqp.Sent);
            Assert.Equal((RunVerdict.Stopped, "보내지 않음"), (stage.End().Verdict, stage.Of(3)!.Mark));
        }

        // ---- 신호 ----

        [Theory]
        [InlineData(Loading, true)]
        [InlineData(Loading, false)]
        [InlineData(Unloading, true)]
        [InlineData(Unloading, false)]
        public void No_handshake_signal_is_turned_on_in_an_emergency(string scenario, bool checksFirst)
        {
            Stage stage = new Stage(Indexer, "vendor", scenario, checksFirst ? null : WithoutFirstCheck).Connected(("Alive", true), ("NetReady", true)).Start();
            stage.Pass(1);
            // 설비가 먼저 준비를 알려도 켜지 않는다.
            stage.Plc.Turn((scenario == Loading ? "ReceiveAble" : "SendAble", true));
            stage.Pass(60);
            Assert.Empty(stage.Plc.Written);
            Assert.NotEqual(RunVerdict.Pass, stage.End().Verdict);
        }

        [Fact]
        public void An_emergency_during_the_handshake_keeps_the_next_signal_off()
        {
            Stage stage = Equipment(Loading);
            stage.Pass(1);
            stage.Plc.Turn(("ReceiveAble", true));
            stage.Pass(0.5);
            stage.Plc.Turn(("ReceiveStart", true), ("Emergency", false));
            stage.Pass(2);
            Assert.Equal(new List<string> { "SendAble ON" }, stage.Plc.Written);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Stopped, "보내지 않음"), (record.Verdict, stage.Of(5)!.Mark));
            Assert.Equal(new[] { "SendAble" }, record.LeftOn);
        }

        [Fact]
        public void A_signal_may_be_turned_off_in_an_emergency()
        {
            Stage stage = UpToCompletion(Loading);
            stage.Run.Finish();
            stage.Pass(0.1);
            stage.Plc.Turn(("ReceiveComplete", true), ("Emergency", false));
            stage.Pass(1);
            Assert.Equal("SendComplete OFF", stage.Plc.Written[^1]);
            stage.Run.Stop();
            stage.End();
        }

        // ---- 완료 신호 ----

        [Theory]
        [InlineData(Loading, "SendComplete ON")]
        [InlineData(Unloading, "ReceiveComplete ON")]
        public void The_completion_waits_for_a_person_and_not_for_the_time(string scenario, string completion)
        {
            Stage stage = UpToCompletion(scenario);
            stage.Pass(25);
            Assert.DoesNotContain(completion, stage.Plc.Written);
            Assert.Equal(RunPrompt.Finish, stage.Run.Prompt);
            Assert.Contains("로봇", stage.Run.Todo, StringComparison.Ordinal);
            stage.Run.Finish();
            stage.Pass(0.1);
            Assert.Equal(completion, stage.Plc.Written[^1]);
            stage.Run.Stop();
            stage.End();
        }

        [Fact]
        public void The_completion_stays_off_when_an_emergency_starts_while_the_person_looks()
        {
            Stage stage = UpToCompletion(Loading);
            stage.Plc.TurnQuietly(("Emergency", false));
            stage.Run.Finish();
            stage.Pass(1);
            Assert.DoesNotContain("SendComplete ON", stage.Plc.Written);
            Assert.Equal((RunVerdict.Stopped, "보내지 않음"), (stage.End().Verdict, stage.Of(6)!.Mark));
        }

        [Fact]
        public void The_completion_stays_off_when_the_person_answers_too_late()
        {
            Stage stage = UpToCompletion(Loading);
            stage.Pass(31);
            Assert.DoesNotContain("SendComplete ON", stage.Plc.Written);
            RunRecord record = stage.End();
            // 설비는 30초를 넘기면 스스로 멈춘다. 늦은 것은 시험 대상이 아니라 테스터다.
            Assert.Equal((RunVerdict.Stopped, "답이 늦음"), (record.Verdict, stage.Of(6)!.Mark));
            Assert.Equal(new[] { "SendAble", "SendStart" }, record.LeftOn);
        }

        [Theory]
        [InlineData(Loading, "vendor")]
        [InlineData(Unloading, "vendor")]
        [InlineData(Loading, "all")]
        [InlineData(Unloading, "all")]
        public void Without_a_person_the_run_stops_before_the_completion(string scenario, string mode)
        {
            Stage stage = new Stage(Indexer, mode, scenario).Connected(mode == "vendor" ? Ready : Array.Empty<(string, bool)>()).Start(alone: 60);
            if (mode == "vendor") Partner(stage, scenario);
            stage.Pass(60);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Stopped, "답할 사람 없음"), (record.Verdict, stage.Of(6)!.Mark));
            Assert.DoesNotContain(stage.Plc.Written, written => written.Contains("Complete ON", StringComparison.Ordinal));
        }

        // ---- 확인하지 않는 곳 ----

        [Fact]
        public void A_profile_without_safety_signals_sends_as_before()
        {
            Stage stage = new Stage("sample-minimal.json", "vendor", "T2").Connected().Start();
            Assert.Equal(new List<string> { "LoadRequest ON" }, stage.Plc.Written);
            stage.Run.Stop();
            stage.End();
        }

        /// <summary>로봇이 움직이기 시작한 때까지 간다.</summary>
        private static Stage UpToCompletion(string scenario)
        {
            Stage stage = Equipment(scenario);
            Partner(stage, scenario);
            stage.Pass(1);
            Assert.Equal(scenario == Loading ? "SendStart ON" : "ReceiveStart ON", stage.Plc.Written[^1]);
            return stage;
        }

        /// <summary>설비가 준비와 시작을 차례로 알린다.</summary>
        private static void Partner(Stage stage, string scenario)
        {
            (string able, string start) = scenario == Loading ? ("ReceiveAble", "ReceiveStart") : ("SendAble", "SendStart");
            stage.Pass(0.7);
            stage.Plc.Turn((able, true));
            stage.Pass(1);
            stage.Plc.Turn((start, true));
            stage.Drain();
        }
    }
}
