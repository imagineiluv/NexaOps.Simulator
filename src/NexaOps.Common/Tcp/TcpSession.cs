using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace NexaOps.Common.Tcp
{
    public enum TcpLoss
    {
        /// <summary>접속하지 못했거나 포트를 열지 못했다.</summary>
        NotOpened,

        /// <summary>상대가 끊었다.</summary>
        PeerClosed,

        /// <summary>제한 시간 안에 답이 없거나 보내지 못했다.</summary>
        TimedOut,

        /// <summary>상대가 보낸 것을 읽을 수 없다.</summary>
        BadFrame,

        /// <summary>네트워크 오류로 끊겼거나 이미 끊긴 연결이다.</summary>
        Broken,
        QueueFull,
        HandlerFailed,
        Stopped,
    }

    public sealed class TcpLossException : IOException
    {
        public TcpLossException(TcpLoss loss, string message, Exception? inner = null)
            : base(message, inner)
        {
            Loss = loss;
        }

        public TcpLoss Loss { get; }
    }

    /// <summary>TCP 연결 하나. 메시지를 하나씩 주고받는다.</summary>
    /// <remarks>
    /// 끊김, 시간 초과, 취소, 읽을 수 없는 메시지 뒤에는 어디까지 주고받았는지 알 수 없다. 그래서 그때마다 소켓을 닫고, 닫힌 연결은 다시 쓰지 않는다.
    /// .NET Framework의 소켓 읽기와 쓰기는 취소할 수 없으므로 소켓을 닫아 멈춘다.
    /// </remarks>
    public sealed class TcpSession : IDisposable
    {
        private readonly Socket _socket;
        private readonly NetworkStream _stream;
        private readonly ITcpFraming _framing;
        private readonly TimeSpan _readLimit;
        private readonly TimeSpan _writeLimit;
        private readonly SemaphoreSlim _writer = new(1, 1);
        private readonly SemaphoreSlim _reader = new(1, 1);
        private byte[] _buffer = new byte[4096];
        private int _filled;
        private int _closed;

        public TcpSession(Socket socket, ITcpFraming framing, TimeSpan readLimit, TimeSpan writeLimit)
        {
            (_socket, _framing, _readLimit, _writeLimit) = (socket, framing, readLimit, writeLimit);
            RemoteEndpoint = socket.RemoteEndPoint;
            socket.NoDelay = true;
            NoticeDeadPeer(socket);
            _stream = new NetworkStream(socket, ownsSocket: true);
        }

        public EndPoint RemoteEndpoint { get; }

        /// <summary>접속한다. 이름에 주소가 여럿이면 차례로 해 본다.</summary>
        public static async Task<TcpSession> DialAsync(string host, int port, TimeSpan limit, ITcpFraming framing, TimeSpan readLimit, TimeSpan writeLimit, CancellationToken stop)
        {
            using var within = CancellationTokenSource.CreateLinkedTokenSource(stop);
            within.CancelAfter(limit);
            Exception? last = null;
            try
            {
                IPAddress[] addresses = IPAddress.TryParse(host, out IPAddress? address) ? new[] { address } : await ResolveAsync(host, within.Token).ConfigureAwait(false);
                foreach (IPAddress each in addresses)
                {
                    var socket = new Socket(each.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        using (within.Token.Register(socket.Dispose)) await socket.ConnectAsync(each, port).ConfigureAwait(false);
                        within.Token.ThrowIfCancellationRequested();
                        return new TcpSession(socket, framing, readLimit, writeLimit);
                    }
                    catch (Exception error) when (error is SocketException or ObjectDisposedException or OperationCanceledException or IOException or ArgumentException or NullReferenceException)
                    {
                        // 소켓을 닫아 접속을 멈추면 .NET Framework는 여러 가지 예외를 낸다.
                        socket.Dispose();
                        within.Token.ThrowIfCancellationRequested();
                        last = error;
                    }
                }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                throw new TcpLossException(TcpLoss.TimedOut, "제한 시간 안에 접속하지 못했습니다.");
            }
            catch (SocketException error)
            {
                last = error;
            }

            throw new TcpLossException(TcpLoss.NotOpened, "접속하지 못했습니다.", last);
        }

        private static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken stop)
        {
            var resolve = Dns.GetHostAddressesAsync(host);
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (stop.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(resolve, cancelled.Task).ConfigureAwait(false) != resolve)
                {
                    // Observe eventual DNS failure; .NET Framework cannot cancel DNS itself.
                    _ = resolve.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    stop.ThrowIfCancellationRequested();
                }
                return await resolve.ConfigureAwait(false);
            }
        }

        public async Task<TcpReceivedFrame> ReadFrameAsync(CancellationToken stop)
        {
            await _reader.WaitAsync(stop).ConfigureAwait(false);
            try { return await NextFrameAsync(stop, true).ConfigureAwait(false); }
            finally { _reader.Release(); }
        }
        public async Task SendAsync(byte[] message, CancellationToken stop)
        {
            byte[] bytes = _framing.Wrap(message);
            await _writer.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                await WriteAsync(bytes, stop).ConfigureAwait(false);
            }
            finally
            {
                _writer.Release();
            }
        }

        public async Task<byte[]> ReadAsync(CancellationToken stop)
        {
            await _reader.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                return await NextAsync(stop).ConfigureAwait(false);
            }
            finally
            {
                _reader.Release();
            }
        }

        /// <summary>보내고 답을 받는다. 여럿이 함께 불러도 한 번에 하나씩 묻는다.</summary>
        public async Task<byte[]> ExchangeAsync(byte[] request, CancellationToken stop)
        {
            byte[] bytes = _framing.Wrap(request);
            await _writer.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                await _reader.WaitAsync(stop).ConfigureAwait(false);
                try
                {
                    await WriteAsync(bytes, stop).ConfigureAwait(false);
                    return await NextAsync(stop).ConfigureAwait(false);
                }
                finally
                {
                    _reader.Release();
                }
            }
            finally
            {
                _writer.Release();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            _stream.Dispose();
            _socket.Dispose();
        }

        private Task WriteAsync(byte[] bytes, CancellationToken stop) => GuardAsync(async () =>
        {
            await _stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            return 0;
        }, _writeLimit, stop);

        private async Task<byte[]> NextAsync(CancellationToken stop) => (await NextFrameAsync(stop, false).ConfigureAwait(false)).Payload;

        private async Task<TcpReceivedFrame> NextFrameAsync(CancellationToken stop, bool captureWire)
        {
            using var limit = new CancellationTokenSource();
            if (_readLimit != Timeout.InfiniteTimeSpan) limit.CancelAfter(_readLimit);
            while (true)
            {
                switch (_framing.Find(new ReadOnlySpan<byte>(_buffer, 0, _filled), out int length, out int used))
                {
                    case FrameState.Done:
                        var message = new byte[length];
                        int offset = _framing is DelimitedFraming delimiter ? delimiter.PayloadOffset : 0;
                        Buffer.BlockCopy(_buffer, offset, message, 0, length);
                        var wire = captureWire ? new byte[used] : Array.Empty<byte>();
                        if (captureWire) Buffer.BlockCopy(_buffer, 0, wire, 0, used);
                        _filled -= used;
                        Buffer.BlockCopy(_buffer, used, _buffer, 0, _filled);
                        return new TcpReceivedFrame(message, wire);
                    case FrameState.Bad:
                        Dispose();
                        throw new TcpLossException(TcpLoss.BadFrame, "상대가 보낸 것을 읽을 수 없습니다.");
                }

                if (_filled == _buffer.Length) Array.Resize(ref _buffer, _buffer.Length * 2);
                int read = await GuardAsync(() => _stream.ReadAsync(_buffer, _filled, _buffer.Length - _filled), limit.Token, stop).ConfigureAwait(false);
                if (read == 0)
                {
                    Dispose();
                    throw new TcpLossException(TcpLoss.PeerClosed, "상대가 연결을 끊었습니다.");
                }

                _filled += read;
            }
        }

        private async Task<int> GuardAsync(Func<Task<int>> work, TimeSpan limit, CancellationToken stop)
        {
            using var timer = new CancellationTokenSource(limit);
            return await GuardAsync(work, timer.Token, stop).ConfigureAwait(false);
        }

        private async Task<int> GuardAsync(Func<Task<int>> work, CancellationToken limit, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _closed) != 0) throw new TcpLossException(TcpLoss.Broken, "연결이 끊겼습니다.");
            try
            {
                using (stop.Register(Dispose))
                using (limit.Register(Dispose)) return await work().ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or InvalidOperationException or NullReferenceException)
            {
                Dispose();
                stop.ThrowIfCancellationRequested();
                if (limit.IsCancellationRequested) throw new TcpLossException(TcpLoss.TimedOut, "제한 시간 안에 답이 없습니다.", error);
                throw new TcpLossException(TcpLoss.Broken, "연결이 끊겼습니다.", error);
            }
        }

        /// <summary>전원이나 케이블이 빠져 끊긴 것을 20초 안에 알아챈다. 10초 동안 조용하면 1초마다 묻고, Windows는 답이 열 번 없으면 끊는다.</summary>
        private static void NoticeDeadPeer(Socket socket)
        {
            var values = new byte[12];
            BitConverter.GetBytes(1u).CopyTo(values, 0);
            BitConverter.GetBytes(10_000u).CopyTo(values, 4);
            BitConverter.GetBytes(1_000u).CopyTo(values, 8);
            socket.IOControl(IOControlCode.KeepAliveValues, values, null);
        }
    }
}
