using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;
using ConnectionState = NexaTestBench.Links.ConnectionState;

namespace NexaTestBench.Runs.Tests
{
    /// <summary>Fictional client only: TestBench simultaneously supplies an MC3E equipment peer and an HSMS TC host.
    /// No customer client or equipment is involved in these acceptance tests.</summary>
    public sealed class ClientDemoTests
    {
        private const string FileName = "client-plc-tc-demo.json";
        private static string Text() => File.ReadAllText(Path.Combine("profiles", FileName));

        [Fact]
        public void Every_demo_scenario_targets_only_client_and_compiles_actual_framework_nodes()
        {
            ProfileReadResult read = ProfileFile.Read(Text());
            Assert.Empty(read.Problems);
            Profile profile = Assert.IsType<Profile>(read.Profile);
            TestMode mode = Assert.Single(profile.Modes);
            Assert.Equal("client", mode.Id);
            Assert.Equal(new[] { "client" }, mode.Target);
            Assert.Equal(6, profile.Scenarios.Count);
            var setups = LinkSetup.For(profile, mode).ToDictionary(s => s.Link.Id);
            Assert.Equal(LinkRole.Listen, setups["plc"].Role);
            Assert.Equal(LinkRole.Dial, setups["tc"].Role);
            Assert.All(setups.Values, s => Assert.Equal("127.0.0.1", s.Host));
            foreach (Scenario scenario in profile.ScenariosOf(mode))
            {
                var plan = new ScenarioPlan(profile, mode, scenario);
                Assert.Equal(2, plan.Links.Count);
                var workflow = ScenarioWorkflowCompiler.Compile(plan);
                Assert.Equal(plan.Visible, workflow.Definition.Graph.Nodes.Select(n => n.Properties["index"].GetInt32()));
                Assert.All(plan.Visible, index => Assert.NotEqual(StepKind.Manual, plan.KindOf(index)));
            }
        }

        [Fact]
        public void Normal_client_cycle_runs_two_real_loopback_protocols_with_a_synthetic_opposite_peer()
        {
            // The opposite mode exists only inside this acceptance test. It plays the client, not a real implementation.
            JsonNode fixture = JsonNode.Parse(Text())!;
            fixture["modes"]!.AsArray().Add(new JsonObject { ["id"] = "fake-client-peer", ["name"] = "Synthetic client peer", ["target"] = new JsonArray("plc", "tc"), ["hide"] = new JsonArray(), ["caution"] = false });
            JsonNode selected = fixture["scenarios"]!.AsArray().Single(s => (string?)s!["id"] == "H01")!.DeepClone();
            fixture["scenarios"] = new JsonArray(selected);
            var reservations = new List<TcpListener>();
            try
            {
                foreach (JsonNode? link in fixture["links"]!.AsArray())
                {
                    var listener = new TcpListener(IPAddress.Loopback, 0);
                    listener.Start(); reservations.Add(listener);
                    link!["address"] = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
                }
            }
            finally { foreach (var reservation in reservations) reservation.Stop(); }
            ProfileReadResult read = ProfileFile.Read(fixture.ToJsonString());
            Assert.Empty(read.Problems);
            Profile profile = read.Profile!;
            var pump = new Pump();
            string root = TestBcl.TempFolder("client-demo-").FullName;
            try
            {
                RunRecord[] records = pump.Run(async () =>
                {
                    await using var harness = Desk("harness");
                    await using var syntheticClient = Desk("peer");
                    var test = new ScenarioRun(harness, Plan("client"));
                    var peer = new ScenarioRun(syntheticClient, Plan("fake-client-peer"));
                    using var wire = new WireRecord(Path.Combine(root, "wire.jsonl"), harness, test);
                    using var peerWire = new WireRecord(Path.Combine(root, "peer-wire.jsonl"), syntheticClient, peer);
                    var done = await Task.WhenAll(test.RunAsync(), peer.RunAsync());
                    Assert.Null(wire.Problem);
                    Assert.Null(peerWire.Problem);
                    return done;
                });
                foreach (RunRecord record in records)
                {
                    Assert.True(record.Verdict == RunVerdict.Pass, string.Join("\n", record.Steps.Select(s => $"{s.Index}: {s.Result} {s.Mark} {s.Why}")));
                    Assert.Equal(record.Plan.Visible.Count, record.Steps.Count());
                }
                var lines = File.ReadLines(Path.Combine(root, "wire.jsonl")).Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
                var peerLines = File.ReadLines(Path.Combine(root, "peer-wire.jsonl")).Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
                VerifyPair(peerLines, "S2F41", "S2F42"); // client receiver-side primary, not pre-send placeholder.
                VerifyPair(lines, "S6F11", "S6F12");     // TC (TestBench) receiver-side primary.
                AssertActualResponse(lines,"S2F42");
                AssertActualResponse(peerLines,"S6F12");
                Assert.Contains(lines, x => Field(x, "kind") == "signal" && Field(x, "signal") == "Done" && x.GetProperty("on").GetBoolean());
            }
            finally { Directory.Delete(root, true); }

            LinkDesk Desk(string name) => new(new LinkChanges(Path.Combine(root, name + ".json")), action => pump.Post(_ => action(), null));
            ScenarioPlan Plan(string mode) => new(profile, profile.Modes.Single(m => m.Id == mode), profile.Scenarios.Single());
        }

        private static void VerifyPair(JsonElement[] lines, string primary, string secondary)
        {
            var p = Assert.Single(lines, x => Field(x, "kind") == "secs" && Field(x, "code") == primary);
            var s = Assert.Single(lines, x => Field(x, "kind") == "secs" && Field(x, "code") == secondary);
            Assert.False(p.GetProperty("sent").GetBoolean());
            Assert.True(s.GetProperty("sent").GetBoolean());
            Assert.True(p.GetProperty("wait").GetBoolean());
            Assert.False(s.GetProperty("wait").GetBoolean());
            Assert.Equal(p.GetProperty("number").GetUInt32(), s.GetProperty("number").GetUInt32());
            Assert.NotEqual(Guid.Empty,p.GetProperty("sessionEpoch").GetGuid());
            Assert.False(s.TryGetProperty("sessionEpoch",out _));
            Assert.False(s.TryGetProperty("operationId",out _));
        }

        private static void AssertActualResponse(JsonElement[] rows,string code)
        {
            var response=Assert.Single(rows,row=>Field(row,"kind")=="secs"&&Field(row,"code")==code&&!row.GetProperty("sent").GetBoolean());
            Assert.NotEqual(Guid.Empty,response.GetProperty("sessionEpoch").GetGuid());
            Assert.NotEqual(Guid.Empty,response.GetProperty("operationId").GetGuid());
            Assert.NotEqual(0u,response.GetProperty("number").GetUInt32());
        }

        // All following cases use deterministic fake client events with the actual profile and Framework runner.
        // They demonstrate stimulus/verification semantics, not correctness of an external client implementation.
        [Theory]
        [InlineData("H02", false, false)]
        [InlineData("H03", true, false)]
        [InlineData("H04", false, false)]
        [InlineData("H05", true, true)]
        public void Fault_missing_ack_disconnect_and_reject_cases_issue_expected_stimulus_and_observe_stop(string scenario, bool completed, bool negativeAck)
        {
            SynchronizationContext? before = SynchronizationContext.Current;
            Stage stage = ConnectedFake(scenario);
            try
            {
                StartRequest(stage);
                if (scenario == "H02")
                {
                    Assert.Contains("Fault ON", stage.Plc.Written);
                }
                else if (scenario == "H04")
                {
                    stage.Pass(.5);
                    Assert.True(stage.Tc.Closed);
                }
                if (completed)
                {
                    stage.Pass(.8);
                    Assert.Contains("Ready ON", stage.Plc.Written);
                    Assert.Contains("Done ON", stage.Plc.Written);
                    stage.Tc.Secs(new SecsMessage(6, 11, true, 47, Item.L(Item.U4(1), Item.U4(9001), Item.L())));
                    stage.Pass(.5);
                    var replies = stage.Tc.Sent.OfType<HsmsMessage>().Where(m => m.Message.Stream == 6 && m.Message.Function == 12).ToArray();
                    if (negativeAck)
                    {
                        var reply = Assert.Single(replies).Message;
                        Assert.Equal(47u, reply.SystemBytes);
                        Assert.Equal((byte)1, reply.Root!.GetValue<byte>());
                    }
                    else Assert.Empty(replies); // H03: deliberate withhold even though incoming W=true.
                }
                if (scenario == "H03") stage.Pass(3); // Synthetic peer supplies stop after its demonstration delay.
                stage.Plc.Turn(("StopRequest", true)); stage.Pass(.15);
                stage.Plc.Turn(("StartRequest", false)); stage.Pass(3);
                RunRecord result = stage.End();
                Assert.True(result.Verdict == RunVerdict.Pass, string.Join("\n", result.Steps.Select(s => $"{s.Index}: {s.Result} {s.Why}")));
                Assert.Contains("Stopped ON", stage.Plc.Written);
                if (completed) { Assert.Contains("Ready OFF", stage.Plc.Written); Assert.Contains("Done OFF", stage.Plc.Written); }
            }
            finally
            {
                stage.Run.Stop(); stage.Drain(); SynchronizationContext.SetSynchronizationContext(before);
            }
        }

        [Fact]
        public void Wrong_client_command_ack_fails_and_does_not_continue_to_simulated_production()
        {
            SynchronizationContext? before = SynchronizationContext.Current;
            Stage stage = ConnectedFake("H01");
            try
            {
                stage.Tc.Secs(new SecsMessage(2, 42, false, 12, Item.L(Item.B(1), Item.L())));
                stage.Tc.Answered.TrySetResult(true); stage.Pass(1);
                Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
                Assert.DoesNotContain("Ready ON", stage.Plc.Written);
                Assert.DoesNotContain("Done ON", stage.Plc.Written);
            }
            finally { stage.Run.Stop(); stage.Drain(); SynchronizationContext.SetSynchronizationContext(before); }
        }

        [Fact]
        public void Wrong_plc_request_is_not_treated_as_start_or_production()
        {
            SynchronizationContext? before = SynchronizationContext.Current;
            Stage stage = ConnectedFake("H01");
            try
            {
                stage.Tc.Secs(new SecsMessage(2, 42, false, 12, Item.L(Item.B(0), Item.L())));
                stage.Tc.Answered.TrySetResult(true); stage.Pass(.2);
                stage.Plc.Turn(("StopRequest", true)); // Wrong client PLC signal, not StartRequest.
                stage.Pass(9);
                Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
                Assert.DoesNotContain("Ready ON", stage.Plc.Written);
                Assert.DoesNotContain("Done ON", stage.Plc.Written);
            }
            finally { stage.Run.Stop(); stage.Drain(); SynchronizationContext.SetSynchronizationContext(before); }
        }

        [Fact]
        public void Explicit_stop_and_reset_are_distinct_and_do_not_create_a_new_start_or_report()
        {
            SynchronizationContext? before = SynchronizationContext.Current;
            Stage stage = ConnectedFake("H06");
            try
            {
                StartRequest(stage); stage.Pass(.4);
                var firstTwo = stage.Tc.Sent.OfType<HsmsMessage>().Where(m => m.Message is { Stream: 2, Function: 41 }).ToArray();
                Assert.Equal(2, firstTwo.Length);
                Assert.Contains("DEMO_STOP", firstTwo[1].Message.Root!.ToString());
                stage.Tc.Secs(new SecsMessage(2, 42, false, 13, Item.L(Item.B(0), Item.L())));
                stage.Pass(.2);
                stage.Plc.Turn(("StopRequest", true)); stage.Pass(.2);
                stage.Plc.Turn(("StartRequest", false)); stage.Pass(.5);
                Assert.Contains("Stopped ON", stage.Plc.Written);
                Assert.Contains("Ready OFF", stage.Plc.Written);
                var commands = stage.Tc.Sent.OfType<HsmsMessage>().Where(m => m.Message is { Stream: 2, Function: 41 }).ToArray();
                Assert.Equal(3, commands.Length);
                Assert.Contains("DEMO_RESET", commands[2].Message.Root!.ToString());
                stage.Tc.Secs(new SecsMessage(2, 42, false, 14, Item.L(Item.B(0), Item.L())));
                stage.Pass(.2);
                stage.Plc.Turn(("ResetRequest", true)); stage.Pass(.3);
                Assert.Contains("Stopped OFF", stage.Plc.Written);
                stage.Plc.Turn(("StopRequest", false)); stage.Pass(.2);
                stage.Plc.Turn(("ResetRequest", false)); stage.Pass(2);
                RunRecord record = stage.End();
                Assert.True(record.Verdict == RunVerdict.Pass, string.Join("\n", record.Steps.Select(s => $"{s.Index}: {s.Result} {s.Why}")));
                Assert.DoesNotContain("Done ON", stage.Plc.Written);
                Assert.DoesNotContain(stage.Tc.Sent.OfType<HsmsMessage>(), m => m.Message is { Stream: 6, Function: 12 });
            }
            finally { stage.Run.Stop(); stage.Drain(); SynchronizationContext.SetSynchronizationContext(before); }
        }
        private static Stage ConnectedFake(string scenario)
        {
            // StageLink fakes connection establishment; fresh network behavior is tested by H01's real peers.
            var stage = new Stage(FileName, "client", scenario, text => text.Replace("\"fresh\": true", "\"fresh\": false", StringComparison.Ordinal)).Connected().Start();
            stage.Plc.ReadAway("StartRequest", "StopRequest");
            stage.Pass(.4);
            Assert.Contains(stage.Tc.Sent.OfType<HsmsMessage>(), m => m.Message.Stream == 2 && m.Message.Function == 41);
            return stage;
        }

        private static void StartRequest(Stage stage)
        {
            stage.Tc.Secs(new SecsMessage(2, 42, false, 12, Item.L(Item.B(0), Item.L())));
            stage.Tc.Answered.TrySetResult(true); stage.Pass(.2);
            stage.Plc.Turn(("StartRequest", true)); stage.Pass(.3);
        }
        private static string? Field(JsonElement line, string name) => line.TryGetProperty(name, out var v) ? v.GetString() : null;
    }
}
