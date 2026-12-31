using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>모든 연결에 공통인 시작, 종료, 알림.</summary>
    internal abstract class LinkConnection : ILinkConnection
    {
        /// <summary>접속하는 상대가 없을 때 확인할 것을 알리기까지의 시간.</summary>
        internal static readonly TimeSpan QuietAfter = TimeSpan.FromSeconds(10);

        private static readonly TimeSpan LongestTime = TimeSpan.FromDays(1);

        private readonly CancellationTokenSource _stop = new();
        private readonly object _gate = new(), _quietGate = new();
        private readonly IReadOnlyList<LinkOption> _options;
        private readonly HashSet<string> _told = new();
        private CancellationTokenSource? _quiet;
        private Task _run = Task.CompletedTask;
        private bool _started, _closed;

        protected LinkConnection(LinkSetup setup)
        {
            Role = setup.Role;
            Host = setup.Host;
            Port = setup.PortNumber ?? throw new ArgumentException("포트를 확인하세요.", nameof(setup));
            Kind = setup.KindName;
            Peer = setup.Profile.NameOf(setup.Real!);
            _options = setup.Options;
        }

        public event Action<LinkStatus>? StatusChanged;
        public event Action<string>? Noted;

        protected LinkRole Role { get; }
        protected string Host { get; }
        protected int Port { get; }
        protected string Kind { get; }

        /// <summary>시험 대상의 이름.</summary>
        protected string Peer { get; }

        /// <summary>한 번이라도 연결된 적이 있는지 알려 준다.</summary>
        protected bool WasConnected { get; private set; }

        protected string Address => $"{Host}:{Port}";

        public void Start()
        {
            lock (_gate)
            {
                if (_started || _closed) return;
                _started = true;
                _run = Task.Run(GuardAsync);
            }
        }

        public async ValueTask DisposeAsync()
        {
            Task run;
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                run = _run;
            }

            await _stop.CancelAsync().ConfigureAwait(false);
            await run.ConfigureAwait(false);
            _stop.Dispose();
        }

        /// <summary>접속하고, 끊기거나 멈추라고 할 때까지 통신한다.</summary>
        protected abstract Task RunAsync(CancellationToken stop);

        protected void Report(ConnectionState state, string? reason = null)
        {
            WasConnected |= state == ConnectionState.Connected;
            StatusChanged?.Invoke(new(state, reason));
        }

        /// <summary>다시 접속하지 않고 멈춘다. 한 번도 연결되지 않았으면 접속 실패로 알린다.</summary>
        protected void ReportEnd(string reason) => Report(WasConnected ? ConnectionState.Lost : ConnectionState.Failed, reason);

        protected void Note(string text) => Noted?.Invoke(text);

        /// <summary>같은 말은 한 번만 남긴다. 계속 읽는 통신에서 기록이 같은 줄로 차지 않게 한다.</summary>
        protected void NoteOnce(string text)
        {
            lock (_told) if (!_told.Add(text)) return;
            Note(text);
        }

        protected string? Option(string name) => _options.FirstOrDefault(option => option.Name == name)?.Value;

        protected TimeSpan Seconds(string name, double fallback)
        {
            double seconds = _options.FirstOrDefault(option => option.Name == name)?.Number is double number and > 0 ? number : fallback;
            return seconds >= LongestTime.TotalSeconds ? LongestTime : TimeSpan.FromMilliseconds(Math.Max(1, seconds * 1000));
        }

        /// <summary>접속을 기다리기 시작한다. 아무도 오지 않으면 확인할 것을 한 번 알린다.</summary>
        protected void WaitForPeer(CancellationToken stop)
        {
            lock (_quietGate)
            {
                _quiet?.Cancel();
                _quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);
                _ = TellWhenQuietAsync(_quiet.Token);
            }
        }

        /// <summary>상대가 왔다. 이 뒤로는 기다린다고 알리지 않는다.</summary>
        protected void PeerCame()
        {
            lock (_quietGate) _quiet?.Cancel();
        }

        private async Task TellWhenQuietAsync(CancellationToken came)
        {
            await Task.Delay(QuietAfter, came).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock (_quietGate)
            {
                if (came.IsCancellationRequested) return;
                string who = Korean.Josa(Peer, "이", "가");
                Report(ConnectionState.Waiting, $"{who} 아직 접속하지 않았습니다. {who} 실행 중인지, 설정이 아래 값과 같은지 확인하세요.");
                Note("아직 접속이 없습니다. 계속 기다립니다.");
            }
        }

        /// <summary>접속하지 못한 까닭과 확인할 것.</summary>
        protected string ReasonToFail(Exception? error) => SocketErrorOf(error) switch
        {
            SocketError.ConnectionRefused => $"{Address}에서 접속을 받지 않습니다. {Korean.Josa(Peer, "이", "가")} 실행 중인지, 포트가 맞는지 확인하세요.",
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => $"{Host} 주소를 찾을 수 없습니다. 주소를 확인하세요.",
            SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.NetworkDown =>
                $"{Host}까지 갈 수 있는 네트워크가 없습니다. 네트워크 연결과 주소를 확인하세요.",
            _ => $"{Address}에서 응답이 없습니다. 상대가 켜져 있는지, 주소와 포트가 맞는지 확인하세요.",
        };

        /// <summary>접속을 기다리지 못하는 까닭과 확인할 것.</summary>
        protected string ReasonNotToListen(Exception? error) => SocketErrorOf(error) switch
        {
            SocketError.AddressAlreadyInUse => $"{Port} 포트를 다른 프로그램이 쓰고 있습니다. 그 프로그램을 끄거나 포트를 바꾸세요.",
            SocketError.AccessDenied => $"Windows가 {Port} 포트를 열지 못하게 합니다. 다른 포트로 바꾸세요.",
            SocketError.AddressNotAvailable => $"{Korean.Josa(Host, "은", "는")} 이 PC의 주소가 아닙니다. {LinkSetup.AnyComputer}이나 이 PC의 주소를 적으세요.",
            _ => $"{Port} 포트를 열지 못했습니다. 주소와 포트를 확인하세요.",
        };

        private async Task GuardAsync()
        {
            try
            {
                await RunAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                // 미리 생각하지 못한 오류도 화면에 보여야 한다. 조용히 멈추면 연결된 것으로 읽힌다.
                Report(ConnectionState.Failed, $"통신을 계속할 수 없습니다. {error.Message}");
            }
        }

        protected static SocketError? SocketErrorOf(Exception? error)
        {
            for (; error is not null; error = error.InnerException)
                if (error is SocketException socket) return socket.SocketErrorCode;
            return null;
        }
    }
}
