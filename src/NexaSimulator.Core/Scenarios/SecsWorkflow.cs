using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Workflow.Compilation;
using NexaFramework.Workflow.Definitions;
using NexaFramework.Workflow.Nodes;
using NexaFramework.Workflow.Runtime;

namespace NexaSimulator.Scenarios
{
    /// <summary>단계마다 실행 노드 하나를 만든다. 반복 본문은 한 번 컴파일해 회차마다 새 실행 범위에서 돌린다. 조건의 본문은 맞을 때만 돌린다.</summary>
    internal sealed class SecsWorkflow
    {
        private static readonly Lazy<INodeCatalog> Catalog = new Lazy<INodeCatalog>(CreateCatalog);
        private static readonly WorkflowPortDefinition[] Ports =
        {
            new WorkflowPortDefinition("in", PortDirection.Input),
            new WorkflowPortDefinition("out", PortDirection.Output),
        };

        private readonly Dictionary<string, int> _indices = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<int, SecsWorkflow> _bodies = new Dictionary<int, SecsWorkflow>();
        internal IReadOnlyList<SecsStep> Steps { get; }
        internal CompiledWorkflow Compiled { get; }
        internal SecsWorkflow Body(int index) => _bodies[index];

        internal SecsWorkflow(IReadOnlyList<SecsStep> steps, string prefix = "")
        {
            Steps = steps;
            var nodes = new List<WorkflowNodeDefinition>();
            var edges = new List<WorkflowEdgeDefinition>();
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var id = prefix + (i + 1).ToString(CultureInfo.InvariantCulture);
                _indices.Add(id, i);
                if (step.IsGroup) _bodies.Add(i, new SecsWorkflow(step.Steps!, id + "-"));
                if (i > 0)
                    edges.Add(new WorkflowEdgeDefinition("edge-" + id,
                        new WorkflowEndpoint(nodes[i - 1].Id, "out"), new WorkflowEndpoint(id, "in")));
                nodes.Add(new WorkflowNodeDefinition(id, step.WorkflowTypeId, Ports));
            }

            var definition = new WorkflowDefinition(new WorkflowGraphDefinition(nodes, edges));
            var result = new WorkflowCompiler().Compile(definition, Catalog.Value);
            if (!result.IsSuccess || result.Workflow == null)
                throw new FormatException("SECS 워크플로우 컴파일 실패 · " +
                    string.Join(", ", result.Diagnostics.Select(d => d.NodeId + " " + d.Code + " " + d.Message)));
            Compiled = result.Workflow;
        }

        private static INodeCatalog CreateCatalog()
        {
            var builder = new NodeCatalogBuilder();
            var ports = new[]
            {
                new NodePortDescriptor("in", PortDirection.Input, "입력", null),
                new NodePortDescriptor("out", PortDirection.Output, "완료", null),
            };
            // 실제 메시지, 연결, 받은 값은 그래프 속성으로 직렬화하지 않고 실행 범위에서 가져온다.
            using var schema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
            foreach (var type in new[] { "secs.send", "secs.receive", "secs.wait", "delay", "flow.repeat", "flow.if" })
                builder.Add(new NodeDescriptor(type, typeof(StepNode), ports, schema.RootElement.Clone()));
            return builder.Build();
        }

        internal Task<WorkflowRunResult> RunAsync(Func<int, string, CancellationToken, Task<WorkflowNodeResult>> execute, CancellationToken stop)
        {
            // WPF의 링크와 진행 이벤트는 실행을 시작한 디스패처에서만 접근한다.
            var context = SynchronizationContext.Current;
            var scheduler = context == null ? null : TaskScheduler.FromCurrentSynchronizationContext();
            Task<WorkflowNodeResult> Invoke(string id, CancellationToken token)
            {
                var index = _indices[id];
                if (scheduler == null || SynchronizationContext.Current == context) return execute(index, id, token);
                return Task.Factory.StartNew(() => execute(index, id, token), token,
                    TaskCreationOptions.DenyChildAttach, scheduler).Unwrap();
            }

            var runner = new WorkflowRunner(new ScopeFactory(Invoke));
            return runner.RunAsync(Compiled, new WorkflowRunnerOptions(), stop);
        }

        private sealed class ScopeFactory : IWorkflowRunScopeFactory
        {
            private readonly Func<string, CancellationToken, Task<WorkflowNodeResult>> _invoke;

            internal ScopeFactory(Func<string, CancellationToken, Task<WorkflowNodeResult>> invoke) => _invoke = invoke;
            public IWorkflowRunScope CreateScope() => new Scope(_invoke);
        }

        private sealed class Scope : IWorkflowRunScope
        {
            private readonly Func<string, CancellationToken, Task<WorkflowNodeResult>> _invoke;

            internal Scope(Func<string, CancellationToken, Task<WorkflowNodeResult>> invoke) => _invoke = invoke;
            public IWorkflowNode Create(NodeActivationMetadata activation) => new StepNode(_invoke);
            public ValueTask DisposeAsync() => default;
        }

        private sealed class StepNode : IWorkflowNode
        {
            private readonly Func<string, CancellationToken, Task<WorkflowNodeResult>> _invoke;
            internal StepNode(Func<string, CancellationToken, Task<WorkflowNodeResult>> invoke) => _invoke = invoke;

            public async ValueTask<WorkflowNodeResult> ExecuteAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await _invoke(context.NodeId, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
