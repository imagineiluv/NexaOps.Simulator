using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Common.Tcp;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    public sealed class CommonTcpFoundationTests
    {
        private static async Task Until(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(20);
            Assert.True(condition(), "Timed out waiting for TCP observation.");
        }

        [Fact]
        public void DelimitersAreBoundedAndPrefixIsNotDiscarded()
        {
            var codec = new DelimitedFraming(new byte[] { 2 }, new byte[] { 3 }, 5);
            Assert.Equal(FrameState.More, codec.Find(new byte[] { 2, 10 }, out _, out _));
            Assert.Equal(FrameState.Done, codec.Find(new byte[] { 2, 10, 3, 2, 11, 3 }, out int length, out int used));
            Assert.Equal(1, length);
            Assert.Equal(3, used);
            Assert.Equal(FrameState.Bad, codec.Find(new byte[] { 4, 10, 3 }, out _, out _));
            Assert.Equal(FrameState.Bad, codec.Find(new byte[] { 2, 1, 1, 1, 1 }, out _, out _));
            Assert.Throws<ArgumentException>(() => codec.Wrap(new byte[] { 3 }));
            Assert.Equal(new byte[] { 2, 10, 3 }, codec.Wrap(new byte[] { 10 }));
        }

        [Fact]
        public async Task SplitCoalescedFramesStayOrderedWithExactWireAndReplyIdentity()
        {
            var frames = new ConcurrentQueue<TcpEvent>();
            using var host = new TcpEventHost("reader", new DelimitedFraming(Array.Empty<byte>(), new byte[] { 13, 10 }, 64),
                Encoding.ASCII, 2, 8, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
            await host.ListenAsync(IPAddress.Loopback, 0, async (e, ct) =>
            {
                frames.Enqueue(e);
                if (e.Kind == TcpEventKind.Received)
                    await host.ReplyAsync(e.SessionId, e.Payload, ct);
            });
            using var a = new TcpClient();
            using var b = new TcpClient();
            await a.ConnectAsync(IPAddress.Loopback, host.BoundPort);
            await b.ConnectAsync(IPAddress.Loopback, host.BoundPort);
            await a.GetStream().WriteAsync(new byte[] { 65, 13 }, 0, 2);
            await a.GetStream().WriteAsync(new byte[] { 10, 66, 13, 10 }, 0, 4);
            await b.GetStream().WriteAsync(new byte[] { 67, 13, 10 }, 0, 3);
            await Until(() => frames.Count(x => x.Kind == TcpEventKind.Received) == 3);
            var data = frames.Where(x => x.Kind == TcpEventKind.Received).ToArray();
            var first = Assert.Single(data.Where(x => x.Text == "A"));
            var second = Assert.Single(data.Where(x => x.Text == "B"));
            var third = Assert.Single(data.Where(x => x.Text == "C"));
            Assert.Equal(first.SessionId, second.SessionId);
            Assert.NotEqual(first.SessionId, third.SessionId);
            Assert.True(first.Sequence < second.Sequence);
            Assert.Equal(new byte[] { 65, 13, 10 }, first.WireBytes);
            Assert.Equal(new byte[] { 65, 13, 10, 66, 13, 10 }, await Read(a, 6));
            Assert.Equal(new byte[] { 67, 13, 10 }, await Read(b, 3));
            await host.StopAsync();
        }

        [Fact]
        public async Task DisconnectCancelsDelayedReplyAndNeverRetargetsNewSession()
        {
            var frames = new ConcurrentQueue<TcpEvent>();
            var delayed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var host = new TcpEventHost("reader", new DelimitedFraming(Array.Empty<byte>(), new byte[] { 10 }, 64),
                Encoding.ASCII, 2, 8, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
            await host.ListenAsync(IPAddress.Loopback, 0, async (e, ct) =>
            {
                frames.Enqueue(e);
                if (e.Kind == TcpEventKind.Received && e.Text == "OLD")
                {
                    delayed.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                }
                if (e.Kind == TcpEventKind.Received && e.Text == "NEW") await host.ReplyAsync(e.SessionId, e.Payload, ct);
            });
            int port = host.BoundPort;
            using (var old = new TcpClient())
            {
                await old.ConnectAsync(IPAddress.Loopback, port);
                byte[] bytes = Encoding.ASCII.GetBytes("OLD\n");
                await old.GetStream().WriteAsync(bytes, 0, bytes.Length);
                await delayed.Task.WaitAsync(TimeSpan.FromSeconds(4));
            }
            await Until(() => frames.Any(x => x.Kind == TcpEventKind.Disconnected));
            var oldId = Assert.Single(frames.Where(x => x.Kind == TcpEventKind.Received)).SessionId;
            using var replacement = new TcpClient();
            await replacement.ConnectAsync(IPAddress.Loopback, port);
            await Assert.ThrowsAsync<InvalidOperationException>(() => host.ReplyAsync(oldId, new byte[] { 88 }, CancellationToken.None));
            byte[] fresh = Encoding.ASCII.GetBytes("NEW\n");
            await replacement.GetStream().WriteAsync(fresh, 0, fresh.Length);
            Assert.Equal(fresh, await Read(replacement, fresh.Length));
            await host.StopAsync();
            using var rebound = new TestListener(IPAddress.Loopback, port);
            rebound.Start();
            rebound.Stop();
        }

        [Fact]
        public async Task SaturatedSessionClosesWithoutBlockingAnotherPeer()
        {
            var events = new ConcurrentQueue<TcpEvent>();
            var blocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var host = new TcpEventHost("reader", new DelimitedFraming(Array.Empty<byte>(), new byte[] { 10 }, 64),
                Encoding.ASCII, 2, 1, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
            await host.ListenAsync(IPAddress.Loopback, 0, async (e, ct) =>
            {
                events.Enqueue(e);
                if (e.Kind == TcpEventKind.Received && e.Text == "BLOCK")
                {
                    blocked.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                }
                else if (e.Kind == TcpEventKind.Received) await host.ReplyAsync(e.SessionId, e.Payload, ct);
            });
            using var a = new TcpClient();
            using var b = new TcpClient();
            await a.ConnectAsync(IPAddress.Loopback, host.BoundPort);
            byte[] block = Encoding.ASCII.GetBytes("BLOCK\n");
            await a.GetStream().WriteAsync(block, 0, block.Length);
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(4));
            byte[] overflow = Encoding.ASCII.GetBytes("A\nB\nC\n");
            await a.GetStream().WriteAsync(overflow, 0, overflow.Length);
            await Until(() => events.Any(x => x.Kind == TcpEventKind.Disconnected && x.Error == TcpLoss.QueueFull));
            await b.ConnectAsync(IPAddress.Loopback, host.BoundPort);
            byte[] fresh = Encoding.ASCII.GetBytes("LIVE\n");
            await b.GetStream().WriteAsync(fresh, 0, fresh.Length);
            Assert.Equal(fresh, await Read(b, fresh.Length));
            await host.StopAsync();
        }

        [Fact]
        public async Task ConnectModeReceivesAndRepliesWithExplicitSession()
        {
            using var listener = new TestListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var events = new ConcurrentQueue<TcpEvent>();
            using var host = new TcpEventHost("client", new DelimitedFraming(Array.Empty<byte>(), new byte[] { 13 }, 64),
                Encoding.ASCII, 1, 8, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
            Task<TcpClient> accepting = listener.AcceptTcpClientAsync();
            await host.ConnectAsync("127.0.0.1", port, TimeSpan.FromSeconds(3), async (e, ct) =>
            {
                events.Enqueue(e);
                if (e.Kind == TcpEventKind.Received) await host.ReplyAsync(e.SessionId, e.Payload, ct);
            });
            using var peer = await accepting.WaitAsync(TimeSpan.FromSeconds(4));
            var wire = new byte[] { 0, 13 };
            await peer.GetStream().WriteAsync(wire, 0, wire.Length);
            Assert.Equal(wire, await Read(peer, wire.Length));
            await Until(() => events.Count(x => x.Kind == TcpEventKind.Received) == 1);
            Assert.Equal("client", Assert.Single(events.Where(x => x.Kind == TcpEventKind.Received)).DeviceId);
            await host.StopAsync();
        }
        [Fact]
        public async Task StopCancelsInFlightDialBeforeWaitingForLifecycle()
        {
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var host = new TcpEventHost("dial", new DelimitedFraming(Array.Empty<byte>(), new byte[] { 10 }, 64),
                Encoding.ASCII, 1, 8, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3),
                async (h, p, t, f, r, w, ct) =>
                {
                    entered.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                    throw new InvalidOperationException("Unreachable");
                });
            using var escape = new CancellationTokenSource();
            Task connecting = host.ConnectAsync("localhost", 12345, TimeSpan.FromSeconds(30), (e, ct) => Task.CompletedTask, escape.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Task stopping = host.StopAsync();
            try
            {
                await stopping.WaitAsync(TimeSpan.FromSeconds(2));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting);
            }
            finally
            {
                escape.Cancel();
                try { await connecting; } catch (OperationCanceledException) { }
                await stopping;
            }
        }
        private static async Task<byte[]> Read(TcpClient client, int count)
        {
            var result = new byte[count];
            int at = 0;
            while (at < count)
            {
                int read = await client.GetStream().ReadAsync(result, at, count - at).WaitAsync(TimeSpan.FromSeconds(4));
                Assert.True(read > 0);
                at += read;
            }
            return result;
        }
    }
}
