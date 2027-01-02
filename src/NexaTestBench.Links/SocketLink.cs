using NexaOps.Common.Tcp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>TCP 위에서 도는 연결. 기다리는 쪽은 상대가 끊어도 계속 기다리고, 접속하는 쪽은 끊기면 멈춘다.</summary>
    /// <remarks>실제 설비에 저절로 다시 접속하면 사람이 모르는 사이에 시험이 이어질 수 있어, 접속하는 쪽은 사람이 다시 연결한다.</remarks>
    internal abstract class SocketLink : LinkConnection
    {
        public SocketLink(LinkSetup setup)
            : base(setup)
        {
        }

        private static readonly TimeSpan HandOver = TimeSpan.FromMilliseconds(500);

        private readonly Dictionary<TcpSession, Task> _sessions = new();

        protected virtual void Listening() { }
        protected abstract ITcpFraming Framing { get; }

        /// <summary>동시에 받을 접속의 수.</summary>
        protected virtual int MaximumPeers => 1;

        /// <summary>상대가 보낸 것을 읽지 못했을 때 덧붙일, 확인할 형식.</summary>
        protected abstract string FormatHint { get; }

        protected TimeSpan AnswerLimit => Seconds(LinkOptionNames.Answer, 3);

        /// <summary>읽을 것이 없어도 끊지 않는 시간. 기본은 제한 없음이다.</summary>
        protected virtual TimeSpan ReadLimit => Timeout.InfiniteTimeSpan;

        /// <summary>접속한 상대와 통신한다. 끊기면 <see cref="TcpLossException"/>을 던진다.</summary>
        protected abstract Task ServeAsync(TcpSession session, CancellationToken stop);

        /// <summary>상대가 끊은 뒤에 남은 것을 치운다.</summary>
        protected virtual void Left(TcpSession session)
        {
        }

        protected override Task RunAsync(CancellationToken stop) => Role == LinkRole.Listen ? ListenAsync(stop) : DialAsync(stop);

        private async Task DialAsync(CancellationToken stop)
        {
            TcpSession client;
            try
            {
                client = await TcpSession.DialAsync(Host, Port, Seconds(LinkOptionNames.Connect, 3), Framing, ReadLimit, AnswerLimit, stop).ConfigureAwait(false);
            }
            catch (TcpLossException error)
            {
                Report(ConnectionState.Failed, ReasonToFail(error));
                return;
            }

            using (client)
            {
                try
                {
                    await ServeAsync(client, stop).ConfigureAwait(false);
                }
                catch (TcpLossException error)
                {
                    ReportEnd(ReasonToLose(error));
                }
                finally
                {
                    Left(client);
                }
            }
        }

        private async Task ListenAsync(CancellationToken stop)
        {
            if (!IPAddress.TryParse(Host == "localhost" ? LinkSetup.ThisComputer : Host, out IPAddress? address))
            {
                Report(ConnectionState.Failed, $"기다리는 주소는 {LinkSetup.AnyComputer}이나 이 PC의 IP 주소로 적으세요.");
                return;
            }

            var server = new TcpListener(address, Port);
            try
            {
                server.Start(backlog: 16);
                Listening();
            }
            catch (SocketException error)
            {
                Report(ConnectionState.Failed, ReasonNotToListen(error));
                return;
            }

            WaitForPeer(stop);
            try
            {
                using CancellationTokenRegistration close = stop.Register(server.Stop);
                while (true)
                {
                    if (await AcceptAsync(server, stop).ConfigureAwait(false) is not TcpSession session) continue;
                    if (await IsFullAsync(stop).ConfigureAwait(false))
                    {
                        Note($"{session.RemoteEndpoint}에서 또 접속했습니다. 이미 연결된 상대가 있어 새 접속을 끊었습니다.");
                        session.Dispose();
                        continue;
                    }

                    PeerCame();
                    lock (_sessions) _sessions[session] = Task.Run(() => HoldAsync(session, stop), CancellationToken.None);
                }
            }
            finally
            {
                server.Stop();
                PeerCame();
                Task[] left;
                lock (_sessions) left = _sessions.Values.ToArray();
                await Task.WhenAll(left).ConfigureAwait(false);
            }
        }

        /// <summary>접속 하나를 받는다. 포트 검사처럼 받기도 전에 끊긴 접속은 없던 것으로 한다.</summary>
        private async Task<TcpSession?> AcceptAsync(TcpListener server, CancellationToken stop)
        {
            Socket? socket = null;
            try
            {
                socket = await server.AcceptSocketAsync().ConfigureAwait(false);
                return new TcpSession(socket, Framing, ReadLimit, AnswerLimit);
            }
            catch (Exception error) when (error is SocketException or ObjectDisposedException or InvalidOperationException or IOException)
            {
                socket?.Dispose();
                stop.ThrowIfCancellationRequested();
                if (error is not SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.NotConnected or SocketError.InvalidArgument }) throw;
                return null;
            }
        }

        /// <summary>자리가 찼는지 본다. 끊고 바로 다시 접속한 상대가 밀려나지 않게 앞의 접속이 끝날 틈을 준다.</summary>
        private async Task<bool> IsFullAsync(CancellationToken stop)
        {
            Task[] holding = Holding();
            if (holding.Length < MaximumPeers) return false;
            await Task.WhenAny(holding.Concat(new[] { Task.Delay(HandOver, stop) }).ToArray()).ConfigureAwait(false);
            return Holding().Length >= MaximumPeers;

            Task[] Holding()
            {
                lock (_sessions) return _sessions.Values.Where(task => !task.IsCompleted).ToArray();
            }
        }

        private async Task HoldAsync(TcpSession session, CancellationToken stop)
        {
            string? reason = null;
            try
            {
                await ServeAsync(session, stop).ConfigureAwait(false);
            }
            catch (TcpLossException error)
            {
                reason = ReasonToLose(error);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                reason = $"통신을 계속할 수 없습니다. {error.Message}";
            }

            Left(session);
            session.Dispose();
            bool last;
            lock (_sessions)
            {
                _sessions.Remove(session);
                last = _sessions.Count == 0;
            }

            if (stop.IsCancellationRequested || reason is null) return;
            if (!last)
            {
                Note($"접속 하나가 끝났습니다. {reason}");
                return;
            }

            Report(ConnectionState.Waiting, $"{reason} 다시 접속하기를 기다립니다.");
            WaitForPeer(stop);
        }

        private string ReasonToLose(TcpLossException error) => error.Loss switch
        {
            TcpLoss.PeerClosed => $"{Korean.Josa(Peer, "이", "가")} 연결을 끊었습니다.",
            TcpLoss.BadFrame => $"{Korean.Josa(Peer, "이", "가")} 보낸 것을 읽을 수 없어 연결을 끊었습니다. {FormatHint}",
            TcpLoss.TimedOut => $"{Korean.Josa(Peer, "이", "가")} 제한 시간 안에 답하지 않아 연결을 끊었습니다.{(WasConnected ? string.Empty : $" {FormatHint}")}",
            _ => "연결이 끊겼습니다. 네트워크와 상대의 전원을 확인하세요.",
        };
    }
}
