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
    public sealed class ScenarioFlowDraftRunTests
    {
        private const string Manual = "{\"t\":0,\"at\":\"client\",\"label\":\"Manual\",\"text\":\"Observe synthetic result\",\"ask\":\"Does it match?\"}";
        private const string InfoA = "{\"t\":0,\"at\":\"client\",\"label\":\"A\",\"text\":\"Branch A\",\"check\":\"none\"}";
        private const string InfoB = "{\"t\":0,\"at\":\"client\",\"label\":\"B\",\"text\":\"Branch B\",\"check\":\"none\"}";
        private const string Send = "{\"t\":0,\"from\":\"tc\",\"to\":\"client\",\"msg\":\"STAT\",\"frame\":{\"dir\":\"REQ\",\"result\":0,\"body\":\"CMD-1|P01\"},\"text\":\"Request\"}";
        private const string Receive = "{\"t\":0,\"from\":\"client\",\"to\":\"tc\",\"msg\":\"STAT\",\"reply\":true,\"frame\":{\"dir\":\"REP\",\"result\":0,\"body\":\"CMD-1|ACK\"},\"text\":\"Reply\",\"expect\":\"Response\"}";
        private const string Link = "{\"id\":\"tc\",\"name\":\"TC\",\"client\":\"tc\",\"server\":\"client\",\"kind\":\"tcp\",\"address\":\"127.0.0.1:57932\",\"options\":[[\"응답 제한\",\"3\",\"초\"]]}";
        private const string Message = "{\"STAT\":{\"kind\":\"frame\",\"title\":\"Status\",\"fields\":[\"Id\",\"Port\"]}}";
        private static string Source(bool connected) =>
            $@"{{""schema"":""nexa-scenario/0.1"",""id"":""flow-source"",""name"":""Flow"",""participants"":[{{""id"":""client"",""name"":""client""}},{{""id"":""tc"",""name"":""TC""}}],""modes"":[{{""id"":""yes"",""name"":""Yes"",""target"":[""client""],""hide"":[],""caution"":false}},{{""id"":""no"",""name"":""No"",""target"":[""client""],""hide"":[],""caution"":false}}],""links"":[{(connected ? Link : "")}],""messages"":{(connected ? Message : "{}")},""scenarios"":[{{""id"":""case"",""name"":""Case"",""steps"":[{(connected ? Send + "," + Receive + "," : Manual + ",")}{InfoA},{InfoB}]}}]}}";

        private static ScenarioFlowDraftResult Compile(bool connected, string mode)
        {
            var result = ScenarioFlowDraftCompiler.Compile(new(Source(connected), mode, "case",
                connected ? Array.Empty<ScenarioRepeatBlock>() : new ScenarioRepeatBlock[] { new(0, 1, 3) }, new ScenarioModeBranchBlock[] { new(connected ? 2 : 1, 1, 1, "yes") }));
            Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
            return result;
        }

        [Fact]
        public void Repeated_manual_observations_have_distinct_records_and_second_failure_stops_third()
        {
            var draft = Compile(false, "yes");
            var stage = new Stage("sample-minimal.json", "yes", draft.ScenarioId, _ => draft.DraftJson!).Start();
            Assert.Equal(RunPrompt.Answer, stage.Run.Prompt);
            Assert.Equal(0, stage.Run.Position);
            stage.Run.Answer(StepResult.Pass);
            stage.Drain();
            Assert.Equal(RunPrompt.Answer, stage.Run.Prompt);
            Assert.Equal(1, stage.Run.Position);
            stage.Run.Answer(StepResult.Fail);
            stage.Drain();
            RunRecord run = stage.End();
            Assert.Equal(RunVerdict.Fail, run.Verdict);
            Assert.Equal(new[] { 0, 1 }, run.Steps.Select(step => step.Index));
            Assert.Equal(new[] { StepResult.Pass, StepResult.Fail }, run.Steps.Select(step => step.Result));
            Assert.Null(run.Of(2));
            Assert.Null(run.Of(3));
            Assert.Equal("step-0-occ-1", draft.Occurrences[0].OccurrenceId);
            Assert.Equal("step-0-occ-2", draft.Occurrences[1].OccurrenceId);
            var session = new RunSession(run.Plan.Profile, run.Plan.Mode, run.StartedAt);
            session.Add(run);
            string recordPath = Path.Combine(Path.GetTempPath(), $"flow-record-{Guid.NewGuid():N}.json");
            try
            {
                RecordFile.Write(session, recordPath);
                var (reloaded, problem) = RecordFile.Read(recordPath, _ => null);
                Assert.Null(problem);
                var persisted = Assert.Single(reloaded!.Runs);
                Assert.Equal(RunVerdict.Fail, persisted.Verdict);
                Assert.Equal(run.Steps.Select(step => (step.Index, step.Result)), persisted.Steps.Select(step => (step.Index, step.Result)));
                Assert.Equal(draft.Occurrences, persisted.Plan.Profile.FlowOccurrences);
                Assert.Null(persisted.Of(2));
                string html = ResultReport.Html(reloaded!, ResultFilter.All);
                Assert.Matches("step-0-occ-2</td><td>선택</td><td><span class=\"st fail\">.*?</svg>NG</span>", html);
                Assert.Contains("step-0-occ-3</td><td>선택</td><td>실행 안 함", html);
                Assert.Contains("step-2-occ-0</td><td>미선택</td><td>해당 없음", html);
                Assert.DoesNotContain("Selected", html);
            }
            finally { File.Delete(recordPath); }
            Assert.Empty(stage.Made);
        }

        [Theory]
        [InlineData("yes", "A")]
        [InlineData("no", "B")]
        public void Selected_branch_runs_after_actual_fake_protocol_pair_without_extra_wire_actions(string mode, string label)
        {
            var draft = Compile(true, mode);
            var stage = new Stage("sample-minimal.json", mode, draft.ScenarioId, _ => draft.DraftJson!).Connected().Start();
            Assert.Single(stage.Tc.Sent);
            Assert.Equal("CMD-1|P01", stage.Tc.LastBody);
            stage.Tc.Frame("REP", "STAT", "CMD-1|ACK");
            stage.Pass(1);
            RunRecord run = stage.End();
            Assert.Equal(RunVerdict.Pass, run.Verdict);
            Assert.Equal(new[] { 0, 1, 2 }, run.Steps.Select(step => step.Index));
            Assert.Equal(label, run.Plan.Scenario.Steps[2].Label);
            Assert.Equal(StepResult.Done, run.Of(2)!.Result);
            Assert.Single(stage.Tc.Sent);
            Assert.Empty(stage.Tc.Written);
            Assert.Single(draft.Occurrences, occ => occ.Disposition == ScenarioFlowDisposition.NotSelected);
            Assert.True(stage.Run.WorkflowResult!.IsSuccessful);
            Assert.Equal(3, stage.Run.WorkflowResult.NodeResults.Count);
        }

        [Fact]
        public void External_effective_override_is_refused_before_fake_socket_creation()
        {
            var draft = Compile(true, "yes");
            var stage = new Stage("sample-minimal.json", "yes", draft.ScenarioId, _ => draft.DraftJson!);
            var item = Assert.Single(stage.Items);
            item.Setup.Set(LinkSetup.HostField, "192.0.2.20");
            Assert.Contains(stage.Desk.ProblemsOf(item), p => p.Field == LinkSetup.HostField);
            stage.Desk.Connect(item);
            Assert.Empty(stage.Made);
            stage.Start();
            Assert.True(stage.Running.IsFaulted);
            Assert.Throws<InvalidOperationException>(() => stage.End());
            Assert.Empty(stage.Made);
        }

        [Fact]
        public void Successful_finite_repeat_has_three_actual_prompts_and_no_fourth_iteration()
        {
            var draft = Compile(false, "no");
            var stage = new Stage("sample-minimal.json", "no", draft.ScenarioId, _ => draft.DraftJson!).Start();
            for (int index = 0; index < 3; index++)
            {
                Assert.Equal(index, stage.Run.Position);
                Assert.Equal(RunPrompt.Answer, stage.Run.Prompt);
                stage.Run.Answer(StepResult.Pass);
                stage.Drain();
            }
            var run = stage.End();
            Assert.Equal(RunVerdict.Pass, run.Verdict);
            Assert.Equal(new[] { 0, 1, 2, 3 }, run.Steps.Select(step => step.Index));
            Assert.Equal(new[] { StepResult.Pass, StepResult.Pass, StepResult.Pass, StepResult.Done }, run.Steps.Select(step => step.Result));
            Assert.Equal("B", run.Plan.Scenario.Steps[3].Label);
            Assert.Equal(draft.Occurrences, run.Plan.Profile.FlowOccurrences);
            Assert.Empty(stage.Made);
        }
    }
}
