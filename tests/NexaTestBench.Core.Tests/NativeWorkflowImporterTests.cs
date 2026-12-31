using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class NativeWorkflowImporterTests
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
        private static NativeImportArtifact A(string name, string text) => new(name, text);
        private static NativeWorkflowImportRequest PlcOnly(string workflow = Plc, string map = Map) => new() { PlcWorkflow = A("reply.workflow", workflow), PlcMap = A("local-map.xml", map) };
        private static NativeWorkflowImportRequest SecsOnly(string scenario = Secs, string smd = Smd, NativeSecsOwner owner = NativeSecsOwner.TcHost, double? t3 = 3) => new()
        { SecsScenario = A("start.scenario.yaml", scenario), SecsSmd = A("local.smd", smd), SecsOwner = owner, SecsT3Seconds = t3 };
        private static NativeWorkflowImportRequest Both(NativeImportOrder order) => new() { PlcWorkflow = A("reply.workflow", Plc), PlcMap = A("local-map.xml", Map), SecsScenario = A("start.scenario.yaml", Secs), SecsSmd = A("local.smd", Smd), SecsOwner = NativeSecsOwner.TcHost, SecsT3Seconds = 3, Order = order };

        [Fact]
        public void Offline_native_importer_is_exposed_by_core() => Assert.NotNull(typeof(ProfileFile).Assembly.GetType("NexaTestBench.Core.NativeWorkflowImporter"));

        [Theory]
        [InlineData(NativeImportOrder.PlcThenSecs, "plc")]
        [InlineData(NativeImportOrder.SecsThenPlc, "tc")]
        public void Combined_draft_is_editable_preserves_explicit_order_ownership_wire_values_and_source_hashes(NativeImportOrder order, string firstLink)
        {
            var result = NativeWorkflowImporter.Import(Both(order));
            Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Code + " " + d.Message)));
            Assert.True(result.RequiresReview);
            Assert.NotNull(ProfileDraft.Read(result.DraftJson!));
            Profile profile = Assert.IsType<Profile>(ProfileFile.Read(result.DraftJson!).Profile);
            Assert.Equal("client", Assert.Single(Assert.Single(profile.Modes).Target));
            Assert.Equal(2, profile.Links.Count);
            Assert.Equal("M100", profile.Signals["REQ.START"]);
            Assert.Equal("B1A1", profile.Signals["STATUS.READY"]);
            Assert.Equal(4, profile.Scenarios.Single().Steps.Count);
            JsonNode draft = JsonNode.Parse(result.DraftJson!)!;
            var steps = draft["scenarios"]![0]!["steps"]!.AsArray();
            Assert.Equal(firstLink == "plc" ? "client" : "tc", (string?)steps[0]!["from"]);
            var trigger = Assert.Single(steps, s => (string?)s!["sig"] == "REQ.START");
            var ready = Assert.Single(steps, s => (string?)s!["sig"] == "STATUS.READY");
            Assert.Equal("client", (string?)trigger!["from"]);
            Assert.Equal("plc", (string?)ready!["from"]);
            var command = Assert.Single(steps, s => (string?)s!["msg"] == "S2F41");
            var ack = Assert.Single(steps, s => (string?)s!["msg"] == "S2F42");
            Assert.Equal("tc", (string?)command!["from"]);
            Assert.Equal("START", (string?)command["items"]![0]![1]);
            Assert.Equal("client", (string?)ack!["from"]);
            Assert.Equal("0", (string?)ack["items"]![0]![1]);
            Assert.True((bool)ack["reply"]!);
            Assert.Equal(4, result.Sources.Count);
            string hash = Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(Plc))).ToLowerInvariant();
            Assert.Equal(hash, result.Sources.Single(s => s.Kind == "plc-workflow").Sha256);
            Assert.Equal(hash, result.Steps.Single(s => s.Location == "node:ready").SourceSha256);
            Assert.Contains(hash, (string?)ready["src"]);
            Assert.Contains(result.Sources.Single(x => x.Kind == "plc-map").Sha256, (string?)ready["src"]);
            Assert.Contains(result.Diagnostics, d => d.Code == "PLC.TRIGGER_EDGE_REVIEW");
            Assert.Contains(result.Diagnostics, d => d.Code == "IMPORT.ORDER_REVIEW");
        }

        [Fact]
        public void Native_client_equipment_receive_answer_preserves_peer_ownership()
        {
            string yaml = @"name: Synthetic client
start: received
steps:
  - receive: S2F41_Start
    answer: S2F42_Ack
    values: true";
            var result = NativeWorkflowImporter.Import(SecsOnly(yaml, owner: NativeSecsOwner.ClientEquipment));
            Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Code + " " + d.Message)));
            Assert.Equal(new[] { "tc", "client" }, result.Steps.Select(s => s.Owner));
            Assert.Contains(result.Diagnostics, d => d.Code == "SECS.TRIGGER_REVIEW");
        }

        [Fact]
        public void Native_receive_shape_only_numeric_reply_is_captured_not_forced_to_exemplar()
        {
            var result = NativeWorkflowImporter.Import(SecsOnly(Secs.Replace("values: true", "values: false", StringComparison.Ordinal)));
            Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Code + " " + d.Message)));
            var doc = JsonNode.Parse(result.DraftJson!)!;
            Assert.Equal("HCACK", (string?)doc["messages"]!["S2F42"]!["vary"]![0]);
            Assert.Equal("HCACK", (string?)doc["messages"]!["S2F42"]!["renew"]![0]);
        }

        [Theory]
        [InlineData("missing", "PLC.MAP_REF")]
        [InlineData("D", "PLC.MAP_BIT_UNSUPPORTED")]
        public void Missing_or_word_map_reference_is_not_silently_converted(string variant, string expected)
        {
            string map = variant == "D" ? Map.Replace("DeviceCode=\"B\"", "DeviceCode=\"D\"", StringComparison.Ordinal) : Map.Replace("Name=\"READY\"", "Name=\"OTHER\"", StringComparison.Ordinal);
            Reject(NativeWorkflowImporter.Import(PlcOnly(map: map)), expected);
        }

        [Theory]
        [InlineData("startup", "PLC.TRIGGER_UNSUPPORTED")]
        [InlineData("multiple", "PLC.WRITE_ATOMIC_OR_VALUE")]
        [InlineData("flow.call", "PLC.NODE_UNSUPPORTED")]
        public void Unsupported_plc_behavior_has_explicit_error_without_partial_draft(string variant, string expected)
        {
            string json = variant switch { "startup" => Plc.Replace("\"on\":\"write\"", "\"on\":\"startup\""), "multiple" => Plc.Replace("STATUS.READY = 1", "STATUS.READY = 1; REQ.START = 0"), _ => Plc.Replace("plc.write", variant) };
            Reject(NativeWorkflowImporter.Import(PlcOnly(json)), expected);
        }

        [Theory]
        [InlineData("missing", "SECS.SMD_REF")]
        [InlineData("unknown-item", "SECS.SMD_ITEM")]
        [InlineData("dynamic", "SECS.SMD_ITEM")]
        [InlineData("repeat", "SECS.ADVANCED_STEP")]
        [InlineData("direction", "SECS.DIRECTION")]
        [InlineData("no-t3", "SECS.T3_REQUIRED")]
        public void Unsupported_secs_reference_behavior_or_config_fails_closed(string variant, string expected)
        {
            var request = variant switch
            {
                "missing" => SecsOnly(Secs.Replace("S2F41_Start", "S9F99_Unknown")),
                "unknown-item" => SecsOnly(Secs.Replace("RCMD: START", "UNKNOWN: START")),
                "dynamic" => SecsOnly(Secs.Replace("RCMD: START", "RCMD: '{received:foo}'")),
                "repeat" => SecsOnly("name: Repeat\nstart: manual\nsteps:\n  - repeat: 2\n    steps: []"),
                "direction" => SecsOnly(owner: NativeSecsOwner.ClientEquipment),
                _ => SecsOnly(t3: null),
            };
            Reject(NativeWorkflowImporter.Import(request), expected);
        }

        [Fact]
        public void Order_role_address_and_protocol_require_explicit_compatible_config()
        {
            Reject(NativeWorkflowImporter.Import(Both(NativeImportOrder.Unspecified)), "IMPORT.ORDER");
            Reject(NativeWorkflowImporter.Import(new() { PlcWorkflow = A("x.workflow", Plc), PlcMap = A("x.xml", Map), PlcAddress = "localhost:5000", PlcProtocol = "modbus" }), "IMPORT.ADDRESS", "IMPORT.PLC_PROTOCOL");
            Reject(NativeWorkflowImporter.Import(new() { SecsScenario = A("a.scenario.yaml", Secs), SecsSmd = A("a.smd", Smd), SecsProtocol = "tcp" }), "IMPORT.SECS_ROLE", "IMPORT.SECS_PROTOCOL");
        }

        [Fact]
        public void Explicit_source_pair_and_local_security_reject_file_paths_dtd_and_yaml_aliases()
        {
            Reject(NativeWorkflowImporter.Import(new() { PlcWorkflow = A("x.workflow", Plc) }), "IMPORT.PLC_PAIR");
            Reject(NativeWorkflowImporter.Import(new() { PlcWorkflow = A("C:/user/x.workflow", Plc), PlcMap = A("x.xml", Map) }), "IMPORT.ARTIFACT");
            Reject(NativeWorkflowImporter.Import(PlcOnly(map: "<!DOCTYPE PLCDriver SYSTEM 'http://127.0.0.1:1/a'><PLCDriver/>")), "PLC.MAP_XML");
            Reject(NativeWorkflowImporter.Import(SecsOnly("name: &x Test\nstart: manual\nsteps:\n  - send: *x")), "SECS.YAML_FORMAT");
        }

        [Fact]
        public void Actual_public_plc_and_secs_sample_files_are_read_and_advanced_semantics_diagnosed()
        {
            string Sample(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "NativeSamples", file));
            var plc = NativeWorkflowImporter.Import(new() { PlcWorkflow = A("lot-start-reply.workflow", Sample("lot-start-reply.workflow")), PlcMap = A("EQ01_PLC_MAP.xml", Sample("EQ01_PLC_MAP.xml")) });
            Reject(plc, "PLC.NODE_UNSUPPORTED", "PLC.BRANCH");
            var secs = NativeWorkflowImporter.Import(new() { SecsScenario = A("lot.scenario.yaml", Sample("lot.scenario.yaml")), SecsSmd = A("example.smd", Sample("example.smd")), SecsOwner = NativeSecsOwner.ClientEquipment, SecsT3Seconds = 45 });
            Reject(secs, "SECS.ADVANCED_STEP");
            var alive = NativeWorkflowImporter.Import(new() { SecsScenario = A("alive.scenario.yaml", Sample("alive.scenario.yaml")), SecsSmd = A("example.smd", Sample("example.smd")), SecsOwner = NativeSecsOwner.ClientEquipment, SecsT3Seconds = 45 });
            Reject(alive, "SECS.TRIGGER_UNSUPPORTED");
            Assert.Equal(2, plc.Sources.Count); Assert.Equal(2, secs.Sources.Count);
        }

        [Fact]
        public void Actual_public_map_and_smd_can_be_imported_for_a_representable_manual_subset()
        {
            string Sample(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "NativeSamples", file));
            string manualPlc = @"{""version"":""2.0"",""metadata"":{""id"":""manual-ready"",""extensions"":{""nexa.plcemu"":{""trigger"":{""on"":""write"",""source"":""client"",""tag"":""EQ_SIGNAL"",""item"":""BUSY"",""op"":""eq"",""value"":""1""}}}},
 ""graph"":{""nodes"":[{""id"":""ready"",""typeId"":""plc.write"",""properties"":{""tag"":""EQ_SIGNAL"",""item"":""READY"",""value"":""1""},""ports"":[{""id"":""in"",""direction"":""input""},{""id"":""out"",""direction"":""output""}]}],""edges"":[]}}";
            var plc = NativeWorkflowImporter.Import(PlcOnly(manualPlc, Sample("EQ01_PLC_MAP.xml")));
            Assert.True(plc.IsSuccess, string.Join("; ", plc.Diagnostics.Select(d => d.Code + " " + d.Message)));
            Assert.Equal("B1A0", ProfileFile.Read(plc.DraftJson!).Profile!.Signals["EQ_SIGNAL.READY"]);
            string nativeTyped = Plc.Replace("\"tag\":\"REQ\"","\"tag\":\"LOT_START_REQ\"").Replace("\"item\":\"START\"","\"item\":\"LOT_ID\"").Replace("\"value\":\"1\"","\"value\":\"LOT001\"").Replace("STATUS.READY = 1","EQ_STATUS.RUN = 1");
            var publicTyped=NativeWorkflowImporter.Import(PlcOnly(nativeTyped,Sample("EQ01_PLC_MAP.xml")));
            Assert.True(publicTyped.IsSuccess,string.Join(";",publicTyped.Diagnostics.Select(d=>d.Code+" "+d.Message)));
            var typedProfile=ProfileFile.Read(publicTyped.DraftJson!).Profile!;
            Assert.Equal("D2001",typedProfile.PlcItems["LOT_START_REQ.LOT_ID"].Address);
            Assert.Equal("A",typedProfile.PlcItems["LOT_START_REQ.LOT_ID"].RepresentationName);
            Assert.Equal("W1000.1",typedProfile.PlcItems["EQ_STATUS.RUN"].Address);
            Assert.Equal("LOT001",typedProfile.Scenarios[0].Steps[0].PlcValue);
            string manualSecs = @"name: Public SMD subset
start: manual
steps:
  - send: S6F11_LotStarted
    reply: S6F12_EventReportAck
    values: true";
            var secs = NativeWorkflowImporter.Import(SecsOnly(manualSecs, Sample("example.smd"), NativeSecsOwner.ClientEquipment));
            Assert.True(secs.IsSuccess, string.Join("; ", secs.Diagnostics.Select(d => d.Code + " " + d.Message)));
            Assert.Equal(new[] { "client", "tc" }, secs.Steps.Select(s => s.Owner));
            Assert.Contains(resultFields(secs), x => x == "LOT001");
            static IEnumerable<string?> resultFields(NativeWorkflowImportResult r) => JsonNode.Parse(r.DraftJson!)!["scenarios"]![0]!["steps"]![0]!["items"]!.AsArray().Select(x => (string?)x![1]);
        }

        [Fact]
        public void Malformed_native_known_properties_cannot_be_silently_defaulted()
        {
            Reject(NativeWorkflowImporter.Import(SecsOnly(Secs.Replace("start: manual", "start: [manual]"))), "SECS.YAML_FORMAT");
            Reject(NativeWorkflowImporter.Import(SecsOnly(Secs.Replace("send: S2F41_Start", "send: [S2F41_Start]"))), "SECS.STEP");
            Reject(NativeWorkflowImporter.Import(PlcOnly(Plc.Replace("\"source\":\"client\"", "\"source\":true"))), "PLC.TRIGGER_UNSUPPORTED");
            Reject(NativeWorkflowImporter.Import(PlcOnly(map: Map.Replace("Representation=\"BIT\"", "Representation=\"BIT\" Endian=\"reverse\""))), "PLC.MAP_PROPERTY");
        }
        [Fact]
        public void Typed_native_workflow_preserves_exact_ASCII_word_and_word_bit_values()
        {
            string map = Map.Replace("</BlockMap>", @"<Block Name=""LOT"" DeviceCode=""D"" HeadDevice=""018608"" Points=""10""><Item Name=""ID"" Offset=""0"" Points=""10"" Representation=""A""/></Block><Block Name=""WORD"" DeviceCode=""W"" HeadDevice=""1000"" Points=""1""><Item Name=""FLAG"" Offset=""0:1"" Points=""0:1"" Representation=""BIT""/></Block></BlockMap>");
            string flow = Plc.Replace("STATUS.READY = 1", "LOT.ID = LOT-001");
            var result=NativeWorkflowImporter.Import(PlcOnly(flow,map));
            Assert.True(result.IsSuccess,string.Join(";",result.Diagnostics.Select(d=>d.Code+" "+d.Message)));
            var profile=ProfileFile.Read(result.DraftJson!).Profile!;
            Assert.Equal("D18608",profile.PlcItems["LOT.ID"].Address);
            Assert.Equal("A",profile.PlcItems["LOT.ID"].RepresentationName);
            Assert.Equal(10,profile.PlcItems["LOT.ID"].Points);
            Assert.Equal("LOT-001",profile.Scenarios[0].Steps[1].PlcValue);
            var flag=NativeWorkflowImporter.Import(PlcOnly(Plc.Replace("STATUS.READY = 1","WORD.FLAG = 1"),map));
            Assert.True(flag.IsSuccess,string.Join(";",flag.Diagnostics.Select(d=>d.Code+" "+d.Message)));
            Assert.Equal("W1000.1",ProfileFile.Read(flag.DraftJson!).Profile!.PlcItems["WORD.FLAG"].Address);
            Reject(NativeWorkflowImporter.Import(PlcOnly(flow,map.Replace("Representation=\"A\"","Representation=\"A\" Multiplier=\"invalid\""))),"PLC.MAP_TYPED_UNSUPPORTED");
            Reject(NativeWorkflowImporter.Import(PlcOnly(flow.Replace("LOT-001","ABCDEFGHIJKLMNOPQRSTU"),map)),"PLC.TYPED_VALUE");
        }

        [Fact]
        public void Explicit_interleave_is_complete_and_preserves_native_order_and_SECS_transaction_pair()
        {
            string[] order={"plc-workflow:metadata.extensions.nexa.plcemu.trigger","secs-scenario:steps[0].primary","secs-scenario:steps[0].secondary","plc-workflow:node:ready"};
            NativeWorkflowImportRequest Request(string[] steps, NativeImportOrder mode=NativeImportOrder.Unspecified)=>new()
            {
                PlcWorkflow=A("reply.workflow",Plc),PlcMap=A("local-map.xml",Map),
                SecsScenario=A("start.scenario.yaml",Secs),SecsSmd=A("local.smd",Smd),
                SecsOwner=NativeSecsOwner.TcHost,SecsT3Seconds=3,Order=mode,
                ExplicitStepOrder=steps
            };
            var result=NativeWorkflowImporter.Import(Request(order));
            Assert.True(result.IsSuccess,string.Join(";",result.Diagnostics.Select(d=>d.Code+" "+d.Message)));
            Assert.Equal(new[]{"metadata.extensions.nexa.plcemu.trigger","steps[0].primary","steps[0].secondary","node:ready"},result.Steps.Select(x=>x.Location));
            Assert.Equal(new[]{0,1,2,3},result.Steps.Select(x=>x.StepIndex));
            Reject(NativeWorkflowImporter.Import(Request(order,NativeImportOrder.PlcThenSecs)),"IMPORT.ORDER");
            var incomplete=NativeWorkflowImporter.Import(Request(order.Take(3).ToArray()));
            Reject(incomplete,"IMPORT.EXPLICIT_ORDER");
            Assert.Equal(new[]{order[0],order[3],order[1],order[2]},incomplete.RequiredStepOrder);
            Reject(NativeWorkflowImporter.Import(Request(new[]{order[3],order[1],order[2],order[0]})),"IMPORT.EXPLICIT_ORDER");
            Reject(NativeWorkflowImporter.Import(Request(new[]{order[0],order[1],order[3],order[2]})),"IMPORT.EXPLICIT_ORDER");
            Reject(NativeWorkflowImporter.Import(Request(new[]{order[0],order[1],order[1],order[3]})),"IMPORT.EXPLICIT_ORDER");
        }


        [Fact]
        public void Explicit_interleave_preserves_repeated_same_primary_after_occurrence_correlation()
        {
            string repeated=Secs+"\n  - send: S2F41_Start\n    reply: S2F42_Ack\n    values: true\n    set: { RCMD: NEXT }";
            NativeWorkflowImportRequest Request(NativeImportOrder mode, string[]? ordered)=>new()
            {
                PlcWorkflow=A("reply.workflow",Plc),PlcMap=A("local-map.xml",Map),
                SecsScenario=A("repeated.yaml",repeated),SecsSmd=A("local.smd",Smd),
                SecsOwner=NativeSecsOwner.TcHost,SecsT3Seconds=3,Order=mode,ExplicitStepOrder=ordered
            };
            Assert.True(NativeWorkflowImporter.Import(Request(NativeImportOrder.PlcThenSecs,null)).IsSuccess);
            var result=NativeWorkflowImporter.Import(Request(NativeImportOrder.Unspecified,new[]{
                "plc-workflow:metadata.extensions.nexa.plcemu.trigger","secs-scenario:steps[0].primary","secs-scenario:steps[0].secondary",
                "plc-workflow:node:ready","secs-scenario:steps[1].primary","secs-scenario:steps[1].secondary"}));
            Assert.True(result.IsSuccess,string.Join(";",result.Diagnostics.Select(d=>d.Code+" "+d.Message)));
            Assert.Equal(6,result.Steps.Count);
        }

        [Fact]
        public void Finite_native_repeat_expands_only_explicit_literal_pairs_with_unique_origins()
        {
            string yaml="name: Repeated\nstart: manual\nsteps:\n  - repeat: 2\n    steps:\n      - send: S2F41_Start\n        reply: S2F42_Ack\n        values: true\n        set: { RCMD: START }";
            var result=NativeWorkflowImporter.Import(SecsOnly(yaml));
            Assert.True(result.IsSuccess,string.Join(";",result.Diagnostics.Select(d=>d.Code+" "+d.Message)));
            Assert.Equal(new[]{"steps[0].repeat[0].steps[0].primary","steps[0].repeat[0].steps[0].secondary","steps[0].repeat[1].steps[0].primary","steps[0].repeat[1].steps[0].secondary"},result.Steps.Select(x=>x.Location));
            Assert.All(result.Steps,step=>Assert.Equal(result.Sources.Single(s=>s.Kind=="secs-scenario").Sha256,step.SourceSha256));
            Assert.Contains(result.Diagnostics,d=>d.Code=="SECS.FINITE_REPEAT_REVIEW");
            var doc=JsonNode.Parse(result.DraftJson!)!;
            Assert.Equal(new[]{"S2F41","S2F42","S2F41","S2F42"},doc["scenarios"]![0]!["steps"]!.AsArray().Select(x=>(string?)x!["msg"]));
        }

        [Theory]
        [InlineData("0","send: S2F41_Start\n        reply: S2F42_Ack\n        values: true","SECS.ADVANCED_STEP")]
        [InlineData("9","send: S2F41_Start\n        reply: S2F42_Ack\n        values: true","SECS.ADVANCED_STEP")]
        [InlineData("2","repeat: 2\n        steps: []","SECS.ADVANCED_STEP")]
        [InlineData("2","delay: 10ms","SECS.ADVANCED_STEP")]
        [InlineData("2","send: S2F41_Start\n        values: true","SECS.ADVANCED_STEP")]
        [InlineData("2","send: S2F41_Start\n        reply: S2F42_Ack\n        values: false","SECS.ADVANCED_STEP")]
        [InlineData("2","send: S2F41_Start\n        reply: S2F42_Ack\n        values: true\n        set: { RCMD: '{n}' }","SECS.SMD_ITEM")]
        public void Finite_repeat_rejects_infinite_nested_dynamic_or_nonexact_behavior(string count,string child,string diagnostic)
        {
            var yaml="name: Repeat\nstart: manual\nsteps:\n  - repeat: "+count+"\n    steps:\n      - "+child;
            Reject(NativeWorkflowImporter.Import(SecsOnly(yaml)),diagnostic);
        }

        [Fact]
        public void Expansion_budget_is_global_with_no_partial_import()
        {
            string child="      - send: S2F41_Start\n        reply: S2F42_Ack\n        values: true\n";
            string yaml="name: Budget\nstart: manual\nsteps:\n  - repeat: 8\n    steps:\n"+string.Concat(Enumerable.Repeat(child,9));
            Reject(NativeWorkflowImporter.Import(SecsOnly(yaml)),"IMPORT.STEP_LIMIT");
        }

        private static void Reject(NativeWorkflowImportResult result, params string[] codes)
        {
            Assert.False(result.IsSuccess); Assert.Null(result.DraftJson); Assert.Empty(result.Steps);
            foreach (string code in codes) Assert.Contains(result.Diagnostics, d => d.Severity == NativeImportSeverity.Error && d.Code == code);
        }
    }
}
