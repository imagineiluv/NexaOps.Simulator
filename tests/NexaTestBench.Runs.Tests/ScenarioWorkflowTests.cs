using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Workflow.Definitions;
using NexaFramework.Workflow.Runtime;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    public sealed class ScenarioWorkflowTests
    {
        private static ScenarioPlan FilteredPlan()
        {
            var profile = ProfileFile.Read(File.ReadAllText(Path.Combine("profiles", "indexer.json"))).Profile!;
            return profile.Modes.SelectMany(mode => profile.ScenariosOf(mode).Select(scenario => new ScenarioPlan(profile, mode, scenario)))
                .First(plan => plan.Visible.Count >= 3 && plan.Visible.Count < plan.Scenario.Steps.Count);
        }

        [Fact]
        public void Canonical_export_preserves_original_indices_and_only_visible_steps()
        {
            ScenarioPlan plan = FilteredPlan();
            var workflow = ScenarioWorkflowCompiler.Compile(plan);
            var decoded = new WorkflowDocumentCodec().Read(workflow.ExportUtf8().Span);
            Assert.True(decoded.IsSuccess);
            var graph = decoded.Definition!.Graph;
            Assert.Equal(plan.Visible, graph.Nodes.Select(node => node.Properties["index"].GetInt32()));
            Assert.Equal(plan.Visible.Select(ScenarioWorkflowCompiler.NodeId), graph.Nodes.Select(n => n.Id));
            Assert.Equal(plan.Visible.Count - 1, graph.Edges.Count);
            Assert.Equal(workflow.ExportUtf8().ToArray(), ScenarioWorkflowCompiler.Compile(plan).ExportUtf8().ToArray());
        }

        [Theory]
        [InlineData(StepResult.Fail)]
        [InlineData(StepResult.Stopped)]
        public async Task Actual_framework_short_circuits_after_terminal_domain_result(StepResult terminal)
        {
            var plan = FilteredPlan();
            var adapter = new TrackingAdapter(plan.Visible[1], terminal);
            var result = await ScenarioWorkflowCompiler.Compile(plan).RunAsync(adapter, TimeProvider.System);
            Assert.Equal(WorkflowRunStatus.Faulted, result.Status);
            Assert.Equal(plan.Visible.Take(2), adapter.Seen);
            Assert.Equal(WorkflowNodeStatus.Failed, result.NodeResults[ScenarioWorkflowCompiler.NodeId(plan.Visible[1])].Status);
            Assert.Equal(terminal.ToString(), result.NodeResults[ScenarioWorkflowCompiler.NodeId(plan.Visible[1])].Outputs["stepResult"].GetString());
            Assert.Empty(result.FailedAttempts);
        }

        [Fact]
        public async Task Unchecked_is_not_an_engine_fault_and_remaining_nodes_execute_in_order()
        {
            var plan = FilteredPlan();
            var adapter = new TrackingAdapter(plan.Visible[1], StepResult.Unchecked);
            var exported = ScenarioWorkflowCompiler.Compile(plan).ExportUtf8();
            var result = await ScenarioWorkflowCompiler.Import(plan, exported.Span).RunAsync(adapter, TimeProvider.System);
            Assert.True(result.IsSuccessful);
            Assert.Equal(plan.Visible, adapter.Seen);
            Assert.Equal(WorkflowNodeStatus.Succeeded, result.NodeResults[ScenarioWorkflowCompiler.NodeId(plan.Visible[1])].Status);
        }

        [Fact]
        public async Task A_wholly_hidden_scenario_has_no_adapter_side_effects()
        {
            var plan = FilteredPlan();
            var empty = new ScenarioPlan(plan.Profile, plan.Mode, new Scenario { Id = "empty", Name = "Empty", Steps = Array.Empty<Step>() });
            var adapter = new TrackingAdapter(-1, StepResult.Fail);
            var result = await ScenarioWorkflowCompiler.Compile(empty).RunAsync(adapter, TimeProvider.System);
            Assert.True(result.IsSuccessful);
            Assert.Empty(adapter.Seen);
        }
        [Fact]
        public void Domain_stop_retains_stopped_record_and_framework_result_without_later_sends()
        {
            var stage = new Stage("indexer.json", "all", "S02-1").Connected().Start();
            stage.Run.Stop();
            stage.Drain();
            Assert.Equal(RunVerdict.Stopped, stage.End().Verdict);
            Assert.Contains(stage.Run.Record.Steps, step => step.Result == StepResult.Stopped);
            Assert.Equal(WorkflowRunStatus.Faulted, stage.Run.WorkflowResult!.Status);
            Assert.Empty(stage.Eqp.Sent);
            Assert.Empty(stage.Tc.Sent);
        }

        [Fact]
        public void Another_run_on_the_same_desk_is_rejected_before_it_can_replace_message_ownership()
        {
            var stage = new Stage("indexer.json", "all", "S02-1").Connected().Start();
            var competing = new ScenarioRun(stage.Desk, stage.Plan);
            try
            {
                Task<RunRecord> attempted = competing.RunAsync();
                Assert.True(attempted.IsFaulted);
                Assert.IsType<InvalidOperationException>(attempted.Exception!.InnerException);
            }
            finally
            {
                competing.Stop();
                stage.Run.Stop();
                stage.Drain();
                stage.End();
            }
        }

        [Fact]
        public void Same_visible_indices_from_a_different_profile_revision_have_a_different_export()
        {
            string text = File.ReadAllText(Path.Combine("profiles", "indexer.json"));
            ScenarioPlan original = FilteredPlan();
            var changed = ProfileFile.Read(text.Replace(original.Profile.Name, original.Profile.Name + " Changed", StringComparison.Ordinal)).Profile!;
            var edited = new ScenarioPlan(changed, changed.Modes.Single(m => m.Id == original.Mode.Id), changed.Scenarios.Single(s => s.Id == original.Scenario.Id));
            Assert.Equal(original.Visible, edited.Visible);
            var exported = ScenarioWorkflowCompiler.Compile(original).ExportUtf8();
            Assert.NotEqual(exported.ToArray(), ScenarioWorkflowCompiler.Compile(edited).ExportUtf8().ToArray());
            Assert.Equal(exported.ToArray(), ScenarioWorkflowCompiler.Import(original, exported.Span).ExportUtf8().ToArray());
            Assert.Throws<InvalidOperationException>(() => ScenarioWorkflowCompiler.Import(edited, exported.Span));
        }
        private sealed class TrackingAdapter : IScenarioWorkflowStepExecutor
        {
            private readonly int _terminalIndex;
            private readonly StepResult _terminal;

            public TrackingAdapter(int terminalIndex, StepResult terminal)
            {
                _terminalIndex = terminalIndex;
                _terminal = terminal;
            }

            public List<int> Seen { get; } = new();
            public ValueTask<StepResult> ExecuteAsync(int originalStepIndex, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Seen.Add(originalStepIndex);
                return ValueTask.FromResult(originalStepIndex == _terminalIndex ? _terminal : StepResult.Done);
            }
        }
    }
}
