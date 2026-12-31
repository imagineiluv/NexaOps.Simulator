using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using Xunit;

namespace NexaTestBench.ConsoleHost.Tests
{
    /// <summary>Real protocol traffic between two in-process Work test peers, never hardware.</summary>
    public sealed class McpProtocolLoopbackTests
    {
        [Theory]
        [InlineData("0.02")]
        [InlineData("0.5")]
        public async Task Mcp_runs_combined_secs_hsms_and_mc3e_scenario_and_retains_wire_evidence(string pollSeconds)
        {
            string root = TestBcl.TempFolder("work-mcp-protocol-").FullName;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var peerMayClose = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<RunRecord>? peer = null;
            try
            {
                // Mirror is the same 13-step cross-protocol scenario used by CLI regression tests.
                // Reserve all different ephemeral ports together, then use only literal loopback.
                var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "mirror.json")))!;
                var reservations = new List<TcpListener>();
                try
                {
                    foreach (JsonNode? link in fixture["links"]!.AsArray())
                    {
                        var listener = new TcpListener(IPAddress.Loopback, 0);
                        listener.Start();
                        reservations.Add(listener);
                        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                        link!["address"] = $"127.0.0.1:{port}";
                    }
                }
                finally
                {
                    foreach (var reservation in reservations) reservation.Stop();
                }
                // The original 13-step mirror ends with B publishing Ready=false. CLI owns B
                // and closes its links after its own terminal result, potentially before A's next
                // PLC poll. Add a real A->B completion acknowledgement after A observes Ready=false.
                // Keep the shared mirror fixture unchanged for its other tests.
                fixture["links"]!.AsArray().Single(l => (string?)l!["id"] == "plc")!["options"]![0]![1] = pollSeconds;
                fixture["messages"]!["CLOSE_ACK"] = JsonNode.Parse("{\"kind\":\"json\",\"title\":\"Peer completion acknowledgement\"}");
                fixture["scenarios"]![0]!["steps"]!.AsArray().Add(JsonNode.Parse("{\"t\":1.0,\"from\":\"a\",\"to\":\"b\",\"link\":\"json\",\"msg\":\"CLOSE_ACK\",\"json\":{\"ready\":false,\"complete\":true},\"text\":\"Peer completion acknowledgement\",\"expect\":\"Complete\",\"limit\":\"5초\"}"));
                string json = fixture.ToJsonString();
                ProfileReadResult read = ProfileFile.Read(json);
                Assert.Empty(read.Problems);
                Profile profile = Assert.IsType<Profile>(read.Profile);
                File.WriteAllText(Path.Combine(root, "mirror.json"), json);

                await using var mcp = new TestStdio(root, timeout.Token);
                await mcp.Request("initialize", new() { ["protocolVersion"] = "2025-06-18" });
                JsonNode started = await mcp.Call("tb_run_start", new()
                {
                    ["profile"] = "mirror.json", ["mode"] = "of-a", ["scenario"] = "P01",
                    ["confirm"] = true, ["timeoutSeconds"] = 40
                });
                Assert.Equal("running", (string?)started["state"]);
                string runId = (string)started["runId"]!;

                // The opposite mode owns the peer side; both the MCP runner and peer execute
                // real NexaTestBench ScenarioRun over Work Links, using the Framework engine.
                peer = Task.Run(() =>
                {
                    var thread = new OneThread();
                    return thread.Run(async () =>
                    {
                        await using var desk = new LinkDesk(new LinkChanges(Path.Combine(root, "peer-unused.json")), action => thread.Post(_ => action(), null));
                        TestMode mode = profile.Modes.Single(m => m.Id == "of-b");
                        foreach (var item in desk.ItemsOf(profile, mode)) McpWorkspace.Guard(item.Setup);
                        var run = new ScenarioRun(desk, new ScenarioPlan(profile, mode, profile.Scenarios.Single(s => s.Id == "P01"))) { IsConfirmed = true };
                        using var registration = timeout.Token.Register(() => thread.Post(_ => run.Stop(), null));
                        // A terminal result on B is not permission to stop A. Let A finish
                        // naturally; the existing timeout registration handles actual cancellation.
                        RunRecord record = await run.RunAsync();
                        await peerMayClose.Task.WaitAsync(timeout.Token);
                        return record;
                    });
                });

                JsonNode status;
                do
                {
                    await Task.Delay(100, timeout.Token);
                    status = await mcp.Call("tb_run_status", new() { ["runId"] = runId });
                } while ((string?)status["state"] == "running");

                string resultPath = Path.Combine(root, (string)status["output"]!);
                string resultText = File.Exists(resultPath) ? File.ReadAllText(resultPath) : "(no result)";
                Assert.True((string?)status["state"] == "pass", status + "\n" + resultText);
                Assert.Equal(0, (int)status["exitCode"]!);
                JsonNode result = await mcp.Call("tb_result", new() { ["path"] = (string)status["output"]! });
                Assert.Equal("pass", (string?)result["scenarios"]![0]!["result"]);

                peerMayClose.TrySetResult(true);
                RunRecord peerRecord = await peer.WaitAsync(timeout.Token);
                Assert.True(peerRecord.Verdict == RunVerdict.Pass, $"peer verdict={peerRecord.Verdict} steps={string.Join(";", peerRecord.Steps.Select(s => $"{s.Index}:{s.Result}:{s.Why}"))}\nMCP={resultText}");

                // Validate actual recorded protocol evidence, not just a green framework state.
                string wirePath = Path.Combine(Path.GetDirectoryName(resultPath)!, "wire-P01.jsonl");
                JsonNode[] wire = File.ReadLines(wirePath).Select(s => JsonNode.Parse(s)!).ToArray();
                JsonNode request = Assert.Single(wire, w => Is(w, "kind", "secs") && Is(w, "code", "S6F11"));
                JsonNode reply = Assert.Single(wire, w => Is(w, "kind", "secs") && Is(w, "code", "S6F12"));
                Assert.Equal("hsms", (string?)request["link"]);
                Assert.Equal("hsms", (string?)reply["link"]);
                Assert.False((bool)request["sent"]!);
                Assert.True((bool)reply["sent"]!);
                Assert.Equal((uint)request["number"]!, (uint)reply["number"]!);

                // Ready is driven by the MCP side (B) while Start is driven by its peer (A).
                // Both transitions remain mandatory; the peer must observe the final one before acknowledging.
                JsonNode[] ready = wire.Where(w => Is(w, "kind", "signal") && Is(w, "link", "plc") && Is(w, "signal", "Ready")).ToArray();
                Assert.Contains(ready, w => (bool)w["on"]!);
                Assert.Contains(ready, w => !(bool)w["on"]!);
                JsonNode[] start = wire.Where(w => Is(w, "kind", "signal") && Is(w, "link", "plc") && Is(w, "signal", "Start")).ToArray();
                Assert.Contains(start, w => (bool)w["on"]!);
                Assert.Contains(start, w => !(bool)w["on"]!);
                Assert.Equal(14, peerRecord.Steps.Count());
                Assert.Equal(StepResult.Pass, peerRecord.Of(12)!.Result); // A observed Ready=false.
                Assert.Equal(StepResult.Done, peerRecord.Of(13)!.Result); // A actually sent the ACK.
                JsonNode ack = Assert.Single(wire, w => Is(w, "kind", "json") && Is(w, "link", "json") &&
                    ((string?)w["text"])?.Contains("\"complete\"", StringComparison.Ordinal) == true);
                Assert.False((bool)ack["sent"]!);
                JsonNode ackBody = JsonNode.Parse((string)ack["text"]!)!;
                Assert.False((bool)ackBody["ready"]!);
                Assert.True((bool)ackBody["complete"]!);
                Assert.True(Array.IndexOf(wire, ready.Last(w => !(bool)w["on"]!)) < Array.IndexOf(wire, ack));
                Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(resultPath)!, "report.html")));
            }
            finally
            {
                if (peer is { IsCompleted: false }) timeout.Cancel();
                peerMayClose.TrySetResult(true);
                if (peer is not null)
                {
                    try { await peer.WaitAsync(TimeSpan.FromSeconds(15)); }
                    catch when (timeout.IsCancellationRequested) { }
                }
                Directory.Delete(root, true);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DynamicSecs_MCP_scenario_valid_receives_pass_and_malformed_receive_never_ACKs(bool malformed)
        {
            string root=TestBcl.TempFolder("work-mcp-dynamic-secs-").FullName;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var peerMayClose=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<RunRecord>? peer=null;
            try
            {
                JsonNode receiver=NexaTestBench.Shared.DynamicSecsFixture.DynamicDocument(true);
                var probe=new TcpListener(IPAddress.Loopback,0);
                try
                {
                    probe.Start();
                    receiver["links"]![0]!["address"]=$"127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
                }
                finally{probe.Stop();}
                // The CLI opens the links before attaching ScenarioRun evidence. The host
                // initiates this explicit readiness transaction from its running scenario;
                // the peer may send dynamic events only after receiving it and acknowledging.
                receiver["messages"]!["S3F101"]=JsonNode.Parse("{\"kind\":\"secs\",\"title\":\"Synthetic readiness request\",\"body\":\"READY:B\"}");
                receiver["messages"]!["S3F102"]=JsonNode.Parse("{\"kind\":\"secs\",\"title\":\"Synthetic readiness response\",\"body\":\"READY_ACK:B\"}");
                JsonNode peerDoc=receiver.DeepClone();
                peerDoc["modes"]![0]!["target"]=new JsonArray("tc");
                peerDoc["links"]![0]!["options"]=new JsonArray(new JsonArray("SECS role","equipment"));
                var receiverSteps=receiver["scenarios"]![0]!["steps"]!.AsArray();
                var peerSteps=peerDoc["scenarios"]![0]!["steps"]!.AsArray();
                var receiveTemplate=receiverSteps[0]!.DeepClone();
                var ackTemplate=receiverSteps[1]!.DeepClone();
                receiverSteps.Clear();peerSteps.Clear();
                var readiness=JsonNode.Parse("{\"t\":0,\"from\":\"tc\",\"to\":\"client\",\"link\":\"tc\",\"msg\":\"S3F101\",\"items\":[[\"READY\",\"1\"]],\"text\":\"Start dynamic fixture from running host\",\"expect\":\"Ready request\",\"limit\":\"3초\"}")!;
                var readyAck=JsonNode.Parse("{\"t\":1,\"from\":\"client\",\"to\":\"tc\",\"link\":\"tc\",\"msg\":\"S3F102\",\"items\":[[\"READY_ACK\",\"0\"]],\"reply\":true,\"text\":\"Acknowledge readiness\",\"expect\":\"Ready accepted\",\"limit\":\"3초\"}")!;
                receiverSteps.Add(readiness);receiverSteps.Add(readyAck);
                peerSteps.Add(readiness.DeepClone());peerSteps.Add(readyAck.DeepClone());
                for(int count=0;count<=2;count++)
                {
                    JsonNode observation=receiveTemplate.DeepClone(),ack=ackTemplate.DeepClone();
                    observation["t"]=count*2+2;ack["t"]=count*2+3;
                    receiverSteps.Add(observation);receiverSteps.Add(ack);
                    JsonNode outgoing=observation.DeepClone();
                    foreach(string field in new[]{"secsMatch","secsValues","secsNative"})outgoing.AsObject().Remove(field);
                    var rows=new JsonArray(new JsonArray("DATAID","1"),new JsonArray("REPORTS.#",count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    for(int i=0;i<count;i++)
                    {
                        rows.Add(new JsonArray($"REPORTS[{i+1}].RPTID",(i+1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                        rows.Add(new JsonArray($"REPORTS[{i+1}].VALUE",malformed&&count==1?new string('X',17):"actual"+i));
                    }
                    outgoing["items"]=rows;
                    peerSteps.Add(outgoing);peerSteps.Add(ack.DeepClone());
                }
                string json=receiver.ToJsonString();
                var read=ProfileFile.Read(json);Assert.Empty(read.Problems);
                var peerRead=ProfileFile.Read(peerDoc.ToJsonString());Assert.Empty(peerRead.Problems);
                Profile peerProfile=Assert.IsType<Profile>(peerRead.Profile);
                File.WriteAllText(Path.Combine(root,"dynamic.json"),json);

                await using var mcp=new TestStdio(root,timeout.Token);
                await mcp.Request("initialize",new(){["protocolVersion"]="2025-06-18"});
                JsonNode started=await mcp.Call("tb_run_start",new(){["profile"]="dynamic.json",["mode"]="test",["scenario"]="test",["confirm"]=true,["timeoutSeconds"]=40});
                Assert.Equal("running",(string?)started["state"]);
                string runId=(string)started["runId"]!;
                peer=Task.Run(()=>
                {
                    var thread=new OneThread();
                    return thread.Run(async()=>
                    {
                        await using var desk=new LinkDesk(new LinkChanges(Path.Combine(root,"peer-unused.json")),action=>thread.Post(_=>action(),null));
                        TestMode mode=peerProfile.Modes.Single();
                        foreach(var item in desk.ItemsOf(peerProfile,mode))McpWorkspace.Guard(item.Setup);
                        var run=new ScenarioRun(desk,new ScenarioPlan(peerProfile,mode,peerProfile.Scenarios.Single())){IsConfirmed=true};
                        using var registration=timeout.Token.Register(()=>thread.Post(_=>run.Stop(),null));
                        RunRecord record=await run.RunAsync();
                        await peerMayClose.Task.WaitAsync(timeout.Token);
                        return record;
                    });
                });
                JsonNode status;
                do
                {
                    await Task.Delay(100,timeout.Token);
                    status=await mcp.Call("tb_run_status",new(){["runId"]=runId});
                }while((string?)status["state"]=="running");
                string resultPath=Path.Combine(root,(string)status["output"]!);
                string resultText=File.Exists(resultPath)?File.ReadAllText(resultPath):"(no result)";
                if(malformed)
                {
                    Assert.True((string?)status["state"]=="fail",status+"\n"+resultText);
                    peerMayClose.TrySetResult(true);
                    var failedPeer=await peer.WaitAsync(timeout.Token);
                    Assert.NotEqual(RunVerdict.Pass,failedPeer.Verdict);
                    JsonNode[] failedWire=File.ReadLines(Path.Combine(Path.GetDirectoryName(resultPath)!,"wire-test.jsonl")).Select(line=>JsonNode.Parse(line)!).ToArray();
                    var received=failedWire.Where(w=>Is(w,"kind","secs")&&Is(w,"code","S6F11")).ToArray();
                    var sent=failedWire.Where(w=>Is(w,"kind","secs")&&Is(w,"code","S6F12")).ToArray();
                    Assert.True(received.Length==2,$"Malformed fixture must first receive two actual primaries. Receiver={resultText}; peer={string.Join(";",failedPeer.Steps.Select(step=>$"{step.Index}:{step.Result}:{step.Why}"))}; wire={string.Join(";",failedWire.Select(w=>w.ToJsonString()))}");
                    Assert.Single(sent);
                    Assert.Equal((uint)received[0]["number"]!,(uint)sent[0]["number"]!);
                    Assert.NotEqual((uint)received[1]["number"]!,(uint)sent[0]["number"]!);
                    JsonNode diagnosis=await mcp.Call("tb_diagnose",new(){["path"]=(string)status["output"]!,["scenario"]="test"});
                    Assert.DoesNotContain("<SECSMessage",diagnosis.ToJsonString());
                    Assert.DoesNotContain(new string('X',17),diagnosis.ToJsonString());
                    return;
                }
                Assert.True((string?)status["state"]=="pass",status+"\n"+resultText);
                peerMayClose.TrySetResult(true);
                var peerRecord=await peer.WaitAsync(timeout.Token);
                Assert.True(peerRecord.Verdict==RunVerdict.Pass,string.Join("; ",peerRecord.Steps.Select(s=>$"{s.Index}:{s.Result}:{s.Why}")));
                JsonNode result=JsonNode.Parse(resultText)!;
                var record=JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(resultPath)!,(string)result["record"]!)))!;
                var steps=record["runs"]![0]!["steps"]!.AsArray();
                for(int count=0;count<=2;count++)
                {
                    JsonNode observed=steps.Single(step=>(int)step!["index"]! == count*2+2)!;
                    Assert.Equal("Pass",(string?)observed["result"]);
                    JsonArray rows=observed["content"]!["rows"]!.AsArray();
                    Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture),(string?)rows.Single(row=>(string?)row![0]=="REPORTS.#")![1]);
                    if(count>0)Assert.Equal("actual"+(count-1),(string?)rows.Single(row=>(string?)row![0]==$"REPORTS[{count}].VALUE")![1]);
                    Assert.Empty(observed["content"]!["raw"]!.AsArray());
                    Assert.DoesNotContain(observed["checks"]!.AsArray(),check=>(string?)check!["state"]=="Taken"||((string?)check["name"])?.StartsWith("REPORTS[")==true);
                }
                JsonNode[] wire=File.ReadLines(Path.Combine(Path.GetDirectoryName(resultPath)!,"wire-test.jsonl")).Select(line=>JsonNode.Parse(line)!).ToArray();
                var requests=wire.Where(w=>Is(w,"kind","secs")&&Is(w,"code","S6F11")).ToArray();
                var answers=wire.Where(w=>Is(w,"kind","secs")&&Is(w,"code","S6F12")).ToArray();
                Assert.Equal(3,requests.Length);Assert.Equal(3,answers.Length);
                for(int i=0;i<3;i++)
                {
                    Assert.False((bool)requests[i]["sent"]!);Assert.True((bool)answers[i]["sent"]!);
                    Assert.Equal((uint)requests[i]["number"]!,(uint)answers[i]["number"]!);
                }
                Assert.DoesNotContain(wire,w=>w.ToJsonString().Contains("<SECSMessage"));
            }
            finally
            {
                if(peer is { IsCompleted:false })timeout.Cancel();
                peerMayClose.TrySetResult(true);
                if(peer is not null)try{await peer.WaitAsync(TimeSpan.FromSeconds(15));}catch when(timeout.IsCancellationRequested){}
                Directory.Delete(root,true);
            }
        }

        private static bool Is(JsonNode node, string property, string value) => (string?)node[property] == value;

        /// <summary>Injects JSON-RPC requests into the real stdio host, keeping the input open for polling.</summary>
        private sealed class TestStdio : IAsyncDisposable
        {
            private readonly Input _input = new();
            private readonly Output _output = new();
            private readonly CancellationToken _stop;
            private readonly Task _host;
            private int _id;
            public TestStdio(string root, CancellationToken stop)
            {
                _stop = stop;
                _host = McpHost.RunAsync(root, execution: true, _input, _output, stop);
            }
            public async Task<JsonNode> Call(string name, JsonObject args)
            {
                JsonNode result = await Request("tools/call", new() { ["name"] = name, ["arguments"] = args });
                Assert.False((bool)result["isError"]!, result["content"]![0]!["text"]!.ToString());
                return JsonNode.Parse((string)result["content"]![0]!["text"]!)!;
            }
            public async Task<JsonNode> Request(string method, JsonObject args)
            {
                int id = ++_id;
                _input.Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = args }.ToJsonString() + "\n");
                JsonNode reply = JsonNode.Parse(await _output.Lines.Reader.ReadAsync(_stop))!;
                Assert.Equal(id, (int)reply["id"]!);
                return reply["result"]!;
            }
            public async ValueTask DisposeAsync()
            {
                _input.End();
                await _host.WaitAsync(TimeSpan.FromSeconds(15));
            }

            private sealed class Input : TextReader
            {
                private readonly Channel<char> _channel = Channel.CreateUnbounded<char>();
                public void Send(string text) { foreach (char c in text) _channel.Writer.TryWrite(c); }
                public void End() => _channel.Writer.TryComplete();
                public override async Task<int> ReadAsync(char[] buffer, int index, int count)
                {
                    if (!await _channel.Reader.WaitToReadAsync()) return 0;
                    if (!_channel.Reader.TryRead(out char c)) return 0;
                    buffer[index] = c;
                    return 1;
                }
            }

            private sealed class Output : TextWriter
            {
                public Channel<string> Lines { get; } = Channel.CreateUnbounded<string>();
                public override Encoding Encoding => Encoding.UTF8;
                public override Task WriteLineAsync(string? value) { Lines.Writer.TryWrite(value!); return Task.CompletedTask; }
            }
        }
    }
}
