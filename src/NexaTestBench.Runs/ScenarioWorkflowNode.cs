using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Workflow.Nodes;
using NexaFramework.Workflow.Runtime;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>Work-specific adapter contract for a host running a compiled scenario. Implementations are bound to one
    /// prepared scenario and must preserve the original step indices, timeout baselines, safety policy and actor affinity.</summary>
    public interface IScenarioWorkflowStepExecutor
    {
        ValueTask<StepResult> ExecuteAsync(int originalStepIndex, CancellationToken cancellationToken);
    }

    /// <summary>One Framework node executes exactly one original Work step. A non-passing terminal domain outcome stops
    /// graph admission; the Work run record remains authoritative for the distinct Fail and Stopped verdicts.</summary>
    public sealed class ScenarioWorkflowNode : IWorkflowNode
    {
        private readonly IScenarioWorkflowStepExecutor _executor;

        public ScenarioWorkflowNode(IScenarioWorkflowStepExecutor executor)
        {
            _executor = executor;
        }

        public async ValueTask<WorkflowNodeResult> ExecuteAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            if (!context.Properties.TryGetValue("index", out var raw) || !raw.TryGetInt32(out int index) ||
                index < -1 || context.NodeId != ScenarioWorkflowCompiler.NodeId(index))
                return WorkflowNodeResult.Failed("Invalid Work step identity.");

            cancellationToken.ThrowIfCancellationRequested();
            if (index == -1) return WorkflowNodeResult.Succeeded();
            StepResult result = await _executor.ExecuteAsync(index, cancellationToken).ConfigureAwait(false);
            var outputs = new Dictionary<string, JsonElement> { ["stepResult"] = JsonSerializer.SerializeToElement(result.ToString()) };
            return result switch
            {
                StepResult.Done or StepResult.Pass or StepResult.Unchecked => WorkflowNodeResult.Succeeded(outputs),
                StepResult.Fail or StepResult.Stopped => new WorkflowNodeResult(WorkflowNodeStatus.Failed, outputs, error: result.ToString()),
                _ => WorkflowNodeResult.Failed("Unknown Work step result."),
            };
        }
    }

    internal sealed class ScenarioWorkflowRunScopeFactory : IWorkflowRunScopeFactory
    {
        private readonly IScenarioWorkflowStepExecutor _executor;

        public ScenarioWorkflowRunScopeFactory(IScenarioWorkflowStepExecutor executor)
        {
            _executor = executor;
        }

        public IWorkflowRunScope CreateScope() => new Scope(_executor);

        private sealed class Scope : IWorkflowRunScope
        {
            private readonly IScenarioWorkflowStepExecutor _executor;

            public Scope(IScenarioWorkflowStepExecutor executor)
            {
                _executor = executor;
            }

            public IWorkflowNode Create(NodeActivationMetadata activation) => activation.ImplementationType == typeof(ScenarioWorkflowNode)
                ? new ScenarioWorkflowNode(_executor)
                : throw new InvalidOperationException("Unexpected Work workflow node type.");

            // The host owns the adapter and connection lifetime. The scope owns only fresh node instances.
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
