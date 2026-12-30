using System.Reflection;
using Xunit;

namespace NexaTestBench.Cli.Tests;

/// <summary>프로젝트가 docs/testbench/README.md에 적은 방향으로만 서로를 쓰는지 본다.</summary>
public sealed class ReferenceTests
{
    [Theory]
    [InlineData("NexaTestBench.SecsNative")]
    [InlineData("NexaTestBench.Core", "NexaTestBench.SecsNative")]
    [InlineData("NexaTestBench.Links", "NexaTestBench.Core", "NexaTestBench.SecsNative")]
    [InlineData("NexaTestBench.Runs", "NexaTestBench.Core", "NexaTestBench.Links")]
    [InlineData("NexaTestBench.Traces", "NexaTestBench.Core", "NexaOps.Logs.Core", "NexaOps.Logs.Analysis")]
    [InlineData("NexaTestBench.Cli", "NexaTestBench.Core", "NexaTestBench.Links", "NexaTestBench.Runs", "NexaTestBench.Traces")]
    public void A_project_uses_only_the_projects_it_may(string project, params string[] allowed)
    {
        string[] used = [.. Assembly.Load(project).GetReferencedAssemblies().Select(name => name.Name!)
            .Where(name => name.StartsWith("NexaTestBench.", StringComparison.Ordinal) || name.StartsWith("NexaOps.", StringComparison.Ordinal))];
        Assert.Empty(used.Except(allowed));
    }
}
