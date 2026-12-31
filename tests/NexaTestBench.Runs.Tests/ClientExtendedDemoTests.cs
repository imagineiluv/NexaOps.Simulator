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
    public sealed class ClientExtendedDemoTests
    {
        private const string FileName = "client-plc-tc-extended-demo.json";
        private static string Read() => File.ReadAllText(Path.Combine("profiles", FileName));

        [Fact]
        public void Companion_is_client_only_and_all_nine_scenarios_compile_without_manual_steps()
        {
            var result = ProfileFile.Read(Read());
            Assert.Empty(result.Problems);
            var profile = Assert.IsType<Profile>(result.Profile);
            var mode = Assert.Single(profile.Modes);
            Assert.Equal(new[] { "client" }, mode.Target);
            Assert.Equal(Enumerable.Range(7, 9).Select(n => $"H{n:00}"), profile.Scenarios.Select(s => s.Id));
            foreach (var setup in LinkSetup.For(profile, mode))
                Assert.Equal("127.0.0.1", setup.Host);
            foreach (var scenario in profile.Scenarios)
            {
                var plan = new ScenarioPlan(profile, mode, scenario);
                Assert.Equal(2, plan.Links.Count);
                Assert.All(plan.Visible, index => Assert.NotEqual(StepKind.Manual, plan.KindOf(index)));
                Assert.Equal(plan.Visible, ScenarioWorkflowCompiler.Compile(plan).Definition.Graph.Nodes.Select(n => n.Properties["index"].GetInt32()));
            }
        }

        [Theory]
        [InlineData("H09", "S2F41", "S2F42")]
        [InlineData("H10", "S5F1", "S5F2")]
        public void Selected_scenarios_run_with_two_real_loopback_protocols_and_correlated_wire_evidence(
            string scenario, string primary, string secondary)
        {
            JsonNode fixture = JsonNode.Parse(Read())!;
            fixture["modes"]!.AsArray().Add(new JsonObject { ["id"] = "fake-client", ["name"] = "Synthetic client peer",
                ["target"] = new JsonArray("plc", "tc"), ["hide"] = new JsonArray(), ["caution"] = false });
            fixture["scenarios"] = new JsonArray(fixture["scenarios"]!.AsArray().Single(s => (string?)s!["id"] == scenario)!.DeepClone());
            var reservations = new List<TcpListener>();
            try
            {
                foreach (var link in fixture["links"]!.AsArray())
                {
                    var listener = new TcpListener(IPAddress.Loopback, 0);
                    listener.Start(); reservations.Add(listener);
                    link!["address"] = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
                }
            }
            finally { foreach (var listener in reservations) listener.Stop(); }
            var read = ProfileFile.Read(fixture.ToJsonString());
            Assert.Empty(read.Problems);
            Profile profile = read.Profile!;
            string root = Directory.CreateTempSubdirectory("client-extended-").FullName;
            var pump = new Pump();
            try
            {
                RunRecord[] records = pump.Run(async () =>
                {
                    await using var harness = Desk("harness");
                    await using var peer = Desk("peer");
                    var test = new ScenarioRun(harness, Plan("client"));
                    var fake = new ScenarioRun(peer, Plan("fake-client"));
                    using var wire = new WireRecord(Path.Combine(root, "harness.jsonl"), harness, test);
                    using var fakeWire = new WireRecord(Path.Combine(root, "peer.jsonl"), peer, fake);
                    var runs = await Task.WhenAll(test.RunAsync(), fake.RunAsync());
                    Assert.Null(wire.Problem);
                    Assert.Null(fakeWire.Problem);
                    return runs;
                });
                foreach (var record in records)
                    Assert.True(record.Verdict == RunVerdict.Pass, string.Join('\n', record.Steps.Select(s => $"{s.Index}: {s.Result} {s.Mark} {s.Why}")));
                var lines = File.ReadLines(Path.Combine(root, scenario == "H09" ? "peer.jsonl" : "harness.jsonl"))
                    .Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
                var primaries = lines.Where(x => Field(x, "kind") == "secs" && Field(x, "code") == primary && !x.GetProperty("sent").GetBoolean()).ToArray();
                Assert.NotEmpty(primaries);
                foreach (var p in primaries)
                {
                    Assert.True(p.GetProperty("wait").GetBoolean());
                    var reply = Assert.Single(lines, x => Field(x, "kind") == "secs" && Field(x, "code") == secondary
                        && x.GetProperty("sent").GetBoolean() && x.GetProperty("number").GetUInt32() == p.GetProperty("number").GetUInt32());
                    Assert.False(reply.GetProperty("wait").GetBoolean());
                }
                var harnessLines = File.ReadLines(Path.Combine(root, "harness.jsonl")).Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
                Assert.Contains(harnessLines, x => Field(x, "kind") == "signal" &&
                    Field(x, "signal") == (scenario == "H10" ? "Fault" : "Done") && x.GetProperty("on").GetBoolean());
            }
            finally { Directory.Delete(root, true); }

            LinkDesk Desk(string name) => new(new LinkChanges(Path.Combine(root, name + ".json")), action => pump.Post(_ => action(), null));
            ScenarioPlan Plan(string mode) => new(profile, profile.Modes.Single(m => m.Id == mode), profile.Scenarios.Single());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Local_mode_rejection_requires_negative_ack_and_no_plc_start(bool wrongAck)
        {
            WithStage("H08", stage =>
            {
                Assert.Contains(stage.Tc.Sent.OfType<HsmsMessage>(), m => m.Message is { Stream: 2, Function: 41 } &&
                    m.Message.Root!.ToString().Contains("DEMO_LOCAL", StringComparison.Ordinal));
                Ack(stage, 0, 11);
                Assert.Contains(stage.Tc.Sent.OfType<HsmsMessage>(), m => m.Message is { Stream: 2, Function: 41 } &&
                    m.Message.Root!.ToString().Contains("DEMO_START", StringComparison.Ordinal));
                Ack(stage, wrongAck ? (byte)0 : (byte)2, 12);
                stage.Pass(10);
                Assert.Equal(wrongAck ? RunVerdict.Fail : RunVerdict.Pass, stage.End().Verdict);
                Assert.DoesNotContain("Ready ON", stage.Plc.Written);
                Assert.DoesNotContain("Done ON", stage.Plc.Written);
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Delayed_ready_and_completion_require_observed_start_and_report(bool missingReport)
        {
            WithStage("H13", stage =>
            {
                Ack(stage, 0, 11);
                stage.Plc.Turn(("StartRequest", true)); stage.Pass(.5);
                Assert.DoesNotContain("Ready ON", stage.Plc.Written);
                stage.Pass(3); Assert.Contains("Ready ON", stage.Plc.Written);
                stage.Plc.Turn(("StartRequest", false)); stage.Pass(1);
                if (!missingReport)
                {
                    stage.Tc.Secs(new SecsMessage(6, 11, true, 42, Item.L(Item.U4(701), Item.U4(9901), Item.L())));
                    stage.Pass(3);
                }
                stage.Pass(10);
                Assert.Equal(missingReport ? RunVerdict.Fail : RunVerdict.Pass, stage.End().Verdict);
            });
        }

        [Fact]
        public void Initial_gem_requests_check_explicit_model_status_and_time_ack()
        {
            WithStage("H07", stage =>
            {
                Assert.Contains(stage.Tc.Sent.OfType<HsmsMessage>(), m => m.Message is { Stream: 1, Function: 1 });
                stage.Tc.Secs(new SecsMessage(1, 2, false, 11, Item.L(Item.A("TESTER"), Item.A("0.1"))));
                stage.Tc.Answered.TrySetResult(); stage.Pass(.3);
                Assert.Contains(stage.Tc.Sent.OfType<HsmsMessage>(), m => m.Message is { Stream: 1, Function: 5 });
                stage.Tc.Secs(new SecsMessage(1, 6, false, 12, Item.L(Item.A("DEMO_IDLE"))));
                stage.Pass(.3);
                Assert.Contains(stage.Tc.Sent.OfType<HsmsMessage>(), m => m.Message is { Stream: 2, Function: 31 });
                stage.Tc.Secs(new SecsMessage(2, 32, false, 13, Item.B(0)));
                stage.Pass(3);
                Passed(stage);
            });
        }

        [Fact]
        public void Unknown_lot_rejects_both_validation_and_track_in_without_production()
        {
            WithStage("H11", stage =>
            {
                Assert.Contains("DEMO_LOT_VALIDATE_LOT999", stage.Tc.Sent.OfType<HsmsMessage>().Last().Message.Root!.ToString());
                Ack(stage, 2, 11);
                Assert.Contains("DEMO_TRACK_IN_LOT999", stage.Tc.Sent.OfType<HsmsMessage>().Last().Message.Root!.ToString());
                Ack(stage, 2, 12);
                stage.Pass(3);
                Passed(stage);
                Assert.DoesNotContain("Ready ON", stage.Plc.Written);
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Reconnect_observes_same_report_on_new_session_and_counts_extra_duplicate_as_failure(bool extra)
        {
            WithStage("H12", stage =>
            {
                Ack(stage, 0, 11);
                stage.Plc.Turn(("StartRequest", true)); stage.Pass(1);
                Assert.Contains("Done ON", stage.Plc.Written);
                StageLink first = stage.Tc;
                first.Secs(Event(41)); stage.Pass(.5);
                Assert.Contains(first.Sent.OfType<HsmsMessage>(), m => m.Message is { Stream: 6, Function: 12, SystemBytes: 41 });
                Assert.True(first.Closed);
                stage.Pass(.7);
                StageLink second = stage.Tc;
                Assert.NotSame(first, second);
                second.Report(ConnectionState.Connected);
                stage.Pass(.2);
                second.Secs(Event(42)); stage.Pass(.3);
                Assert.Contains(second.Sent.OfType<HsmsMessage>(), m => m.Message is { Stream: 6, Function: 12, SystemBytes: 42 });
                if (extra) second.Secs(Event(43));
                stage.Plc.Turn(("StartRequest", false));
                stage.Pass(3);
                Assert.Equal(extra ? RunVerdict.Fail : RunVerdict.Pass, stage.End().Verdict);
            });
            static SecsMessage Event(uint number) => new(6, 11, true, number, Item.L(Item.U4(701), Item.U4(9901), Item.L()));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Missing_ready_only_passes_if_client_supplies_stop_and_clear(bool missingStop)
        {
            WithStage("H14", stage =>
            {
                Ack(stage, 0, 11);
                stage.Plc.Turn(("StartRequest", true)); stage.Pass(3);
                Assert.DoesNotContain("Ready ON", stage.Plc.Written);
                if (!missingStop)
                {
                    stage.Plc.Turn(("StopRequest", true)); stage.Pass(.2);
                    stage.Plc.Turn(("StartRequest", false)); stage.Pass(3);
                    Assert.Contains("Stopped ON", stage.Plc.Written);
                }
                stage.Pass(10);
                Assert.Equal(missingStop ? RunVerdict.Fail : RunVerdict.Pass, stage.End().Verdict);
            });
        }

        [Fact]
        public void Negative_alarm_ack_and_reset_are_observable_separate_actions()
        {
            WithStage("H15", stage =>
            {
                Ack(stage, 0, 11);
                stage.Plc.Turn(("StartRequest", true)); stage.Pass(.2);
                Assert.Contains("Fault ON", stage.Plc.Written);
                stage.Tc.Secs(new SecsMessage(5, 1, true, 40, Item.L(Item.B(128), Item.U4(98001), Item.A("DEMO_FAULT"))));
                stage.Pass(.2);
                var alarmAck = Assert.Single(stage.Tc.Sent.OfType<HsmsMessage>(), m => m.Message is { Stream: 5, Function: 2 }).Message;
                Assert.Equal(40u, alarmAck.SystemBytes);
                Assert.Equal((byte)1, alarmAck.Root!.GetValue<byte>());
                stage.Plc.Turn(("StopRequest", true)); stage.Pass(.2);
                stage.Plc.Turn(("StartRequest", false)); stage.Pass(.4);
                Assert.Contains("DEMO_RESET", stage.Tc.Sent.OfType<HsmsMessage>().Last().Message.Root!.ToString());
                Ack(stage, 0, 12);
                stage.Plc.Turn(("ResetRequest", true)); stage.Pass(.2);
                Assert.Contains("Fault OFF", stage.Plc.Written);
                stage.Tc.Secs(new SecsMessage(5, 1, true, 41, Item.L(Item.B(0), Item.U4(98001), Item.A("DEMO_FAULT"))));
                stage.Pass(.4);
                stage.Plc.Turn(("StopRequest", false)); stage.Pass(.2);
                stage.Plc.Turn(("ResetRequest", false)); stage.Pass(3);
                Passed(stage);
            });
        }

        private static void Passed(Stage stage)
        {
            var record = stage.End();
            Assert.True(record.Verdict == RunVerdict.Pass, string.Join('\n', record.Steps.Select(s => $"{s.Index}: {s.Result} {s.Mark} {s.Why}")));
        }
        private static void Ack(Stage stage, byte ack, uint system)
        {
            stage.Tc.Secs(new SecsMessage(2, 42, false, system, Item.L(Item.B(ack), Item.L())));
            stage.Tc.Answered.TrySetResult();
            stage.Pass(.3);
        }

        private static void WithStage(string scenario, Action<Stage> action)
        {
            var before = SynchronizationContext.Current;
            var stage = new Stage(FileName, "client", scenario, text => text.Replace("\"fresh\": true", "\"fresh\": false", StringComparison.Ordinal))
                .Connected().Start();
            try
            {
                stage.Plc.ReadAway("StartRequest", "StopRequest");
                stage.Pass(.4);
                action(stage);
            }
            finally { stage.Run.Stop(); stage.Drain(); SynchronizationContext.SetSynchronizationContext(before); }
        }

        private static string? Field(JsonElement line, string name) => line.TryGetProperty(name, out var value) ? value.GetString() : null;
    }
}
