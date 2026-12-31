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

namespace NexaTestBench.Cli.Tests
{
    /// <summary>Real protocol traffic between two in-process Work test peers, never hardware.</summary>
    public sealed class McpProtocolLoopbackTests
    {
        [Theory]
        [InlineData("0.02")]
        [InlineData("0.5")]
        public async Task Mcp_runs_combined_secs_hsms_and_mc3e_scenario_and_retains_wire_evidence(string pollSeconds)
        {
            string root = Directory.CreateTempSubdirectory("work-mcp-protocol-").FullName;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var peerMayClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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

                peerMayClose.TrySetResult();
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
                peerMayClose.TrySetResult();
                if (peer is not null)
                {
                    try { await peer.WaitAsync(TimeSpan.FromSeconds(15)); }
                    catch when (timeout.IsCancellationRequested) { }
                }
                Directory.Delete(root, true);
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
                public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
                {
                    if (!await _channel.Reader.WaitToReadAsync(cancellationToken)) return 0;
                    if (!_channel.Reader.TryRead(out char c)) return 0;
                    buffer.Span[0] = c;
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
