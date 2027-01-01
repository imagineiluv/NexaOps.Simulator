using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Workflow.Compilation;
using NexaFramework.Workflow.Definitions;
using NexaFramework.Workflow.Graph;
using NexaFramework.Workflow.Nodes;
using NexaFramework.Workflow.Runtime;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>Compiles the visible steps of an existing Work scenario into the Framework v2 workflow format.</summary>
    public static class ScenarioWorkflowCompiler
    {
        public const string StepTypeId = "NexaTestBench.ScenarioStep.v1";
        private static readonly WorkflowPortDefinition[] Ports = new WorkflowPortDefinition[] { new("in", PortDirection.Input), new("out", PortDirection.Output) };

        /// <summary>Stable node identifier based on the original profile step index, never the filtered position.</summary>
        public static string NodeId(int index) => $"step-{index.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

        /// <summary>Only the approved Work adapter node is available; the exported graph cannot invoke arbitrary assemblies.</summary>
        public static INodeCatalog CreateCatalog()
        {
            using var schema = JsonDocument.Parse("{\"type\":\"object\",\"required\":[\"index\",\"profileRevision\",\"plan\"],\"properties\":{\"index\":{\"type\":\"integer\",\"minimum\":-1},\"profileRevision\":{\"type\":\"string\"},\"plan\":{\"type\":\"string\"},\"effectiveBindingRevision\":{\"type\":\"string\"}},\"additionalProperties\":false}");
            var builder = new NodeCatalogBuilder();
            builder.Add(new NodeDescriptor(StepTypeId, typeof(ScenarioWorkflowNode),
                new[] { new NodePortDescriptor("in", PortDirection.Input), new NodePortDescriptor("out", PortDirection.Output) }, schema.RootElement));
            return builder.Build();
        }

        /// <summary>The graph contains no connection addresses, messages, credentials or PLC values. An external host must
        /// supply the exact profile/mode/scenario and a prepared Work step executor; exporting is not authorization to run.</summary>
        public static ScenarioWorkflow Compile(ScenarioPlan plan) => CompileFrom(plan,null);

        internal static ScenarioWorkflow CompileFrom(ScenarioPlan plan, int? start)
        {
            if (plan is null) throw new ArgumentNullException(nameof(plan));
            foreach (int index in plan.Visible)
                if (plan.Scenario.Steps[index].Skip && plan.SkipProblem(index) is string problem)
                    throw new InvalidOperationException(problem);
            // Canonical Framework requires at least one node. A wholly hidden scenario is a no-op,
            // and no step executor is called for it. Work still retains its existing empty-run verdict.
            IReadOnlyList<int> indices = plan.Visible.Count == 0 ? new[] { -1 } : plan.Visible;
            string planId = $"{plan.Profile.Id}/{plan.Mode.Id}/{plan.Scenario.Id}";
            string profileRevision = Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(plan.Profile.Written))).ToLowerInvariant();
            if (start is int indexToResume)
            {
                indices = indices.SkipWhile(i => i != indexToResume).ToArray();
                if (indices.Count == 0) throw new InvalidOperationException("Invisible debug position.");
            }
            var nodes = indices.Select(index =>
            {
                var props=new Dictionary<string,JsonElement>
                {
                    ["index"]=JsonSerializer.SerializeToElement(index),
                    ["profileRevision"]=JsonSerializer.SerializeToElement(profileRevision),
                    ["plan"]=JsonSerializer.SerializeToElement(planId),
                };
                if(plan.Profile.EffectiveBindingRevision is string nativeRevision)
                    props["effectiveBindingRevision"]=JsonSerializer.SerializeToElement(nativeRevision);
                return new WorkflowNodeDefinition(NodeId(index),StepTypeId,Ports,props);
            }).ToArray();
            var edges = nodes.Zip(nodes.Skip(1), (from, to) => new WorkflowEdgeDefinition($"{from.Id}-to-{to.Id}",
                new WorkflowEndpoint(from.Id, "out"), new WorkflowEndpoint(to.Id, "in"))).ToArray();
            var definition = new WorkflowDefinition(new WorkflowGraphDefinition(nodes, edges),
                new WorkflowMetadata(id: planId, name: plan.Scenario.Name));
            var compilation = new WorkflowCompiler().Compile(definition, CreateCatalog());
            if (!compilation.IsSuccess || compilation.Workflow is null)
                throw new InvalidOperationException("Unable to compile Work scenario: " + string.Join("; ", compilation.Diagnostics.Select(d => d.Code + ": " + d.Message)));
            return new ScenarioWorkflow(definition, compilation.Workflow);
        }

        /// <summary>Accepts a previously exported graph only when it matches the current validated profile revision,
        /// mode, scenario, node properties and order. Arbitrary or edited graphs are not executable by the Work host.
        /// Parse a real profile file before importing; a programmatically constructed profile has no source revision.</summary>
        public static ScenarioWorkflow Import(ScenarioPlan plan, ReadOnlySpan<byte> exportedUtf8)
        {
            if (plan is null) throw new ArgumentNullException(nameof(plan));
            if (string.IsNullOrEmpty(plan.Profile.Written)) throw new InvalidOperationException("Import requires a validated source profile.");
            var read = new WorkflowDocumentCodec().Read(exportedUtf8);
            if (!read.IsSuccess || read.Definition is null) throw new InvalidOperationException("Invalid canonical Work workflow.");
            var written = new WorkflowDocumentCodec().Write(read.Definition);
            ScenarioWorkflow expected = Compile(plan);
            if (!written.IsSuccess || !written.Utf8Json.Span.SequenceEqual(expected.ExportUtf8().Span))
                throw new InvalidOperationException("The workflow differs from the selected profile revision, mode or scenario.");
            return expected;
        }
    }

    /// <summary>Immutable canonical workflow compiled from a Work scenario. The adapter owns protocol and operator state;
    /// the Framework runner owns node admission, ordering and termination. No retry, resume or parallel execution is enabled.</summary>
    public sealed class ScenarioWorkflow
    {
        private readonly CompiledWorkflow _compiled;

        internal ScenarioWorkflow(WorkflowDefinition definition, CompiledWorkflow compiled) => (Definition, _compiled) = (definition, compiled);

        public WorkflowDefinition Definition { get; }

        public ReadOnlyMemory<byte> ExportUtf8()
        {
            var written = new WorkflowDocumentCodec().Write(Definition);
            if (!written.IsSuccess) throw new InvalidOperationException("Unable to export the canonical Work workflow.");
            return written.Utf8Json;
        }

        /// <summary>Executes this graph using an application-owned prepared step adapter. The caller owns adapter lifetime,
        /// exclusive access to connections, and reconciliation of physical side effects. This is a new run, never a replay.</summary>
        public Task<WorkflowRunResult> RunAsync(IScenarioWorkflowStepExecutor executor, CancellationToken cancellationToken = default)
        {
            if (executor is null) throw new ArgumentNullException(nameof(executor));
            return new WorkflowRunner(new ScenarioWorkflowRunScopeFactory(executor)).RunAsync(_compiled,
                new WorkflowRunnerOptions { MaxParallelism = 1 }, cancellationToken);
        }
    }
}
