using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class BoundedFlowSaveTests
    {
        [Fact]
        public void Saves_new_validated_draft_only_refuses_overwrite_and_changed_source()
        {
            const string source = @"{""schema"":""nexa-scenario/0.1"",""id"":""source"",""name"":""Source"",""participants"":[{""id"":""client"",""name"":""client""}],
""modes"":[{""id"":""yes"",""name"":""Yes"",""target"":[""client""],""hide"":[],""caution"":false}],
""links"":[],""scenarios"":[{""id"":""case"",""name"":""Case"",""steps"":[
{""t"":0,""at"":""client"",""label"":""Observe"",""text"":""Observe synthetic result"",""ask"":""Does it match?""}]}]}";
            var accepted = ScenarioFlowDraftCompiler.Compile(new(source, "yes", "case", new ScenarioRepeatBlock[] { new(0, 1, 3) }, Array.Empty<ScenarioModeBranchBlock>()));
            Assert.True(accepted.IsSuccess, string.Join("\n", accepted.Diagnostics));
            string folder = Path.Combine(Path.GetTempPath(), "nexa-flow-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string original = Path.Combine(folder, "original.json");
            string target = Path.Combine(folder, "new.json");
            string bundle = Path.Combine(folder, "bundled");
            File.WriteAllText(original, source);
            Assert.NotNull(BoundedFlowSave.Save(accepted, original, original, bundle));
            Assert.Equal(source, File.ReadAllText(original));
            Assert.Null(BoundedFlowSave.Save(accepted, original, target, bundle));
            var generated = ProfileFile.Open(target).Profile!;
            Assert.True(generated.FlowLocalOnly);
            Assert.Equal(accepted.SourceRevision, generated.FlowSourceRevision);
            Assert.NotNull(BoundedFlowSave.Save(accepted, original, target, bundle));
            File.AppendAllText(original, " ");
            Assert.NotNull(BoundedFlowSave.Save(accepted, original, Path.Combine(folder, "stale.json"), bundle));
            Assert.False(File.Exists(Path.Combine(folder, "stale.json")));
        }
    }
}
