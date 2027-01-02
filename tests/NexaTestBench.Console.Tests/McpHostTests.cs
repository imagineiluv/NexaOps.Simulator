using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using Xunit;
namespace NexaTestBench.ConsoleHost.Tests
{
    public sealed class McpHostTests : IDisposable
    {
        private readonly string _root = TestBcl.TempFolder("work-mcp-test-").FullName;
        public void Dispose() => Directory.Delete(_root, true);

        private static async Task ReadFrameAsync(Stream stream,byte[] frame,CancellationToken token)
        {
            int index=0;
            while(index<frame.Length)
            {
                int count=await stream.ReadAsync(frame,index,frame.Length-index,token).WaitAsync(token);
                if(count==0)throw new EndOfStreamException();
                index+=count;
            }
        }
        [Theory]
        [InlineData("step")]
        [InlineData("runTo")]
        [InlineData("continue")]
        public async Task Debug_barrier_precedes_send_and_step_stops_before_reply(string action)
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback,0);
            listener.Start();
            var sample = Sample(listener.LocalEndpoint.ToString()!).Replace("CMD","123");
            File.WriteAllText(Path.Combine(_root,"debug.json"),sample);
            await using var session = new Session(_root,true);
            await session.Initialize();
            var report = await session.Call("tb_validate_all",new() { ["json"] = sample });
            var args = new JsonObject { ["profile"]="debug.json", ["mode"]="test", ["scenario"]="T1",
                ["confirm"]=true, ["profileRevision"]=report["profileRevision"]!.DeepClone(), ["breakpoints"]=new JsonArray("99") };
            Assert.True((bool)(await session.RawCall("tb_run_start",args))["isError"]!);
            args["breakpoints"] = new JsonArray("0:step.index = 0");
            Assert.True((bool)(await session.RawCall("tb_run_start",args))["isError"]!);
            args["breakpoints"] = new JsonArray("0:step.index == 0 AND NOT (step.completed > 0)");
            var run = await session.Call("tb_run_start",args);
            string id = (string)run["runId"]!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
            async Task<JsonNode> Pause(int expected)
            {
                while (true)
                {
                    await Task.Delay(20,timeout.Token);
                    var status = await session.Call("tb_run_status",new() { ["runId"]=id });
                    Assert.Equal("running",(string?)status["state"]);
                    if (!(bool)status["paused"]!) continue;
                    Assert.Equal(expected,(int)status["currentStepIndex"]!);
                    return status;
                }
            }
            var first = await Pause(0);
            Assert.True((bool)first["evaluation"]!["hit"]!);
            Assert.Equal(0,(int)first["watch"]!["step.completed"]!);
            Assert.False(peer.GetStream().DataAvailable);
            var edit = new JsonObject { ["runId"]=id, ["action"]="breakpoints", ["breakpoints"]=new JsonArray("1:step.index == 1 AND step.completed == 1") };
            var changed = await session.Call("tb_debug_control",edit);
            Assert.True((bool)changed["paused"]!);
            Assert.Equal(1,(int)Assert.Single(changed["breakpoints"]!.AsArray())!);
            edit["breakpoints"] = new JsonArray("99");
            Assert.True((bool)(await session.RawCall("tb_debug_control",edit))["isError"]!);
            if (action != "continue")
            {
                edit["breakpoints"] = new JsonArray();
                Assert.Empty((await session.Call("tb_debug_control",edit))["breakpoints"]!.AsArray());
            }
            var step = new JsonObject { ["runId"]=id, ["action"]=action, ["pauseId"]=first["pauseId"]!.DeepClone() };
            if (action == "runTo")
            {
                step["targetIndex"] = 0;
                Assert.True((bool)(await session.RawCall("tb_debug_control",step))["isError"]!);
                Assert.False(peer.GetStream().DataAvailable);
                step["targetIndex"] = 1;
            }
            await session.Call("tb_debug_control",step);
            var next = await Pause(1);
            Assert.Equal(1,(int)next["watch"]!["step.completed"]!);
            Assert.Equal(123,(int)next["watch"]!["var.Command"]!);
            if (action == "continue") Assert.Equal(2,(int)next["evaluation"]!["sequence"]!);
            Assert.True(peer.GetStream().DataAvailable);
            Assert.Single(next["steps"]!.AsArray());
            Assert.True((bool)(await session.RawCall("tb_debug_control",step))["isError"]!);
            await session.Call("tb_run_cancel",new() { ["runId"]=id });
            JsonNode end;
            do
            {
                await Task.Delay(20,timeout.Token);
                end = await session.Call("tb_run_status",new() { ["runId"]=id });
            } while ((string?)end["state"]=="running");
            Assert.Equal("cancelled",(string?)end["state"]);
            Assert.False((bool)end["paused"]!);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Debug_write_is_versioned_idempotent_and_changes_only_the_running_snapshot(bool data)
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback,0);
            listener.Start();
            var profile = JsonNode.Parse(Sample(listener.LocalEndpoint.ToString()!))!;
            var definition = profile["messages"]!["STAT"]!;
            definition["vary"] = new JsonArray("Command");
            definition["renew"] = new JsonArray("Command");
            var steps = profile["scenarios"]![0]!["steps"]!.AsArray();
            steps[0]!["frame"]!["body"] = "123";
            steps[1]!["frame"]!["body"] = "123";
            steps.Insert(1,steps[0]!.DeepClone());
            string sample = profile.ToJsonString();
            string path = Path.Combine(_root,"debug.json");
            File.WriteAllText(path,sample);
            await using var session = new Session(_root,true);
            await session.Initialize();
            var validation = await session.Call("tb_validate_all",new() { ["json"]=sample });
            string revision = (string)validation["profileRevision"]!;
            var run = await session.Call("tb_run_start",new() { ["profile"]="debug.json", ["mode"]="test", ["scenario"]="T1",
                ["confirm"]=true, ["profileRevision"]=revision, ["breakpoints"]=new JsonArray("1",data ? "change:var.Command" : "2:var.Command == 42") });
            string id = (string)run["runId"]!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
            async Task<JsonNode> Wait(Func<JsonNode,bool> ready)
            {
                while (true)
                {
                    await Task.Delay(20,timeout.Token);
                    var status = await session.Call("tb_run_status",new() { ["runId"]=id });
                    Assert.Equal("running",(string?)status["state"]);
                    if (ready(status)) return status;
                }
            }
            var paused = await Wait(s => (bool)s["paused"]!);
            var write = new JsonObject { ["runId"]=id, ["profileRevision"]=revision, ["requestId"]=Guid.NewGuid().ToString("N"),
                ["pauseId"]=paused["pauseId"]!.DeepClone(), ["target"]="var.Command", ["value"]=1000,
                ["version"]=paused["versions"]!["var.Command"]!.DeepClone(), ["confirm"]=true };
            Assert.True((bool)(await session.RawCall("tb_debug_write",write))["isError"]!);
            int desired = data && (int)paused["watch"]!["var.Command"]! == 42 ? 43 : 42;
            if (data)
            {
                Assert.Equal("var.Command",(string?)paused["dataPoints"]![0]);
                Assert.Empty(paused["dataHits"]!.AsArray());
                Assert.True((bool)(await session.RawCall("tb_debug_control",new() { ["runId"]=id, ["action"]="breakpoints",
                    ["breakpoints"]=new JsonArray("change:var.secret") }))["isError"]!);
            }
            write["value"]=desired;
            await session.Call("tb_debug_write",write);
            var changed = await Wait(s => s["lastEdit"] != null);
            Assert.Equal(desired,(int)changed["watch"]!["var.Command"]!);
            var changes = changed["changes"]!.AsArray();
            Assert.Equal(2,changes.Count);
            Assert.Equal("send",(string?)changes[0]!["origin"]);
            Assert.Equal(0,(int)changes[0]!["index"]!);
            Assert.Equal("debugger",(string?)changes[1]!["origin"]);
            Assert.Equal(1,(int)changes[1]!["index"]!);
            Assert.Equal("var.Command",(string?)changes[1]!["target"]);
            Assert.Equal((int)changes[0]!["after"]!,(int)changes[1]!["before"]!);
            Assert.Equal(desired,(int)changes[1]!["after"]!);
            Assert.Equal(1,(int)(await session.Call("tb_debug_write",write))["lastEdit"]!["sequence"]!);
            write["requestId"]=Guid.NewGuid().ToString("N");
            Assert.True((bool)(await session.RawCall("tb_debug_write",write))["isError"]!);
            await session.Call("tb_debug_control",new() { ["runId"]=id, ["action"]="continue", ["pauseId"]=paused["pauseId"]!.DeepClone() });
            var second = await Wait(s => (bool)s["paused"]! && (int)s["currentStepIndex"]! == 2);
            if (data)
            {
                Assert.Null(second["evaluation"]);
                Assert.Equal("var.Command",(string?)second["dataHits"]![0]!["target"]);
                Assert.Equal(desired,(int)second["dataHits"]![0]!["after"]!);
            }
            else Assert.True((bool)second["evaluation"]!["hit"]!);
            var bytes = new byte[46];
            await ReadFrameAsync(peer.GetStream(),bytes,timeout.Token);
            Assert.Equal(desired.ToString("D3"),Encoding.ASCII.GetString(bytes,43,3));
            Assert.Equal(sample,File.ReadAllText(path));
            await session.Call("tb_run_cancel",new() { ["runId"]=id });
        }

        [Fact]
        public async Task Evidence_summary_keeps_rounds_without_raw_content_or_local_paths()
        {
            var source=JsonNode.Parse(LabelProject.Sample(LabelTemplate.Cognex))!;
            source["version"]="1.2.3";
            source["scenarios"]![0]!["group"]="Line A";
            var data=new
            {
                schema="nexa-scenario-record/0.1", createdAt=DateTimeOffset.UtcNow, mode="listen", tester="private-name",
                equipment="private-device", memo="private-memo", profile=source.ToJsonString(),
                runs=new[]{"Fail","Pass"}.Select((result,i)=>new
                {
                    scenario="label-test",startedAt=DateTimeOffset.UtcNow.AddMinutes(i),links=new[]{"private-link"},over=true,
                    steps=new[]{new { index=0,result,time=0.5,why="private-error" }}
                })
            };
            string record=Path.Combine(_root,"history.json");
            File.WriteAllText(record,System.Text.Json.JsonSerializer.Serialize(data));
            await using var session=new Session(_root,false);
            await session.Initialize();
            var evidence=await session.Call("tb_evidence_report",new(){["path"]="history.json"});
            var query=new JsonObject {["path"]="history.json",["scenario"]="label-test",["round"]=2};
            var checkpoints=await session.Call("tb_trial_timing",query);
            Assert.Equal(500000,(long)checkpoints["checkpoints"]![0]!["atUs"]!);
            Assert.Null(checkpoints["checkpoints"]![0]!["usedUs"]);
            Assert.Equal((string?)evidence["trials"]![1]!["verdict"],(string?)checkpoints["verdict"]);
            Assert.DoesNotContain("private-",checkpoints.ToJsonString());
            query["round"]=3;
            Assert.True((bool)(await session.RawCall("tb_trial_timing",query))["isError"]!);
            Assert.Equal("nexa-evidence/1",(string?)evidence["schema"]);
            Assert.Equal("1.2.3",(string?)evidence["profileVersion"]);
            Assert.Equal("Line A",(string?)evidence["trials"]![0]!["group"]);
            Assert.Equal(1,(int)evidence["failedAttempts"]!);
            Assert.Equal(1,(int)evidence["retests"]!);
            Assert.Equal(2,evidence["trials"]!.AsArray().Count);
            Assert.Equal(1,(int)evidence["nodes"]!["executed"]!);
            Assert.Null(evidence["branches"]!["percent"]);
            Assert.True((bool)evidence["partial"]!);
            foreach (string hidden in new[]{"private-","127.0.0.1","ABC123","TRIGGER",_root})
                Assert.DoesNotContain(hidden,evidence.ToJsonString());
            Assert.True((bool)(await session.RawCall("tb_evidence_report",new(){["path"]="../history.json"}))["isError"]!);
            Assert.Single(Directory.GetFiles(_root));
        }
        [Fact]
        public async Task CycleComparisonRequiresMatchingConditionsAndFunctionalEvidence()
        {
            await using var session=new Session(_root,false);
            await session.Initialize();
            void Save(string version,int time,int seed=1,string verdict="Pass",bool functionalPass=true,int count=3)
            {
                var conditions=new {scenario="line",inputId="private-input",seed,load=2,repetitions=3,method="median"};
                var runs=Enumerable.Range(0,count).Select(i=>new {schema="nexa-cycle/1",verdict=i==0?verdict:"Pass",
                    segments=new[]{new {id="A",device="PC",kind="Processing",startUs=0,endUs=i==2?999:time,after=Array.Empty<string>()}}});
                File.WriteAllText(Path.Combine(_root,version+".json"),System.Text.Json.JsonSerializer.Serialize(
                    new {schema="nexa-cycle-batch/1",version,conditions,functionalPass,runs}));
            }
            Task<JsonNode> Read()=>session.Call("tb_cycle_compare",new(){["baseline"]="a.json",["candidate"]="b.json"});
            Save("a",100);
            Save("b",80);
            var report=await Read();
            Assert.Equal(-20d,(double)report["changePercent"]!);
            Assert.DoesNotContain("private-input",report.ToJsonString());
            Save("b",10,seed:2);
            Assert.Null((await Read())["changePercent"]);
            Save("b",10,verdict:"Timeout",functionalPass:false);
            var distribution=await session.Call("tb_cycle_batch",new(){["path"]="b.json"});
            Assert.Equal(2,(int)distribution["timed"]!);
            var node=Assert.Single(distribution["nodes"]!.AsArray())!;
            Assert.Equal(504.5,(double)node["medianUs"]!);
            Assert.Equal(999,(int)node["p95Us"]!);
            Assert.DoesNotContain("private-input",distribution.ToJsonString());
            var first=await session.Call("tb_cycle_batch",new(){["path"]="b.json",["round"]=1});
            Assert.Equal("Timeout",(string?)first["verdict"]);
            Assert.True((bool)(await session.RawCall("tb_cycle_batch",new(){["path"]="b.json",["round"]=4}))["isError"]!);
            var failed=await Read();
            Assert.Null(failed["changePercent"]);
            Assert.Equal(1,(int)failed["candidate"]!["failed"]!);
            Assert.Contains("candidate_functional_failure",failed.ToJsonString());
            Save("b",10,count:2);
            Assert.Null((await Read())["changePercent"]);
        }

        [Fact]
        public async Task CycleTraceMeasuresParallelJoinAndRejectsImpossibleOrdering()
        {
            await using var session = new Session(_root,false);
            await session.Initialize();
            string path = Path.Combine(_root,"cycle.json");
            void Save(string verdict, long start = 3000000, string kind = "Processing")
            {
                var segments = new[] {
                    new { id="A", device="PLC", kind, startUs=0L, endUs=2000000L, after=Array.Empty<string>() },
                    new { id="B", device="PC", kind="Communication", startUs=0L, endUs=3000000L, after=Array.Empty<string>() },
                    new { id="C", device="Robot", kind="Processing", startUs=start, endUs=4000000L, after=new[]{"A","B"} }
                };
                File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(new {schema="nexa-cycle/1",verdict,segments,simulatedUs=123}));
            }
            Task<JsonNode> Read() => session.Call("tb_cycle_analysis",new(){["path"]="cycle.json"});
            Save("Pass");
            var data = await Read();
            Assert.Equal(4000000,(long)data["elapsedUs"]!);
            Assert.Equal(123,(long)data["simulatedUs"]!);
            Assert.Equal("B",(string?)data["criticalPath"]![0]);
            Assert.Equal("C",(string?)data["criticalPath"]![1]);
            Assert.Equal(1000000,(long)data["timeline"]![2]!["joinWaitUs"]!);
            Assert.True((bool)data["eligible"]!);
            foreach (string verdict in new[]{"Timeout","Cancelled","Incomplete","Fail"})
            {
                Save(verdict);
                Assert.False((bool)(await Read())["eligible"]!);
            }
            Save("Pass",kind:"Pause");
            Assert.False((bool)(await Read())["eligible"]!);
            Save("Pass",2000000);
            Assert.True((bool)(await session.RawCall("tb_cycle_analysis",new(){["path"]="cycle.json"}))["isError"]!);
        }

        [Fact]
        public async Task TemplatePreviewSeparatesReadersAndExportsOnlyVersionedReferences()
        {
            await using var session=new Session(_root,false);
            await session.Initialize();
            var catalog=await session.Call("tb_template_catalog",new());
            Assert.Equal(3,catalog["templates"]!.AsArray().Count);
            JsonObject Reader(string name,string tag,string address,int port) => new()
            {
                ["template"]="cognex",["version"]="1.0.0",["runner"]="testbench.label.tcp",
                ["name"]=name,["tag"]=tag,["address"]=address,["readerPort"]=port
            };
            var a=Reader("CellA","ReadyA","M101",10301);
            var b=Reader("CellB","ReadyB","M102",10302);
            var rows=new JsonArray(a,b);
            JsonObject Args()=>new(){["json"]=rows.ToJsonString()};
            var result=await session.Call("tb_template_preview",Args());
            var items=result["instances"]!.AsArray();
            Assert.NotEqual((string?)items[0]!["id"],(string?)items[1]!["id"]);
            JsonObject Profile(int i)=>JsonNode.Parse((string)items[i]!["profileJson"]!)!.AsObject();
            Assert.Equal("M101",(string?)Profile(0)["signals"]!["ReadyA"]);
            Assert.Equal("M102",(string?)Profile(1)["signals"]!["ReadyB"]);
            Assert.Equal("127.0.0.1:10302",(string?)Profile(1)["links"]![0]!["address"]);
            var package=result["package"]!.ToJsonString();
            foreach(string local in new[]{"CellA","ReadyB","M101","127.0.0.1","10302","password","history"})
                Assert.DoesNotContain(local,package);
            Assert.Contains("1.0.0",package);
            Assert.False((bool)result["saved"]!);
            Assert.False((bool)result["executed"]!);
            foreach(var change in new JsonObject {["readerPort"]=10301,["tag"]="ReadyA",["address"]="M101",["name"]="CellA",
                ["version"]="2.0",["runner"]="other",["password"]="private",["unknown"]=true})
            {
                var old=b[change.Key]?.DeepClone();
                b[change.Key]=change.Value!.DeepClone();
                Assert.True((bool)(await session.RawCall("tb_template_preview",Args()))["isError"]!);
                if(old==null)b.Remove(change.Key);else b[change.Key]=old;
            }
            b.Remove("tag");
            Assert.True((bool)(await session.RawCall("tb_template_preview",Args()))["isError"]!);
        }
        [Fact]
        public async Task Moving_paused_position_skips_sends_and_reenters_without_replaying_prior_steps()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback,0);
            listener.Start();
            var profile = JsonNode.Parse(Sample(listener.LocalEndpoint.ToString()!))!;
            var steps = profile["scenarios"]![0]!["steps"]!.AsArray();
            steps.Insert(1,steps[0]!.DeepClone());
            steps.Insert(2,steps[0]!.DeepClone());
            foreach (int i in Enumerable.Range(0,3)) steps[i]!["frame"]!["body"] = new[] { "AAA","BBB","CCC" }[i];
            var sample = profile.ToJsonString();
            File.WriteAllText(Path.Combine(_root,"move.json"),sample);
            await using var session = new Session(_root,true);
            await session.Initialize();
            var validation = await session.Call("tb_validate_all",new() { ["json"]=sample });
            string revision = (string)validation["profileRevision"]!;
            var run = await session.Call("tb_run_start",new() { ["profile"]="move.json", ["mode"]="test", ["scenario"]="T1",
                ["confirm"]=true, ["profileRevision"]=revision, ["breakpoints"]=new JsonArray("0") });
            string id = (string)run["runId"]!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
            async Task<JsonNode> At(int index)
            {
                while (true)
                {
                    await Task.Delay(20,timeout.Token);
                    var status = await session.Call("tb_run_status",new() { ["runId"]=id });
                    Assert.Equal("running",(string?)status["state"]);
                    if (!(bool)status["paused"]!) continue;
                    Assert.Equal(index,(int)status["currentStepIndex"]!);
                    Assert.Equal(index,(int)status["watch"]!["step.index"]!);
                    return status;
                }
            }
            JsonObject Control(JsonNode state,string action,int target) => new() { ["runId"]=id, ["action"]=action,
                ["pauseId"]=state["pauseId"]!.DeepClone(), ["profileRevision"]=revision, ["targetIndex"]=target };
            var a = await At(0);
            var stale = Control(a,"move",2);
            stale["profileRevision"] = "wrong";
            Assert.True((bool)(await session.RawCall("tb_debug_control",stale))["isError"]!);
            await session.Call("tb_debug_control",Control(a,"move",2));
            var c = await At(2);
            Assert.Empty(c["steps"]!.AsArray());
            Assert.False(peer.GetStream().DataAvailable);
            Assert.True((bool)(await session.RawCall("tb_debug_control",Control(a,"move",1)))["isError"]!);
            await session.Call("tb_debug_control",Control(c,"step",0));
            var d = await At(3);
            var frame = new byte[23];
            await ReadFrameAsync(peer.GetStream(),frame,timeout.Token);
            Assert.Equal("CCC",Encoding.ASCII.GetString(frame,20,3));
            await session.Call("tb_debug_control",Control(d,"move",2));
            var again = await At(2);
            Assert.Single(again["steps"]!.AsArray());
            Assert.False(peer.GetStream().DataAvailable);
            await session.Call("tb_debug_control",Control(again,"step",0));
            var end = await At(3);
            await ReadFrameAsync(peer.GetStream(),frame,timeout.Token);
            Assert.Equal("CCC",Encoding.ASCII.GetString(frame,20,3));
            Assert.Equal(new[] { "move","step","move","step" },end["history"]!.AsArray().Select(e => (string)e!["kind"]!));
            await session.Call("tb_run_cancel",new() { ["runId"]=id });
        }

        [Fact]
        public async Task SignalImpactReportsAConflictWithoutSavingOrExecuting()
        {
            await using var session = new Session(_root, false);
            await session.Initialize();
            var profile = JsonNode.Parse(Sample("127.0.0.1:48123"))!;
            profile["signals"] = new JsonObject { ["Ready"]="M10", ["Busy"]="M11" };
            var result = await session.Call("tb_signal_impact", new JsonObject
            {
                ["json"]=profile.ToJsonString(), ["tag"]="Ready", ["address"]="M11"
            });
            Assert.Equal("Busy", Assert.Single(Strings(result["impact"]!, "conflicts")));
            Assert.False((bool)result["saved"]!);
            Assert.False((bool)result["executed"]!);
            Assert.Equal(64, ((string)result["profileRevision"]!).Length);
        }
        [Fact]
        public async Task TypedWordImpactPreservesRepresentationAndFindsPhysicalOverlaps()
        {
            await using var session = new Session(_root, false);
            await session.Initialize();
            var profile = JsonNode.Parse(Sample("127.0.0.1:48123"))!.AsObject();
            profile["links"] = new JsonArray(new JsonObject { ["id"]="mc",["name"]="PLC",["client"]="cim",["server"]="eqp",["kind"]="mc3e",["address"]="127.0.0.1:48123",["signals"]=true });
            profile["signals"] = new JsonObject();
            profile["messages"] = new JsonObject();
            JsonObject Item(string address,string type,int points,bool readOnly=false) => new() { ["address"]=address,["representation"]=type,["points"]=points,["readOnly"]=readOnly };
            profile["plcItems"] = new JsonObject { ["Data.LOT"]=Item("D18000","A",10),["Existing"]=Item("D18611","I",1),["ReadOnlyAlias"]=Item("D18612.0","BIT",1,true),["Separate"]=Item("D186080","I",1) };
            profile["scenarios"] = new JsonArray(new JsonObject { ["id"]="T1",["name"]="Typed word",["steps"]=new JsonArray(new JsonObject { ["t"]=0,["from"]="cim",["to"]="eqp",["plcItem"]="Data.LOT",["plcValue"]="LOT-042",["text"]="Write lot",["expect"]="Lot matches",["limit"]="5초" },new JsonObject { ["t"]=1,["from"]="eqp",["to"]="cim",["plcItem"]="Data.LOT",["plcValue"]="LOT-042",["text"]="Read lot",["expect"]="Lot matches",["limit"]="5초" }) });
            var before = profile.ToJsonString();
            Assert.Empty(ProfileFile.Read(before).Problems);
            JsonObject Args(string address) => new() { ["json"]=before,["tag"]="Data.LOT",["address"]=address };
            var result=await session.Call("tb_signal_impact",Args("D018608"));
            var impact=result["impact"]!;
            Assert.Equal("D18608",(string?)impact["after"]);
            Assert.Equal("A",(string?)impact["representation"]);
            Assert.Equal(10,(int)impact["points"]!);
            Assert.Equal(new[]{"Existing","ReadOnlyAlias"},Strings(impact,"conflicts").OrderBy(x=>x).ToArray());
            Assert.Contains(impact["references"]!.AsArray(), r=>(string?)r!["reason"]=="plcItem");
            Assert.False((bool)result["saved"]!);
            Assert.False((bool)result["executed"]!);
            Assert.Equal(before,profile.ToJsonString());
            Assert.True((bool)(await session.RawCall("tb_signal_impact",Args("M100")))["isError"]!);
            Assert.True((bool)(await session.RawCall("tb_signal_impact",Args("D16777215")))["isError"]!);
        }

        [Fact]
        public async Task SignalEvidenceMustAgreeWithMapBeforeOfflineDraftCompilation()
        {
            File.WriteAllText(Path.Combine(_root,"a.xml"),@"<PLCDriver><BlockMap>
                <Block Name=""REQ"" DeviceCode=""M"" HeadDevice=""100"" Points=""1""><Item Name=""START"" Offset=""0"" Points=""1"" Representation=""BIT""/></Block>
                <Block Name=""STATUS"" DeviceCode=""M"" HeadDevice=""200"" Points=""1""><Item Name=""READY"" Offset=""0"" Points=""1"" Representation=""BIT""/></Block>
                </BlockMap></PLCDriver>");
            await using var session = new Session(_root,false);
            await session.Initialize();
            JsonObject Row(string signal,string address,string relation) => new() {
                ["device"]="PLC1",["signal"]=signal,["address"]=address,["width"]="1",["type"]="BIT",["unit"]="bool",
                ["protocol"]="mc3e",["role"]="listen",["port"]="5001",["relation"]=relation,["value"]="1",
                ["source"]="signals.xlsx",["location"]="PLC!A2:K2",["raw"]=signal+" "+address };
            var first = Row("REQ.START","M100","trigger");
            var second = Row("STATUS.READY","M200","reply");
            var rows = new JsonArray(first,second);
            var doc = new JsonObject { ["schema"]="nexa-signals/1",["rows"]=rows };
            JsonObject Args() => new() { ["json"]=doc.ToJsonString(),["map"]="a.xml" };
            var report = await session.Call("tb_spec_preview",Args());
            Assert.True((bool)report["workflowValid"]!,report.ToJsonString());
            var profile = ProfileFile.Read((string)report["draft"]!).Profile!;
            Assert.Equal(2,profile.Signals.Count);
            Assert.Contains("  - wait: 'STATUS.READY = 1'",(string?)report["expectation"]);
            var copy = first.DeepClone();
            copy["source"]="manual.pdf";
            copy["location"]="p.3";
            rows.Add(copy);
            Assert.Equal((string?)report["draft"],(string?)(await session.Call("tb_spec_preview",Args()))["draft"]);
            copy["address"]="M101";
            var conflict = await session.Call("tb_spec_preview",Args());
            Assert.Null(conflict["draft"]);
            Assert.Equal("[0,2]",conflict["issues"]![0]!["indices"]!.ToJsonString());
            rows.RemoveAt(2);
            foreach (var change in new[]{"M100","M201","M99999999"})
            {
                second["address"]=change;
                Assert.Null((await session.Call("tb_spec_preview",Args()))["draft"]);
            }
            Assert.Single(Directory.GetFiles(_root));
        }
        [Fact]
        public async Task SignalEvidenceReviewKeepsOriginalRowsAndRequiresExplicitCurrentSelection()
        {
            const string map = "<PLCDriver><BlockMap><Block Name=\"REQ\" DeviceCode=\"M\" HeadDevice=\"100\" Points=\"1\"><Item Name=\"START\" Offset=\"0\" Points=\"1\" Representation=\"BIT\"/></Block><Block Name=\"STATUS\" DeviceCode=\"M\" HeadDevice=\"200\" Points=\"1\"><Item Name=\"READY\" Offset=\"0\" Points=\"1\" Representation=\"BIT\"/></Block></BlockMap></PLCDriver>";
            File.WriteAllText(Path.Combine(_root,"spec-map.xml"),map);
            await using var session=new Session(_root,false);
            await session.Initialize();
            JsonObject Row(string signal,string address,string relation,string source,string location)=>new(){
                ["device"]="PLC1",["signal"]=signal,["address"]=address,["width"]="1",["type"]="bit",["unit"]="bool",
                ["protocol"]="MC3E",["role"]="listen",["port"]="5001",["relation"]=relation,["value"]="1",
                ["source"]=source,["location"]=location,["raw"]=signal+" "+address };
            var rows=new JsonArray(Row("REQ.START","m0100","trigger","signals.xlsx","Sheet1!A2:K2"),
                Row("STATUS.READY","M200","reply","signals.xlsx","Sheet1!A3:K3"),
                Row("REQ.START","M101","trigger","manual.pdf","p.3 row 1"));
            var doc=new JsonObject{["schema"]="nexa-signals/1",["rows"]=rows};
            var args=new JsonObject{["json"]=doc.ToJsonString(),["map"]="spec-map.xml"};
            var first=await session.Call("tb_spec_review",args);
            Assert.Equal("nexa-signal-review/1",(string?)first["schema"]);
            Assert.False((bool)first["workflowValid"]!);
            Assert.True(JsonNode.DeepEquals(rows,first["rows"]));
            Assert.Equal("M100",(string?)first["canonicalRows"]![0]!["address"]);
            var conflict=first["issues"]!.AsArray().Single(i=>(string?)i!["field"]=="address"&&(string?)i["code"]=="conflict");
            Assert.Equal("[0,2]",conflict!["indices"]!.ToJsonString());
            Assert.Null(first["draft"]);
            args["selectedRows"]=new JsonArray(0,1);
            Assert.True((bool)(await session.RawCall("tb_spec_review",args))["isError"]!);
            args["expectedRevision"]=first["revision"]!.DeepClone();
            var approved=await session.Call("tb_spec_review",args);
            Assert.True((bool)approved["workflowValid"]!,approved.ToJsonString());
            Assert.True(JsonNode.DeepEquals(rows,approved["rows"]));
            Assert.Equal("[2]",approved["excludedRows"]!.ToJsonString());
            Assert.Equal("M100",ProfileFile.Read((string)approved["draft"]!).Profile!.Signals["REQ.START"]);
            Assert.Equal("[0,1]",approved["selectedRows"]!.ToJsonString());
            Assert.Equal(2,approved["references"]!.AsArray().Count);
            Assert.False((bool)approved["saved"]!);Assert.False((bool)approved["executed"]!);
            args["selectedRows"]=new JsonArray(0,0,1);
            Assert.True((bool)(await session.RawCall("tb_spec_review",args))["isError"]!);
            args["selectedRows"]=new JsonArray(0,1);
            File.AppendAllText(Path.Combine(_root,"spec-map.xml"),"\n");
            Assert.True((bool)(await session.RawCall("tb_spec_review",args))["isError"]!);
            Assert.Single(Directory.GetFiles(_root));
        }

        [Fact]
        public async Task SignalEvidenceReviewDiagnosesPhysicalOverlapAndOutOfRangeBeforeDraft()
        {
            File.WriteAllText(Path.Combine(_root,"spec-map.xml"),"<PLCDriver/>");
            await using var session=new Session(_root,false);await session.Initialize();
            JsonObject Row(string signal,string address,string relation)=>new(){
                ["device"]="PLC1",["signal"]=signal,["address"]=address,["width"]="1",["type"]="BIT",["unit"]="bool",
                ["protocol"]="mc3e",["role"]="listen",["port"]="5001",["relation"]=relation,["value"]="1",
                ["source"]="signals.xlsx",["location"]="Sheet1!A2:K2",["raw"]=signal+" "+address };
            var rows=new JsonArray(Row("REQ.START","M100","trigger"),Row("STATUS.READY","m000100","reply"));
            var doc=new JsonObject{["schema"]="nexa-signals/1",["rows"]=rows};
            var args=new JsonObject{["json"]=doc.ToJsonString(),["map"]="spec-map.xml"};
            var overlap=await session.Call("tb_spec_review",args);
            var issue=Assert.Single(overlap["issues"]!.AsArray().Where(i=>(string?)i!["code"]=="overlap"));
            Assert.Equal("[0,1]",issue!["indices"]!.ToJsonString());Assert.Null(overlap["draft"]);
            rows[1]!["address"]="M16777216";rows[1]!["protocol"]="unknown";args["json"]=doc.ToJsonString();
            var invalid=await session.Call("tb_spec_review",args);
            Assert.Contains(invalid["issues"]!.AsArray(),i=>(string?)i!["field"]=="address"&&(string?)i["code"]=="range");
            Assert.Contains(invalid["issues"]!.AsArray(),i=>(string?)i!["field"]=="protocol"&&(string?)i["code"]=="unsupported");
            Assert.Null(invalid["draft"]);Assert.Single(Directory.GetFiles(_root));
        }
        [Fact]
        public async Task SignalPackageCreatePinsSelectedDraftAndReopensExactlyOnceWithoutExecution()
        {
            const string map="<PLCDriver><BlockMap><Block Name=\"REQ\" DeviceCode=\"M\" HeadDevice=\"100\" Points=\"1\"><Item Name=\"START\" Offset=\"0\" Points=\"1\" Representation=\"BIT\"/></Block><Block Name=\"STATUS\" DeviceCode=\"M\" HeadDevice=\"200\" Points=\"1\"><Item Name=\"READY\" Offset=\"0\" Points=\"1\" Representation=\"BIT\"/></Block></BlockMap></PLCDriver>";
            string mapPath=Path.Combine(_root,"spec-map.xml");File.WriteAllText(mapPath,map);
            await using var session=new Session(_root,false);await session.Initialize();
            JsonObject Row(string signal,string address,string relation,string source)=>new(){["device"]="PLC1",["signal"]=signal,["address"]=address,["width"]="1",["type"]="BIT",["unit"]="bool",["protocol"]="mc3e",["role"]="listen",["port"]="5001",["relation"]=relation,["value"]="1",["source"]=source,["location"]="row 1",["raw"]=signal+" "+address};
            var rows=new JsonArray(Row("REQ.START","M100","trigger","signals.xlsx"),Row("STATUS.READY","M200","reply","signals.xlsx"),Row("REQ.START","M101","trigger","manual.pdf"));
            var doc=new JsonObject{["schema"]="nexa-signals/1",["rows"]=rows};
            var args=new JsonObject{["json"]=doc.ToJsonString(),["map"]="spec-map.xml"};
            var initial=await session.Call("tb_spec_review",args);Assert.Null(initial["draft"]);
            args["selectedRows"]=new JsonArray(0,1);args["expectedRevision"]=initial["revision"]!.DeepClone();
            var review=await session.Call("tb_spec_review",args);Assert.True((bool)review["workflowValid"]!);
            Assert.NotNull(review["draftRevision"]);args["expectedDraftRevision"]=review["draftRevision"]!.DeepClone();args["path"]="generated";args["confirm"]=false;
            Assert.True((bool)(await session.RawCall("tb_spec_create",args))["isError"]!);Assert.False(Directory.Exists(Path.Combine(_root,"generated")));
            args["confirm"]=true;args["selectedRows"]=new JsonArray(1,2);
            Assert.True((bool)(await session.RawCall("tb_spec_create",args))["isError"]!);
            args["selectedRows"]=new JsonArray(0,1);args["path"]="../escape";
            Assert.True((bool)(await session.RawCall("tb_spec_create",args))["isError"]!);
            args["path"]="generated";File.AppendAllText(mapPath,"\n");
            Assert.True((bool)(await session.RawCall("tb_spec_create",args))["isError"]!);
            File.WriteAllText(mapPath,map);Assert.Empty(Directory.GetDirectories(_root));
            var created=await session.Call("tb_spec_create",args);Assert.True((bool)created["created"]!);Assert.False((bool)created["executed"]!);
            string folder=Path.Combine(_root,"generated");var project=BenchProject.Open(folder);
            var profile=ProfileFile.Open(Assert.Single(ProfileFile.BundledPaths(project.Profiles))).Profile!;Assert.Equal(2,profile.Signals.Count);
            Assert.Equal("M100",profile.Signals["REQ.START"]);
            Assert.Equal(map,File.ReadAllText(Path.Combine(project.Data,"map.xml")));
            Assert.Contains("STATUS.READY = 1",File.ReadAllText(Path.Combine(project.Data,"reply.expect.yaml")));
            var evidence=JsonNode.Parse(File.ReadAllText(Path.Combine(project.Data,"evidence.json")))!;
            Assert.True(JsonNode.DeepEquals(rows,evidence["rows"]));Assert.Equal("[2]",evidence["excludedRows"]!.ToJsonString());
            Assert.True(File.Exists(Path.Combine(project.Data,"workflows","reply.workflow")));
            var repeated=await session.Call("tb_spec_create",args);Assert.False((bool)repeated["created"]!);Assert.True((bool)repeated["reused"]!);
            Assert.Equal((string?)created["projectId"],(string?)repeated["projectId"]);Assert.Single(Directory.GetDirectories(_root));
            File.AppendAllText(Path.Combine(project.Data,"reply.expect.yaml"),"\nchanged");
            Assert.True((bool)(await session.RawCall("tb_spec_create",args))["isError"]!);
            Assert.Single(Directory.GetDirectories(_root));Assert.Equal(map,File.ReadAllText(mapPath));
        }
        [Fact]
        public async Task MapRelocationIsDeviceScopedChecksRangesAndTraversesCycles()
        {
            const string map = @"<PLCDriver><BlockMap>
                <Block Name=""Lot"" DeviceCode=""D"" HeadDevice=""100"" Points=""2""><Item Name=""Id"" Offset=""0"" Points=""1"" Representation=""I""/></Block>
                <Block Name=""Lots"" DeviceCode=""D"" HeadDevice=""1000"" Points=""2""><Item Name=""Id"" Offset=""0"" Points=""1"" Representation=""I""/></Block>
                </BlockMap></PLCDriver>";
            void Put(string name,string text) => File.WriteAllText(Path.Combine(_root,name),text);
            Put("a.xml",map);
            Put("b.xml",map);
            Put("settings.yaml","devices:\n  - {name: A, mapFile: a.xml, workflowFolder: a}\n  - {name: B, mapFile: b.xml, workflowFolder: b}\n");
            Directory.CreateDirectory(Path.Combine(_root,"a"));
            Put("a/sub.workflow",@"{""nodes"":[{""id"":""write"",""properties"":{""tag"":""Lot""}},{""id"":""repeat"",""typeId"":""flow.call"",""properties"":{""workflow"":""root""}}]}");
            Put("a/root.workflow",@"{""nodes"":[{""id"":""call"",""typeId"":""flow.repeat"",""properties"":{""workflow"":""sub""}}]}");
            Put("tests.yaml","expectations:\n  - {name: match, device: A, then: Lot.Id = 1}\n  - {name: wrong, device: B, then: Lot.Id = 1}\n  - {name: prefix, device: A, then: Lots.Id = 1}");
            await using var session = new Session(_root,false);
            await session.Initialize();
            var args = new JsonObject { ["settings"]="settings.yaml", ["map"]="a.xml", ["block"]="Lot", ["address"]="D200",
                ["workflows"]=new JsonArray("a/sub.workflow","a/root.workflow"),["expect"]="tests.yaml" };
            var report = await session.Call("tb_map_impact",args);
            Assert.Equal("A",(string?)report["device"]);
            var move = report["move"]!;
            Assert.Equal("D100",(string?)move["before"]);
            Assert.Empty(move["conflicts"]!.AsArray());
            var hits = report["hits"]!.AsArray();
            Assert.Equal(4,hits.Count);
            Assert.Equal("a",(string?)report["workflowScope"]!["directory"]);
            Assert.True((bool)report["workflowScope"]!["complete"]!);
            args["workflows"]=new JsonArray("a/sub.workflow");
            var partialReport=await session.Call("tb_map_impact",args);
            Assert.Equal("a/root.workflow",(string?)partialReport["workflowScope"]!["missing"]![0]);
            Assert.Null(partialReport["regression"]!["selection"]);
            Assert.True((bool)partialReport["regression"]!["fullSuite"]!);
            args["workflows"]=new JsonArray("a/sub.workflow","a/root.workflow");
            Assert.Contains(hits,h => (string?)h!["flow"]=="match");
            Assert.Contains(hits,h => (string?)h!["node"]=="call");
            Put("a/sub.workflow",@"{""nodes"":[{""id"":""dynamic"",""properties"":{""tag"":""{input}""}},{""id"":""loop"",""typeId"":""flow.call"",""properties"":{""workflow"":""root""}}]}");
            var uncertain=await session.Call("tb_map_impact",args);
            Assert.True((bool)uncertain["regression"]!["fullSuite"]!);
            Assert.Null(uncertain["regression"]!["selection"]);
            Assert.Contains(uncertain["hits"]!.AsArray(),h=>(string?)h!["kind"]=="possible call sub" && (bool?)h["exact"]==false);
            Assert.Equal(2,uncertain["hits"]!.AsArray().Count(h=>((string?)h!["kind"])!.StartsWith("possible call ")));
            var rename = args.DeepClone().AsObject();
            rename.Remove("address");
            rename["replacement"]="LotCode";
            Put("a/sub.workflow",@"{""nodes"":[{""id"":""write"",""properties"":{""tag"":""Lot"",""writes"":""Lot.Id = 1\nLots.Id = 2"",""value"":""Lot"",""text"":""Lot.Id""}}]}");
            var renamed = await session.Call("tb_map_rename",rename);
            var patches = renamed["patches"]!.AsArray();
            Assert.Equal(3,patches.Count);
            string Apply(string file)
            {
                string source = File.ReadAllText(Path.Combine(_root,file)).Replace("\r\n","\n");
                var edit = patches.Single(p => (string?)p!["file"] == file)!;
                foreach (var pos in edit["positions"]!.AsArray())
                    source = source.Remove((int)pos!,3).Insert((int)pos!,"LotCode");
                return source;
            }
            Assert.Contains("Name=\"LotCode\"",Apply("a.xml"));
            Assert.Contains("LotCode.Id = 1",Apply("a/sub.workflow"));
            Assert.Contains("Lots.Id = 2",Apply("a/sub.workflow"));
            Assert.Contains("\"value\":\"Lot\"",Apply("a/sub.workflow"));
            Assert.Contains("device: A, then: LotCode.Id",Apply("tests.yaml"));
            Assert.Contains("device: B, then: Lot.Id",Apply("tests.yaml"));
            Assert.Equal("1",report["regression"]!["selection"]!.GetValue<string>().Split(':')[1]);
            Put("tests.yaml","device: A\nexpectations:\n  - {then: Other.Id = 1}\n  - {never: Lot.Id = 3}\n  - {device: B, never: Lot.Id = 4}\nclient:\n  - delay: 1s\n");
            var review = await session.Call("tb_map_rename",rename);
            var plan = review["regression"]!;
            Assert.Equal(plan["revision"]!.GetValue<string>() + ":2",(string?)plan["selection"]);
            Assert.Equal(2,plan["guards"]!.AsArray().Count);
            Assert.Single(review["patches"]!.AsArray().Single(p => (string?)p!["file"]=="tests.yaml")!["positions"]!.AsArray());
            Put("tests.yaml","device: A\nrun:\n  - workflow: root\nexpectations:\n  - then: Lot.Id = 1\nclient:\n  - write: Lot.Id = 1\n");
            var broad = (await session.Call("tb_map_impact",args))["regression"]!;
            Assert.True((bool)broad["fullSuite"]!);
            Assert.Equal(2,broad["reasons"]!.AsArray().Count);
            Assert.Null(broad["selection"]);
            rename["replacement"]="lots";
            Assert.True((bool)(await session.RawCall("tb_map_rename",rename))["isError"]!);
            args["address"]="D999";
            var conflict = await session.Call("tb_map_impact",args);
            Assert.Equal("Lots",(string?)conflict["move"]!["conflicts"]![0]);
            args["map"]="b.xml";
            Assert.True((bool)(await session.RawCall("tb_map_impact",args))["isError"]!);
            Assert.Equal(map,File.ReadAllText(Path.Combine(_root,"a.xml")));
            Assert.Equal(map,File.ReadAllText(Path.Combine(_root,"b.xml")));
        }

        [Fact]
        public async Task VersionsRestoreOneStepWithoutOverwritingDraftOrMatchingReorderedRequests()
        {
            await using var session=new Session(_root,false);
            await session.Initialize();
            var baseline=Sample("127.0.0.1:48123");
            var draft=JsonNode.Parse(baseline)!;
            var steps=draft["scenarios"]![0]!["steps"]!.AsArray();
            steps[0]!["text"]="Edited request";
            steps[1]!["text"]="Edited reply";
            steps[1]!["custom"]=42;
            var args=new JsonObject { ["baseline"]=baseline,["current"]=draft.ToJsonString(),["restore"]=new JsonArray(0) };
            // Unsupported fields must block the candidate, never be silently discarded.
            Assert.True((bool)(await session.RawCall("tb_workflow_compare",args))["isError"]!);
            steps[1]!.AsObject().Remove("custom");
            args["current"]=draft.ToJsonString();
            var result=await session.Call("tb_workflow_compare",args);
            Assert.Equal(2,result["changes"]!.AsArray().Count);
            Assert.Equal("/scenarios/@T1/steps/1",(string?)result["changes"]![1]!["path"]);
            var candidate=JsonNode.Parse((string)result["candidate"]!)!;
            var after=candidate["scenarios"]![0]!["steps"]!;
            Assert.Equal("Request",(string?)after[0]!["text"]);
            Assert.True(JsonNode.DeepEquals(steps[1],after[1]));
            args.Remove("restore");
            var first=steps[0]!;
            steps.RemoveAt(0);
            steps.Add(first);
            args["current"]=draft.ToJsonString();
            var reordered=await session.Call("tb_workflow_compare",args);
            Assert.Equal("ordered-array",(string?)Assert.Single(reordered["changes"]!.AsArray())!["category"]);
            steps[1]=steps[0]!.DeepClone();
            steps[1]!["t"]=1;
            args["baseline"]=draft.ToJsonString();
            steps[0]!["text"]="Ambiguous";
            args["current"]=draft.ToJsonString();
            var repeated=await session.Call("tb_workflow_compare",args);
            Assert.Equal("ordered-array",(string?)Assert.Single(repeated["changes"]!.AsArray())!["category"]);
        }

        [Theory]
        [InlineData("link", "cmd-a", "cmd-b")]
        [InlineData("sig", "StartRequest", "StopRequest")]
        [InlineData("plcItem", "Data.Quantity", "Data.Lot")]
        public async Task VersionsTreatChangedSignalOrLinkIdentityAsOrderedArray(string field,string before,string after)
        {
            await using var session=new Session(_root,false);
            await session.Initialize();
            var previous=JsonNode.Parse(Sample("127.0.0.1:48123"))!;
            var step=previous["scenarios"]![0]!["steps"]![0]!.AsObject();
            if(field!="link") { step.Remove("msg"); step.Remove("frame"); }
            step[field]=before;
            var current=previous.DeepClone();
            current["scenarios"]![0]!["steps"]![0]![field]=after;
            var diff=await session.Call("tb_workflow_compare",new(){["baseline"]=previous.ToJsonString(),["current"]=current.ToJsonString()});
            var change=Assert.Single(diff["changes"]!.AsArray());
            Assert.Equal("ordered-array",(string?)change!["category"]);
            Assert.Equal("/scenarios/@T1/steps",(string?)change["path"]);
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        }

        [Fact]
        public async Task VersionsARevisionBoundRestoreRefusesStaleSelection()
        {
            await using var session=new Session(_root,false);
            await session.Initialize();
            var baseline=Sample("127.0.0.1:48123");
            var draft=JsonNode.Parse(baseline)!;
            draft["scenarios"]![0]!["steps"]![0]!["text"]="Edited request";
            var args=new JsonObject{["baseline"]=baseline,["current"]=draft.ToJsonString()};
            var diff=await session.Call("tb_workflow_compare",args);
            var revision=(string?)diff["revision"];
            Assert.NotNull(revision);Assert.Equal(64,revision!.Length);
            args["restore"]=new JsonArray(0);args["expectedRevision"]=revision;
            var restored=await session.Call("tb_workflow_compare",args);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(baseline),JsonNode.Parse((string)restored["candidate"]!)));
            draft["scenarios"]![0]!["steps"]![1]!["text"]="New unsaved reply";
            args["current"]=draft.ToJsonString();
            Assert.True((bool)(await session.RawCall("tb_workflow_compare",args))["isError"]!);
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        }

        [Fact]
        public async Task VersionsKeepScenarioStepOrderAndRequireCompatibleSchemas()
        {
            await using var session=new Session(_root,false);
            await session.Initialize();
            var previous=Sample("127.0.0.1:48123");
            var current=JsonNode.Parse(previous)!;
            current["scenarios"]![0]!["steps"]![0]!["text"]="Uncommitted";
            var args=new JsonObject { ["baseline"]=previous,["current"]=current.ToJsonString() };
            var diff=await session.Call("tb_workflow_compare",args);
            Assert.Equal("step",(string?)Assert.Single(diff["changes"]!.AsArray())!["category"]);
            Assert.Equal("T1",Assert.Single(Strings(diff,"affected")));
            args["restore"]=new JsonArray(0);
            var restored=await session.Call("tb_workflow_compare",args);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(previous),JsonNode.Parse((string)restored["candidate"]!)));
            current["schema"]="nexa-scenario/0.2";
            args["current"]=current.ToJsonString();
            Assert.True((bool)(await session.RawCall("tb_workflow_compare",args))["isError"]!);
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        }

        [Fact]
        public async Task VersionsSeparateLayoutOrderAndConditionsAndRejectDanglingRestore()
        {
            await using var session=new Session(_root,false);
            await session.Initialize();
            const string baseline=@"{""graph"":{""nodes"":[{""id"":""a"",""typeId"":""start""},{""id"":""b"",""typeId"":""delay""}],""edges"":[{""id"":""e"",""from"":{""nodeId"":""a"",""portId"":""out""},""to"":{""nodeId"":""b""},""condition"":""ok""}]},""editor"":{""nodes"":{""a"":{""position"":{""x"":1,""y"":2}}}}}";
            var draft=JsonNode.Parse(baseline)!;
            draft["editor"]!["nodes"]!["a"]!["position"]!["x"]=20;
            JsonObject Args()=>new(){["baseline"]=baseline,["current"]=draft.ToJsonString()};
            var layout=await session.Call("tb_workflow_compare",Args());
            Assert.Equal("layout",(string?)Assert.Single(layout["changes"]!.AsArray())!["category"]);
            var graph=draft["graph"]!;
            graph["nodes"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""c"",""typeId"":""delay""}"));
            graph["edges"]![0]!["to"]!["nodeId"]="c";
            graph["edges"]![0]!["condition"]="changed";
            draft["extension"]="unsaved";
            var result=await session.Call("tb_workflow_compare",Args());
            int Find(string path)=>(int)result["changes"]!.AsArray().Single(n=>(string?)n!["path"]==path)!["index"]!;
            var args=Args();
            args["restore"]=new JsonArray(Find("/graph/nodes/@c"));
            Assert.True((bool)(await session.RawCall("tb_workflow_compare",args))["isError"]!);
            args["restore"]!.AsArray().Add(Find("/graph/edges/@e/to/nodeId"));
            var restored=await session.Call("tb_workflow_compare",args);
            var candidate=JsonNode.Parse((string)restored["candidate"]!)!;
            Assert.Equal("unsaved",(string?)candidate["extension"]);
            Assert.Equal("changed",(string?)candidate["graph"]!["edges"]![0]!["condition"]);
            Assert.Equal(2,candidate["graph"]!["nodes"]!.AsArray().Count);
            Assert.False((bool)restored["saved"]!);
            Assert.False((bool)restored["executed"]!);
            var other=JsonNode.Parse(baseline)!;
            var second=JsonNode.Parse(@"{""id"":""f"",""from"":{""nodeId"":""a"",""portId"":""alt""},""to"":{""nodeId"":""b""}}");
            other["graph"]!["edges"]!.AsArray().Add(second);
            var ordered=other.ToJsonString();
            other["graph"]!["edges"]!.AsArray().RemoveAt(1);
            other["graph"]!["edges"]!.AsArray().Insert(0,second);
            var diff=await session.Call("tb_workflow_compare",new(){["baseline"]=ordered,["current"]=other.ToJsonString()});
            Assert.Equal("reordered",(string?)Assert.Single(diff["changes"]!.AsArray())!["kind"]);
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        }

        [Fact]
        public async Task QualityDetectsRelativeItemWriteAndCopyCollision()
        {
            await using var session=new Session(_root,false);
            await session.Initialize();
            var graph=new JsonObject{["nodes"]=new JsonArray(
                new JsonObject{["id"]="one",["typeId"]="plc.write",["properties"]=new JsonObject{["tag"]="Block",["writes"]="Status = 1"}},
                new JsonObject{["id"]="two",["typeId"]="plc.copy",["properties"]=new JsonObject{["tag"]="Block",["item"]="Status",["fromTag"]="Other"}}),
                ["edges"]=new JsonArray()};
            var result=await session.Call("tb_workflow_quality",new(){["json"]=graph.ToJsonString()});
            Assert.Contains(result["findings"]!.AsArray(),x=>(string?)x!["rule"]=="PLC.WRITE_RACE");
        }
        [Fact]
        public async Task WorkflowQualitySeparatesImpossibleJoinsFromConditionalHazards()
        {
            await using var session = new Session(_root,false);
            await session.Initialize();
            var nodes = new JsonArray();
            var edges = new JsonArray();
            void Node(string id,string type,string tag) => nodes.Add(new JsonObject {
                ["id"]=id,["typeId"]=type,["properties"]=new JsonObject { ["tag"]=tag } });
            void Edge(string a,string b,string port="out") => edges.Add(new JsonObject {
                ["from"]=new JsonObject { ["nodeId"]=a,["portId"]=port },["to"]=new JsonObject { ["nodeId"]=b } });
            var graph = new JsonObject { ["nodes"]=nodes,["edges"]=edges };
            async Task<JsonArray> Inspect()
            {
                var result = await session.Call("tb_workflow_quality",new() { ["json"]=graph.ToJsonString() });
                Assert.False((bool)result["executed"]!);
                return result["findings"]!.AsArray();
            }
            Node("a","plc.wait","X"); Node("b","plc.wait","Y");
            Node("x","plc.write","X"); Node("y","plc.write","Y"); Node("z","plc.write","X");
            Edge("a","y","matched"); Edge("b","x","matched"); Edge("a","z","timeout");
            var hazards = await Inspect();
            Assert.Contains(hazards,f=>(string?)f!["rule"]=="PLC.MUTUAL_WAIT" && f["nodes"]!.AsArray().Count==4);
            Assert.Contains(hazards,f=>(string?)f!["rule"]=="PLC.WRITE_RACE");
            Assert.Contains(hazards,f=>(string?)f!["rule"]=="PLC.TIMEOUT" && (string?)f["nodes"]![0]=="b");
            Assert.All(hazards,f=>Assert.Equal("review",(string?)f!["severity"]));
            Node("join","end",""); Edge("y","join"); Edge("z","join");
            Assert.Contains(await Inspect(),f=>(string?)f!["rule"]=="PLC.JOIN");
            nodes[5]!["joinPolicy"]="any";
            Assert.DoesNotContain(await Inspect(),f=>(string?)f!["rule"]=="PLC.JOIN");
            nodes.Clear(); edges.Clear();
            Node("check","plc.check",""); Node("yes","plc.write","X"); Node("no","plc.write","X");
            Edge("check","yes","true"); Edge("check","no","false");
            Assert.Empty(await Inspect());
            nodes.Clear(); edges.Clear();
            Node("start","start",""); Node("wait","plc.wait","X"); Node("end","end","");
            Edge("start","wait"); Edge("wait","end","timeout"); Edge("wait","wait","matched");
            nodes[1]!["joinPolicy"]="any";
            Assert.Empty(await Inspect());
            Edge("start","unknown");
            Assert.Contains(await Inspect(),f=>(string?)f!["rule"]=="PLC.EDGE");
            Node("loop","flow.call",""); Edge("loop","loop");
            var broken = await Inspect();
            Assert.Contains(broken,f=>(string?)f!["rule"]=="PLC.UNREACHABLE");
            Assert.Contains(broken,f=>(string?)f!["rule"]=="PLC.NO_EXIT");
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        }
        [Fact]
        public async Task InterlocksRequireAllRoutesToPassAnExplicitGuardAndRetainTheCitation()
        {
            await using var session = new Session(_root,false);
            await session.Initialize();
            var graph = JsonNode.Parse(@"                {""metadata"":{""id"":""demo""},""graph"":{""nodes"":[
                  {""id"":""guard"",""typeId"":""plc.check"",""properties"":{""tag"":""Gate"",""item"":""Ready"",""op"":""eq"",""value"":""1""}},
                  {""id"":""run"",""typeId"":""plc.write"",""joinPolicy"":""any"",""properties"":{""tag"":""Motor"",""value"":""1""}}
                ],""edges"":[{""from"":{""nodeId"":""guard"",""portId"":""true""},""to"":{""nodeId"":""run""}}]}}")!;
            var spec = JsonNode.Parse(@"                {""schema"":""nexa-interlocks/1"",""workflow"":""demo"",""rules"":[{""id"":""I1"",""signal"":""Gate.Ready"",""value"":""1"",""target"":""run"",""source"":""manual p.5""}]}")!;
            JsonObject Args() => new() { ["json"]=graph.ToJsonString(),["interlocks"]=spec.ToJsonString() };
            async Task<JsonArray> Inspect() => (await session.Call("tb_workflow_quality",Args()))["findings"]!.AsArray();
            Assert.Empty(await Inspect());
            var edges = graph["graph"]!["edges"]!.AsArray();
            var nodes = graph["graph"]!["nodes"]!.AsArray();
            nodes.Add(JsonNode.Parse(@"{""id"":""reset"",""typeId"":""plc.write"",""properties"":{""writes"":""Gate.Ready = 0""}}"));
            edges[0]!["to"]!["nodeId"]="reset";
            edges.Add(JsonNode.Parse(@"{""from"":{""nodeId"":""reset"",""portId"":""out""},""to"":{""nodeId"":""run""}}"));
            var reset = Assert.Single(await Inspect())!;
            Assert.Contains("reset",(string?)reset["reason"]);
            Assert.Equal(3,reset["nodes"]!.AsArray().Count);
            nodes.RemoveAt(2);
            edges.RemoveAt(1);
            edges[0]!["to"]!["nodeId"]="run";
            var bypass = edges[0]!.DeepClone();
            bypass["from"]!["portId"]="false";
            edges.Add(bypass);
            var hit = Assert.Single(await Inspect())!;
            Assert.Equal("PLC.INTERLOCK_PATH",(string?)hit["rule"]);
            Assert.Contains("manual p.5",(string?)hit["reason"]);
            Assert.Contains("guard.false",(string?)hit["reason"]);
            Assert.Equal(2,hit["nodes"]!.AsArray().Count);
            edges.RemoveAt(1);
            var guard = graph["graph"]!["nodes"]![0]!;
            guard["typeId"]="plc.wait";
            edges[0]!["from"]!["portId"]="timeout";
            Assert.Equal("PLC.INTERLOCK_PATH",(string?)Assert.Single(await Inspect())!["rule"]);
            edges[0]!["from"]!["portId"]="matched";
            Assert.DoesNotContain(await Inspect(),n=>(string?)n!["rule"]=="PLC.INTERLOCK_PATH");
            guard["properties"]!["value"]="0";
            spec["rules"]![0]!["source"]="";
            var findings = await Inspect();
            Assert.Contains(findings,n=>(string?)n!["rule"]=="PLC.INTERLOCK_SOURCE");
            Assert.Contains(findings,n=>(string?)n!["rule"]=="PLC.INTERLOCK_PATH");
            spec["workflow"]="other";
            Assert.True((bool)(await session.RawCall("tb_workflow_quality",Args()))["isError"]!);
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        }
        [Fact]
        public async Task InterlockPathsFollowNestedCallSitesAndRequireFreshChecksForRepeats()
        {
            await using var session = new Session(_root,false);
            await session.Initialize();
            var root = JsonNode.Parse(@"                {""metadata"":{""id"":""root""},""nodes"":[
                 {""id"":""guard"",""typeId"":""plc.check"",""properties"":{""tag"":""Gate"",""op"":""eq"",""value"":""1""}},
                 {""id"":""invoke"",""typeId"":""flow.call"",""properties"":{""workflow"":""Station""}}],
                 ""edges"":[{""from"":{""nodeId"":""guard"",""portId"":""true""},""to"":{""nodeId"":""invoke""}}]}")!;
            var subflows = JsonNode.Parse(@"                [{""metadata"":{""id"":""sub"",""name"":""Station""},""graph"":{""nodes"":[{""id"":""start"",""typeId"":""flow.call"",""properties"":{""workflow"":""drive""}}],""edges"":[]}},
                 {""metadata"":{""id"":""drive""},""nodes"":[{""id"":""run"",""typeId"":""plc.write"",""properties"":{""tag"":""Motor""}}],""edges"":[]}]")!;
            var spec = @"{""schema"":""nexa-interlocks/1"",""workflow"":""root"",""rules"":[{""id"":""I1"",""target"":""invoke/start/run"",""signal"":""Gate"",""value"":""1"",""source"":""manual p.5""}]}";
            JsonObject Args() => new() { ["json"]=root.ToJsonString(),["interlocks"]=spec,["subflows"]=subflows.ToJsonString() };
            async Task<JsonArray> Inspect() => (await session.Call("tb_workflow_quality",Args()))["findings"]!.AsArray();
            Assert.Empty(await Inspect());
            root["edges"]![0]!["from"]!["portId"]="false";
            var hit=Assert.Single(await Inspect())!;
            Assert.Equal("PLC.INTERLOCK_PATH",(string?)hit["rule"]);
            Assert.Equal("invoke/start/run",(string?)hit["nodes"]![3]);
            root["edges"]![0]!["from"]!["portId"]="true";
            root["nodes"]![1]!["typeId"]="flow.repeat";
            Assert.Contains("iteration",(string?)Assert.Single(await Inspect())!["reason"]);
            subflows[0]!["graph"]!["nodes"]![0]!["properties"]!["workflow"]="root";
            Assert.Contains(await Inspect(),f=>(string?)f!["rule"]=="PLC.CALL_DEPTH");
            subflows[0]!["graph"]!["nodes"]![0]!["properties"]!["workflow"]="unknown";
            Assert.Contains(await Inspect(),f=>(string?)f!["rule"]=="PLC.CALL_UNKNOWN");
            subflows[1]!["metadata"]!["id"]="SUB";
            Assert.True((bool)(await session.RawCall("tb_workflow_quality",Args()))["isError"]!);
        }

        [Fact]
        public async Task SyntheticCoverageHostAdvertisesOnlyAuthorizedActionsAndPreservesReceipt()
        {
            JsonObject Plan()=>new(){["json"]=LabelProject.Sample(LabelTemplate.Combined),["seed"]=5,["rounds"]=1,["timeoutSeconds"]=10,
                ["excludeCaseIds"]=new JsonArray(NexaTestBench.Links.LabelSuite.Cases.Concat(NexaTestBench.Links.LabelSuite.ExtendedCases).Where(c=>c.Id!="normal").Select(c=>(JsonNode?)JsonValue.Create(c.Id)).ToArray())};
            await using var observer=new Session(_root,false);
            await observer.Initialize();
            var tools=(await observer.CatalogTools())["tools"]!.AsArray();
            var coverageTool=Assert.Single(tools.Where(t=>(string?)t!["name"]=="tb_coverage_plan"));
            Assert.Equal(2,(int)coverageTool!["inputSchema"]!["properties"]!["rounds"]!["maximum"]!);
            Assert.True((bool)coverageTool["annotations"]!["readOnlyHint"]!);
            Assert.DoesNotContain(tools,t=>(string?)t!["name"]=="tb_coverage_run"||(string?)t!["name"]=="tb_coverage_retest");
            var plan=await observer.Call("tb_coverage_plan",Plan());
            Assert.Equal(0,(int)plan["executed"]!);
            Assert.Contains("Synthetic label loopback",(string?)plan["scope"]);
            JsonObject Run(string hash)=>new(){["planFingerprint"]=hash,["requestId"]=Guid.NewGuid().ToString("N"),["confirm"]=true,["resetConfirmed"]=true};
            Assert.True((bool)(await observer.RawCall("tb_coverage_run",Run((string)plan["planFingerprint"]!)))["isError"]!);
            await using var runner=new Session(_root,true);
            await runner.Initialize();
            var enabled=(await runner.CatalogTools())["tools"]!.AsArray();
            Assert.Contains(enabled,t=>(string?)t!["name"]=="tb_coverage_run");
            Assert.Contains(enabled,t=>(string?)t!["name"]=="tb_coverage_retest");
            var own=await runner.Call("tb_coverage_plan",Plan());
            var req=Run((string)own["planFingerprint"]!);
            req["resetConfirmed"]=false;
            Assert.True((bool)(await runner.RawCall("tb_coverage_run",req))["isError"]!);
            req["resetConfirmed"]=true;
            var first=await runner.Call("tb_coverage_run",req);
            Assert.Equal(1,(int)first["passed"]!);
            var again=await runner.Call("tb_coverage_run",req);
            Assert.True(JsonNode.DeepEquals(first["attempts"],again["attempts"]));
            Assert.Single(again["attempts"]!.AsArray());
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        }

        [Fact]
        public async Task LabelProcessRequiresOptInAndPreservesTwoDistinctReceiptsAcrossRetry()
        {
            string json=LabelProject.Sample(LabelTemplate.Combined);
            var args=new JsonObject {["json"]=json,["confirm"]=true,["caseId"]="line-normal"};
            await using var observer=new Session(_root,false);
            await observer.Initialize();
            Assert.True((bool)(await observer.RawCall("tb_label_case",args))["isError"]!);
            var plan=await observer.Call("tb_label_plan",new(){["json"]=json});
            await using var runner=new Session(_root,true);
            await runner.Initialize();
            foreach(var row in plan["cases"]!.AsArray().Concat(plan["extendedCases"]!.AsArray()))
            {
                args["caseId"]=(string)row!["id"]!;
                var result=await runner.Call("tb_label_case",args);
                Assert.True((bool)result["passed"]!,result.ToJsonString());
            }
            args["secondCode"]="LOT-204";args["readerTrigger"]="||>SCAN";args["feedMode"]="sensor-retry";
            foreach(string id in new[]{"line-normal","line-misread","line-reconnect"})
            {
                args["caseId"]=id;
                var result=await runner.Call("tb_label_case",args);
                Assert.Equal(id=="line-misread"?1:2,(int)result["good"]!);
                string trace = result["cycle"]!.ToJsonString();
                Assert.DoesNotContain("LOT-204",trace);
                Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
                File.WriteAllText(Path.Combine(_root,"measured.json"),trace);
                var timing = await runner.Call("tb_cycle_analysis",new(){["path"]="measured.json"});
                Assert.True(JsonNode.DeepEquals(timing,result["analysis"]));
                var updates = result["events"]!.AsArray().SelectMany(e=>e!["completed"]!.AsArray()).ToArray();
                Assert.Equal(result["cycle"]!["segments"]!.AsArray().Count, updates.Length);
                for (int i=0;i<updates.Length;i++)
                    Assert.True(JsonNode.DeepEquals(result["cycle"]!["segments"]![i],updates[i]));
                Assert.Equal(trace,File.ReadAllText(Path.Combine(_root,"measured.json")));
                File.Delete(Path.Combine(_root,"measured.json"));
                Assert.Equal(id!="line-misread",(bool)timing["eligible"]!);
                var rows = timing["timeline"]!.AsArray();
                foreach (var device in new[]{"printer","reader"})
                    Assert.Equal(2,rows.Count(r=>(string?)r!["kind"]=="Communication" && (string?)r["device"]==device));
                Assert.Equal(id=="line-reconnect"?1:0,rows.Count(r=>(string?)r!["kind"]=="Retry" && (string?)r["device"]=="reader"));
                var retry = Assert.Single(rows.Where(r=>(string?)r!["kind"]=="Retry" && (string?)r["device"]=="sensor-mock"));
                Assert.True((long)retry!["durationUs"]! > 0);
                Assert.Equal(id=="line-reconnect"?11:10,rows.Count);
                Assert.Equal(0,(int)result["pending"]!);
                var events=result["events"]!.AsArray();
                Assert.Single(events,e=>(string?)e!["state"]=="timeout");
                Assert.Equal(2,events.Where(e=>(string?)e!["device"]=="printer").Select(e=>(int)e!["label"]!).Distinct().Count());
                Assert.Equal(2,events.Where(e=>(string?)e!["state"] is "OK" or "NG").Select(e=>(string)e!["job"]!).Distinct().Count());
            }
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task CatalogV2MatchesListedToolSchemasAndDoesNotOfferExecution(bool execution)
        {
            await using var session=new Session(_root,execution);
            await session.Initialize();
            var tools=(await session.CatalogTools())["tools"]!.AsArray();
            var catalog=await session.Call("authoring_catalog",new JsonObject());
            Assert.Equal(1,(int)catalog["version"]!); // Preserve old clients.
            Assert.Equal("nexa-authoring/2",(string?)catalog["schema"]);
            var skills=catalog["items"]!.AsArray();
            Assert.Contains(skills,s=>(string?)s?["artifactKind"]=="scenario");
            Assert.Contains(skills,s=>(string?)s?["artifactKind"]=="specification");
            var review=Assert.Single(skills.SelectMany(s=>s!["capabilities"]!.AsArray()).Where(c=>(string?)c?["tool"]=="tb_spec_review"));
            Assert.Equal("integer",(string?)review!["requestSchema"]!["properties"]!["selectedRows"]!["items"]!["type"]);
            foreach(var item in skills)
            foreach(var c in item!["capabilities"]!.AsArray())
            {
                var listed=Assert.Single(tools.Where(t=>(string?)t?["name"]==(string?)c?["tool"]));
                Assert.True((bool)listed!["annotations"]!["readOnlyHint"]!);
                Assert.True(JsonNode.DeepEquals(listed["inputSchema"],c!["requestSchema"]));
                Assert.Contains((string?)c["operation"],new[]{"read","discover","preview","check"});
                Assert.Equal("object",(string?)c["receiptSchema"]!["type"]);
                if((string?)c["operation"]=="check") Assert.Contains(c["receiptSchema"]!["required"]!.AsArray(),r=>(string?)r=="workflowValid");
                Assert.False((bool)c["requiresExactRevision"]!); // Preview only, no authority or revision claim.
            }
            Assert.Empty(Directory.EnumerateFiles(_root));
        }


        [Fact]
        public async Task Stdio_initialize_and_tools_list_do_not_run_or_expose_run_by_default()
        {
            using var input = new StringReader(@"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{""protocolVersion"":""2025-06-18""}}
{""jsonrpc"":""2.0"",""method"":""notifications/initialized""}
{""jsonrpc"":""2.0"",""id"":2,""method"":""tools/list""}");
            using var output = new StringWriter();
            await McpHost.RunAsync(_root, false, input, output, CancellationToken.None);
            var responses = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => JsonNode.Parse(s)!).ToArray();
            Assert.Equal(2, responses.Length);
            Assert.Equal("2025-06-18", (string?)responses[0]["result"]!["protocolVersion"]);
            var tools = responses[1]["result"]!["tools"]!.AsArray();
            Assert.Contains(tools, t => (string?)t!["name"] == "tb_validate");
            Assert.Contains(tools, t => (string?)t!["name"] == "tb_workflow_export" && (bool)t["annotations"]!["readOnlyHint"]!);
            foreach (string name in new[] { "tb_validate_draft", "tb_diagnose", "tb_retest_plan", "tb_import_native" })
                Assert.Contains(tools, t => (string?)t!["name"] == name && (bool)t["annotations"]!["readOnlyHint"]!);
            Assert.DoesNotContain(tools, t => (string?)t!["name"] == "tb_run_start");
            Assert.DoesNotContain(tools, t => (string?)t!["name"] == "tb_run_retest");
        }

        [Fact]
        public async Task Discovery_supports_repository_native_samples_and_portable_profiles()
        {
            string samples = Path.Combine(_root, "samples", "testbench");
            string profiles = Path.Combine(_root, "profiles");
            Directory.CreateDirectory(samples);
            Directory.CreateDirectory(profiles);
            File.WriteAllText(Path.Combine(samples, "sample.json"), Sample("127.0.0.1:7000"));
            File.WriteAllText(Path.Combine(profiles, "portable.json"), Sample("127.0.0.1:7000"));
            await using var session = new Session(_root, false);
            await session.Initialize();
            var result = await session.Call("tb_profiles", new());
            string[] paths = result["profiles"]!.AsArray()
                .Select(p => ((string)p!["path"]!).Replace('\\', '/')).ToArray();
            Assert.Contains("samples/testbench/sample.json", paths);
            Assert.Contains("profiles/portable.json", paths);
        }
        [Theory]
        [InlineData("../outside.json")]
        [InlineData("C:/Windows/win.ini")]
        [InlineData("file.json:stream")]
        public void Path_policy_denies_outside_or_special_paths(string path)
        {
            Assert.ThrowsAny<Exception>(() => new McpWorkspace(_root).File(path, mustExist: false));
        }

        [Theory]
        [InlineData("127.0.0.1", true)]
        [InlineData("127.0.0.2", false)]
        [InlineData("::1", false)]
        [InlineData("localhost", false)]
        [InlineData("0.0.0.0", false)]
        [InlineData("192.0.2.1", false)]
        public void Execution_accepts_only_exact_literal_ipv4_loopback(string host, bool allowed)
            => Assert.Equal(allowed, McpWorkspace.IsLocalHost(host));
        [Fact]
        public async Task Tool_call_validates_and_plans_without_writing_or_connecting()
        {
            File.WriteAllText(Path.Combine(_root, "safe.json"), Sample("192.0.2.20:7000"));
            await using var session = new Session(_root, false);
            await session.Initialize();
            var validated = await session.Call("tb_validate", new() { ["profile"] = "safe.json" });
            Assert.True((bool)validated["valid"]!);
            var plan = await session.Call("tb_plan", new() { ["profile"] = "safe.json", ["mode"] = "test", ["scenario"] = "T1" });
            Assert.Equal(2, plan["steps"]!.AsArray().Count);
            Assert.False((bool)plan["links"]![0]!["localOnly"]!);
            Assert.Single(Directory.EnumerateFiles(_root));
        }

        [Fact]
        public async Task Workflow_export_roundtrips_exact_framework_graph_without_writing_connecting_or_exposing_raw_body()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            const string secret = "SENSITIVE_FRAME_VALUE_01";
            string text = Sample("127.0.0.1:" + port).Replace("\"CMD\"", "\"" + secret + "\"", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(_root, "safe.json"), text);
            await using var session = new Session(_root, false);
            await session.Initialize();
            var args = new JsonObject { ["profile"] = "safe.json", ["mode"] = "test", ["scenario"] = "T1" };
            JsonNode result = await session.Call("tb_workflow_export", args);
            string raw = result.ToJsonString();
            Assert.DoesNotContain(secret, raw, StringComparison.Ordinal);
            Assert.DoesNotContain("127.0.0.1", raw, StringComparison.Ordinal);
            Assert.True((bool)result["adapterContract"]!["requiresPreparedWorkSession"]!);
            Assert.False((bool)result["adapterContract"]!["standaloneExecutable"]!);
            Profile profile = ProfileFile.Read(text).Profile!;
            var plan = new ScenarioPlan(profile, profile.Modes.Single(), profile.Scenarios.Single());
            var imported = ScenarioWorkflowCompiler.Import(plan, Encoding.UTF8.GetBytes(result["workflow"]!.ToJsonString()));
            Assert.Equal(ScenarioWorkflowCompiler.Compile(plan).ExportUtf8().ToArray(), imported.ExportUtf8().ToArray());
            Assert.False(listener.Pending());
            Assert.Single(Directory.EnumerateFileSystemEntries(_root));
            args["mode"] = "missing";
            Assert.True((bool)(await session.RawCall("tb_workflow_export", args))["isError"]!);
            args["mode"] = "test";
            args["scenario"] = "missing";
            Assert.True((bool)(await session.RawCall("tb_workflow_export", args))["isError"]!);
        }
        [Fact]
        public async Task Workflow_export_rejects_a_large_valid_scenario_instead_of_returning_truncated_json()
        {
            var document = JsonNode.Parse(Sample("127.0.0.1:7000"))!;
            var original = document["scenarios"]![0]!["steps"]!.AsArray();
            var expanded = new JsonArray();
            for (int i = 0; i < 130; i++)
            {
                var request = original[0]!.DeepClone(); request["t"] = i * 2;
                var reply = original[1]!.DeepClone(); reply["t"] = i * 2 + 0.4;
                expanded.Add(request); expanded.Add(reply);
            }
            document["scenarios"]![0]!["steps"] = expanded;
            string text = document.ToJsonString();
            var parsed = ProfileFile.Read(text);
            Assert.True(parsed.Profile is not null, string.Join("; ", parsed.Problems));
            File.WriteAllText(Path.Combine(_root, "large.json"), text);
            await using var session = new Session(_root, false);
            await session.Initialize();
            var args = new JsonObject { ["profile"] = "large.json", ["mode"] = "test", ["scenario"] = "T1" };
            var result = await session.RawCall("tb_workflow_export", args);
            Assert.True((bool)result["isError"]!);
            Assert.Contains("256-node export limit", result["content"]![0]!["text"]!.ToString());
            Assert.Single(Directory.EnumerateFileSystemEntries(_root));
        }
        [Fact]
        public async Task Explicit_run_opt_in_still_refuses_remote_normal_scenario_without_opening_socket()
        {
            File.WriteAllText(Path.Combine(_root, "safe.json"), Sample("192.0.2.20:7000"));
            await using var session = new Session(_root, true);
            await session.Initialize();
            JsonNode result = await session.RawCall("tb_run_start", new() { ["profile"] = "safe.json", ["mode"] = "test", ["scenario"] = "T1", ["confirm"] = true });
            Assert.True((bool)result["isError"]!);
            Assert.Contains("127.0.0.1", result["content"]![0]!["text"]!.ToString());
            Assert.False(Directory.Exists(Path.Combine(_root, "mcp-results")));
        }

        [Fact]
        public async Task Unknown_tool_argument_and_disabled_execution_are_refused()
        {
            await using var session = new Session(_root, false);
            await session.Initialize();
            Assert.True((bool)(await session.RawCall("tb_profiles", new() { ["allow"] = "192.0.2.20" }))["isError"]!);
            Assert.True((bool)(await session.RawCall("tb_run_start", new()))["isError"]!);
        }

        [Fact]
        public async Task Draft_requires_confirmation_and_never_overwrites()
        {
            await using var session = new Session(_root, false);
            await session.Initialize();
            string json = Sample("127.0.0.1:7000");
            var args = new JsonObject { ["path"] = "draft.json", ["json"] = json, ["confirm"] = false };
            Assert.True((bool)(await session.RawCall("tb_create_draft", args))["isError"]!);
            Assert.False(File.Exists(Path.Combine(_root, "draft.json")));
            args["confirm"] = true;
            Assert.True((bool)(await session.Call("tb_create_draft", args))["created"]!);
            Assert.True((bool)(await session.RawCall("tb_create_draft", args))["isError"]!);
            Assert.Equal(json, File.ReadAllText(Path.Combine(_root, "draft.json")));
        }

        [Fact]
        public void Effective_machine_override_is_guarded_before_connection()
        {
            string path = Path.Combine(_root, "safe.json"), linkFile = Path.Combine(_root, "links.json");
            File.WriteAllText(path, Sample("127.0.0.1:7000"));
            File.WriteAllText(linkFile, "{\"fixture/test/cmd\":{\"host\":\"0.0.0.0\"}}");
            using var stop = new CancellationTokenSource();
            var run = new CliRun(TextWriter.Null, TextWriter.Null, linkFile, stop.Token, mcpLocalOnly: true);
            Assert.Throws<McpPolicyException>(() => run.Start(new[] { path, "--mode", "test", "--scenario", "T1", "--out", Path.Combine(_root, "result") }));
        }

        [Fact]
        public async Task Local_run_cancels_and_does_not_report_pass()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            File.WriteAllText(Path.Combine(_root, "safe.json"), Sample("127.0.0.1:" + port));
            await using var session = new Session(_root, true);
            await session.Initialize();
            var run = await session.Call("tb_run_start", new() { ["profile"] = "safe.json", ["mode"] = "test", ["scenario"] = "T1", ["confirm"] = true, ["timeoutSeconds"] = 10 });
            string id = (string)run["runId"]!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
            await session.Call("tb_run_cancel", new() { ["runId"] = id });
            JsonNode status;
            do
            {
                await Task.Delay(50, timeout.Token);
                status = await session.Call("tb_run_status", new() { ["runId"] = id });
            } while ((string?)status["state"] == "running");
            Assert.Equal("cancelled", (string?)status["state"]);
        }

        [Fact]
        public async Task Draft_validation_compiles_inline_profile_without_file_or_socket_actions()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            await using var session = new Session(_root, false);
            await session.Initialize();
            var args = new JsonObject { ["json"] = Sample("127.0.0.1:" + port), ["mode"] = "test", ["scenario"] = "T1" };
            JsonNode valid = await session.Call("tb_validate_draft", args);
            Assert.True((bool)valid["valid"]!);
            Assert.True((bool)valid["workflowValid"]!);
            Assert.True((bool)valid["localRunEligible"]!);
            Assert.Equal(2, (int)valid["visibleSteps"]!);
            Assert.False(listener.Pending());
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
            args["json"] = Sample("192.0.2.20:7000");
            JsonNode remote = await session.Call("tb_validate_draft", args);
            Assert.True((bool)remote["workflowValid"]!);
            Assert.False((bool)remote["localRunEligible"]!);
            args["json"] = "{}";
            JsonNode invalid = await session.Call("tb_validate_draft", args);
            Assert.False((bool)invalid["valid"]!);
            Assert.False((bool)invalid["workflowValid"]!);
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        }

        [Fact]
        public async Task Diagnosis_returns_matched_step_evidence_not_raw_payload_and_forged_result_cannot_retest()
        {
            string profile = Sample("127.0.0.1:7000");
            File.WriteAllText(Path.Combine(_root, "candidate.json"), profile);
            string folder = Directory.CreateDirectory(Path.Combine(_root, "prior")).FullName;
            string time = "2026-12-30T12:00:00+00:00";
            var result = new JsonObject
            {
                ["schema"]="nexa-scenario-result/0.1", ["profile"]="fixture", ["mode"]="test", ["startedAt"]=time, ["exitCode"]=1, ["record"]="record.json",
                ["scenarios"]=new JsonArray(new JsonObject { ["id"]="T1", ["result"]="fail" })
            };
            File.WriteAllText(Path.Combine(folder, "result.json"), result.ToJsonString());
            var record = new JsonObject
            {
                ["schema"]="nexa-scenario-record/0.1", ["profile"]=profile, ["mode"]="test", ["createdAt"]=time,
                ["runs"]=new JsonArray(new JsonObject
                {
                    ["scenario"]="T1", ["over"]=true, ["leftOn"]=new JsonArray(), ["others"]=new JsonArray(),
                    ["steps"]=new JsonArray(
                        new JsonObject { ["index"]=0, ["result"]="Done", ["time"]=0.1 },
                        new JsonObject { ["index"]=1, ["result"]="Fail", ["time"]=0.4, ["why"]="SECRET_REASON", ["content"]=new JsonObject { ["raw"]="SECRET_WIRE" },
                            ["checks"]=new JsonArray(new JsonObject { ["name"]="Field", ["state"]="Different", ["expected"]="SECRET_EXPECTED", ["actual"]="SECRET_ACTUAL" }) })
                })
            };
            File.WriteAllText(Path.Combine(folder, "record.json"), record.ToJsonString());
            await using var session = new Session(_root, true);
            await session.Initialize();
            var diagnosed = await session.Call("tb_diagnose", new() { ["path"]="prior/result.json" });
            Assert.Equal("matched", (string?)diagnosed["recordStatus"]);
            var observation = diagnosed["scenarios"]![0]!["observations"]![0]!;
            Assert.Equal("value-mismatch", (string?)observation["classification"]);
            Assert.Equal(1, (int)observation["differentChecks"]!);
            Assert.DoesNotContain("SECRET_", diagnosed.ToJsonString(), StringComparison.Ordinal);
            Assert.NotEmpty(diagnosed["nextChecks"]!.AsArray());
            Assert.True((bool)diagnosed["definitiveSingleFailure"]!);
            record["runs"]![0]!["leftOn"] = new JsonArray("Ready");
            File.WriteAllText(Path.Combine(folder, "record.json"), record.ToJsonString());
            var residual = await session.Call("tb_diagnose", new() { ["path"]="prior/result.json" });
            Assert.False((bool)residual["definitiveSingleFailure"]!);
            Assert.Equal(1, (int)residual["scenarios"]![0]!["residualSignalCount"]!);
            record["runs"]![0]!["leftOn"] = new JsonArray();
            record["runs"]![0]!["over"] = false;
            File.WriteAllText(Path.Combine(folder, "record.json"), record.ToJsonString());
            var incomplete = await session.Call("tb_diagnose", new() { ["path"]="prior/result.json" });
            Assert.False((bool)incomplete["definitiveSingleFailure"]!);
            record["runs"]![0]!["over"] = true;
            File.WriteAllText(Path.Combine(folder, "record.json"), record.ToJsonString());
            var args = new JsonObject { ["priorResult"]="prior/result.json", ["profile"]="candidate.json", ["mode"]="test", ["scenario"]="T1" };
            var plan = await session.Call("tb_retest_plan", args);
            Assert.False((bool)plan["eligible"]!);
            args["confirm"] = true; args["resetConfirmed"] = true;
            Assert.True((bool)(await session.RawCall("tb_run_retest", args))["isError"]!);
            Assert.False(Directory.Exists(Path.Combine(_root, "mcp-results")));
            result["record"] = "../candidate.json";
            File.WriteAllText(Path.Combine(folder, "result.json"), result.ToJsonString());
            var unsafeResult = await session.Call("tb_diagnose", new() { ["path"]="prior/result.json" });
            Assert.NotEqual("matched", (string?)unsafeResult["recordStatus"]);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Definite_local_failure_retest_requires_reset_and_approval_and_preserves_prior_result(bool draft)
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            File.WriteAllText(Path.Combine(_root, "candidate.json"), Sample("127.0.0.1:" + port));
            await using var session = new Session(_root, true);
            await session.Initialize();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var started = await session.Call("tb_run_start", new() { ["profile"]="candidate.json", ["mode"]="test", ["scenario"]="T1", ["confirm"]=true, ["timeoutSeconds"]=10 });
            string priorId = (string)started["runId"]!;
            using (var peer = await listener.AcceptTcpClientAsync(timeout.Token))
            {
                JsonNode status;
                do
                {
                    await Task.Delay(50, timeout.Token);
                    status = await session.Call("tb_run_status", new() { ["runId"]=priorId });
                } while ((string?)status["state"] == "running");
                Assert.Equal("fail", (string?)status["state"]);
            }
            string relative = (string)started["output"]!;
            string full = Path.Combine(_root, relative);
            byte[] before = File.ReadAllBytes(full);
            var diagnosed = await session.Call("tb_diagnose", new() { ["path"]=relative });
            Assert.Equal("matched", (string?)diagnosed["recordStatus"]);
            Assert.Contains(diagnosed["scenarios"]![0]!["observations"]!.AsArray(), o => o!["classification"]!.ToString() == "missing-response");
            var args = new JsonObject { ["priorResult"]=relative, ["profile"]="candidate.json", ["mode"]="test", ["scenario"]="T1" };
            JsonNode plan = await session.Call("tb_retest_plan", args);
            Assert.True((bool)plan["eligible"]!, plan.ToJsonString());
            File.WriteAllText(Path.Combine(_root, "candidate.json"), Sample("192.0.2.20:7000"));
            JsonNode remote = await session.Call("tb_retest_plan", args);
            Assert.False((bool)remote["eligible"]!);
            File.WriteAllText(Path.Combine(_root, "candidate.json"), Sample("127.0.0.1:" + port));
            args["confirm"] = false; args["resetConfirmed"] = true;
            Assert.True((bool)(await session.RawCall("tb_run_retest", args))["isError"]!);
            args.Remove("resetConfirmed");
            args["confirm"] = true;
            Assert.True((bool)(await session.RawCall("tb_run_retest", args))["isError"]!);
            args["resetConfirmed"] = true;
            File.AppendAllText(full, "\n");
            Assert.True((bool)(await session.RawCall("tb_run_retest", args))["isError"]!);
            File.WriteAllBytes(full, before);
            string original = File.ReadAllText(Path.Combine(_root,"candidate.json"));
            if (draft)
            {
                static string Hash(string text) => RenamePatches.Digest(text);
                args["sourceRevision"] = Hash(original);
                string weaker = original.Replace("ACK","BAD");
                args["candidateJson"] = weaker;
                args["profileRevision"] = Hash(weaker);
                Assert.True((bool)(await session.RawCall("tb_run_retest",args))["isError"]!);
                string fixedTime = original.Replace("0.4,","0.5,");
                Assert.NotEqual(original,fixedTime);
                args["candidateJson"] = fixedTime;
                Assert.True((bool)(await session.RawCall("tb_run_retest",args))["isError"]!);
                args["profileRevision"] = Hash(fixedTime);
                args["breakpoints"] = new JsonArray(0);
                Assert.True((bool)(await session.RawCall("tb_run_retest",args))["isError"]!);
                args.Remove("breakpoints");
                args["sourceRevision"] = Hash(fixedTime);
                Assert.True((bool)(await session.RawCall("tb_run_retest",args))["isError"]!);
                args["sourceRevision"] = Hash(original);
            }
            JsonNode second = await session.Call("tb_run_retest", args);
            Assert.Equal(original,File.ReadAllText(Path.Combine(_root,"candidate.json")));
            if (draft) Assert.Equal((string?)args["profileRevision"],(string?)second["profileRevision"]);
            string secondId = (string)second["runId"]!;
            Assert.NotEqual(priorId, secondId);
            Assert.Equal(priorId, (string?)second["priorRunId"]);
            Assert.Equal(before, File.ReadAllBytes(full));
            using var secondPeer = await listener.AcceptTcpClientAsync(timeout.Token);
            await session.Call("tb_run_cancel", new() { ["runId"]=secondId });
        }

        private const string NativePlc = @"{""version"":""2.0"",""metadata"":{""id"":""reply"",""name"":""Synthetic reply"",""extensions"":{""nexa.plcemu"":{""trigger"":{""on"":""write"",""source"":""client"",""tag"":""REQ"",""item"":""START"",""op"":""eq"",""value"":""1""}}}},
 ""graph"":{""nodes"":[{""id"":""ready"",""typeId"":""plc.write"",""joinPolicy"":""all"",""properties"":{""writes"":""STATUS.READY = 1""},""ports"":[{""id"":""in"",""direction"":""input""},{""id"":""out"",""direction"":""output""}]}],""edges"":[]}}";
        private const string NativeMap = @"<PLCDriver><ItemGroupCollection><ItemGroup Name=""FLAGS""><Item Name=""READY"" Offset=""1"" Points=""1"" Representation=""BIT""/></ItemGroup></ItemGroupCollection><BlockMap>
<Block Name=""REQ"" DeviceCode=""M"" HeadDevice=""100"" Points=""2""><Item Name=""START"" Offset=""0"" Points=""1"" Representation=""BIT""/></Block>
<Block Name=""STATUS"" DeviceCode=""B"" HeadDevice=""1A0"" Points=""16""><ItemGroup Name=""FLAGS""/></Block></BlockMap></PLCDriver>";
        private const string NativeSecs = @"name: Synthetic TC
start: manual
steps:
  - send: S2F41_Start
    reply: S2F42_Ack
    values: true
    set: { RCMD: START }";
        [Fact]
        public async Task DynamicSecs_native_import_MCP_preview_preserves_shape_without_inventing_or_exporting_repeated_values()
        {
            const string scenario="name: Repeat receive\nstart: manual\nsteps:\n  - receive: Event\n    answer: Ack\n    values: true";
            File.WriteAllText(Path.Combine(_root,"repeat.scenario.yaml"),scenario);
            File.WriteAllText(Path.Combine(_root,"repeat.smd"),NexaTestBench.Shared.RepeatedSecsFixture.NativeSmd);
            await using var session=new Session(_root,false);
            await session.Initialize();
            var args=new JsonObject { ["secsScenario"]="repeat.scenario.yaml",["secsSmd"]="repeat.smd",["secsOwner"]="tcHost",["secsT3Seconds"]=3 };
            JsonNode converted=await session.Call("tb_import_native",args);
            Assert.True((bool)converted["valid"]!,converted.ToJsonString());
            Assert.True((bool)converted["workflowValid"]!);
            Assert.True((bool)converted["requiresReview"]!);
            Assert.False((bool)converted["saved"]!);
            Assert.False((bool)converted["executed"]!);
            string draft=(string)converted["draftJson"]!;
            Assert.NotNull(ProfileFile.Read(draft).Profile);
            JsonNode observed=JsonNode.Parse(draft)!["scenarios"]![0]!["steps"]![0]!;
            Assert.Equal("nativeShape",(string?)observed["secsMatch"]);
            Assert.Null(observed["items"]);
            Assert.DoesNotContain("LOT-A",converted.ToJsonString());
            Assert.DoesNotContain("LOT-B",converted.ToJsonString());
            Assert.Equal(2,Directory.EnumerateFileSystemEntries(_root).Count());
        }

        [Fact]
        public async Task RepeatedSecs_native_import_MCP_is_validated_preview_only_with_indexed_values()
        {
            const string scenario = NexaTestBench.Shared.RepeatedSecsFixture.NativeScenario;
            const string smd = NexaTestBench.Shared.RepeatedSecsFixture.NativeSmd;
            File.WriteAllText(Path.Combine(_root, "repeat.scenario.yaml"), scenario);
            File.WriteAllText(Path.Combine(_root, "repeat.smd"), smd);
            await using var session = new Session(_root, false);
            await session.Initialize();
            var args = new JsonObject { ["secsScenario"]="repeat.scenario.yaml", ["secsSmd"]="repeat.smd", ["secsOwner"]="clientEquipment", ["secsT3Seconds"]=3 };
            JsonNode converted = await session.Call("tb_import_native", args);
            Assert.True((bool)converted["valid"]!, converted.ToJsonString());
            Assert.True((bool)converted["workflowValid"]!);
            Assert.True((bool)converted["requiresReview"]!);
            Assert.False((bool)converted["saved"]!);
            Assert.False((bool)converted["executed"]!);
            string draft = (string)converted["draftJson"]!;
            Assert.NotNull(ProfileFile.Read(draft).Profile);
            Assert.Contains("REPORTS[1].VALUE", draft);
            Assert.Contains("REPORTS[2].VALUE", draft);
            Assert.Equal(2,Directory.EnumerateFileSystemEntries(_root).Count());
        }

        private const string NativeSmd = @"<SECSMessage>
<S2F41_Start><Header><MessageName>S2F41_Start</MessageName><Stream>2</Stream><Function>41</Function><Direction>H-&gt;E</Direction><Wait>True</Wait></Header><DataItem><L ItemName="""" Count=""2"" Fixed=""True""><A ItemName=""RCMD"" Count=""10"" Fixed=""False"">DEMO_START</A><L ItemName="""" Count=""0"" Fixed=""True""/></L></DataItem></S2F41_Start>
<S2F42_Ack><Header><MessageName>S2F42_Ack</MessageName><Stream>2</Stream><Function>42</Function><Direction>H&lt;-E</Direction><Wait>False</Wait></Header><DataItem><L ItemName="""" Count=""2"" Fixed=""True""><B ItemName=""HCACK"" Count=""1"" Fixed=""True"">0x00</B><L ItemName="""" Count=""0"" Fixed=""True""/></L></DataItem></S2F42_Ack>
</SECSMessage>";

        [Fact]
        public async Task Native_import_preview_validates_both_protocols_and_never_writes_or_runs()
        {
            File.WriteAllText(Path.Combine(_root, "reply.workflow"), NativePlc);
            File.WriteAllText(Path.Combine(_root, "map.xml"), NativeMap);
            File.WriteAllText(Path.Combine(_root, "scenario.yml"), NativeSecs);
            File.WriteAllText(Path.Combine(_root, "messages.smd"), NativeSmd);
            using var plcListener = new TestListener(System.Net.IPAddress.Loopback, 0);
            using var secsListener = new TestListener(System.Net.IPAddress.Loopback, 0);
            plcListener.Start(); secsListener.Start();
            string plcAddress = $"127.0.0.1:{((System.Net.IPEndPoint)plcListener.LocalEndpoint).Port}";
            string secsAddress = $"127.0.0.1:{((System.Net.IPEndPoint)secsListener.LocalEndpoint).Port}";
            await using var session = new Session(_root, false);
            await session.Initialize();
            var args = new JsonObject
            {
                ["plcWorkflow"]="reply.workflow", ["plcMap"]="map.xml", ["secsScenario"]="scenario.yml", ["secsSmd"]="messages.smd",
                ["order"]="plcThenSecs", ["secsOwner"]="tcHost", ["secsT3Seconds"]=3,
                ["plcAddress"]=plcAddress, ["secsAddress"]=secsAddress
            };
            JsonNode converted = await session.Call("tb_import_native", args);
            Assert.True((bool)converted["valid"]!, converted.ToJsonString());
            Assert.True((bool)converted["workflowValid"]!);
            Assert.True((bool)converted["requiresReview"]!);
            Assert.False((bool)converted["saved"]!);
            Assert.False((bool)converted["executed"]!);
            Assert.Equal(4, converted["sources"]!.AsArray().Count);
            Assert.Equal(4, converted["steps"]!.AsArray().Count);
            var read = ProfileFile.Read((string)converted["draftJson"]!);
            Assert.NotNull(read.Profile);
            Assert.Equal("M100", read.Profile!.Signals["REQ.START"]);
            Assert.Equal("B1A1", read.Profile.Signals["STATUS.READY"]);
            Assert.Equal(4, read.Profile.Scenarios.Single().Steps.Count);
            Assert.DoesNotContain(_root.Replace("\\", "\\\\"), converted.ToJsonString(), StringComparison.OrdinalIgnoreCase);
            Assert.False(plcListener.Pending());
            Assert.False(secsListener.Pending());
            Assert.Equal(4, Directory.EnumerateFileSystemEntries(_root).Count());
            args.Remove("order");
            var unordered = await session.Call("tb_import_native", args);
            Assert.False((bool)unordered["valid"]!);
            Assert.Null(unordered["draftJson"]);
            args["explicitStepOrder"]=new JsonArray();
            var locations=await session.Call("tb_import_native",args);
            Assert.False((bool)locations["valid"]!);
            Assert.Equal(4,locations["requiredStepOrder"]!.AsArray().Count);
            args["explicitStepOrder"]=new JsonArray("plc-workflow:metadata.extensions.nexa.plcemu.trigger","secs-scenario:steps[0].primary","secs-scenario:steps[0].secondary","plc-workflow:node:ready");
            var interleaved=await session.Call("tb_import_native",args);
            Assert.True((bool)interleaved["valid"]!,interleaved.ToJsonString());
            Assert.Equal("S2F41",ProfileFile.Read((string)interleaved["draftJson"]!).Profile!.Scenarios[0].Steps[1].Message);
            args["order"]="plcThenSecs";
            Assert.False((bool)(await session.Call("tb_import_native",args))["valid"]!);
            args.Remove("explicitStepOrder");
            args["order"]="plcThenSecs";
            args["secsAddress"]="192.0.2.20:5000";
            var remote = await session.Call("tb_import_native", args);
            Assert.False((bool)remote["valid"]!);
            Assert.Null(remote["draftJson"]);
        }

        [Fact]
        public async Task Native_import_rejects_traversal_wrong_extension_large_file_and_missing_explicit_t3()
        {
            File.WriteAllText(Path.Combine(_root, "reply.workflow"), NativePlc);
            File.WriteAllText(Path.Combine(_root, "map.xml"), NativeMap);
            File.WriteAllText(Path.Combine(_root, "wrong.txt"), NativePlc);
            File.WriteAllText(Path.Combine(_root, "scenario.yaml"), NativeSecs);
            File.WriteAllText(Path.Combine(_root, "messages.smd"), NativeSmd);
            using (var big = File.Create(Path.Combine(_root, "large.workflow"))) big.SetLength(McpWorkspace.MaximumFileBytes + 1L);
            await using var session = new Session(_root, false);
            await session.Initialize();
            foreach (string path in new[] { "../reply.workflow", "C:/Windows/reply.workflow", "wrong.txt", "large.workflow", "reply.workflow:stream" })
                Assert.True((bool)(await session.RawCall("tb_import_native", new() { ["plcWorkflow"]=path, ["plcMap"]="map.xml" }))["isError"]!);
            Assert.True((bool)(await session.RawCall("tb_import_native", new() { ["secsScenario"]="scenario.yaml", ["secsSmd"]="messages.smd", ["secsOwner"]="tcHost" }))["isError"]!);
            Assert.False(Directory.Exists(Path.Combine(_root, "mcp-results")));
        }

        [Fact]
        public async Task Native_import_current_public_sample_reports_unsupported_behavior_without_partial_draft()
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "NativeSamples", "lot-start-reply.workflow"), Path.Combine(_root, "lot-start-reply.workflow"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "NativeSamples", "EQ01_PLC_MAP.xml"), Path.Combine(_root, "EQ01_PLC_MAP.xml"));
            await using var session = new Session(_root, false);
            await session.Initialize();
            var result = await session.Call("tb_import_native", new() { ["plcWorkflow"]="lot-start-reply.workflow", ["plcMap"]="EQ01_PLC_MAP.xml" });
            Assert.False((bool)result["valid"]!);
            Assert.Contains(result["diagnostics"]!.AsArray(), d => (string?)d!["code"] == "PLC.NODE_UNSUPPORTED");
            Assert.Null(result["draftJson"]);
            Assert.Equal(2, Directory.EnumerateFileSystemEntries(_root).Count());
        }

        [Fact]
        public async Task Native_import_withholds_draft_with_credential_like_payload()
        {
            File.WriteAllText(Path.Combine(_root, "scenario.yaml"), NativeSecs.Replace("RCMD: START", "Password: PWD1234", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(_root, "messages.smd"), NativeSmd.Replace("RCMD", "Password", StringComparison.Ordinal));
            await using var session = new Session(_root, false);
            await session.Initialize();
            var result = await session.Call("tb_import_native", new() { ["secsScenario"]="scenario.yaml", ["secsSmd"]="messages.smd", ["secsOwner"]="tcHost", ["secsT3Seconds"]=3 });
            Assert.True((bool)result["valid"]!, result.ToJsonString());
            Assert.Null(result["draftJson"]);
            Assert.Equal("possible-credential-content", (string?)result["draftWithheldReason"]);
            Assert.DoesNotContain("PWD1234", result.ToJsonString(), StringComparison.Ordinal);
        }

        private static string GroupSample(string address)
        {
            var root = JsonNode.Parse(Sample(address))!;
            var cases = root["scenarios"]!.AsArray();
            var first = (JsonObject)cases[0]!;
            first["group"] = " Batch ";
            first["steps"]!.AsArray().Insert(0, JsonNode.Parse("{\"t\":0,\"at\":\"cim\",\"label\":\"Info\",\"check\":\"none\",\"text\":\"Informational annotation\",\"skip\":true}"));
            JsonObject second = (JsonObject)first.DeepClone();
            second["id"]="T2"; second["group"]="Batch";
            JsonObject ungrouped = (JsonObject)second.DeepClone();
            ungrouped["id"]="T3"; ungrouped.Remove("group");
            JsonObject other = (JsonObject)second.DeepClone();
            other["id"]="T4"; other["group"]="batch";
            cases.Add(second); cases.Add(ungrouped); cases.Add(other);
            return root.ToJsonString();
        }

        [Fact]
        public async Task Group_preview_is_stable_ordered_and_preserves_static_skip_original_indexes()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            File.WriteAllText(Path.Combine(_root, "group.json"), GroupSample("127.0.0.1:" + port));
            await using var session = new Session(_root, false);
            await session.Initialize();
            var args = new JsonObject { ["profile"]="group.json", ["mode"]="test", ["group"]="Batch", ["skipScenarioIds"]=new JsonArray("T2") };
            JsonNode plan = await session.Call("tb_plan", args);
            Assert.Equal("not-run", (string?)plan["status"]);
            Assert.Equal(new[] { "T1", "T2" }, Strings(plan, "memberIds"));
            Assert.Equal(new[] { "T1" }, Strings(plan, "selectedIds"));
            Assert.Equal(new[] { "T2" }, Strings(plan, "skippedIds"));
            Assert.Equal(new[] { "T1", "T2" }, Strings(plan, "notRunIds"));
            Assert.Equal(new[] { "T1" }, Strings(plan, "eligibleIds"));
            var member = plan["members"]![0]!;
            Assert.Equal(new[] { 0, 1, 2 }, member["originalStepIndexes"]!.AsArray().Select(v => (int)v!));
            Assert.Equal(new[] { 0 }, member["staticSkippedStepIndexes"]!.AsArray().Select(v => (int)v!));
            Assert.Equal("cmd", (string?)member["links"]![0]!["id"]);
            Assert.True((bool)member["links"]![0]!["localOnly"]!);
            Assert.Equal((string?)plan["planFingerprint"], (string?)(await session.Call("tb_plan", args))["planFingerprint"]);
            Assert.False(listener.Pending());
            Assert.Single(Directory.EnumerateFileSystemEntries(_root));
            args["skipScenarioIds"] = new JsonArray("T3");
            Assert.True((bool)(await session.RawCall("tb_plan", args))["isError"]!);
            args.Remove("skipScenarioIds"); args.Remove("group"); args["ungrouped"]=true;
            Assert.Equal(new[] { "T3" }, Strings(await session.Call("tb_plan", args), "memberIds"));
            args.Remove("ungrouped"); args["group"]="batch";
            Assert.Equal(new[] { "T4" }, Strings(await session.Call("tb_plan", args), "memberIds"));
        }

        [Fact]
        public async Task Group_bound_run_rejects_omitted_fingerprint_skipped_case_reset_and_drift_before_socket()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            string profilePath = Path.Combine(_root, "group.json"), json = GroupSample("127.0.0.1:" + port);
            File.WriteAllText(profilePath, json);
            await using var session = new Session(_root, true);
            await session.Initialize();
            var preview = await session.Call("tb_plan", new() { ["profile"]="group.json", ["mode"]="test", ["group"]="Batch", ["skipScenarioIds"]=new JsonArray("T2") });
            string fingerprint = (string)preview["planFingerprint"]!;
            var args = new JsonObject { ["profile"]="group.json", ["mode"]="test", ["scenario"]="T1", ["confirm"]=true, ["timeoutSeconds"]=10 };
            Assert.True((bool)(await session.RawCall("tb_run_start", args))["isError"]!);
            args["planFingerprint"]=fingerprint; args["resetConfirmed"]=true;
            Assert.True((bool)(await session.RawCall("tb_run_start", args))["isError"]!); // missing selector
            args["group"]="batch";
            Assert.True((bool)(await session.RawCall("tb_run_start", args))["isError"]!); // case-sensitive group
            args["group"]="Batch"; args.Remove("resetConfirmed");
            Assert.True((bool)(await session.RawCall("tb_run_start", args))["isError"]!);
            args["resetConfirmed"]=true; args["scenario"]="T2";
            Assert.True((bool)(await session.RawCall("tb_run_start", args))["isError"]!);
            args["scenario"]="T1";
            args["skipScenarioIds"]=new JsonArray("T1");
            Assert.True((bool)(await session.RawCall("tb_run_start", args))["isError"]!);
            args["skipScenarioIds"]=new JsonArray("T2");
            File.WriteAllText(Path.Combine(_root, "other.json"), json);
            args["profile"]="other.json";
            Assert.True((bool)(await session.RawCall("tb_run_start", args))["isError"]!);
            args["profile"]="group.json";
            File.AppendAllText(profilePath, "\n");
            Assert.True((bool)(await session.RawCall("tb_run_start", args))["isError"]!);
            Assert.False(listener.Pending());
            Assert.False(Directory.Exists(Path.Combine(_root, "mcp-results")));
            File.WriteAllText(profilePath, json);
            var started = await session.Call("tb_run_start", args);
            Assert.Equal(fingerprint, (string?)started["planFingerprint"]);
            Assert.Equal("T1", (string?)started["scenario"]);
            string runFolder = Path.GetDirectoryName(Path.GetDirectoryName(Path.Combine(_root, (string)started["output"]!))!)!;
            var receipt = JsonNode.Parse(File.ReadAllText(Path.Combine(runFolder, "group-plan.json")))!;
            Assert.Equal(fingerprint, (string?)receipt["planFingerprint"]);
            Assert.True((bool)receipt["resetConfirmed"]!);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
            await session.Call("tb_run_cancel", new() { ["runId"]=(string)started["runId"]! });
        }

        [Fact]
        public async Task Group_all_skipped_cannot_run_and_cli_group_list_is_not_execution()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            string profile = Path.Combine(_root, "group.json");
            File.WriteAllText(profile, GroupSample("127.0.0.1:" + port));
            await using var session = new Session(_root, true);
            await session.Initialize();
            var preview = await session.Call("tb_plan", new() { ["profile"]="group.json", ["mode"]="test", ["group"]="Batch", ["skipScenarioIds"]=new JsonArray("T1", "T2") });
            Assert.Equal("not-run", (string?)preview["status"]);
            Assert.True((bool)preview["allSkipped"]!);
            Assert.Empty(Strings(preview, "eligibleIds"));
            Assert.True((bool)(await session.RawCall("tb_run_start", new() { ["profile"]="group.json", ["mode"]="test", ["scenario"]="T1", ["confirm"]=true,
                ["resetConfirmed"]=true, ["group"]="Batch", ["planFingerprint"]=(string)preview["planFingerprint"]! }))["isError"]!);
            using var output = new StringWriter(); using var errors = new StringWriter();
            var cli = new CliRun(output, errors, Path.Combine(_root, "unused.json"), CancellationToken.None);
            Assert.Equal(CliRun.SomeOpen, cli.Start(new[] { profile, "--mode", "test", "--group", "Batch", "--skip-scenario", "T1,T2", "--list" }));
            var cliPlan = JsonNode.Parse(output.ToString())!;
            Assert.Equal(Strings(preview, "notRunIds"), Strings(cliPlan, "notRunIds"));
            Assert.Equal((string?)preview["planFingerprint"], (string?)cliPlan["planFingerprint"]);
            Assert.Equal(CliRun.Failed, cli.Start(new[] { profile, "--mode", "test", "--group", "Batch" }));
            Assert.False(listener.Pending());
            Assert.Single(Directory.EnumerateFileSystemEntries(_root));
        }

        [Fact]
        public void Static_skip_cli_rejects_changed_nonliteral_effective_endpoint_before_reach()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            string profile = Path.Combine(_root, "group.json"), overrides = Path.Combine(_root, "links.json");
            File.WriteAllText(profile, GroupSample("127.0.0.1:" + port));
            File.WriteAllText(overrides, "{\"fixture/test/cmd\":{\"host\":\"localhost\"}}");
            using var output = new StringWriter(); using var errors = new StringWriter();
            string resultFolder = Path.Combine(_root, "out");
            var cli = new CliRun(output, errors, overrides, CancellationToken.None);
            int code = cli.Start(new[] { profile, "--mode", "test", "--scenario", "T1", "--out", resultFolder, "--wait", "0.3", "--allow", "localhost" });
            Assert.Equal(CliRun.SomeOpen, code);
            Assert.False(listener.Pending());
            var result = JsonNode.Parse(File.ReadAllText(Path.Combine(resultFolder, "result.json")))!;
            Assert.Equal("not-run", (string?)result["scenarios"]![0]!["result"]);
            Assert.Contains("SKIP", (string?)result["scenarios"]![0]!["why"]);
            Assert.False(File.Exists(Path.Combine(resultFolder, "wire-T1.jsonl")));
        }

        [Fact]
        public async Task New_group_preview_blocks_an_older_definitive_failure_retest_for_excluded_case()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var profile = JsonNode.Parse(GroupSample("127.0.0.1:" + port))!;
            foreach (JsonObject scenario in profile["scenarios"]!.AsArray().OfType<JsonObject>())
                scenario["steps"]!.AsArray().RemoveAt(0); // a definite fail, not a static skip/unchecked run
            File.WriteAllText(Path.Combine(_root, "group.json"), profile.ToJsonString());
            await using var session = new Session(_root, true);
            await session.Initialize();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var first = await session.Call("tb_run_start", new() { ["profile"]="group.json", ["mode"]="test", ["scenario"]="T1", ["confirm"]=true, ["timeoutSeconds"]=10 });
            using (var peer = await listener.AcceptTcpClientAsync(timeout.Token))
            {
                JsonNode status;
                do
                {
                    await Task.Delay(50, timeout.Token);
                    status = await session.Call("tb_run_status", new() { ["runId"]=(string)first["runId"]! });
                } while ((string?)status["state"] == "running");
                Assert.Equal("fail", (string?)status["state"]);
            }
            var args = new JsonObject { ["priorResult"]=(string)first["output"]!, ["profile"]="group.json", ["mode"]="test", ["scenario"]="T1" };
            Assert.True((bool)(await session.Call("tb_retest_plan", args))["eligible"]!);
            var group = await session.Call("tb_plan", new() { ["profile"]="group.json", ["mode"]="test", ["group"]="Batch", ["skipScenarioIds"]=new JsonArray("T1") });
            Assert.False((bool)(await session.Call("tb_retest_plan", args))["eligible"]!);
            args["confirm"]=true; args["resetConfirmed"]=true;
            Assert.True((bool)(await session.RawCall("tb_run_retest", args))["isError"]!);
            args["group"]="Batch"; args["planFingerprint"]=(string)group["planFingerprint"]!;
            Assert.True((bool)(await session.RawCall("tb_run_retest", args))["isError"]!);
            Assert.False(listener.Pending());
            Assert.Single(Directory.GetDirectories(Path.Combine(_root, "mcp-results")));
        }

        [Fact]
        public async Task Canonical_map_preview_requires_both_revisions_and_refuses_changed_bytes_without_network()
        {
            using var listener=new TestListener(System.Net.IPAddress.Loopback,0);
            listener.Start();
            int port=((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            string profile=Path.Combine(_root,"bound.json"),map=Path.Combine(_root,"native.xml");
            var node=JsonNode.Parse(Sample("127.0.0.1:"+port))!.AsObject();
            var link=node["links"]![0]!.AsObject();
            link["kind"]="mc3e";link["signals"]=true;link["nativeDefinition"]="native.xml";
            node["nativePlcBindings"]=JsonNode.Parse(@"{""version"":1,""references"":[{""alias"":""Data.Quantity"",""linkId"":""cmd"",""deviceId"":""EQ01"",""block"":""Data"",""item"":""Quantity"",""kind"":""typed""}]}");
            node["messages"]=new JsonObject();
            node["scenarios"]![0]!["steps"]=JsonNode.Parse(@"[{""t"":0,""from"":""cim"",""to"":""eqp"",""plcItem"":""Data.Quantity"",""plcValue"":""42"",""text"":""Quantity""},{""t"":1,""at"":""eqp"",""label"":""Verify"",""text"":""Verify"",""ask"":""OK?""}]");
            File.WriteAllText(profile,node.ToJsonString());
            const string xml=@"<PLCDriver><BlockMap><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""18608"" Points=""1""><Item Name=""Quantity"" Offset=""0"" Points=""1"" Representation=""I""/></Block></BlockMap></PLCDriver>";
            File.WriteAllText(map,xml);
            await using var session=new Session(_root,true);await session.Initialize();
            var args=new JsonObject {["profile"]="bound.json",["mode"]="test",["scenario"]="T1"};
            var preview=await session.Call("tb_plan",args);
            Assert.Equal("D18608",(string?)preview["nativeMapFields"]![0]!["address"]);
            Assert.Equal(64,((string)preview["profileRevision"]!).Length);
            Assert.Equal(64,((string)preview["effectiveBindingRevision"]!).Length);
            args["confirm"]=true;
            Assert.True((bool)(await session.RawCall("tb_run_start",args))["isError"]!);
            args["profileRevision"]=preview["profileRevision"]!.DeepClone();
            args["effectiveBindingRevision"]=preview["effectiveBindingRevision"]!.DeepClone();
            DateTime timestamp=File.GetLastWriteTimeUtc(map);
            File.WriteAllText(map,xml.Replace("18608","18609"));File.SetLastWriteTimeUtc(map,timestamp);
            Assert.True((bool)(await session.RawCall("tb_run_start",args))["isError"]!);
            Assert.False(listener.Pending());
            Assert.False(Directory.Exists(Path.Combine(_root,"mcp-results")));
            args.Remove("confirm");args.Remove("profileRevision");args.Remove("effectiveBindingRevision");
            var fresh=await session.Call("tb_plan",args);
            Assert.Equal((string?)preview["profileRevision"],(string?)fresh["profileRevision"]);
            Assert.NotEqual((string?)preview["effectiveBindingRevision"],(string?)fresh["effectiveBindingRevision"]);
            Assert.Equal("D18609",(string?)fresh["nativeMapFields"]![0]!["address"]);
        }
        private static string[] Strings(JsonNode value, string key) => value[key]!.AsArray().Select(v => (string)v!).ToArray();

        private static string Sample(string address) => @"{
  ""schema"": ""nexa-scenario/0.1"", ""id"": ""fixture"", ""name"": ""Fixture"",
  ""participants"": [{""id"":""cim"",""name"":""CIM""},{""id"":""eqp"",""name"":""EQP""}],
  ""modes"": [{""id"":""test"",""name"":""Test"",""target"":[""eqp""],""hide"":[],""caution"":false}],
  ""links"": [{""id"":""cmd"",""name"":""Command"",""client"":""cim"",""server"":""eqp"",""kind"":""tcp"",""address"":""ADDRESS""}],
  ""signals"": {},
  ""messages"": {""STAT"":{""kind"":""frame"",""title"":""Status"",""fields"":[""Command""]}},
  ""scenarios"": [{""id"":""T1"",""name"":""Status"",""goal"":""Status test"",""steps"":[
      {""t"":0,""from"":""cim"",""to"":""eqp"",""msg"":""STAT"",""frame"":{""dir"":""REQ"",""result"":0,""body"":""CMD""},""text"":""Request""},
      {""t"":0.4,""from"":""eqp"",""to"":""cim"",""reply"":true,""msg"":""STAT"",""frame"":{""dir"":""REP"",""result"":0,""body"":""ACK""},""text"":""Reply"",""expect"":""Reply"", ""limit"":""3초""}
  ]}]
}".Replace("ADDRESS", address, StringComparison.Ordinal);

        private sealed class Session : IAsyncDisposable
        {
            private readonly Input _input = new();
            private readonly Output _output = new();
            private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(30));
            private readonly Task _task;
            private int _id;
            public Session(string root, bool execution) => _task = McpHost.RunAsync(root, execution, _input, _output, _stop.Token);
            public Task<JsonNode> CatalogTools() => Request("tools/list",new JsonObject());
            public async Task Initialize() => await Request("initialize", new() { ["protocolVersion"] = "2025-06-18" });
            public async Task<JsonNode> RawCall(string name, JsonObject args) => await Request("tools/call", new() { ["name"] = name, ["arguments"] = args.DeepClone() });
            public async Task<JsonNode> Call(string name, JsonObject args)
            {
                JsonNode result = await RawCall(name, args);
                Assert.False((bool)result["isError"]!, result["content"]![0]!["text"]!.ToString());
                return JsonNode.Parse(result["content"]![0]!["text"]!.ToString())!;
            }
            private async Task<JsonNode> Request(string method, JsonObject args)
            {
                int id = ++_id;
                _input.Send(new JsonObject { ["jsonrpc"]="2.0", ["id"]=id, ["method"]=method, ["params"]=args }.ToJsonString() + "\n");
                var reply = JsonNode.Parse(await _output.Lines.Reader.ReadAsync(_stop.Token))!;
                Assert.Equal(id, (int)reply["id"]!);
                return reply["result"]!;
            }
            public async ValueTask DisposeAsync()
            {
                _input.End();
                await _task.WaitAsync(TimeSpan.FromSeconds(10));
                _stop.Dispose();
            }

            private sealed class Input : TextReader
            {
                private readonly System.Threading.Channels.Channel<char> _channel = System.Threading.Channels.Channel.CreateUnbounded<char>();
                public void Send(string value) { foreach (char c in value) _channel.Writer.TryWrite(c); }
                public void End() => _channel.Writer.TryComplete();
                public override async Task<int> ReadAsync(char[] buffer, int index, int count)
                {
                    if (!await _channel.Reader.WaitToReadAsync()) return 0;
                    if (_channel.Reader.TryRead(out char c)) { buffer[index] = c; return 1; }
                    return 0;
                }
            }

            private sealed class Output : TextWriter
            {
                public readonly System.Threading.Channels.Channel<string> Lines = System.Threading.Channels.Channel.CreateUnbounded<string>();
                public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
                public override Task WriteLineAsync(string? value) { Lines.Writer.TryWrite(value!); return Task.CompletedTask; }
            }
        }
    }
}
