using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.ConsoleHost.Tests
{
    /// <summary>프로젝트가 docs/testbench/README.md에 적은 방향으로만 서로를 쓰는지 본다.</summary>
    public sealed class ReferenceTests
    {
        [Theory]
        // Typed PLC profiles validate through the existing Emulator Core codec, never a second implementation.
        [InlineData("NexaTestBench.Core", "NexaSimulator.Core", "NexaEmulator.Core")]
        [InlineData("NexaTestBench.Links", "NexaTestBench.Core", "NexaSimulator.Core")]
        [InlineData("NexaTestBench.Runs", "NexaTestBench.Core", "NexaTestBench.Links")]
        [InlineData("NexaTestBench.Traces", "NexaTestBench.Core", "NexaOps.Logs.Core", "NexaOps.Logs.Analysis")]
        [InlineData("NexaTestBench.Console", "NexaTestBench.Core", "NexaTestBench.Links", "NexaTestBench.Runs", "NexaTestBench.Traces")]
        public void A_project_uses_only_the_projects_it_may(string project, params string[] allowed)
        {
            string[] used = Assembly.Load(project).GetReferencedAssemblies().Select(name => name.Name!)
                .Where(name => name.StartsWith("Nexa", StringComparison.Ordinal) && !name.StartsWith("NexaFramework.", StringComparison.Ordinal) && !name.StartsWith("NexaGEM.", StringComparison.Ordinal) && !name.StartsWith("NexaLogic.", StringComparison.Ordinal)).ToArray();
            // NexaOps.Common은 어디서나 쓰는 공용 코드다.
            Assert.Empty(used.Except(allowed).Except(new[] { "NexaOps.Common" }));
        }
    }
}
