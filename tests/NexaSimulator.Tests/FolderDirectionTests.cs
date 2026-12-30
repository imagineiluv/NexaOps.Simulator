using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>폴더 사이의 방향(docs/folder-directions.md) 가운데 하나를 지킨다.</summary>
    public class FolderDirectionTests
    {
        private static readonly Regex Forbidden = new Regex(@"\b(NexaSimulator\.)?(Runtime|Configuration|Testing|Mcp|Desktop)\.[A-Z]|\busing NexaSimulator\.(Runtime|Configuration|Testing|Mcp|Desktop)\b");

        [Fact]
        public void Scenarios_use_only_the_secs_folder()
        {
            var folder = Path.Combine(TestSupport.RepoRoot(), "src", "NexaSimulator.Core", "Scenarios");
            var files = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories);
            Assert.NotEmpty(files);
            var wrong = files.SelectMany(file => File.ReadAllLines(file)
                .Select((line, at) => (Text: line.Trim(), Place: Path.GetFileName(file) + ":" + (at + 1)))
                .Where(line => !line.Text.StartsWith("//") && IsForbidden(line.Text))
                .Select(line => line.Place + " " + line.Text)).ToList();
            Assert.True(wrong.Count == 0, "Scenarios는 Secs만 쓴다(docs/folder-directions.md):\n" + string.Join("\n", wrong));
        }

        [Theory]
        [InlineData("using NexaSimulator.Runtime;", true)]
        [InlineData("var link = new Runtime.SecsLink();", true)]
        [InlineData("using NexaSimulator.Secs;", false)]
        [InlineData("using System.Runtime.CompilerServices;", false)]
        public void The_check_finds_a_forbidden_use(string line, bool forbidden) => Assert.Equal(forbidden, IsForbidden(line));

        private static bool IsForbidden(string line) => Forbidden.IsMatch(line.Replace("System.Runtime.", string.Empty));
    }
}
