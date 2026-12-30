using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    /// <summary>답할 사람 없이 시험한다. 사람이 없어서 생긴 일을 OK나 NG로 적지 않는다.</summary>
    public sealed class AloneTests
    {
        /// <summary>설비가 답한 뒤 사람이 보는 단계가 있는 시나리오.</summary>
        private static Stage Example(string steps) => new Stage("sample-minimal.json", "vendor", "T1", text => text.Replace(
            "\"text\": \"설비가 답합니다.\", \"expect\": \"같은 명령 번호로 3초 안에 답함\", \"limit\": \"3초\"}",
            "\"text\": \"설비가 답합니다.\", \"expect\": \"같은 명령 번호로 3초 안에 답함\", \"limit\": \"3초\"}" + steps, StringComparison.Ordinal))
            .Connected().Start(alone: 60);

        private const string Look = ",{\"t\":5,\"at\":\"eqp\",\"label\":\"램프 보기\",\"text\":\"램프가 켜집니다.\",\"ask\":\"켜져 있음\"}";

        private static string Hear(string limit, double at = 6) => $",{{\"t\":{at},\"from\":\"eqp\",\"to\":\"cim\",\"sig\":\"LoadReady\",\"on\":true,\"text\":\"준비를 알립니다.\",\"expect\":\"ON\"{limit}}}";

        private static void Reply(Stage stage)
        {
            string id = ((Links.FrameMessage)stage.Made["cmd"].Sent[0]).Frame.Body.Split('|')[0];
            stage.Made["cmd"].Frame("REP", "STAT", $"{id}|ACK");
            stage.Drain();
        }

        [Fact]
        public void A_step_for_a_person_waits_as_long_as_the_example_and_is_not_ok()
        {
            Stage stage = Example(Look + Hear(string.Empty));
            Reply(stage);
            Assert.Equal((2, RunPrompt.None), (stage.Run.Position!.Value, stage.Run.Prompt));
            stage.Pass(4);
            Assert.Null(stage.Of(3));
            stage.Pass(1);
            Assert.Equal((StepResult.Unchecked, "확인 못 함"), (stage.Of(3)!.Result, stage.Of(3)!.Mark));
            stage.Plc.Turn(("LoadReady", true));
            Assert.Equal(RunVerdict.Unchecked, stage.End().Verdict);
        }

        [Fact]
        public void A_step_without_a_limit_is_given_up_and_not_ng()
        {
            Stage stage = Example(Hear(string.Empty));
            Reply(stage);
            stage.Pass(59);
            Assert.False(stage.Running.IsCompleted);
            stage.Pass(2);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Stopped, "오래 기다림"), (record.Verdict, stage.Of(3)!.Mark));
            Assert.Contains("60초", stage.Of(3)!.Why, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(Look, RunVerdict.Stopped, "답할 사람 없음")]
        [InlineData("", RunVerdict.Fail, "오지 않음")]
        public void A_limit_that_starts_when_a_person_answers_does_not_make_ng(string before, RunVerdict verdict, string mark)
        {
            Stage stage = Example(before + Hear(",\"limit\":\"2초\"", before.Length > 0 ? 6 : 1));
            Reply(stage);
            stage.Pass(20);
            RunRecord record = stage.End();
            Assert.Equal((verdict, mark), (record.Verdict, record.Steps.Last().Mark));
        }

        [Fact]
        public void Nobody_can_say_that_the_work_is_done()
        {
            Stage stage = Example(",{\"t\":4,\"at\":\"eqp\",\"label\":\"포트 비우기\",\"check\":\"none\",\"do\":\"포트를 비우세요.\",\"text\":\"포트를 비웁니다.\"},{\"t\":5,\"from\":\"cim\",\"to\":\"eqp\",\"sig\":\"LoadRequest\",\"on\":true,\"text\":\"투입을 요청합니다.\"},{\"t\":6,\"at\":\"cim\",\"label\":\"신호 끄기\",\"off\":true,\"check\":\"auto\",\"text\":\"끕니다.\",\"expect\":\"OFF\"}");
            Reply(stage);
            RunRecord record = stage.End();
            Assert.Equal((RunVerdict.Stopped, "답할 사람 없음"), (record.Verdict, stage.Of(3)!.Mark));
            Assert.Empty(stage.Plc.Written);
        }

        [Fact]
        public void A_run_that_did_no_step_is_not_ok()
        {
            Stage stage = Example(string.Empty);
            var record = new RunRecord(stage.Plan, DateTimeOffset.Now, Array.Empty<string>());
            record.Close(Array.Empty<string>(), Array.Empty<string>());
            Assert.Equal(RunVerdict.Stopped, record.Verdict);
            Reply(stage);
            Assert.Equal(RunVerdict.Pass, stage.End().Verdict);
        }
    }
}
