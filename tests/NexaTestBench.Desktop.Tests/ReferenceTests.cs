using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>WPF 창이 docs/testbench/README.md에 적은 방향으로만 다른 프로젝트를 쓰는지 본다.</summary>
    public sealed class ReferenceTests
    {
        [Fact]
        public void The_window_uses_only_the_projects_it_may()
        {
            string[] allowed = new[] { "NexaTestBench.Core", "NexaTestBench.Links", "NexaTestBench.Runs", "NexaTestBench.Traces", "NexaOps.Common.Wpf" };
            string[] used = typeof(MainWindow).Assembly.GetReferencedAssemblies().Select(name => name.Name!)
                .Where(name => name.StartsWith("NexaTestBench.", StringComparison.Ordinal) || name.StartsWith("NexaOps.", StringComparison.Ordinal)).ToArray();
            Assert.Empty(used.Except(allowed));
        }
    }
}
