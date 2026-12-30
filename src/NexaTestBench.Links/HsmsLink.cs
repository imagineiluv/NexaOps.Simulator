using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NexaGEM.Abstractions;
using NexaGEM.Abstractions.Exceptions;
using NexaGEM.SecsCore;
using NexaGEM.SecsCore.Hsms;
using NexaGEM.SecsCore.SecsII;
using NexaSimulator.Secs;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>HSMS로 연결하고 S1F13으로 통신을 수립한다. 접속하는 쪽은 끊겨도 T5마다 다시 접속한다.</summary>
    /// <remarks>
    /// HSMS에서는 접속하는 쪽이 상대가 켜질 때까지 T5마다 다시 접속하는 것이 규격이다. 먼저 켜진 쪽이 상대를 기다릴 수 있어야 하기 때문이다.
    /// 여기서는 연결에 필요한 S1F1과 S1F13에만 답한다. 나머지 메시지는 <see cref="Received"/>로 알리고, 프로필에 정한 답은 <see cref="LinkDesk"/>가 보낸다.
    /// </remarks>
    internal sealed class HsmsLink : LinkConnection, IMessageLink
    {
        public HsmsLink(LinkSetup setup)
            : base(setup)
        {
        }

        /// <summary>상대가 먼저 S1F13을 보낼 때까지 기다리는 시간.</summary>
        private static readonly TimeSpan PeerFirst = TimeSpan.FromSeconds(2);

        private const string Model = "TESTER", Revision = "0.1";

        private volatile SecsConnection? _open;
        private bool _connected;

        public event Action<LinkMessage>? Received;

        private TimeSpan RetryAfter => Seconds("T5", 10);

        public async Task SendAsync(LinkMessage message, CancellationToken cancellationToken)
        {
            if (message is not HsmsMessage hsms) throw new ArgumentException("이 연결로 보낼 수 없는 형식입니다.", nameof(message));
            SecsConnection connection = _open ?? throw new InvalidOperationException("연결되어 있지 않습니다.");
            if (await connection.SendAsync(hsms.Message, cancellationToken).ConfigureAwait(false) is SecsMessage answer) Received?.Invoke(new HsmsMessage(answer));
        }

        protected override async Task RunAsync(CancellationToken stop)
        {
            if (Role == LinkRole.Listen && ReasonPortIsTaken() is string taken)
            {
                Report(ConnectionState.Failed, taken);
                return;
            }

            if (Role == LinkRole.Listen) WaitForPeer(stop);
            string? told = null;
            while (true)
            {
                _connected = false;
                string reason = await ConnectOnceAsync(stop).ConfigureAwait(false);
                string next = Role == LinkRole.Listen ? "다시 접속하기를 기다립니다." : $"{Option("T5") ?? "10"}초마다 다시 접속합니다.";
                Report(ConnectionState.Waiting, $"{reason} {next}");
                // 연결됐다가 끊긴 것은 상태가 바뀌면서 기록된다. 되풀이되는 실패는 까닭이 바뀔 때만 남긴다.
                if (!_connected && reason != told) Note($"{reason} {next}");
                told = _connected ? null : reason;
                if (Role == LinkRole.Listen) WaitForPeer(stop);
                else await Task.Delay(RetryAfter, stop).ConfigureAwait(false);
            }
        }

        /// <summary>한 번 접속해 끊길 때까지 통신하고, 접속하지 못했거나 끊긴 까닭을 돌려준다.</summary>
        private async Task<string> ConnectOnceAsync(CancellationToken stop)
        {
            var session = ushort.TryParse(Option(LinkOptionNames.Session), out ushort number) ? number : (ushort)0;
            TimeSpan answerLimit = Seconds("T3", 45);
            var transport = new HsmsTransport(Options.Create(new HsmsOptions
            {
                Mode = Role == LinkRole.Listen ? ConnectionMode.Passive : ConnectionMode.Active, Endpoint = Address, SessionId = session, AutoReconnect = false,
                T3 = answerLimit, T5 = RetryAfter, T6 = Seconds("T6", 5), T7 = Seconds("T7", 10), T8 = Seconds("T8", 5),
            }));
            await using var connection = new SecsConnection(transport, new SecsIICodec(), SystemTimeProvider.Instance,
                new SecsConnectionOptions { SessionId = session, T3 = answerLimit }, logger: new BrokenMessages(Note));
            using var lost = CancellationTokenSource.CreateLinkedTokenSource(stop);
            connection.StateChanged += (_, change) =>
            {
                if (change.Previous == NexaGEM.Abstractions.ConnectionState.Selected) _ = lost.CancelAsync();
            };

            try
            {
                await connection.ConnectAsync(stop).ConfigureAwait(false);
            }
            catch (SecsTimeoutException error)
            {
                return $"{Korean.Josa(Peer, "이", "가")} TCP로는 연결됐지만 HSMS 선택(Select)이 끝나지 않았습니다({error.TimerName}). HSMS를 쓰는 포트인지 확인하세요.";
            }
            catch (SecsException error)
            {
                return error.InnerException is SocketException && Role == LinkRole.Dial
                    ? ReasonToFail(error)
                    : $"{Korean.Josa(Peer, "이", "가")} HSMS 선택(Select) 전에 연결을 끊었습니다. 세션 번호와 접속 방식(Active, Passive)을 확인하세요.";
            }

            PeerCame();
            var established = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task reading = ReadAsync(connection, session, established, lost.Token);
            try
            {
                if (await EstablishAsync(connection, established.Task, lost.Token).ConfigureAwait(false) is string refused) return refused;
                (_open, _connected) = (connection, true);
                Report(ConnectionState.Connected);
                await reading.ConfigureAwait(false);
            }
            catch (Exception error) when (!stop.IsCancellationRequested && error is OperationCanceledException or SecsException)
            {
            }
            finally
            {
                _open = null;
                await lost.CancelAsync().ConfigureAwait(false);
                await reading.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            stop.ThrowIfCancellationRequested();
            return $"{Korean.Josa(Peer, "과", "와")}의 HSMS 연결이 끊겼습니다.";
        }

        /// <summary>S1F13과 S1F14로 통신을 수립한다. 거절되면 까닭을 돌려준다.</summary>
        private async Task<string?> EstablishAsync(SecsConnection connection, Task peerAsked, CancellationToken lost)
        {
            // 양쪽이 동시에 묻지 않게 상대에게 먼저 물을 틈을 준다. CIM은 보통 연결되자마자 S1F13을 보낸다.
            if (await Task.WhenAny(peerAsked, Task.Delay(PeerFirst, lost)).ConfigureAwait(false) == peerAsked) return null;
            lost.ThrowIfCancellationRequested();

            SecsMessage? answer;
            try
            {
                answer = await connection.SendAsync(new SecsMessage(1, 13, replyExpected: true, WhoAmI()), lost).ConfigureAwait(false);
            }
            catch (SecsTimeoutException)
            {
                return $"{Korean.Josa(Peer, "이", "가")} 통신 수립 요청(S1F13)에 T3 안에 답하지 않았습니다.";
            }

            if (answer is { Stream: 1, Function: 14, Root: { Format: SecsFormat.List, Count: > 0 } root } && root.Items[0] is { Format: SecsFormat.Binary, Count: > 0 } code)
                return code.RawData.Span[0] == 0 ? null : $"{Korean.Josa(Peer, "이", "가")} 통신 수립을 거절했습니다(COMMACK {code.RawData.Span[0]}).";
            return $"{Korean.Josa(Peer, "이", "가")} 통신 수립 요청(S1F13)에 {answer?.ToSxFy() ?? "알 수 없는 메시지"}로 답했습니다. S1F14가 와야 합니다.";
        }

        private async Task ReadAsync(SecsConnection connection, ushort session, TaskCompletionSource established, CancellationToken lost)
        {
            await foreach (SecsMessage message in connection.ReceiveAsync(lost).ConfigureAwait(false))
            {
                if (message.DeviceId is ushort other && other != session)
                    NoteOnce($"{Korean.Josa(Peer, "이", "가")} 세션 번호 {other}로 보냈습니다. 테스터의 설정은 {session}입니다. 두 값을 맞추세요.");
                if (ReplyFinder.DefaultReply(message, IdentityRole, Model, Revision) is SecsMessage automatic)
                {
                    await connection.SendAsync(automatic, lost).ConfigureAwait(false);
                    if (message.Function == 13) established.TrySetResult();
                }
                else Received?.Invoke(new HsmsMessage(message));
            }
        }

        /// <summary>S1F13과 S1F14에 적을 이름. 상위(접속하는 쪽)는 빈 목록을 보내는 것이 규격이다.</summary>
        private EquipmentRole IdentityRole => Role == LinkRole.Listen ? EquipmentRole.Equipment : EquipmentRole.Host;
        private Item WhoAmI() => ReplyFinder.Identity(IdentityRole, Model, Revision);

        /// <summary>다른 프로그램이 쓰는 포트면 까닭을 돌려준다. 통신 부품은 쓰고 있는 포트도 함께 열어 버려 먼저 확인한다.</summary>
        private string? ReasonPortIsTaken()
        {
            if (!IPAddress.TryParse(Host == "localhost" ? LinkSetup.ThisComputer : Host, out IPAddress? address))
                return $"기다리는 주소는 {LinkSetup.AnyComputer}이나 이 PC의 IP 주소로 적으세요.";
            try
            {
                using var probe = new TcpListener(address, Port) { ExclusiveAddressUse = true };
                probe.Start();
                return null;
            }
            catch (SocketException error)
            {
                return ReasonNotToListen(error);
            }
        }

        /// <summary>본문을 풀지 못해 버려지는 메시지를 연결 기록에 남긴다.</summary>
        private sealed class BrokenMessages : ILogger<SecsConnection>
        {
            private readonly Action<string> _note;

            public BrokenMessages(Action<string> note)
            {
                _note = note;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Error;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Error) _note($"받은 SECS 메시지의 본문을 읽지 못해 버렸습니다. {exception?.Message}");
            }
        }
    }
}
