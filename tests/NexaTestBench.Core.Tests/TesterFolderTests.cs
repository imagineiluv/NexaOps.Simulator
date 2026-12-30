using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class TesterFolderTests : IDisposable
    {
        private readonly string _parent = Directory.CreateTempSubdirectory("tester-folder-").FullName;

        [Theory]
        [InlineData(new string[0], "NexaTestBench")]
        [InlineData(new[] { "NexaScenarioTester" }, "NexaScenarioTester")]
        [InlineData(new[] { "NexaTestBench" }, "NexaTestBench")]
        [InlineData(new[] { "NexaScenarioTester", "NexaTestBench" }, "NexaTestBench")]
        public void What_was_saved_under_the_former_name_is_still_used(string[] there, string used)
        {
            foreach (string name in there) Directory.CreateDirectory(Path.Combine(_parent, name));
            Assert.Equal(Path.Combine(_parent, used), TesterFolder.In(_parent));
            // 폴더를 고르기만 하고 만들거나 옮기지 않는다.
            Assert.Equal(there.Order(), Directory.GetDirectories(_parent).Select(Path.GetFileName).Order());
        }

        public void Dispose() => Directory.Delete(_parent, true);
    }
}
