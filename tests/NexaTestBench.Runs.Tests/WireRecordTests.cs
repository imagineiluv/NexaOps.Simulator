using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    public sealed class WireRecordTests : IDisposable
    {
        private readonly string _folder = TestBcl.TempFolder("wire-").FullName;

        private string File1 => Path.Combine(_folder, "wire.jsonl");

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        private static JsonElement[] Read(string path) => File.ReadAllLines(path).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();

        [Fact]
        public void Everything_that_passes_is_kept_whole_and_the_first_real_step_is_marked()
        {
            Stage stage = new Stage("indexer.json", "all", "S02-1").Connected();
            string glass = new('G', 500);
            var run = new ScenarioRun(stage.Desk, stage.Plan);
            using (var wire = new WireRecord(File1, stage.Desk, run))
            {
                Task<RunRecord> running = run.RunAsync();
                stage.Drain();
                stage.Plc.Turn(("SendAble", true));
                stage.Eqp.Frame("REQ", "RGET", "FLD-0009|L|P01:01|ARM:L|LOT-7|GL-77");
                stage.Pass(1);
                stage.Tc.Secs(new(6, 13, true, 5, Item.L(Item.A(glass))));
                stage.Drain();
                run.Stop();
                stage.Drain();
                Assert.True(running.IsCompleted);
                Assert.Null(wire.Problem);
            }

            // 끝난 뒤의 일은 적지 않는다.
            stage.Tc.Secs(new(6, 13, true, 6, Item.L()));
            stage.Drain();

            JsonElement[] lines = Read(File1);
            Assert.Equal(("nexa-wire/0.1", "S02-1"), (lines[0].GetProperty("schema").GetString(), lines[0].GetProperty("scenario").GetString()));
            Assert.Single(lines, line => line.GetProperty("kind").GetString() == "begin");
            Assert.Contains(lines, line => line.GetProperty("kind").GetString() == "signal" && line.GetProperty("signal").GetString() == "SendAble" && line.GetProperty("on").GetBoolean());
            Assert.Equal(new[] { false, true }, lines.Where(line => line.GetProperty("kind").GetString() == "frame").Select(line => line.GetProperty("sent").GetBoolean()));
            JsonElement report = Assert.Single(lines, line => line.GetProperty("kind").GetString() == "secs");
            Assert.Contains(glass, report.GetProperty("body").GetString()!, StringComparison.Ordinal);
            Assert.NotEqual(Guid.Empty,report.GetProperty("sessionEpoch").GetGuid());
            Assert.False(report.TryGetProperty("operationId",out _)); // inbound primary has no local send operation
        }

        [Fact]
        public void A_file_that_cannot_be_written_does_not_stop_the_test()
        {
            File.WriteAllText(File1, "앞의 기록");
            Stage stage = new Stage("indexer.json", "all", "S02-1").Connected();
            var run = new ScenarioRun(stage.Desk, stage.Plan);
            using var wire = new WireRecord(File1, stage.Desk, run);
            Assert.NotNull(wire.Problem);
            _ = run.RunAsync();
            stage.Drain();
            stage.Eqp.Frame("REQ", "RGET", "FLD-0009|L|P01:01|ARM:L|LOT-7|GL-77");
            stage.Pass(1);
            Assert.NotEmpty(run.Record.Steps);
            Assert.Equal("앞의 기록", File.ReadAllText(File1));
            run.Stop();
            stage.Drain();
        }
    }
}
