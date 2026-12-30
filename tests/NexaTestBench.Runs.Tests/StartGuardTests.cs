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

namespace NexaTestBench.Runs.Tests
{
    /// <summary>시작하면 안 되는 시험은 창이 없어도 시험이 스스로 거절한다. 설비와 PLC는 모두 흉내 낸 것이다.</summary>
    public sealed class StartGuardTests
    {
        private const string Get = "S02-1", Loading = "S05-1";

        private static readonly (string, bool)[] Ready = new[] { ("Alive", true), ("NetReady", true), ("Emergency", true), ("TransferPermit", true) };

        private static Stage Equipment(string scenario) => new Stage("indexer.json", "vendor", scenario).Connected(Ready);

        private static LinkItem PlcOf(Stage stage) => stage.Items.Single(item => item.Setup.Link.Signals && item.Setup.Role != LinkRole.None);

        /// <summary>SendAble을 켠 채로 시험을 중지한다.</summary>
        private static Stage WithSignalLeftOn()
        {
            Stage stage = Equipment(Loading).Start();
            stage.Pass(1);
            stage.Plc.Turn(("ReceiveAble", true));
            stage.Pass(0.5);
            stage.Run.Stop();
            stage.Drain();
            Assert.Equal(new[] { "SendAble" }, stage.Run.Record.LeftOn);
            Assert.Equal(new[] { "SendAble" }, PlcOf(stage).LeftOn);
            return stage;
        }

        [Fact]
        public void A_run_is_refused_while_a_signal_is_left_on_at_the_equipment()
        {
            Stage stage = WithSignalLeftOn();
            int written = stage.Plc.Written.Count;
            stage.Start(Get);
            stage.Pass(1);
            Assert.Contains("SendAble", Refused(stage), StringComparison.Ordinal);
            Assert.Empty(stage.Eqp.Sent);
            Assert.Equal(written, stage.Plc.Written.Count);
            // 거절한 시험이 남은 신호를 잊게 하면 안 된다.
            Assert.Equal(new[] { "SendAble" }, stage.Desk.LeftOn!.LeftOn);
        }

        [Fact]
        public async Task A_run_starts_again_after_the_signals_are_turned_off()
        {
            Stage stage = WithSignalLeftOn();
            Task<IReadOnlyList<string>> off = SignalWriter.TurnOffAsync(stage.Desk, PlcOf(stage));
            stage.Pass(2);
            Assert.Empty(await off);
            Assert.Null(stage.Desk.LeftOn);
            stage.Start(Get);
            stage.Pass(1);
            Assert.Single(stage.Eqp.Sent);
            stage.Run.Stop();
            stage.End();
        }

        [Fact]
        public async Task A_signal_that_could_not_be_turned_off_still_keeps_the_next_run_away()
        {
            Stage stage = WithSignalLeftOn();
            stage.Plc.Stuck.Add("SendAble");
            Task<IReadOnlyList<string>> off = SignalWriter.TurnOffAsync(stage.Desk, PlcOf(stage));
            stage.Pass(2);
            Assert.Equal(new[] { "SendAble" }, await off);
            stage.Start(Get);
            Assert.Contains("SendAble", Refused(stage), StringComparison.Ordinal);
            Assert.Empty(stage.Eqp.Sent);
        }

        [Theory]
        [InlineData(Get)]
        [InlineData(Loading)]
        public void Nothing_is_sent_to_the_equipment_without_a_person_who_confirmed(string scenario)
        {
            Stage stage = Equipment(scenario).Start(confirmed: false);
            stage.Pass(1);
            stage.Plc.Turn(("ReceiveAble", true));
            stage.Pass(1);
            Assert.Contains("사람의 확인", Refused(stage), StringComparison.Ordinal);
            Assert.Empty(stage.Eqp.Sent);
            Assert.Empty(stage.Plc.Written);
            Assert.Empty(stage.Run.Record.Steps);
        }

        [Fact]
        public void A_run_that_sends_nothing_to_real_equipment_needs_no_confirmation()
        {
            Stage stage = new Stage("indexer.json", "all", Get).Connected();
            Assert.False(stage.Plan.NeedsCaution);
            stage.Start(confirmed: false);
            Assert.Null(stage.Run.Refusal);
            stage.Run.Stop();
            stage.End();
        }

        private static string Refused(Stage stage)
        {
            stage.Drain();
            return Assert.IsType<InvalidOperationException>(stage.Running.Exception?.InnerException).Message;
        }
    }
}
