using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaSimulator.Configuration;
using NexaSimulator.Scenarios;
using NexaSimulator.Secs;
using NexaGEM.Abstractions;

namespace NexaSimulator.Runtime
{
    /// <summary>오간 SECS 메시지 한 건과, SMD 정의와 견준 결과.</summary>
    public sealed class SecsLinkMessage
    {
        internal SecsLinkMessage(long number, LogEntry entry, SmdMessage? definition, IReadOnlyList<string> differences)
        {
            Number = number;
            Entry = entry;
            Definition = definition;
            Differences = differences;
        }

        /// <summary>이 연결에서 몇 번째 메시지인지(1부터). 그 뒤의 것만 읽을 때 쓴다.</summary>
        public long Number { get; }

        public LogEntry Entry { get; }

        /// <summary>가장 맞는 정의. SMD에 없으면 null.</summary>
        public SmdMessage? Definition { get; }

        /// <summary>정의와 다른 점(형식, 길이, 리스트의 항목 수). 맞거나 정의가 없으면 비어 있다.</summary>
        public IReadOnlyList<string> Differences { get; }

        /// <summary>정의의 이름. 없으면 빈 글.</summary>
        public string Name => Definition?.Name ?? string.Empty;
    }

    /// <summary>
    /// 창 없이 도는 SECS 연결 하나. 설정 파일의 <c>secs:</c> 항목마다 하나씩 띄운다.
    /// 받은 요청에 SMD의 응답 정의로 답하고, 오간 메시지를 기록 파일에 남기고, 가장 최근 것을 기억한다.
    /// </summary>
    /// <remarks>이벤트는 통신 스레드에서 난다.</remarks>
    public sealed class SecsLink : IStepLink, IStepWireEvidence, IAsyncDisposable
    {
        /// <summary>기억하는 최근 메시지 수.</summary>
        public const int MaxRecent = 500;

        private readonly object _gate = new object();
        private readonly Queue<SecsLinkMessage> _recent = new Queue<SecsLinkMessage>();
        private readonly SecsSession _session;
        private readonly SecsLogWriter? _log;
        private readonly EquipmentRole _role;
        private long _sent;
        private long _received;
        private long _different;
        private long _number;
        private volatile string _state = string.Empty;
        private readonly bool _staysOnThisPc;
        private int _disposed;

        /// <param name="settings">연결 설정.</param>
        /// <param name="smd">메시지 정의. 없으면 빈 SMD를 준다.</param>
        /// <param name="log">기록 파일. null이면 남기지 않는다. 이 연결이 닫는다.</param>
        public SecsLink(SecsLinkSettings settings, SmdFile smd, SecsLogWriter? log = null)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            Smd = smd ?? throw new ArgumentNullException(nameof(smd));
            _log = log;
            var session = settings.ToSession();
            _role = session.Role;
            var mode = settings.ReplyMode();
            _session = new SecsSession(session);
            _staysOnThisPc = SecsPeer.StaysOnThisPc(session);
            if (_log != null) { _session.ConnectionEnded += _log.EndConnection; _session.SendCompleted += _log.WriteCompletion; }
            Scenarios = new ScenarioEngine(this);
            _session.ReplyPicker = async request =>
            {
                // 도는 시나리오가 답할 것이 있으면 그것이 먼저다.
                var reply = Scenarios.AnswerFor(request) ?? ReplyFinder.Find(Smd, request, _role, mode);
                // 그 요청의 정의에 적힌 응답 지연.
                var delay = ReplyFinder.DelayFor(Smd, request, _role);
                if (reply is not null && delay > TimeSpan.Zero) await Task.Delay(delay).ConfigureAwait(false);
                return reply;
            };
            _session.StateChanged += (connected, text) =>
            {
                _state = text;
                StateChanged?.Invoke(this, connected, text);
                Scenarios.OnConnected(connected);
            };
            _session.DeviceIdDoubted += doubt => DeviceIdDoubted?.Invoke(this, doubt);
            _session.Message += OnMessage;
        }

        public bool HasSentReply(LogEntry request, byte function, Item? expectedBody) => _session.HasSentReply(request, function, expectedBody);
        public SecsLinkSettings Settings { get; }

        public string Name => Settings.Name.Trim();

        /// <summary>사람이 이 PC 밖의 상대에게 보내도 된다고 확인했는지. 아니면 그런 상대에게는 자동 응답만 한다.</summary>
        public bool OutsideConfirmed { get; internal set; }

        /// <summary>상대가 어디인지 찾는 법(시험에서 바꾼다).</summary>
        internal Func<SecsSessionSettings, SecsPeer> FindPeer { get; set; } = SecsPeer.Find;

        /// <summary>메시지 정의.</summary>
        public SmdFile Smd { get; }

        /// <summary>이 연결이 맡은 쪽.</summary>
        public EquipmentRole Role => _role;

        /// <summary>받은 메시지("기록 안 함"도 넣는다). 단계의 receive가 여기서 찾는다.</summary>
        public ReceivedMessages Received { get; } = new ReceivedMessages();

        /// <summary>이 연결에서 도는 시나리오.</summary>
        public ScenarioEngine Scenarios { get; }

        /// <summary>HSMS Selected 상태인지.</summary>
        public bool IsConnected => _session.IsConnected;

        /// <summary>같이 띄운 상대 쪽 연결(<see cref="PartnerLinks"/>). 없으면 null.</summary>
        internal SecsLink? Opposite { get; set; }

        /// <summary>같이 띄운 상대가 있으면 그쪽도 붙었는지. 포트를 연 쪽이 접속한 쪽보다 조금 먼저 붙는다.</summary>
        public bool IsReady => IsConnected && Opposite?.IsConnected != false;

        /// <summary>마지막 상태 글(기다린다, 연결되었다, 끊겼다 …).</summary>
        public string StateText => _state;

        /// <summary>보낸 메시지 수("기록 안 함" 메시지는 세지 않는다).</summary>
        public long SentCount => Interlocked.Read(ref _sent);

        /// <summary>받은 메시지 수("기록 안 함" 메시지는 세지 않는다).</summary>
        public long ReceivedCount => Interlocked.Read(ref _received);

        /// <summary>SMD 정의와 형식이 달랐던 메시지 수.</summary>
        public long DifferentCount => Interlocked.Read(ref _different);

        /// <summary>연결되거나 끊기거나 문제를 알릴 때(연결 여부, 글).</summary>
        public event Action<SecsLink, bool, string>? StateChanged;

        /// <summary>Device ID가 상대와 다르거나 다를 수 있을 때.</summary>
        public event Action<SecsLink, DeviceIdDoubt>? DeviceIdDoubted;

        /// <summary>메시지를 보내거나 받았을 때("기록 안 함" 메시지는 빼고).</summary>
        public event Action<SecsLink, SecsLinkMessage>? Message;

        /// <summary>연결을 시작한다. 끊기면 닫을 때까지 스스로 다시 붙는다.</summary>
        public void Start() => _session.Start();

        /// <summary>가장 최근 메시지(오래된 것부터). 많아야 <see cref="MaxRecent"/>개.</summary>
        public IReadOnlyList<SecsLinkMessage> Recent(int max = MaxRecent)
        {
            lock (_gate)
            {
                var all = _recent.ToArray();
                return max >= all.Length ? all : all.Skip(all.Length - Math.Max(0, max)).ToArray();
            }
        }

        /// <summary><paramref name="since"/>번 뒤의 메시지를 앞에서부터 <paramref name="max"/>개. 0이면 기억하는 것 가운데 가장 최근 <paramref name="max"/>개.</summary>
        public IReadOnlyList<SecsLinkMessage> After(long since, int max)
        {
            if (since <= 0) return Recent(max);
            lock (_gate) return _recent.Where(m => m.Number > since).Take(Math.Max(0, max)).ToArray();
        }

        /// <summary>마지막 메시지의 번호. 없으면 0.</summary>
        public long LastNumber => Interlocked.Read(ref _number);

        /// <summary>
        /// 정의 없이 보낸다. 요청(W)이면 답을 기다려 돌려주고, 아니면 null.
        /// 이 PC 밖의 상대인데 사람이 확인하지 않았으면 <see cref="InvalidOperationException"/>. 원격 제어, MCP, 시나리오가 모두 여기를 지난다.
        /// </summary>
        public async Task<SecsMessage?> SendAsync(byte stream, byte function, bool wait, Item? body, string? name = null)
        {
            EnsureMaySend();
            return await _session.SendAsync(stream, function, wait, body, name).ConfigureAwait(false);
        }

        /// <summary>부르는 쪽이 확인을 잊어도 이 PC 밖으로 나가지 않게 한다.</summary>
        private void EnsureMaySend()
        {
            // 붙지 않았으면 세션이 그 까닭을 말한다.
            if (_staysOnThisPc || OutsideConfirmed || !IsConnected) return;
            var peer = FindPeer(_session.Settings);
            if (!peer.IsThisPc)
                throw new InvalidOperationException("이 PC 밖의 상대(" + peer.Address + ")라 보내지 않았다. 실제 설비면 움직일 수 있다. " + OutsideTarget.HowToConfirm);
        }

        /// <summary>이름으로 정의를 찾는다(대소문자 구분 없이). 없으면 null.</summary>
        public SmdMessage? Find(string messageName) =>
            Smd.Messages.FirstOrDefault(m => string.Equals(m.Name, (messageName ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>SMD의 메시지를 보낸다. 요청(W)이면 답을 기다려 돌려주고, 아니면 null.</summary>
        public async Task<SecsMessage?> SendAsync(SmdMessage definition)
        {
            EnsureMaySend();
            return await _session.SendAsync(definition).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Scenarios.StopAll("연결을 닫아 멈췄다.");
            try
            {
                await _session.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _log?.Dispose();
            }
        }

        private void OnMessage(LogEntry entry)
        {
            var received = entry.Direction == LogDirection.Received ? Received.Add(entry) : null;
            Record(entry);
            if (received != null) Scenarios.OnReceived(received);
        }

        /// <summary>정의와 견주고, 기록 파일에 남기고, 알린다("기록 안 함" 메시지는 빼고).</summary>
        private void Record(LogEntry entry)
        {
            var sender = entry.Direction == LogDirection.Sent ? _role : entry.Direction == LogDirection.Received ? Other(_role) : (EquipmentRole?)null;
            SmdMessage? definition = null;
            IReadOnlyList<string> differences = new string[0];
            if (entry.Problem is null && Smd.Messages.Count > 0)
                (definition, differences) = SmdCheck.Find(Smd, entry.Stream, entry.Function, entry.Body?.Item, sender);
            if (definition?.NoLogging == true) return;

            _log?.Write(entry, definition is not null && differences.Count == 0 ? definition.Body : null);
            if (entry.Direction == LogDirection.Sent) Interlocked.Increment(ref _sent);
            else Interlocked.Increment(ref _received);
            if (definition is not null && differences.Count > 0) Interlocked.Increment(ref _different);

            SecsLinkMessage message;
            lock (_gate)
            {
                message = new SecsLinkMessage(Interlocked.Increment(ref _number), entry, definition, differences);
                _recent.Enqueue(message);
                while (_recent.Count > MaxRecent) _recent.Dequeue();
            }

            Message?.Invoke(this, message);
        }

        private static EquipmentRole Other(EquipmentRole role) => role == EquipmentRole.Host ? EquipmentRole.Equipment : EquipmentRole.Host;
    }
}
