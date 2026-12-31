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
    public sealed class NativeImportAdapterTests
    {
        private const string Plc = @"{""version"":""2.0"",""metadata"":{""id"":""reply"",""name"":""Synthetic reply"",""extensions"":{""nexa.plcemu"":{""trigger"":{""on"":""write"",""source"":""client"",""tag"":""REQ"",""item"":""START"",""op"":""eq"",""value"":""1""}}}},
 ""graph"":{""nodes"":[{""id"":""ready"",""typeId"":""plc.write"",""joinPolicy"":""all"",""properties"":{""writes"":""STATUS.READY = 1""},""ports"":[{""id"":""in"",""direction"":""input""},{""id"":""out"",""direction"":""output""}]}],""edges"":[]}}";
        private const string Map = @"<PLCDriver><ItemGroupCollection><ItemGroup Name=""FLAGS""><Item Name=""READY"" Offset=""1"" Points=""1"" Representation=""BIT""/></ItemGroup></ItemGroupCollection><BlockMap>
<Block Name=""REQ"" DeviceCode=""M"" HeadDevice=""100"" Points=""2""><Item Name=""START"" Offset=""0"" Points=""1"" Representation=""BIT""/></Block>
<Block Name=""STATUS"" DeviceCode=""B"" HeadDevice=""1A0"" Points=""16""><ItemGroup Name=""FLAGS""/></Block></BlockMap></PLCDriver>";
        private const string Secs = @"name: Synthetic TC
start: manual
steps:
  - send: S2F41_Start
    reply: S2F42_Ack
    values: true
    set: { RCMD: START }";
        private const string Smd = @"<SECSMessage>
<S2F41_Start><Header><MessageName>S2F41_Start</MessageName><Stream>2</Stream><Function>41</Function><Direction>H-&gt;E</Direction><Wait>True</Wait></Header><DataItem><L ItemName="""" Count=""2"" Fixed=""True""><A ItemName=""RCMD"" Count=""10"" Fixed=""False"">DEMO_START</A><L ItemName="""" Count=""0"" Fixed=""True""/></L></DataItem></S2F41_Start>
<S2F42_Ack><Header><MessageName>S2F42_Ack</MessageName><Stream>2</Stream><Function>42</Function><Direction>H&lt;-E</Direction><Wait>False</Wait></Header><DataItem><L ItemName="""" Count=""2"" Fixed=""True""><B ItemName=""HCACK"" Count=""1"" Fixed=""True"">0x00</B><L ItemName="""" Count=""0"" Fixed=""True""/></L></DataItem></S2F42_Ack>
</SECSMessage>";

        [Fact]
        public void Explicit_source_files_convert_to_real_editable_combined_profile()
        {
            string folder = Path.Combine(Path.GetTempPath(), "tb-adapter-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string Write(string name, string value)
            {
                string path = Path.Combine(folder, name);
                File.WriteAllText(path, value);
                return path;
            }
            var selection = new NativeImportSelection(Write("reply.workflow", Plc), Write("local-map.xml", Map),
                Write("start.scenario.yaml", Secs), Write("local.smd", Smd), 1, 1, "3",
                "127.0.0.1:57930", "127.0.0.1:57931");
            var result = NativeImportAdapter.Convert(selection);
            Assert.NotNull(result.DraftJson);
            Assert.True(result.RequiresReview);
            Assert.Contains("IMPORT.ORDER_REVIEW", result.Diagnostic);
            var profile = Assert.IsType<Profile>(ProfileFile.Read(result.DraftJson!).Profile);
            Assert.Equal(2, profile.Links.Count);
            Assert.Equal(4, profile.Scenarios.Single().Steps.Count);
            var interleaved = NativeImportAdapter.Convert(selection with { Order=3, ExplicitStepOrderText="plc-workflow:metadata.extensions.nexa.plcemu.trigger\nsecs-scenario:steps[0].primary\nsecs-scenario:steps[0].secondary\nplc-workflow:node:ready" });
            Assert.NotNull(interleaved.DraftJson);
            Assert.Equal("S2F41",ProfileFile.Read(interleaved.DraftJson!).Profile!.Scenarios[0].Steps[1].Message);
            Assert.Null(NativeImportAdapter.Convert(selection with { Order=3, ExplicitStepOrderText="plc-workflow:node:ready" }).DraftJson);
            Assert.Null(NativeImportAdapter.Convert(selection with { Order = 0 }).DraftJson);
            Assert.Null(NativeImportAdapter.Convert(selection with { SecsT3 = "NaN" }).DraftJson);
            Assert.Null(NativeImportAdapter.Convert(selection with { PlcAddress = "192.0.2.1:57930" }).DraftJson);
            Assert.Null(NativeImportAdapter.Convert(selection with { PlcWorkflow = "relative.workflow" }).DraftJson);
            Assert.Null(NativeImportAdapter.Convert(selection with { PlcWorkflow = selection.PlcMap }).DraftJson);
        }
    }
}
