using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaEmulator.Configuration;
using NexaEmulator.Desktop.ViewModels;
using NexaEmulator.Runtime;
using NexaEmulator.Workflows;
using NexaFramework.Workflow.Runtime;
using Xunit;

namespace NexaEmulator.Tests
{
    public sealed class GenericTcpWorkflowTests
    {
        private const string Settings = @"devices:
  - name: Generic
    listenAddress: 127.0.0.1
    port: 0
    workflowFolder: workflows
    tcp:
      role: Listen
      encoding: utf-8
      endHex: 0D0A
      maximumWireBytes: 512
      maximumPeers: 2
      queueCapacity: 8
      readTimeoutMs: 5000
      writeTimeoutMs: 3000
";

        [Fact]
        public void TcpProfileNoMapAndTriggerRoundTripPreserveMeaning()
        {
            var settings = EmulatorSettings.Parse(Settings);
            var device = Assert.Single(settings.Devices);
            Assert.NotNull(device.Tcp);
            Assert.Equal("0D0A", device.Tcp!.EndHex);
            Assert.Empty(device.MapFile);
            var copy = EmulatorSettings.Parse(settings.ToYaml());
            Assert.Equal("Listen", copy.Devices.Single().Tcp!.Role);
            Assert.DoesNotContain(SettingsChecker.Check(copy), f => f.Level == CheckLevel.Error);
            var row = new DeviceEditRow(copy.Devices.Single());
            row.TcpEndHex = "0A";
            Assert.Equal("0A", row.ToSettings().Tcp!.EndHex);
            Assert.Equal("0D0A", copy.Devices.Single().Tcp!.EndHex);
            var trigger = new TriggerSpec { Kind = TriggerKind.TcpReceived, Written = true };
            Assert.Equal(TriggerKind.TcpReceived, TriggerSpec.FromExtensions(trigger.ToExtensions(null)).Kind);
        }

        [Fact]
        public async Task RealHostRunsEachTcpFrameAndRepliesOnlyToOriginatingPeerWithoutPlcMap()
        {
            string folder = Path.Combine(Path.GetTempPath(), "nexa-generic-tcp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(folder, "workflows"));
            try
            {
                var settings = EmulatorSettings.Parse(Settings);
                settings.BaseDirectory = folder;
                var model = new WorkflowModel("echo", "Echo");
                model.Trigger = new TriggerSpec { Kind = TriggerKind.TcpReceived, Written = true };
                var delay = model.AddNode(EmulatorNodeTypes.Find("delay")!, 0, 0);
                delay.SetText(delay.Type!.Properties.Single(p => p.Name == "ms"), "30");
                var reply = model.AddNode(EmulatorNodeTypes.Find("tcp.reply")!, 100, 0);
                reply.SetText(reply.Type!.Properties.Single(p => p.Name == "value"), "{$tcpText}");
                model.Edges.Add(new EdgeModel(model.NewEdgeId(), delay.Id, "out", reply.Id));
                model.Save(Path.Combine(folder, "workflows", "echo.workflow"));
                var runs = new ConcurrentQueue<RunEvent>();
                var traces = new ConcurrentQueue<TcpWorkflowTrace>();
                await using var host = await EmulatorHost.StartAsync(settings, engine => { engine.Progress += (s,e) => runs.Enqueue(e); engine.TcpTrace += traces.Enqueue; });
                var device = Assert.Single(host.Devices);
                Assert.Null(device.Error);
                Assert.Null(device.Device);
                Assert.NotNull(device.Tcp);
                Assert.NotNull(device.Engine);
                Assert.True(Assert.Single(device.Engine!.Workflows).IsRunnable);
                using var a = new TcpClient();
                using var b = new TcpClient();
                await a.ConnectAsync(IPAddress.Loopback, device.Tcp!.BoundPort);
                await b.ConnectAsync(IPAddress.Loopback, device.Tcp.BoundPort);
                var first = Encoding.UTF8.GetBytes("A\r\nB\r\nC\r\n");
                var other = Encoding.UTF8.GetBytes("D\r\n");
                await a.GetStream().WriteAsync(first, 0, first.Length);
                await b.GetStream().WriteAsync(other, 0, other.Length);
                Assert.Equal(first, await Read(a, first.Length));
                Assert.Equal(other, await Read(b, other.Length));
                await TestSupport.EventuallyAsync(() => runs.Count(e => e.Kind == RunEventKind.RunFinished && e.Status == "Succeeded") == 4,
                    "Every admitted frame must run exactly once");
                Assert.Equal(4, runs.Count(e => e.Kind == RunEventKind.RunStarted));
                Assert.Equal(4, traces.Count(e => e.Direction == "TX"));
                foreach (var tx in traces.Where(e => e.Direction == "TX")) Assert.Contains(traces, rx => rx.Direction == "Received" && rx.RunId == tx.RunId && rx.Session == tx.Session && rx.Hex == tx.Hex);
            }
            finally { Directory.Delete(folder, true); }
        }

        private static async Task<byte[]> Read(TcpClient peer, int count)
        {
            byte[] result = new byte[count];
            int at = 0;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var registration = stop.Token.Register(peer.Close);
            while (at < count)
            {
                int read = await peer.GetStream().ReadAsync(result, at, count - at);
                Assert.True(read > 0);
                at += read;
            }
            return result;
        }
    }
}

