using System.Text;
using System.Net;
using System.Net.Sockets;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using System.Text.Json.Nodes;
using NexaTestBench.Core;
using Xunit;
namespace NexaTestBench.Cli.Tests;

public sealed class McpHostTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("work-mcp-test-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task Label_ports_are_preflighted_and_partial_start_is_reversible()
    {
        var project=BenchProject.Create(_root,"line",[],template:LabelTemplate.Combined);
        var text=File.ReadAllText(ProfileFile.BundledPaths(project.Profiles).Single());
        await using var mcp=new Session(_root,true);
        await mcp.Initialize();
        var conflict=await mcp.RawCall("tb_label_plan",new JsonObject {["json"]=text.Replace(":10023",":9100")});
        Assert.True((bool)conflict["isError"]!);
        string detail=(string)conflict["content"]![0]!["text"]!;
        Assert.Contains("9100",detail);
        Assert.Contains("zpl",detail);
        Assert.Contains("dmcc",detail);

        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var occupied=new TcpListener(IPAddress.Loopback,0);
        occupied.ExclusiveAddressUse=true;
        occupied.Start();
        int reader=((IPEndPoint)occupied.LocalEndpoint).Port;
        using var probe=new TcpListener(IPAddress.Loopback,0);
        probe.Start();
        int printer=((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var profile=ProfileFile.Read(text).Profile!;
        var links=LinkSetup.For(profile,profile.Modes.Single()).OrderBy(s=>s.Link.Id=="zpl"?0:1).ToArray();
        links[0].Set(LinkSetup.PortField,printer.ToString());
        links[1].Set(LinkSetup.PortField,reader.ToString());
        await using var line=new LabelSession(links,"||>TRIGGER ON",null);
        var error=await Assert.ThrowsAsync<LabelStartException>(()=>line.StartAsync(limit.Token));
        Assert.Contains("dmcc",error.Message);
        Assert.Contains(reader.ToString(),error.Message);
        using (var freed=new TcpListener(IPAddress.Loopback,printer)) freed.Start();
        using (var client=new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback,reader,limit.Token);
            using var peer=await occupied.AcceptTcpClientAsync(limit.Token);
        }
        occupied.Stop();
        await line.StartAsync(limit.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>line.StartAsync(limit.Token));
        LabelResult? last=null;
        line.Updated+=e=>last=e;
        await line.RunAsync("^XA^BC^FDRESTART^FS^XZ",false,limit.Token);
        Assert.Equal("일치",last?.State);
        Assert.Equal(0,line.Remaining);
    }

    [Fact]
    public async Task SignalEvidenceMustAgreeWithMapBeforeOfflineDraftCompilation()
    {
        File.WriteAllText(Path.Combine(_root,"a.xml"),"""
            <PLCDriver><BlockMap>
            <Block Name="REQ" DeviceCode="M" HeadDevice="100" Points="1"><Item Name="START" Offset="0" Points="1" Representation="BIT"/></Block>
            <Block Name="STATUS" DeviceCode="M" HeadDevice="200" Points="1"><Item Name="READY" Offset="0" Points="1" Representation="BIT"/></Block>
            </BlockMap></PLCDriver>
            """);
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
    public async Task VersionsKeepScenarioStepOrderAndRequireCompatibleSchemas()
    {
        await using var session=new Session(_root,false);
        await session.Initialize();
        var previous=Sample("127.0.0.1:48123");
        var current=JsonNode.Parse(previous)!;
        current["scenarios"]![0]!["steps"]![0]!["text"]="Uncommitted";
        var args=new JsonObject { ["baseline"]=previous,["current"]=current.ToJsonString() };
        var diff=await session.Call("tb_workflow_compare",args);
        Assert.Equal("ordered-array",(string?)Assert.Single(diff["changes"]!.AsArray())!["category"]);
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
        const string baseline="""{"graph":{"nodes":[{"id":"a","typeId":"start"},{"id":"b","typeId":"delay"}],"edges":[{"id":"e","from":{"nodeId":"a","portId":"out"},"to":{"nodeId":"b"},"condition":"ok"}]},"editor":{"nodes":{"a":{"position":{"x":1,"y":2}}}}}""";
        var draft=JsonNode.Parse(baseline)!;
        draft["editor"]!["nodes"]!["a"]!["position"]!["x"]=20;
        JsonObject Args()=>new(){["baseline"]=baseline,["current"]=draft.ToJsonString()};
        var layout=await session.Call("tb_workflow_compare",Args());
        Assert.Equal("layout",(string?)Assert.Single(layout["changes"]!.AsArray())!["category"]);
        var graph=draft["graph"]!;
        graph["nodes"]!.AsArray().Add(JsonNode.Parse("""{"id":"c","typeId":"delay"}"""));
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
        var second=JsonNode.Parse("""{"id":"f","from":{"nodeId":"a","portId":"alt"},"to":{"nodeId":"b"}}""");
        other["graph"]!["edges"]!.AsArray().Add(second);
        var ordered=other.ToJsonString();
        other["graph"]!["edges"]!.AsArray().RemoveAt(1);
        other["graph"]!["edges"]!.AsArray().Insert(0,second);
        var diff=await session.Call("tb_workflow_compare",new(){["baseline"]=ordered,["current"]=other.ToJsonString()});
        Assert.Equal("reordered",(string?)Assert.Single(diff["changes"]!.AsArray())!["kind"]);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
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
        var graph = JsonNode.Parse("""
            {"metadata":{"id":"demo"},"graph":{"nodes":[
              {"id":"guard","typeId":"plc.check","properties":{"tag":"Gate","item":"Ready","op":"eq","value":"1"}},
              {"id":"run","typeId":"plc.write","joinPolicy":"any","properties":{"tag":"Motor","value":"1"}}
            ],"edges":[{"from":{"nodeId":"guard","portId":"true"},"to":{"nodeId":"run"}}]}}
            """)!;
        var spec = JsonNode.Parse("""
            {"schema":"nexa-interlocks/1","workflow":"demo","rules":[{"id":"I1","signal":"Gate.Ready","value":"1","target":"run","source":"manual p.5"}]}
            """)!;
        JsonObject Args() => new() { ["json"]=graph.ToJsonString(),["interlocks"]=spec.ToJsonString() };
        async Task<JsonArray> Inspect() => (await session.Call("tb_workflow_quality",Args()))["findings"]!.AsArray();
        Assert.Empty(await Inspect());
        var edges = graph["graph"]!["edges"]!.AsArray();
        var nodes = graph["graph"]!["nodes"]!.AsArray();
        nodes.Add(JsonNode.Parse("""{"id":"reset","typeId":"plc.write","properties":{"writes":"Gate.Ready = 0"}}"""));
        edges[0]!["to"]!["nodeId"]="reset";
        edges.Add(JsonNode.Parse("""{"from":{"nodeId":"reset","portId":"out"},"to":{"nodeId":"run"}}"""));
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
        var root = JsonNode.Parse("""
            {"metadata":{"id":"root"},"nodes":[
             {"id":"guard","typeId":"plc.check","properties":{"tag":"Gate","op":"eq","value":"1"}},
             {"id":"invoke","typeId":"flow.call","properties":{"workflow":"Station"}}],
             "edges":[{"from":{"nodeId":"guard","portId":"true"},"to":{"nodeId":"invoke"}}]}
            """)!;
        var subflows = JsonNode.Parse("""
            [{"metadata":{"id":"sub","name":"Station"},"graph":{"nodes":[{"id":"start","typeId":"flow.call","properties":{"workflow":"drive"}}],"edges":[]}},
             {"metadata":{"id":"drive"},"nodes":[{"id":"run","typeId":"plc.write","properties":{"tag":"Motor"}}],"edges":[]}]
            """)!;
        var spec = """{"schema":"nexa-interlocks/1","workflow":"root","rules":[{"id":"I1","target":"invoke/start/run","signal":"Gate","value":"1","source":"manual p.5"}]}""";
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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Authoring_catalog_reports_real_capabilities_and_guide_compiles_offline(bool execution)
    {
        await using var session = new Session(_root, execution);
        await session.Initialize();
        var catalog = await session.Call("authoring_catalog", new());
        var skill = Assert.Single(catalog["skills"]!.AsArray())!;
        Assert.Equal("testbench-scenario", (string?)skill["skillId"]);
        Assert.Equal(execution ? "tb_run_start" : null, (string?)skill["expectTool"]);
        var guide = await session.Call((string)skill["guideTool"]!, new());
        var result = await session.Call((string)skill["checkTool"]!, guide["example"]!.DeepClone().AsObject());
        Assert.True((bool)result["valid"]!);
        Assert.True((bool)result["workflowValid"]!);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public async Task MapRelocationIsDeviceScopedChecksRangesAndTraversesCycles()
    {
        const string map = """
            <PLCDriver><BlockMap>
            <Block Name="Lot" DeviceCode="D" HeadDevice="100" Points="2"><Item Name="Id" Offset="0" Points="1" Representation="I"/></Block>
            <Block Name="Lots" DeviceCode="D" HeadDevice="1000" Points="2"><Item Name="Id" Offset="0" Points="1" Representation="I"/></Block>
            </BlockMap></PLCDriver>
            """;
        void Put(string name,string text) => File.WriteAllText(Path.Combine(_root,name),text);
        Put("a.xml",map);
        Put("b.xml",map);
        Put("settings.yaml","devices:\n  - {name: A, mapFile: a.xml, workflowFolder: a}\n  - {name: B, mapFile: b.xml, workflowFolder: b}\n");
        Directory.CreateDirectory(Path.Combine(_root,"a"));
        Put("a/sub.workflow","""{"nodes":[{"id":"write","properties":{"tag":"Lot"}},{"id":"repeat","typeId":"flow.call","properties":{"workflow":"root"}}]}""");
        Put("a/root.workflow","""{"nodes":[{"id":"call","typeId":"flow.repeat","properties":{"workflow":"sub"}}]}""");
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
        Assert.Contains(hits,h => (string?)h!["flow"]=="match");
        Assert.Contains(hits,h => (string?)h!["node"]=="call");
        var rename = args.DeepClone().AsObject();
        rename.Remove("address");
        rename["replacement"]="LotCode";
        Put("a/sub.workflow","""{"nodes":[{"id":"write","properties":{"tag":"Lot","writes":"Lot.Id = 1\nLots.Id = 2","value":"Lot","text":"Lot.Id"}}]}""");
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
    public async Task CombinedLabelSuiteExercisesRecoveryAndRepeatedPrintsAndRequiresOptIn()
    {
        var project = NexaTestBench.Core.BenchProject.Create(_root,"label",[],template:NexaTestBench.Core.LabelTemplate.Combined);
        var json = File.ReadAllText(NexaTestBench.Core.ProfileFile.BundledPaths(project.Profiles).Single());
        var args = new JsonObject { ["json"]=json,["caseId"]="normal",["confirm"]=true };
        await using var read = new Session(_root,false);
        await read.Initialize();
        foreach (var reverse in new[]{false,true})
        {
            var broken=JsonNode.Parse(json)!;
            var device=broken["links"]![0]!;
            if (reverse)
            {
                device["client"]=device["server"]!.DeepClone();
                device["server"]="client";
            }
            else device["kind"]="hsms";
            var invalid=broken.ToJsonString();
            var preview=await read.Call("tb_validate_draft",new() { ["json"]=invalid,["mode"]="listen",["scenario"]="label-test" });
            Assert.False((bool)preview["localRunEligible"]!);
            Assert.Contains("TCP Listen",preview["blockers"]!.ToJsonString());
            Assert.True((bool)(await read.RawCall("tb_label_plan",new() { ["json"]=invalid }))["isError"]!);
        }
        var plan = await read.Call("tb_label_plan",new() { ["json"]=json });
        Assert.Equal(5,plan["cases"]!.AsArray().Count);
        Assert.True((bool)(await read.RawCall("tb_label_case",args))["isError"]!);
        await using var session = new Session(_root,true);
        await session.Initialize();
        args["confirm"]=false;
        Assert.True((bool)(await session.RawCall("tb_label_case",args))["isError"]!);
        args["confirm"]=true;
        var runs = new HashSet<string>();
        Assert.Equal(3,plan["extendedCases"]!.AsArray().Count);
        foreach (var id in new[]{"line-reconnect","line-misread","line-reconnect"})
        {
            args["caseId"]=id;
            session.Progress.Clear();
            var line=await session.Call("tb_label_case",args);
            Assert.True(JsonNode.DeepEquals(line["events"],session.Progress));
            Assert.True(runs.Add((string)line["runId"]!));
            Assert.Equal(0,(int)line["pending"]!);
            Assert.Equal(id=="line-reconnect"?2:1,(int)line["good"]!);
            var events=line["events"]!.AsArray();
            foreach (var print in events.Where(e=>(string?)e!["device"]=="printer"))
            {
                var bits=(string)print!["code128"]!;
                var row=bits.SelectMany(bit=>Enumerable.Repeat(bit=='1'?(byte)0:(byte)255,3)).ToArray();
                var pixels=Enumerable.Range(0,80).SelectMany(_=>row).ToArray();
                var decoded=new ZXing.BarcodeReaderGeneric().Decode(pixels,row.Length,80,ZXing.RGBLuminanceSource.BitmapFormat.Gray8);
                Assert.Equal(ZXing.BarcodeFormat.CODE_128,decoded.BarcodeFormat);
                Assert.Equal((string?)print["product"],decoded.Text);
            }
            var replies=events.Where(e=>(string?)e!["state"] is "OK" or "NG").ToArray();
            Assert.Equal(2,replies.Length);
            foreach (var key in new[]{"job","product","label"})
                Assert.NotEqual(replies[0]![key]!.ToString(),replies[1]![key]!.ToString());
            Assert.Equal(id=="line-reconnect"?1:0,events.Count(e=>(string?)e!["state"]=="재접속"));
        }
        args["secondCode"]="LOT-204";
        args["readerTrigger"]="||>SCAN";
        session.Progress.Clear();
        var mapped=await session.Call("tb_label_case",args);
        Assert.Equal("||>SCAN",(string?)mapped["readerTrigger"]);
        Assert.Equal("LOT-204",(string?)mapped["events"]!.AsArray().Last()!["value"]);
        args["readerTrigger"]="SCAN\r\n";
        Assert.True((bool)(await session.RawCall("tb_label_case",args))["isError"]!);
        args.Remove("readerTrigger");
        foreach (var invalid in new[]{"^FS","ABC123","BAD>CODE",new string('A',129)})
        {
            args["secondCode"]=invalid;
            Assert.True((bool)(await session.RawCall("tb_label_case",args))["isError"]!);
        }
        args.Remove("secondCode");
        args["feedMode"]="unsupported";
        Assert.True((bool)(await session.RawCall("tb_label_case",args))["isError"]!);
        foreach (var feed in new[]{"normal","sensor-retry"})
        {
            session.Progress.Clear();
            args["caseId"]="line-misread";
            args["feedMode"]=feed;
            var batch=await session.Call("tb_label_case",args);
            Assert.True(JsonNode.DeepEquals(batch["events"],session.Progress));
            var jobs=batch["events"]!.AsArray().GroupBy(e=>(string)e!["job"]!).ToArray();
            Assert.Equal(2,jobs.Length);
            foreach (var job in jobs)
            {
                var states=job.Select(e=>(string)e!["state"]!).ToArray();
                Assert.Single(job,e=>(string?)e!["device"]=="printer");
                Assert.Single(job.Select(e=>(string)e!["product"]!).Distinct());
                Assert.Equal("dispatch",states[0]);
                Assert.True(Array.IndexOf(states,"present")>=0 && Array.IndexOf(states,"present")<Array.IndexOf(states,"request"));
                Assert.Equal(job==jobs[1] && feed=="sensor-retry"?1:0,states.Count(x=>x=="timeout"));
                Assert.Equal(job==jobs[1]?"rejected":"accepted",states.Last());
            }
        }
        args.Remove("feedMode");
        foreach (var item in plan["cases"]!.AsArray().Concat(plan["extendedCases"]!.AsArray()))
        {
            args["caseId"]=item!["id"]!.DeepClone();
            var result = await session.Call("tb_label_case",args);
            Assert.True((bool)result["passed"]!,result.ToJsonString());
            Assert.True(JsonNode.DeepEquals(item["path"],result["path"]));
            Assert.True(runs.Add((string)result["runId"]!));
        }
    }
    [Fact]
    public async Task Stdio_initialize_and_tools_list_do_not_run_or_expose_run_by_default()
    {
        using var input = new StringReader("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}
            {"jsonrpc":"2.0","method":"notifications/initialized"}
            {"jsonrpc":"2.0","id":2,"method":"tools/list"}
            """);
        using var output = new StringWriter();
        await McpHost.RunAsync(_root, false, input, output, CancellationToken.None);
        var responses = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => JsonNode.Parse(s)!).ToArray();
        Assert.Equal(2, responses.Length);
        Assert.Equal("2025-06-18", (string?)responses[0]["result"]!["protocolVersion"]);
        var tools = responses[1]["result"]!["tools"]!.AsArray();
        Assert.Contains(tools, t => (string?)t!["name"] == "tb_validate");
        Assert.Contains(tools, t => (string?)t!["name"] == "tb_workflow_export" && (bool)t["annotations"]!["readOnlyHint"]!);
        foreach (string name in new[] { "authoring_catalog", "tb_authoring_guide", "tb_validate_draft", "tb_diagnose", "tb_retest_plan", "tb_import_native" })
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
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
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
        File.WriteAllText(linkFile, """{"fixture/test/cmd":{"host":"0.0.0.0"}}""");
        using var stop = new CancellationTokenSource();
        var run = new CliRun(TextWriter.Null, TextWriter.Null, linkFile, stop.Token, mcpLocalOnly: true);
        Assert.Throws<McpPolicyException>(() => run.Start([path, "--mode", "test", "--scenario", "T1", "--out", Path.Combine(_root, "result")]));
    }

    [Theory]
    [InlineData("step")]
    [InlineData("runTo")]
    [InlineData("continue")]
    public async Task Debug_barrier_precedes_send_and_step_stops_before_reply(string action)
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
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
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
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
        await peer.GetStream().ReadExactlyAsync(bytes,timeout.Token);
        Assert.Equal(desired.ToString("D3"),Encoding.ASCII.GetString(bytes,43,3));
        Assert.Equal(sample,File.ReadAllText(path));
        await session.Call("tb_run_cancel",new() { ["runId"]=id });
    }

    [Fact]
    public async Task Moving_paused_position_skips_sends_and_reenters_without_replaying_prior_steps()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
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
        await peer.GetStream().ReadExactlyAsync(frame,timeout.Token);
        Assert.Equal("CCC",Encoding.ASCII.GetString(frame,20,3));
        await session.Call("tb_debug_control",Control(d,"move",2));
        var again = await At(2);
        Assert.Single(again["steps"]!.AsArray());
        Assert.False(peer.GetStream().DataAvailable);
        await session.Call("tb_debug_control",Control(again,"step",0));
        var end = await At(3);
        await peer.GetStream().ReadExactlyAsync(frame,timeout.Token);
        Assert.Equal("CCC",Encoding.ASCII.GetString(frame,20,3));
        Assert.Equal(new[] { "move","step","move","step" },end["history"]!.AsArray().Select(e => (string)e!["kind"]!));
        await session.Call("tb_run_cancel",new() { ["runId"]=id });
    }

    [Fact]
    public async Task Local_run_cancels_and_does_not_report_pass()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        File.WriteAllText(Path.Combine(_root, "safe.json"), Sample("127.0.0.1:" + port));
        await using var session = new Session(_root, true);
        await session.Initialize();
        var args = new JsonObject { ["profile"] = "safe.json", ["mode"] = "test", ["scenario"] = "T1", ["confirm"] = true, ["timeoutSeconds"] = 10, ["profileRevision"] = "stale" };
        Assert.True((bool)(await session.RawCall("tb_run_start", args))["isError"]!);
        Assert.False(listener.Pending());
        var report = await session.Call("tb_validate_all", new() { ["json"] = File.ReadAllText(Path.Combine(_root,"safe.json")) });
        args["profileRevision"] = report["profileRevision"]!.DeepClone();
        var run = await session.Call("tb_run_start", args);
        Assert.Equal((string?)args["profileRevision"], (string?)run["profileRevision"]);
        string id = (string)run["runId"]!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
        JsonNode live;
        do
        {
            await Task.Delay(20,timeout.Token);
            live = await session.Call("tb_run_status", new() { ["runId"] = id });
        } while (live["currentStepIndex"] == null);
        Assert.InRange((int)live["currentStepIndex"]!,0,1);
        Assert.Equal((string?)args["profileRevision"], (string?)live["profileRevision"]);
        await session.Call("tb_run_cancel", new() { ["runId"] = id });
        JsonNode status;
        do
        {
            await Task.Delay(50, timeout.Token);
            status = await session.Call("tb_run_status", new() { ["runId"] = id });
        } while ((string?)status["state"] == "running");
        Assert.Equal("cancelled", (string?)status["state"]);
        Assert.Null(status["currentStepIndex"]);
        Assert.NotEmpty(status["steps"]!.AsArray());
    }

    [Fact]
    public async Task Draft_validation_compiles_inline_profile_without_file_or_socket_actions()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        await using var session = new Session(_root, false);
        await session.Initialize();
        var args = new JsonObject { ["json"] = Sample("127.0.0.1:" + port), ["mode"] = "test", ["scenario"] = "T1" };
        var draft = JsonNode.Parse((string)args["json"]!)!.AsObject();
        var scenarios = draft["scenarios"]!.AsArray();
        var second = scenarios[0]!.DeepClone();
        second["id"] = "T2";
        scenarios.Add(second);
        string written = draft.ToJsonString() + "\n";
        var all = await session.Call("tb_validate_all", new() { ["json"] = written });
        Assert.True((bool)all["workflowValid"]!);
        Assert.Equal(2,(int)all["plans"]!);
        Assert.Equal(4,(int)all["visibleSteps"]!);
        Assert.False((bool)all["saved"]!);
        Assert.False((bool)all["executed"]!);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(written))).ToLowerInvariant(), (string?)all["profileRevision"]);
        second["steps"]![0]!["t"] = -1;
        var rejected = await session.Call("tb_validate_all", new() { ["json"] = draft.ToJsonString() });
        Assert.False((bool)rejected["workflowValid"]!);
        Assert.NotEmpty(rejected["problems"]!.AsArray());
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
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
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
            Assert.Equal(new[]{0,1},status["coveragePlan"]!["indices"]!.AsArray().Select(n => (int)n!));
            Assert.False((bool)status["coveragePlan"]!["modified"]!);
            Assert.NotNull(status["failure"]?["index"]);
            Assert.NotNull(status["failure"]?["checks"]);
            Assert.Null(status["failure"]?["content"]);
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
            static string Hash(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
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

    private const string NativePlc = """
        {"version":"2.0","metadata":{"id":"reply","name":"Synthetic reply","extensions":{"nexa.plcemu":{"trigger":{"on":"write","source":"client","tag":"REQ","item":"START","op":"eq","value":"1"}}}},
         "graph":{"nodes":[{"id":"ready","typeId":"plc.write","joinPolicy":"all","properties":{"writes":"STATUS.READY = 1"},"ports":[{"id":"in","direction":"input"},{"id":"out","direction":"output"}]}],"edges":[]}}
        """;
    private const string NativeMap = """
        <PLCDriver><ItemGroupCollection><ItemGroup Name="FLAGS"><Item Name="READY" Offset="1" Points="1" Representation="BIT"/></ItemGroup></ItemGroupCollection><BlockMap>
        <Block Name="REQ" DeviceCode="M" HeadDevice="100" Points="2"><Item Name="START" Offset="0" Points="1" Representation="BIT"/></Block>
        <Block Name="STATUS" DeviceCode="B" HeadDevice="1A0" Points="16"><ItemGroup Name="FLAGS"/></Block></BlockMap></PLCDriver>
        """;
    private const string NativeSecs = """
        name: Synthetic TC
        start: manual
        steps:
          - send: S2F41_Start
            reply: S2F42_Ack
            values: true
            set: { RCMD: START }
        """;
    private const string NativeSmd = """
        <SECSMessage>
        <S2F41_Start><Header><MessageName>S2F41_Start</MessageName><Stream>2</Stream><Function>41</Function><Direction>H-&gt;E</Direction><Wait>True</Wait></Header><DataItem><L ItemName="" Count="2" Fixed="True"><A ItemName="RCMD" Count="10" Fixed="False">DEMO_START</A><L ItemName="" Count="0" Fixed="True"/></L></DataItem></S2F41_Start>
        <S2F42_Ack><Header><MessageName>S2F42_Ack</MessageName><Stream>2</Stream><Function>42</Function><Direction>H&lt;-E</Direction><Wait>False</Wait></Header><DataItem><L ItemName="" Count="2" Fixed="True"><B ItemName="HCACK" Count="1" Fixed="True">0x00</B><L ItemName="" Count="0" Fixed="True"/></L></DataItem></S2F42_Ack>
        </SECSMessage>
        """;

    [Fact]
    public async Task Native_import_preview_validates_both_protocols_and_never_writes_or_runs()
    {
        File.WriteAllText(Path.Combine(_root, "reply.workflow"), NativePlc);
        File.WriteAllText(Path.Combine(_root, "map.xml"), NativeMap);
        File.WriteAllText(Path.Combine(_root, "scenario.yml"), NativeSecs);
        File.WriteAllText(Path.Combine(_root, "messages.smd"), NativeSmd);
        using var plcListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        using var secsListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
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
        var inspect = new JsonObject { ["json"]=converted["draftJson"]!.DeepClone(), ["tag"]="REQ.START", ["address"]="M200" };
        var preview = await session.Call("tb_signal_impact",inspect);
        Assert.False((bool)preview["completeProject"]!);
        Assert.Equal("M100",(string?)preview["impact"]!["before"]);
        Assert.Contains(preview["impact"]!["references"]!.AsArray(),r => (string?)r!["reason"] == "sig");
        inspect["address"]="B01A1";
        var clash = await session.Call("tb_signal_impact",inspect);
        Assert.Equal("STATUS.READY",(string?)clash["impact"]!["conflicts"]![0]);
        inspect["address"]="D100";
        Assert.True((bool)(await session.RawCall("tb_signal_impact",inspect))["isError"]!);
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
        first["steps"]!.AsArray().Insert(0, JsonNode.Parse("""{"t":0,"at":"cim","label":"Info","check":"none","text":"Informational annotation","skip":true}"""));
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
    public async Task All_plans_detect_listener_collision_only_in_second_mode()
    {
        var root=JsonNode.Parse(Sample("127.0.0.1:48121"))!;
        root["links"]![0]!["client"]="eqp";
        root["links"]![0]!["server"]="cim";
        root["participants"]!.AsArray().Add(JsonNode.Parse("""{"id":"aux","name":"Aux"}"""));
        root["links"]!.AsArray().Add(JsonNode.Parse("""{"id":"auxlink","name":"Auxiliary","client":"aux","server":"cim","kind":"tcp","address":"127.0.0.1:48121"}"""));
        root["modes"]!.AsArray().Add(JsonNode.Parse("""{"id":"dual","name":"Dual","target":["eqp","aux"],"hide":[],"caution":false}"""));
        await using var session=new Session(_root,false);
        await session.Initialize();
        var all=await session.Call("tb_validate_all",new(){["json"]=root.ToJsonString()});
        Assert.True((bool)all["workflowValid"]!,all.ToJsonString());
        Assert.Equal(2,(int)all["plans"]!);
        Assert.Equal(1,(int)all["deviceConflictCount"]!);
        Assert.Contains("dual / T1",Assert.Single(Strings(all,"deviceConflicts")));
        Assert.False((bool)all["executed"]!);
        root["links"]![1]!["address"]="127.0.0.1:48122";
        var fixedPlan=await session.Call("tb_validate_all",new(){["json"]=root.ToJsonString()});
        Assert.Equal(0,(int)fixedPlan["deviceConflictCount"]!);
        Assert.Empty(Strings(fixedPlan,"deviceConflicts"));
    }

    [Fact]
    public async Task Group_preview_reports_listener_collisions_before_execution()
    {
        var root=JsonNode.Parse(GroupSample("127.0.0.1:48121"))!;
        root["links"]![0]!["client"]="eqp";
        root["links"]![0]!["server"]="cim";
        root["participants"]!.AsArray().Add(JsonNode.Parse("""{"id":"aux","name":"Aux"}"""));
        root["links"]!.AsArray().Add(JsonNode.Parse("""{"id":"auxlink","name":"Auxiliary","client":"eqp","server":"aux","kind":"tcp","address":"127.0.0.1:48121"}"""));
        var read=NexaTestBench.Core.ProfileFile.Read(root.ToJsonString());
        Assert.True(read.Profile!=null,string.Join(" / ",read.Problems));
        File.WriteAllText(Path.Combine(_root,"collision.json"),root.ToJsonString());
        await using var session=new Session(_root,true);
        await session.Initialize();
        var args=new JsonObject { ["profile"]="collision.json",["mode"]="test",["group"]="Batch" };
        var preview=await session.Call("tb_plan",args);
        Assert.Empty(Strings(preview,"eligibleIds"));
        var device=preview["members"]![0]!["devices"]!;
        Assert.Contains("duplicate-listener port=48121 links=cmd,auxlink",Strings(device,"conflicts"));
        args.Remove("group");
        args["scenario"]="T1";
        var single=await session.Call("tb_plan",args);
        Assert.True(JsonNode.DeepEquals(device,single["devices"]));
        var draft=await session.Call("tb_validate_draft",new() { ["json"]=root.ToJsonString(),["mode"]="test",["scenario"]="T1" });
        Assert.False((bool)draft["localRunEligible"]!);
        Assert.True(JsonNode.DeepEquals(device,draft["devices"]));
        Assert.True(JsonNode.DeepEquals(single["links"],draft["links"]));
        Assert.False((bool)draft["executed"]!);
        await using var runner=new Session(_root,true);
        await runner.Initialize();
        args["confirm"]=true;
        var refusal=await runner.RawCall("tb_run_start",args);
        Assert.True((bool)refusal["isError"]!);
        Assert.Contains("duplicate-listener",refusal.ToJsonString());

        // Dial is first in the source, but its local listener must be initiated first.
        root["links"]![0]!["client"]="cim";
        root["links"]![0]!["server"]="eqp";
        var steps=root["scenarios"]![0]!["steps"]!.AsArray();
        var extra=steps[1]!.DeepClone();
        extra["from"]="aux";
        extra["t"]=0.8;
        steps.Add(extra);
        var changed=NexaTestBench.Core.ProfileFile.Read(root.ToJsonString());
        Assert.True(changed.Profile!=null,string.Join(" / ",changed.Problems));
        File.WriteAllText(Path.Combine(_root,"self.json"),root.ToJsonString());
        args["profile"]="self.json";
        var self=await runner.RawCall("tb_run_start",args);
        Assert.Contains("self-connection",self.ToJsonString());
        root["links"]![1]!["address"]="127.0.0.1:48122";
        File.WriteAllText(Path.Combine(_root,"ordered.json"),root.ToJsonString());
        args["profile"]="ordered.json";
        args.Remove("confirm");
        var ordered=(await runner.Call("tb_plan",args))["devices"]!;
        Assert.Empty(Strings(ordered,"conflicts"));
        Assert.Equal(new[]{"auxlink","cmd"},Strings(ordered,"startOrder"));
        Assert.Equal(new[]{"cmd","auxlink"},Strings(ordered,"disconnectOrder"));
        Assert.Equal("all-connected",(string?)ordered["readyWhen"]);
    }

    [Fact]
    public async Task Group_preview_is_stable_ordered_and_preserves_static_skip_original_indexes()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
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
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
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
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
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
        Assert.Equal(CliRun.SomeOpen, cli.Start([profile, "--mode", "test", "--group", "Batch", "--skip-scenario", "T1,T2", "--list"]));
        var cliPlan = JsonNode.Parse(output.ToString())!;
        Assert.Equal(Strings(preview, "notRunIds"), Strings(cliPlan, "notRunIds"));
        Assert.Equal((string?)preview["planFingerprint"], (string?)cliPlan["planFingerprint"]);
        Assert.Equal(CliRun.Failed, cli.Start([profile, "--mode", "test", "--group", "Batch"]));
        Assert.False(listener.Pending());
        Assert.Single(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public void Static_skip_cli_rejects_changed_nonliteral_effective_endpoint_before_reach()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        string profile = Path.Combine(_root, "group.json"), overrides = Path.Combine(_root, "links.json");
        File.WriteAllText(profile, GroupSample("127.0.0.1:" + port));
        File.WriteAllText(overrides, """{"fixture/test/cmd":{"host":"localhost"}}""");
        using var output = new StringWriter(); using var errors = new StringWriter();
        string resultFolder = Path.Combine(_root, "out");
        var cli = new CliRun(output, errors, overrides, CancellationToken.None);
        int code = cli.Start([profile, "--mode", "test", "--scenario", "T1", "--out", resultFolder, "--wait", "0.3", "--allow", "localhost"]);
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
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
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

    private static string[] Strings(JsonNode value, string key) => value[key]!.AsArray().Select(v => (string)v!).ToArray();

    private static string Sample(string address) => """
        {
          "schema": "nexa-scenario/0.1", "id": "fixture", "name": "Fixture",
          "participants": [{"id":"cim","name":"CIM"},{"id":"eqp","name":"EQP"}],
          "modes": [{"id":"test","name":"Test","target":["eqp"],"hide":[],"caution":false}],
          "links": [{"id":"cmd","name":"Command","client":"cim","server":"eqp","kind":"tcp","address":"ADDRESS"}],
          "signals": {},
          "messages": {"STAT":{"kind":"frame","title":"Status","fields":["Command"]}},
          "scenarios": [{"id":"T1","name":"Status","goal":"Status test","steps":[
              {"t":0,"from":"cim","to":"eqp","msg":"STAT","frame":{"dir":"REQ","result":0,"body":"CMD"},"text":"Request"},
              {"t":0.4,"from":"eqp","to":"cim","reply":true,"msg":"STAT","frame":{"dir":"REP","result":0,"body":"ACK"},"text":"Reply","expect":"Reply", "limit":"3초"}
          ]}]
        }
        """.Replace("ADDRESS", address, StringComparison.Ordinal);

    private sealed class Session : IAsyncDisposable
    {
        private readonly Input _input = new();
        private readonly Output _output = new();
        private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(30));
        private readonly Task _task;
        private int _id;
        public Session(string root, bool execution) => _task = McpHost.RunAsync(root, execution, _input, _output, _stop.Token);
        public async Task Initialize() => await Request("initialize", new() { ["protocolVersion"] = "2025-06-18" });
        public async Task<JsonNode> RawCall(string name, JsonObject args) => await Request("tools/call", new() { ["name"] = name, ["arguments"] = args.DeepClone() });
        public async Task<JsonNode> Call(string name, JsonObject args)
        {
            JsonNode result = await RawCall(name, args);
            Assert.False((bool)result["isError"]!, result["content"]![0]!["text"]!.ToString());
            return JsonNode.Parse(result["content"]![0]!["text"]!.ToString())!;
        }
        public JsonArray Progress { get; }=new();
        private async Task<JsonNode> Request(string method, JsonObject args)
        {
            int id = ++_id;
            if (args["arguments"] is JsonObject a && ((string?)a["caseId"])?.StartsWith("line-")==true)
                args["_meta"]=new JsonObject { ["progressToken"]="job-"+id };
            _input.Send(new JsonObject { ["jsonrpc"]="2.0", ["id"]=id, ["method"]=method, ["params"]=args }.ToJsonString() + "\n");
            var reply = JsonNode.Parse(await _output.Lines.Reader.ReadAsync(_stop.Token))!;
            while ((string?)reply["method"]=="notifications/progress")
            {
                var data=reply["params"]!;
                Assert.Equal("job-"+id,(string?)data["progressToken"]);
                Assert.Equal(Progress.Count+1,(int)data["progress"]!);
                Progress.Add(JsonNode.Parse((string)data["message"]!));
                reply=JsonNode.Parse(await _output.Lines.Reader.ReadAsync(_stop.Token))!;
            }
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
            public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
            {
                if (!await _channel.Reader.WaitToReadAsync(cancellationToken)) return 0;
                if (_channel.Reader.TryRead(out char c)) { buffer.Span[0] = c; return 1; }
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