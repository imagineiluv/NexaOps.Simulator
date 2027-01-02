using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NexaOps.Common.Tcp
{
    public enum TcpEventKind { Connected, Received, Disconnected }

    /// <summary>One immutable delivery in a single device/session lane.</summary>
    public sealed class TcpEvent
    {
        private readonly byte[] payload, wire;
        internal TcpEvent(string deviceId, string sessionId, long sequence, TcpEventKind kind, byte[] payload,
            byte[] wire, string? text, TcpLoss? error)
        {
            DeviceId = deviceId; SessionId = sessionId; Sequence = sequence; Kind = kind;
            this.payload = (byte[])payload.Clone(); this.wire = (byte[])wire.Clone(); Text = text;
            Error = error; ObservedAt = DateTimeOffset.UtcNow;
        }
        public string DeviceId { get; }
        public string SessionId { get; }
        public long Sequence { get; }
        public TcpEventKind Kind { get; }
        public byte[] Payload => (byte[])payload.Clone();
        public byte[] WireBytes => (byte[])wire.Clone();
        public string? Text { get; }
        public TcpLoss? Error { get; }
        public DateTimeOffset ObservedAt { get; }
    }

    /// <summary>One generic TCP device; a separate bounded, ordered event lane for every connection.
    /// A peer close invalidates that session before cancelling its active handler. No reply is retried or redirected.</summary>
    public sealed class TcpEventHost : IDisposable
    {
        private readonly object gate = new();
        private readonly SemaphoreSlim lifecycle = new(1, 1);
        private readonly Dictionary<string, Peer> peers = new();
        private readonly string deviceId;
        private readonly DelimitedFraming framing;
        private readonly Encoding encoding;
        private readonly int maximumPeers, queueCapacity;
        private readonly TimeSpan readTimeout, writeTimeout;
        private CancellationTokenSource? stop, pendingDial;
        private readonly Func<string,int,TimeSpan,ITcpFraming,TimeSpan,TimeSpan,CancellationToken,Task<TcpSession>> dial;
        private TcpListener? listener;
        private Task acceptTask = Task.CompletedTask;
        private bool disposed;
        private int boundPort;

        public TcpEventHost(string deviceId, DelimitedFraming framing, Encoding encoding, int maximumPeers, int queueCapacity,
            TimeSpan readTimeout, TimeSpan writeTimeout)
            : this(deviceId, framing, encoding, maximumPeers, queueCapacity, readTimeout, writeTimeout, TcpSession.DialAsync) { }

        internal TcpEventHost(string deviceId, DelimitedFraming framing, Encoding encoding, int maximumPeers, int queueCapacity,
            TimeSpan readTimeout, TimeSpan writeTimeout,
            Func<string,int,TimeSpan,ITcpFraming,TimeSpan,TimeSpan,CancellationToken,Task<TcpSession>> dial)
        {
            this.dial = dial;
            if (string.IsNullOrWhiteSpace(deviceId)) throw new ArgumentException("Device id is required.", nameof(deviceId));
            if (framing == null) throw new ArgumentNullException(nameof(framing));
            if (encoding == null) throw new ArgumentNullException(nameof(encoding));
            if (maximumPeers < 1 || maximumPeers > 64 || queueCapacity < 1 || queueCapacity > 1024 ||
                (long)maximumPeers * queueCapacity * framing.MaximumWireBytes > 64 * 1024 * 1024)
                throw new ArgumentException("TCP peer/queue memory limit exceeded.");
            if ((readTimeout != Timeout.InfiniteTimeSpan && readTimeout <= TimeSpan.Zero) ||
                (writeTimeout != Timeout.InfiniteTimeSpan && writeTimeout <= TimeSpan.Zero))
                throw new ArgumentException("TCP timeout must be positive or infinite.");
            this.deviceId = deviceId; this.framing = framing;
            // Keep exact bytes even when text is invalid; do not silently replace characters.
            this.encoding = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            this.maximumPeers = maximumPeers; this.queueCapacity = queueCapacity;
            this.readTimeout = readTimeout; this.writeTimeout = writeTimeout;
        }

        public int BoundPort { get { lock (gate) return boundPort; } }
        public int ActiveSessionCount { get { lock (gate) return peers.Values.Count(p => p.Active); } }
        public Exception? ListenerError { get; private set; }

        public async Task ListenAsync(IPAddress address, int port, Func<TcpEvent, CancellationToken, Task> handler)
        {
            await lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                RequireIdle(handler);
                var server = new TcpListener(address, port);
                try { server.Start(16); }
                catch { server.Stop(); throw; }
                stop = new CancellationTokenSource();
                listener = server;
                lock (gate) boundPort = ((IPEndPoint)server.LocalEndpoint).Port;
                var token = stop.Token;
                acceptTask = Task.Run(() => AcceptAsync(server, handler, token));
            }
            finally { lifecycle.Release(); }
        }

        public async Task ConnectAsync(string host, int port, TimeSpan connectTimeout, Func<TcpEvent, CancellationToken, Task> handler,
            CancellationToken cancellationToken = default)
        {
            await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                RequireIdle(handler);
                using var pending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                lock (gate) pendingDial = pending;
                TcpSession session;
                try
                {
                    session = await dial(host, port, connectTimeout, framing, readTimeout, writeTimeout, pending.Token).ConfigureAwait(false);
                    if (pending.IsCancellationRequested) { session.Dispose(); pending.Token.ThrowIfCancellationRequested(); }
                }
                finally { lock (gate) pendingDial = null; }
                stop = new CancellationTokenSource();
                if (!Register(session, handler, stop.Token)) { session.Dispose(); throw new InvalidOperationException("Cannot register TCP client."); }
            }
            finally { lifecycle.Release(); }
        }

        private void RequireIdle(Func<TcpEvent, CancellationToken, Task> handler)
        {
            if (disposed) throw new ObjectDisposedException(nameof(TcpEventHost));
            if (stop != null) throw new InvalidOperationException("Stop the device before starting again.");
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            ListenerError = null;
        }

        private async Task AcceptAsync(TcpListener server, Func<TcpEvent, CancellationToken, Task> handler, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    Socket? socket = await server.AcceptSocketAsync().ConfigureAwait(false);
                    try
                    {
                        if (token.IsCancellationRequested) continue;
                        var session = new TcpSession(socket, framing, readTimeout, writeTimeout);
                        socket = null; // ownership transferred
                        if (!Register(session, handler, token)) session.Dispose();
                    }
                    catch (SocketException) { } // individual accepted socket failed
                    catch (IOException) { }
                    finally { socket?.Dispose(); }
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (Exception error) { ListenerError = error; server.Stop(); }
        }

        private bool Register(TcpSession session, Func<TcpEvent, CancellationToken, Task> handler, CancellationToken token)
        {
            lock (gate)
            {
                if (token.IsCancellationRequested || peers.Count >= maximumPeers) return false;
                var peer = new Peer(session, queueCapacity, token);
                peers.Add(peer.Id, peer);
                peer.Run = Task.Run(() => ServeAsync(peer, handler, token));
                return true;
            }
        }

        /// <summary>Fail closed if the originating session is gone. A successful write is transport-only, not a peer ACK.</summary>
        public async Task<byte[]> ReplyAsync(string sessionId, byte[] payload, CancellationToken ct)
        {
            Peer peer;
            lock (gate)
            {
                if (!peers.TryGetValue(sessionId, out var active) || !active.Active)
                    throw new InvalidOperationException("The originating TCP session is no longer active.");
                peer = active;
            }
            // Session object is never reused, even when the remote IP/port reconnects.
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, peer.Token);
            byte[] wire = framing.Wrap(payload);
            await peer.Session.SendAsync(payload, linked.Token).ConfigureAwait(false);
            return wire;
        }

        public void Disconnect(string sessionId)
        {
            Peer peer;
            lock (gate)
            {
                if (!peers.TryGetValue(sessionId, out var active) || !active.Active)
                    throw new InvalidOperationException("The originating TCP session is no longer active.");
                peer = active;
            }
            peer.Close(TcpLoss.Stopped);
        }

        private async Task ServeAsync(Peer peer, Func<TcpEvent, CancellationToken, Task> handler, CancellationToken hostStop)
        {
            var connected = peer.Event(deviceId, TcpEventKind.Connected);
            Task read = ReadAsync(peer);
            try
            {
                await handler(connected, peer.Token).ConfigureAwait(false);
                while (peer.Active)
                {
                    await peer.Available.WaitAsync(peer.Token).ConfigureAwait(false);
                    if (peer.TryTake(out var next)) await handler(next!, peer.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!peer.Active || peer.Token.IsCancellationRequested) { }
            catch { peer.Close(TcpLoss.HandlerFailed); }
            finally
            {
                peer.Close(TcpLoss.Stopped);
                await read.ConfigureAwait(false);
                // Inactive session rejects any reply, even during its terminal callback.
                try { await handler(peer.Event(deviceId, TcpEventKind.Disconnected, error: peer.Loss), hostStop).ConfigureAwait(false); }
                catch { /* terminal notifications cannot revive a session */ }
                peer.Dispose();
                lock (gate) peers.Remove(peer.Id);
            }
        }

        private async Task ReadAsync(Peer peer)
        {
            try
            {
                while (peer.Active)
                {
                    var frame = await peer.Session.ReadFrameAsync(peer.Token).ConfigureAwait(false);
                    string? text;
                    try { text = encoding.GetString(frame.Payload); }
                    catch (DecoderFallbackException) { text = null; } // preserve bytes and indicate undecodable text
                    var e = peer.Event(deviceId, TcpEventKind.Received, frame.Payload, frame.WireBytes, text);
                    if (!peer.TryQueue(e)) { peer.Close(TcpLoss.QueueFull); return; }
                }
            }
            catch (OperationCanceledException) when (peer.Token.IsCancellationRequested) { }
            catch (TcpLossException error) { peer.Close(error.Loss); }
            catch { peer.Close(TcpLoss.Broken); }
        }

        public async Task StopAsync()
        {
            CancellationTokenSource? pending;
            lock (gate) pending = pendingDial;
            try { pending?.Cancel(); } catch (ObjectDisposedException) { }
            await lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (stop == null) return;
                stop.Cancel(); listener?.Stop();
                await acceptTask.ConfigureAwait(false);
                Peer[] active;
                lock (gate) active = peers.Values.ToArray();
                foreach (var peer in active) peer.Close(TcpLoss.Stopped);
                await Task.WhenAll(active.Select(p => p.Run)).ConfigureAwait(false);
                stop.Dispose(); stop = null; listener = null;
                lock (gate) boundPort = 0;
                acceptTask = Task.CompletedTask;
            }
            finally { lifecycle.Release(); }
        }

        public void Dispose()
        {
            lock (gate) disposed = true;
            StopAsync().GetAwaiter().GetResult();
        }

        private sealed class Peer : IDisposable
        {
            private readonly object gate = new();
            private readonly Queue<TcpEvent> queue = new();
            private readonly int capacity;
            private readonly CancellationTokenSource life;
            private readonly CancellationToken token;
            private bool closed;
            private long sequence;
            public Peer(TcpSession session, int capacity, CancellationToken hostStop)
            {
                Session = session; this.capacity = capacity;
                life = CancellationTokenSource.CreateLinkedTokenSource(hostStop); token = life.Token;
            }
            public string Id { get; } = Guid.NewGuid().ToString("N");
            public TcpSession Session { get; }
            public SemaphoreSlim Available { get; } = new(0);
            public Task Run { get; set; } = Task.CompletedTask;
            public CancellationToken Token => token;
            public TcpLoss? Loss { get; private set; }
            public bool Active { get { lock (gate) return !closed && !token.IsCancellationRequested; } }
            public TcpEvent Event(string device, TcpEventKind kind, byte[]? payload = null, byte[]? wire = null, string? text = null, TcpLoss? error = null)
                => new(device, Id, Interlocked.Increment(ref sequence), kind, payload ?? Array.Empty<byte>(), wire ?? Array.Empty<byte>(), text, error);
            public bool TryQueue(TcpEvent e)
            {
                lock (gate)
                {
                    if (closed || queue.Count >= capacity) return false;
                    queue.Enqueue(e); Available.Release(); return true;
                }
            }
            public bool TryTake(out TcpEvent? e)
            {
                lock (gate)
                {
                    if (closed || queue.Count == 0) { e = null; return false; }
                    e = queue.Dequeue(); return true;
                }
            }
            public void Close(TcpLoss loss)
            {
                lock (gate)
                {
                    if (closed) return;
                    closed = true; Loss = loss; queue.Clear();
                }
                Session.Dispose();
                life.Cancel();
            }
            public void Dispose() { life.Dispose(); Available.Dispose(); Session.Dispose(); }
        }
    }
}

