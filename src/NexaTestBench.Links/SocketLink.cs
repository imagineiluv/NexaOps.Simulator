using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Nexa.Components.Tcp;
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

        /// <summary>전원이나 케이블이 빠져 끊긴 것을 20초 안에 알아챈다.</summary>
        private static readonly TcpKeepAliveOptions KeepAlive = new() { Time = TimeSpan.FromSeconds(10), Interval = TimeSpan.FromSeconds(3), RetryCount = 3 };

        private readonly Dictionary<ITcpSession, Task> _sessions = new();

        protected abstract TcpFramingOptions Framing { get; }

        /// <summary>동시에 받을 접속의 수.</summary>
        protected virtual int MaximumPeers => 1;

        /// <summary>상대가 보낸 것을 읽지 못했을 때 덧붙일, 확인할 형식.</summary>
        protected abstract string FormatHint { get; }

        protected TimeSpan AnswerLimit => Seconds(LinkOptionNames.Answer, 3);

        /// <summary>읽을 것이 없어도 끊지 않는 시간. 기본은 제한 없음이다.</summary>
        protected virtual TimeSpan ReadLimit => Timeout.InfiniteTimeSpan;

        /// <summary>접속한 상대와 통신한다. 끊기면 <see cref="TcpComponentException"/>을 던진다.</summary>
        protected abstract Task ServeAsync(ITcpSession session, CancellationToken stop);

        /// <summary>상대가 끊은 뒤에 남은 것을 치운다.</summary>
        protected virtual void Left(ITcpSession session)
        {
        }

        protected override Task RunAsync(CancellationToken stop) => Role == LinkRole.Listen ? ListenAsync(stop) : DialAsync(stop);

        private async Task DialAsync(CancellationToken stop)
        {
            await using ITcpClient client = TcpComponent.Create(new TcpComponentOptions
            {
                Host = Host, Port = Port, ConnectTimeout = Seconds(LinkOptionNames.Connect, 3), ReadTimeout = ReadLimit, WriteTimeout = AnswerLimit,
                KeepAlive = KeepAlive, Framing = Framing,
            });
            try
            {
                await client.ConnectAsync(stop).ConfigureAwait(false);
            }
            catch (TcpComponentException error)
            {
                Report(ConnectionState.Failed, ReasonToFail(error));
                return;
            }

            try
            {
                await ServeAsync(client, stop).ConfigureAwait(false);
            }
            catch (TcpComponentException error)
            {
                ReportEnd(ReasonToLose(error));
            }
            finally
            {
                Left(client);
            }
        }

        private async Task ListenAsync(CancellationToken stop)
        {
            if (!IPAddress.TryParse(Host, out _) && Host != "localhost")
            {
                Report(ConnectionState.Failed, $"기다리는 주소는 {LinkSetup.AnyComputer}이나 이 PC의 IP 주소로 적으세요.");
                return;
            }

            await using ITcpServer server = TcpComponent.CreateServer(new TcpServerOptions
            {
                BindAddress = Host == "localhost" ? LinkSetup.ThisComputer : Host, Port = Port, ReadTimeout = ReadLimit, WriteTimeout = AnswerLimit,
                KeepAlive = KeepAlive, Framing = Framing,
            });
            try
            {
                await server.StartAsync(stop).ConfigureAwait(false);
            }
            catch (TcpComponentException error)
            {
                Report(ConnectionState.Failed, ReasonNotToListen(error));
                return;
            }

            WaitForPeer(stop);
            try
            {
                while (true)
                {
                    ITcpAcceptedSession session = await server.AcceptAsync(stop).ConfigureAwait(false);
                    if (await IsFullAsync(stop).ConfigureAwait(false))
                    {
                        Note($"{session.RemoteEndpoint}에서 또 접속했습니다. 이미 연결된 상대가 있어 새 접속을 끊었습니다.");
                        await session.DisposeAsync().ConfigureAwait(false);
                        continue;
                    }

                    PeerCame();
                    lock (_sessions) _sessions[session] = Task.Run(() => HoldAsync(session, stop), CancellationToken.None);
                }
            }
            finally
            {
                PeerCame();
                Task[] left;
                lock (_sessions) left = _sessions.Values.ToArray();
                await Task.WhenAll(left).ConfigureAwait(false);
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

        private async Task HoldAsync(ITcpAcceptedSession session, CancellationToken stop)
        {
            string? reason = null;
            try
            {
                await ServeAsync(session, stop).ConfigureAwait(false);
            }
            catch (TcpComponentException error)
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
            await session.DisposeAsync().ConfigureAwait(false);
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

        private string ReasonToLose(TcpComponentException error) => error.Code switch
        {
            TcpErrorCode.RemoteClosed => $"{Korean.Josa(Peer, "이", "가")} 연결을 끊었습니다.",
            TcpErrorCode.InvalidFrame => $"{Korean.Josa(Peer, "이", "가")} 보낸 것을 읽을 수 없어 연결을 끊었습니다. {FormatHint}",
            TcpErrorCode.IoTimeout => $"{Korean.Josa(Peer, "이", "가")} 제한 시간 안에 답하지 않아 연결을 끊었습니다.{(WasConnected ? string.Empty : $" {FormatHint}")}",
            _ => "연결이 끊겼습니다. 네트워크와 상대의 전원을 확인하세요.",
        };
    }
}
