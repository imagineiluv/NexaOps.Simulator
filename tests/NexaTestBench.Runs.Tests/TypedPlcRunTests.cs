using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    public sealed class TypedPlcRunTests
    {
        private readonly Xunit.Abstractions.ITestOutputHelper _output;
        public TypedPlcRunTests(Xunit.Abstractions.ITestOutputHelper output)=>_output=output;
        [Fact]
        public void Imported_HCM_golden_sequence_preserves_typed_PLC_then_correlated_SECS_then_PLC_done()
        {
            const string map=@"<PLCDriver><BlockMap>
<Block Name=""LOT_START_REQ"" DeviceCode=""D"" HeadDevice=""2000"" Points=""12""><Item Name=""LOT_ID"" Offset=""1"" Points=""10"" Representation=""A""/></Block>
<Block Name=""EQ_SIGNAL"" DeviceCode=""B"" HeadDevice=""1A0"" Points=""16""><Item Name=""READY"" Offset=""0"" Points=""1"" Representation=""BIT""/></Block>
<Block Name=""LOT_START_REPLY"" DeviceCode=""D"" HeadDevice=""2100"" Points=""2""><Item Name=""RESULT"" Offset=""1"" Points=""1"" Representation=""I""/></Block></BlockMap></PLCDriver>";
            const string plc=@"{""version"":""2.0"",""metadata"":{""extensions"":{""nexa.plcemu"":{""trigger"":{""on"":""write"",""source"":""client"",""tag"":""LOT_START_REQ"",""item"":""LOT_ID"",""op"":""eq"",""value"":""LOT001""}}}},
""graph"":{""nodes"":[
{""id"":""ready"",""typeId"":""plc.write"",""properties"":{""writes"":""EQ_SIGNAL.READY = 1""},""ports"":[{""id"":""in"",""direction"":""input""},{""id"":""out"",""direction"":""output""}]},
{""id"":""done"",""typeId"":""plc.write"",""properties"":{""tag"":""LOT_START_REPLY"",""item"":""RESULT"",""value"":""7""},""ports"":[{""id"":""in"",""direction"":""input""},{""id"":""out"",""direction"":""output""}]}
],""edges"":[{""id"":""r-d"",""from"":{""nodeId"":""ready"",""portId"":""out""},""to"":{""nodeId"":""done"",""portId"":""in""}}]}}";
            const string secs=@"name: HCM golden
start: manual
steps:
  - send: S6F11_LotStarted
    reply: S6F12_EventAck
    values: true";
            const string smd=@"<SECSMessage>
<S6F11_LotStarted><Header><MessageName>S6F11_LotStarted</MessageName><Stream>6</Stream><Function>11</Function><Direction>H&lt;-E</Direction><Wait>True</Wait></Header><DataItem><L ItemName="""" Count=""1"" Fixed=""True""><A ItemName=""LOT_ID"" Count=""20"" Fixed=""False"">LOT001</A></L></DataItem></S6F11_LotStarted>
<S6F12_EventAck><Header><MessageName>S6F12_EventAck</MessageName><Stream>6</Stream><Function>12</Function><Direction>H-&gt;E</Direction><Wait>False</Wait></Header><DataItem><B ItemName=""ACKC6"" Count=""1"" Fixed=""True"">0x00</B></DataItem></S6F12_EventAck></SECSMessage>";
            string[] order={"plc-workflow:metadata.extensions.nexa.plcemu.trigger","plc-workflow:node:ready","secs-scenario:steps[0].primary","secs-scenario:steps[0].secondary","plc-workflow:node:done"};
            var imported=NativeWorkflowImporter.Import(new NativeWorkflowImportRequest
            {
                PlcWorkflow=new("golden.workflow",plc),PlcMap=new("golden-map.xml",map),SecsScenario=new("golden.yaml",secs),SecsSmd=new("golden.smd",smd),
                SecsOwner=NativeSecsOwner.ClientEquipment,SecsT3Seconds=3,ExplicitStepOrder=order
            });
            Assert.True(imported.IsSuccess,string.Join("\n",imported.Diagnostics.Select(x=>x.Code+" "+x.Message)));
            Assert.Equal(new[]{"metadata.extensions.nexa.plcemu.trigger","node:ready","steps[0].primary","steps[0].secondary","node:done"},imported.Steps.Select(x=>x.Location));
            var json=System.Text.Json.Nodes.JsonNode.Parse(imported.DraftJson!)!;
            json["modes"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject{["id"]="surrogates",["name"]="Synthetic PLC and TC target",["target"]=new System.Text.Json.Nodes.JsonArray("plc","tc"),["hide"]=new System.Text.Json.Nodes.JsonArray(),["caution"]=false});
            // The importer targets only HCM. The test-only reverse mode receives the final word, so give that synthetic peer an explicit deadline.
            json["scenarios"]![0]!["steps"]![4]!["limit"] = "5초";
            var read=ProfileFile.Read(json.ToJsonString());
            Assert.True(read.Profile is not null,string.Join("\n",read.Problems));
            var profile=read.Profile!;
            Assert.Equal("D2001",profile.PlcItems["LOT_START_REQ.LOT_ID"].Address);
            Assert.Equal("B1A0",profile.Signals["EQ_SIGNAL.READY"]);
            Assert.Equal("D2101",profile.PlcItems["LOT_START_REPLY.RESULT"].Address);
            var pump=new Pump();
            var ports=profile.Links.ToDictionary(x=>x.Id,_=>MirrorTests.FreePort());
            var fixture=TestBcl.TempFolder("native-golden-");
            var hcm=Desk();var peers=Desk();
            var hcmWire=Path.Combine(fixture.FullName,"hcm.jsonl");
            var peerWire=Path.Combine(fixture.FullName,"peers.jsonl");
            try
            {
                RunRecord[] records=pump.Run(async ()=>{
                    var first=Run(peers,"client",peerWire);var second=Run(hcm,"surrogates",hcmWire);
                    try{return await Task.WhenAll(first,second);}
                    finally{await Task.WhenAll(hcm.DisposeAsync().AsTask(),peers.DisposeAsync().AsTask());}
                });
                Assert.All(records,record=>{
                    Assert.True(record.Verdict==RunVerdict.Pass,string.Join("\n",record.Steps.Select(x=>$"{x.Index} {x.Result} {x.Why}")));
                    Assert.Equal("LOT001",Assert.Single(record.Of(0)!.Checks).Actual);
                    Assert.Equal("7",Assert.Single(record.Of(4)!.Checks).Actual);
                    Assert.Equal(ValueState.Same,Assert.Single(record.Of(0)!.Checks).State);
                    Assert.Equal(ValueState.Same,Assert.Single(record.Of(4)!.Checks).State);
                    Assert.Equal(new[]{0,1,2,3,4},record.Steps.Select(x=>x.Index));
                });
                uint? receivedPrimary=null, receivedSecondary=null;
                foreach(var path in new[]{hcmWire,peerWire})
                {
                    var rows=File.ReadAllLines(path).Select(line=>System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(line)).ToArray();
                    var primary=Assert.Single(rows,r=>r.TryGetProperty("code",out var code)&&code.GetString()=="S6F11");
                    var secondary=Assert.Single(rows,r=>r.TryGetProperty("code",out var code)&&code.GetString()=="S6F12");
                    Assert.True(primary.GetProperty("wait").GetBoolean());
                    Assert.False(secondary.GetProperty("wait").GetBoolean());
                    // TX log is a local attempt before HSMS allocates SystemBytes; use actual RX on each independent peer.
                    if(!primary.GetProperty("sent").GetBoolean())receivedPrimary=primary.GetProperty("number").GetUInt32();
                    if(!secondary.GetProperty("sent").GetBoolean())receivedSecondary=secondary.GetProperty("number").GetUInt32();
                    Assert.NotEqual(primary.GetProperty("sent").GetBoolean(),secondary.GetProperty("sent").GetBoolean());
                    Assert.Contains("LOT001",primary.GetProperty("body").GetString());
                    int readyIndex=Array.FindIndex(rows,r=>r.TryGetProperty("signal",out var signal)&&signal.GetString()=="EQ_SIGNAL.READY"&&r.GetProperty("on").GetBoolean());
                    Assert.True(readyIndex>=0 && readyIndex<Array.IndexOf(rows,primary),"PLC ready must precede the SECS primary on both peers.");
                    Assert.True(Array.IndexOf(rows,primary)<Array.IndexOf(rows,secondary));
                }
                Assert.NotNull(receivedPrimary);
                Assert.NotNull(receivedSecondary);
                Assert.Equal(receivedPrimary,receivedSecondary);
                Assert.NotEqual(0u,receivedPrimary.Value);
                _output.WriteLine("Actual RX S6F11 and S6F12 correlated SystemBytes: {0}; both typed peers PASS, D2001=LOT001 / D2101=7.",receivedPrimary.Value);
                foreach(var source in imported.Sources)_output.WriteLine("{0}: {1}",source.Kind,source.Sha256);
            }
            finally{fixture.Delete(true);}
            LinkDesk Desk()=>new(new LinkChanges(Path.Combine(fixture.FullName,$"{Guid.NewGuid():N}.json")),callback=>pump.Post(_=>callback(),null));
            async Task<RunRecord> Run(LinkDesk desk,string modeId,string path)
            {
                var mode=profile.Modes.Single(x=>x.Id==modeId);
                foreach(var link in desk.ItemsOf(profile,mode))link.Setup.Set(LinkSetup.PortField,ports[link.Setup.Link.Id].ToString());
                var run=new ScenarioRun(desk,new ScenarioPlan(profile,mode,profile.Scenarios[0])){IsConfirmed=true};
                using var wire=new WireRecord(path,desk,run);
                var record=await run.RunAsync();Assert.Null(wire.Problem);return record;
            }
        }


        [Fact]
        public void Both_roles_execute_typed_map_values_and_legacy_bits()
        {
            var read = ProfileFile.Read(@"
            {""schema"":""nexa-scenario/0.1"",""id"":""typed"",""name"":""Native MAP"",
             ""participants"":[{""id"":""hcm"",""name"":""HCM""},{""id"":""eq"",""name"":""EQ""}],
             ""modes"":[{""id"":""hcm"",""name"":""HCM"",""target"":[""hcm""],""hide"":[],""caution"":false},{""id"":""eq"",""name"":""EQ"",""target"":[""eq""],""hide"":[],""caution"":false}],
             ""links"":[{""id"":""plc"",""name"":""PLC"",""client"":""hcm"",""server"":""eq"",""kind"":""mc3e"",""signals"":true,""address"":""127.0.0.1:1""}],
             ""signals"":{""Ready"":""B1A0""},
             ""plcItems"":{""Lot"":{""address"":""D2001"",""representation"":""A"",""points"":10},
                         ""MainLot"":{""address"":""D1023"",""representation"":""A"",""points"":10},
                         ""Run"":{""address"":""W1000.F"",""representation"":""BIT"",""points"":3},
                         ""Array"":{""address"":""B1A2"",""representation"":""BIT"",""points"":3},
                         ""Count"":{""address"":""ZR102"",""representation"":""I"",""points"":2}},
             ""scenarios"":[{""id"":""P01"",""name"":""Typed transfer"",""fresh"":true,""steps"":[
                 {""t"":0.2,""from"":""hcm"",""to"":""eq"",""plcItem"":""Lot"",""plcValue"":""LOT-001"",""text"":""LOT"",""expect"":""Exact"",""limit"":""5초""},
                 {""t"":0.4,""from"":""eq"",""to"":""hcm"",""plcItem"":""Run"",""plcValue"":""101"",""text"":""RUN"",""expect"":""Exact"",""limit"":""5초""},
                 {""t"":0.6,""from"":""hcm"",""to"":""eq"",""plcItem"":""MainLot"",""plcValue"":""MAIN-002"",""text"":""MAIN"",""expect"":""Exact"",""limit"":""5초""},
                 {""t"":0.8,""from"":""eq"",""to"":""hcm"",""plcItem"":""Count"",""plcValue"":""65536"",""text"":""Count"",""expect"":""Exact"",""limit"":""5초""},
                 {""t"":0.9,""from"":""hcm"",""to"":""eq"",""plcItem"":""Array"",""plcValue"":""011"",""text"":""ARRAY"",""expect"":""Exact"",""limit"":""5초""},
                 {""t"":1.0,""from"":""hcm"",""to"":""eq"",""sig"":""Ready"",""on"":true,""text"":""Ready"",""expect"":""ON"",""limit"":""5초""},
                 {""t"":1.2,""from"":""hcm"",""to"":""eq"",""sig"":""Ready"",""on"":false,""text"":""Ready"",""expect"":""OFF"",""limit"":""5초""}]}]}
            ");
            Assert.True(read.Profile is not null, string.Join("\n",read.Problems));
            Profile profile = read.Profile!;
            int port = MirrorTests.FreePort();
            var pump = new Pump();
            var first = Desk(); var second = Desk();
            RunRecord[] results = pump.Run(async () =>
            {
                Task<RunRecord> eq = Run(second, "eq"), hcm = Run(first, "hcm");
                try { return await Task.WhenAll(eq,hcm); }
                finally { await Task.WhenAll(first.DisposeAsync().AsTask(),second.DisposeAsync().AsTask()); }
            });
            Assert.All(results, record => {
                Assert.True(record.Verdict == RunVerdict.Pass,
                    string.Join("\n",record.Steps.Select(step=>$"{step.Index} {step.Result} {step.Mark} {step.Why}")));
                foreach (var item in new[]{(0,"LOT-001"),(1,"101"),(2,"MAIN-002"),(3,"65536"),(4,"011")})
                {
                    var check=Assert.Single(record.Of(item.Item1)!.Checks);
                    Assert.Equal(item.Item2,check.Actual);Assert.Equal(ValueState.Same,check.State);
                }
                Assert.Empty(record.LeftOn);
            });

            LinkDesk Desk() => new(new LinkChanges(Path.Combine(Path.GetTempPath(), $"typed-{Guid.NewGuid():N}.json")), callback => pump.Post(_=>callback(),null));
            Task<RunRecord> Run(LinkDesk desk,string modeName)
            {
                TestMode mode = profile.Modes.Single(x=>x.Id==modeName);
                foreach(LinkItem link in desk.ItemsOf(profile,mode)) link.Setup.Set(LinkSetup.PortField,port.ToString());
                return new ScenarioRun(desk,new ScenarioPlan(profile,mode,profile.Scenarios[0])) { IsConfirmed=true }.RunAsync();
            }
        }
    }
}
