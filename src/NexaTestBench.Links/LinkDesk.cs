using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>화면에 보일 연결 하나의 설정과 지금 상태.</summary>
    public sealed class LinkItem
    {
        internal LinkItem(LinkSetup setup) => Setup = setup;

        public LinkSetup Setup { get; }
        public LinkStatus Status { get; internal set; } = new(ConnectionState.Off);

        /// <summary>마지막으로 읽은 신호. 연결하지 않았거나 아직 읽지 못했으면 null.</summary>
        public IReadOnlyDictionary<string, bool>? Signals { get; internal set; }

        /// <summary>테스터가 켰고, 시험이 끝난 뒤에도 꺼진 것을 확인하지 못한 신호. 실제 설비의 PLC에만 남는다.</summary>
        public IReadOnlyList<string> LeftOn { get; internal set; } = Array.Empty<string>();

        internal ILinkConnection? Connection { get; set; }

        /// <summary>테스터가 쓰고 아직 바뀐 것을 보지 못한 신호. 시험 대상이 바꾼 신호와 가린다.</summary>
        internal ConcurrentDictionary<string, bool> Written { get; } = new();

        /// <summary>Endpoint captured when the current connection was created; edits do not rewrite it.</summary>
        public string? OpenedAddress { get; internal set; }
        internal Task Closing { get; set; } = Task.CompletedTask;
    }

    /// <summary>연결 기록 한 줄.</summary>
    public sealed record LinkLogEntry(DateTime At, string ProfileId, string Who, string Text);

    /// <summary>연결에서 일어난 일 하나. 시험의 판정에 쓴다.</summary>
    /// <param name="Item">일이 일어난 연결.</param>
    /// <param name="Stamp">일어난 때. 통신 스레드에서 잰 <see cref="TimeProvider.GetTimestamp"/>이다. 화면이 바빠 늦게 전해져도 바뀌지 않는다.</param>
    public abstract record LinkHappening(LinkItem Item, long Stamp);

    public sealed record StatusHappened(LinkItem Item, long Stamp, LinkStatus Before, LinkStatus Now) : LinkHappening(Item, Stamp);

    public sealed record MessageCame(LinkItem Item, long Stamp, LinkMessage Message) : LinkHappening(Item, Stamp);

    /// <param name="Before">앞의 값. 연결한 뒤 처음 읽었으면 null.</param>
    public sealed record LevelsCame(LinkItem Item, long Stamp, IReadOnlyDictionary<string, bool>? Before, IReadOnlyDictionary<string, bool> Now) : LinkHappening(Item, Stamp);

    /// <summary>시험 대상이 신호를 읽어 갔다.</summary>
    public sealed record SignalsWereRead(LinkItem Item, long Stamp, IReadOnlyList<string> Signals) : LinkHappening(Item, Stamp);
    public sealed record PlcFieldCame(LinkItem Item, long Stamp, string Field, string Value) : LinkHappening(Item, Stamp);

    /// <summary>테스터가 보냈거나 받은 메시지 한 건, 또는 신호가 바뀐 일 한 건. 연결 기록과 달리 줄이거나 버리지 않는다.</summary>
    /// <param name="Stamp">메시지는 보내기 직전이나 받은 때, 신호는 바뀐 것을 안 때다.</param>
    public abstract record LinkTraffic(LinkItem Item, long Stamp);

    public sealed record MessagePassed(LinkItem Item, long Stamp, bool Sent, LinkMessage Message) : LinkTraffic(Item, Stamp);

    public sealed record SignalTurned(LinkItem Item, long Stamp, string Signal, bool On) : LinkTraffic(Item, Stamp);

    /// <summary>프로필과 시험 방식마다 연결을 만들고, 열고, 닫고, 기록한다.</summary>
    /// <remarks>한 스레드에서만 쓴다. 통신 스레드에서 온 일은 <paramref name="post"/>로 그 스레드에 넘긴다.</remarks>
    public sealed class LinkDesk : IAsyncDisposable
    {
        private readonly LinkChanges _changes;
        private readonly Action<Action> _post;
        private readonly Func<Profile,bool>? _nativeMapAdmission;

        public LinkDesk(LinkChanges changes, Action<Action> post, Func<LinkSetup, ILinkConnection>? open = null, TimeProvider? time = null,Func<Profile,bool>? nativeMapAdmission=null)
        {
            _changes = changes;
            _post = post;
            _open = open ?? LinkConnections.Open;_nativeMapAdmission=nativeMapAdmission;
            Time = time ?? TimeProvider.System;
        }

        private const int MaximumLog = 2000, MaximumSummary = 200;

        private readonly Func<LinkSetup, ILinkConnection> _open;
        private readonly Dictionary<(Profile, string Mode), IReadOnlyList<LinkItem>> _items = new();
        private readonly List<LinkLogEntry> _log = new();
        private bool _closed;

        public TimeProvider Time { get; }

        /// <summary>연결의 상태, 설정, 신호 가운데 하나라도 바뀌었다. 기록만 늘었으면 <see cref="Logged"/>만 알린다.</summary>
        public event Action? Changed;

        /// <summary>연결 기록에 한 줄이 늘었다.</summary>
        public event Action<LinkLogEntry>? Logged;

        /// <summary>연결에서 일이 일어났다. 시험 중에만 듣는다.</summary>
        public event Action<LinkHappening>? Happened;

        /// <summary>오간 것을 하나도 빼지 않고 알린다. 연결에 필요해 스스로 주고받는 S1F1과 S1F13은 여기에 나오지 않는다.</summary>
        public event Action<LinkTraffic>? Passed;

        /// <summary>시험 중인 시나리오가 다루는 메시지인지 알려 준다. 그런 메시지에는 저절로 답하지 않는다. 시험 중이 아니면 null.</summary>
        public Func<LinkItem, LinkMessage, bool>? IsAwaited { get; set; }

        /// <summary>설비에 켜 둔 신호가 남은 연결. 없으면 null. 프로필과 시험 방식을 가리지 않고 찾는다.</summary>
        public LinkItem? LeftOn => _items.Values.SelectMany(items => items).FirstOrDefault(item => item.LeftOn.Count > 0);

        /// <summary>새 것부터 적은 연결 기록.</summary>
        public IEnumerable<LinkLogEntry> LogOf(Profile profile) => _log.Where(entry => entry.ProfileId == profile.Id);

        /// <summary>시험 방식에서 보이는 연결. 이 PC에 저장해 둔 주소와 설정을 넣어 준다.</summary>
        public IReadOnlyList<LinkItem> ItemsOf(Profile profile, TestMode mode)
        {
            if (_items.TryGetValue((profile, mode.Id), out IReadOnlyList<LinkItem>? items)) return items;
            items = LinkSetup.For(profile, mode).Select(setup => new LinkItem(setup)).ToArray();
            foreach (LinkItem item in items) _changes.Apply(item.Setup);
            return _items[(profile, mode.Id)] = items;
        }

        /// <summary>같은 프로그램의 프로필을 고쳐 열었을 때 열린 연결을 넘겨받는다. 달라진 연결은 끊고, 무엇이 바뀌었는지 돌려준다.</summary>
        public IReadOnlyList<string> Replace(Profile old, Profile current)
        {
            var told = new List<string>();
            foreach (((Profile profile, string modeId) key, IReadOnlyList<LinkItem> items) in _items.Where(pair => pair.Key.Item1 == old).ToArray())
            {
                _items.Remove(key);
                TestMode? mode = current.Modes.FirstOrDefault(item => item.Id == key.modeId);
                IReadOnlyList<LinkItem> next = mode is null ? Array.Empty<LinkItem>() : ItemsOf(current, mode);
                foreach (LinkItem was in items)
                {
                    LinkItem? now = next.FirstOrDefault(item => item.Setup.Link.Id == was.Setup.Link.Id);
                    if (now is not null && IsSame(was.Setup, now.Setup))
                    {
                        (now.Status, now.Signals, now.Connection, now.Closing, now.OpenedAddress) = (was.Status, was.Signals, was.Connection, was.Closing, was.OpenedAddress);
                        now.LeftOn = was.LeftOn;
                        was.Connection = null;
                        was.OpenedAddress = null;
                        continue;
                    }

                    bool live = was.Status.IsOpen;
                    string name = $"{was.Setup.Mode.Name}의 {was.Setup.Link.Name}";
                    Disconnect(was);
                    if (now is not null) now.Closing = was.Closing;
                    if (now is null ? live : live || was.Setup.Address != now.Setup.Address)
                        told.Add($"{name}: {(now is null ? "새 프로필에 없습니다." : was.Setup.Address == now.Setup.Address ? "설정이 바뀌었습니다." : $"주소가 {was.Setup.Address}에서 바뀌었습니다. 지금은 {now.Setup.Address}입니다.")}{(live ? " 연결을 끊었습니다." : string.Empty)}");
                }
            }

            Changed?.Invoke();
            return told;
        }

        /// <summary>시험이 끝났거나 신호를 끈 뒤에, 아직 켜져 있는 신호를 적어 둔다. 남아 있는 동안에는 다음 시험이 시작되지 않는다.</summary>
        public void KeepLeftOn(LinkItem plc, IEnumerable<string> signals) => plc.LeftOn = signals.ToArray();

        public IReadOnlyList<LinkProblem> ProblemsOf(LinkItem item) =>
            item.Setup.Problems(ItemsOf(item.Setup.Profile, item.Setup.Mode).Select(other => other.Setup));

        /// <summary>설정을 바꾼 뒤에 부른다. 앞의 실패를 지우고 이 PC에 저장한다. 저장하지 못하면 까닭을 돌려준다.</summary>
        public string? Edited(LinkItem item)
        {
            if (!item.Status.IsOpen) item.Status = new(ConnectionState.Off);
            string? error = _changes.Save(item.Setup);
            Changed?.Invoke();
            return error;
        }

        public bool CanAdmitNativeMap(Profile profile)
        {
            if(profile.IsHistoricalNativeMapSnapshot)return false;
            if(profile.NativeMapBindings is null)return true;
            try {return _nativeMapAdmission?.Invoke(profile)==true;}
            catch(Exception){return false;} // admission failures never open a transport
        }
        public void Connect(LinkItem item)
        {
            if (!CanAdmitNativeMap(item.Setup.Profile) || _closed || item.Setup.Role == LinkRole.None || item.Status.IsOpen || ProblemsOf(item).Count > 0) return;
            if (item.Setup.Role == LinkRole.Listen && TwinOf(item) is LinkItem twin)
            {
                string where = twin.Setup.Profile == item.Setup.Profile ? twin.Setup.Mode.Name : $"{twin.Setup.Profile.Name} {twin.Setup.Mode.Name}";
                Update(item, new(ConnectionState.Failed, $"{item.Setup.Port} 포트를 {where}의 {Korean.Josa(twin.Setup.Link.Name, "이", "가")} 쓰고 있습니다. 그 연결을 먼저 끊으세요."));
                return;
            }

            Close(item);
            Task closing = Task.WhenAll(_items.Values.SelectMany(list => list).Select(each => each.Closing));
            string openedAddress = item.Setup.Address;
            if(!CanAdmitNativeMap(item.Setup.Profile))return;
            ILinkConnection connection = _open(item.Setup);
            item.Connection = connection;
            item.OpenedAddress = openedAddress;
            item.Signals = null;
            connection.StatusChanged += status => Post(connection, (owner, stamp) => Update(owner, status, stamp));
            connection.Noted += text => Post(connection, (owner, _) => Note(owner, text));
            if (connection is IMessageLink messages)
            {
                messages.Received += message => Post(connection, (owner, stamp) =>
                {
                    Passed?.Invoke(new MessagePassed(owner, stamp, false, message));
                    bool awaited = IsAwaited?.Invoke(owner, message) == true;
                    HsmsMessage? answer = awaited ? null : AnswerTo(owner.Setup.Profile, message);
                    string unanswered = answer is not null || !message.NeedsAnswer ? string.Empty
                        : IsAwaited is null ? " (시험 중이 아니어서 답하지 않았습니다)"
                        : message is HsmsMessage && IsAwaited is not null && !awaited ? " (시나리오에 없는 요청이라 답하지 않았습니다)" : string.Empty;
                    Note(owner, $"받음: {Short(message)}{unanswered}");
                    Happened?.Invoke(new MessageCame(owner, stamp, message));
                    if (answer is not null) _ = AnswerAsync(owner, messages, answer);
                });
            }

            if (connection is ISignalLink signals)
            {
                signals.SignalsChanged += levels => Post(connection, (owner, stamp) =>
                {
                    IReadOnlyDictionary<string, bool>? before = owner.Signals;
                    owner.Signals = levels;
                    foreach ((string signal, bool on) in levels)
                    {
                        if (before is null || !before.TryGetValue(signal, out bool was) || was == on) continue;
                        // 테스터가 쓴 것은 보낼 때 적었다.
                        if (!owner.Written.TryRemove(signal, out bool written) || written != on) Note(owner, $"받음: {signal} {(on ? "ON" : "OFF")}");
                    }

                    if (Passed is not null)
                        foreach ((string signal, bool on) in levels.Where(level => before is not null && before.TryGetValue(level.Key, out bool prior) && prior != level.Value)) Passed(new SignalTurned(owner, stamp, signal, on));
                    Happened?.Invoke(new LevelsCame(owner, stamp, before, levels));
                    Changed?.Invoke();
                });
                signals.SignalsRead += names =>
                {
                    if (Happened is not null) Post(connection, (owner, stamp) => Happened?.Invoke(new SignalsWereRead(owner, stamp, names)));
                };
            }

            if (connection is ITypedPlcLink typed)
                typed.FieldObserved += (name, value) => Post(connection, (owner, stamp) =>
                    Happened?.Invoke(new PlcFieldCame(owner, stamp, name, value)));
            item.Status = new(ConnectionState.Waiting);
            Note(item, LinkText.StartOf(item.Setup));
            Changed?.Invoke();
            _ = StartAsync();

            async Task StartAsync()
            {
                // 같은 포트를 바로 다시 쓸 수 있게 앞의 연결이 완전히 닫힌 뒤에 연다.
                await closing.ConfigureAwait(false);
                if(!CanAdmitNativeMap(item.Setup.Profile))
                {
                    await connection.DisposeAsync();
                    Post(connection,(owner,_)=>Update(owner,new(ConnectionState.Failed,"Canonical MAP changed before transport start.")));
                    return;
                }
                connection.Start();
            }
        }

        public void Disconnect(LinkItem item)
        {
            bool told = item.Status.State != ConnectionState.Off;
            Close(item);
            item.Status = new(ConnectionState.Off);
            if (!told) return;
            Note(item, "연결을 끊었습니다.");
            Changed?.Invoke();
        }

        /// <summary>메시지를 보내고 기록한다. 연결되어 있지 않거나 상대가 받지 않으면 예외를 던진다.</summary>
        public Task SendAsync(LinkItem item, LinkMessage message, CancellationToken cancellationToken = default)
        {
            if (item.Connection is not IMessageLink link) throw new InvalidOperationException("연결되어 있지 않습니다.");
            Note(item, $"보냄: {Short(message)}");
            Passed?.Invoke(new MessagePassed(item, Time.GetTimestamp(), true, message));
            return link.SendAsync(message, cancellationToken);
        }

        /// <summary>신호를 켜거나 끄고 기록한다. 실제로 바뀌었는지는 <see cref="ReadAsync"/>로 다시 읽어 확인한다.</summary>
        public Task SetAsync(LinkItem item, string signal, bool on, CancellationToken cancellationToken = default)
        {
            if (item.Connection is not ISignalLink link) throw new InvalidOperationException("연결되어 있지 않습니다.");
            Note(item, $"보냄: {signal} {(on ? "ON" : "OFF")}");
            if (item.Signals is null || !item.Signals.TryGetValue(signal, out bool now) || now != on) item.Written[signal] = on;
            return WriteAsync();

            async Task WriteAsync()
            {
                try
                {
                    await link.SetAsync(signal, on, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    item.Written.TryRemove(signal, out _);
                    throw;
                }
            }
        }

        public Task<string> ReadFieldAsync(LinkItem item, string field, CancellationToken token = default) =>
            item.Connection is ITypedPlcLink typed ? typed.ReadFieldAsync(field, token) : throw new InvalidOperationException("Typed PLC is disconnected.");

        public Task<string> WriteFieldAsync(LinkItem item, string field, string value, CancellationToken token = default) =>
            item.Connection is ITypedPlcLink typed ? typed.WriteFieldAsync(field, value, token) : throw new InvalidOperationException("Typed PLC is disconnected.");
        public Task<bool> ReadAsync(LinkItem item, string signal, CancellationToken cancellationToken = default) =>
            item.Connection is ISignalLink link ? link.ReadAsync(signal, cancellationToken) : throw new InvalidOperationException("연결되어 있지 않습니다.");

        /// <summary>연결 기록에 한 줄을 남긴다. 연결 하나의 일이 아니면 테스터의 이름으로 적는다.</summary>
        public void Note(Profile profile, string text) => Note(profile.Id, TesterName, text);

        private static string Short(LinkMessage message) => message.Summary.Length > MaximumSummary ? $"{message.Summary[..MaximumSummary]}…" : message.Summary;

        /// <summary>프로필에 저절로 보내게 정한 답. 정하지 않았거나 답을 요청하지 않은 메시지면 null.</summary>
        private static HsmsMessage? AnswerTo(Profile profile, LinkMessage message)
        {
            if (message is not HsmsMessage { NeedsAnswer: true, Message: SecsMessage asked } primary) return null;
            if (profile.Messages.GetValueOrDefault($"S{asked.Stream}F{asked.Function + 1}") is not { Kind: "secs", Answer: { } answer } definition) return null;
            SecsExpansion? expanded = definition.Body?.Expand(answer);
            return new HsmsMessage(asked.CreateReply(expanded is not null ? SecsBody.Build(expanded.Body,
                value => expanded.WireExamples.First(example => example.Name == value.Name).Value) : null)) { SessionEpoch = primary.SessionEpoch };
        }

        private async Task AnswerAsync(LinkItem item, IMessageLink link, HsmsMessage answer)
        {
            Note(item, $"보냄: {Short(answer)} (프로필에 정한 답)");
            Passed?.Invoke(new MessagePassed(item, Time.GetTimestamp(), true, answer));
            try
            {
                await link.SendAsync(answer, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                _post(() => Note(item, $"프로필에 정한 답을 보내지 못했습니다. {error.Message}"));
            }
        }

        private static void Close(LinkItem item)
        {
            ILinkConnection? connection = item.Connection;
            item.Connection = null;
            item.OpenedAddress = null;
            item.Signals = null;
            item.Written.Clear();
            if (connection is not null) item.Closing = connection.DisposeAsync().AsTask();
        }

        /// <summary>모든 연결을 닫는다. 그 뒤에는 쓸 수 없다.</summary>
        public async ValueTask DisposeAsync()
        {
            _closed = true;
            LinkItem[] items = _items.Values.SelectMany(list => list).ToArray();
            foreach (LinkItem item in items) Disconnect(item);
            await Task.WhenAll(items.Select(item => item.Closing)).ConfigureAwait(false);
        }

        private static bool IsSame(LinkSetup was, LinkSetup now) =>
            was.Role == now.Role && was.Link.Kind == now.Link.Kind && was.Address == now.Address && was.Options.SequenceEqual(now.Options) &&
            was.User == now.User && was.Password == now.Password && was.UsesTls == now.UsesTls &&
            was.Link.Via == now.Link.Via && was.Link.Topic == now.Link.Topic && was.Link.Signals == now.Link.Signals && was.Link.Ready == now.Link.Ready &&
            (!was.Link.Signals || (was.Profile.EffectiveBindingRevision==now.Profile.EffectiveBindingRevision && was.Profile.Signals.SequenceEqual(now.Profile.Signals) && was.Profile.SignalsOn.SequenceEqual(now.Profile.SignalsOn) && was.Profile.PlcItems.SequenceEqual(now.Profile.PlcItems)));

        /// <summary>다른 프로그램이나 시험 방식에서 같은 포트로 기다리는 연결.</summary>
        private LinkItem? TwinOf(LinkItem item) => _items.Values.SelectMany(list => list).FirstOrDefault(other =>
            other != item && other.Status.IsOpen && other.Setup.Role == LinkRole.Listen && other.Setup.PortNumber == item.Setup.PortNumber);

        /// <summary>통신 스레드에서 온 일을 그 연결을 가진 항목에 넘긴다. 끊은 뒤에 늦게 온 일은 버린다.</summary>
        private void Post(ILinkConnection connection, Action<LinkItem, long> run)
        {
            long stamp = Time.GetTimestamp();
            _post(() =>
            {
                if (_items.Values.SelectMany(list => list).FirstOrDefault(item => item.Connection == connection) is LinkItem owner) run(owner, stamp);
            });
        }

        private void Update(LinkItem item, LinkStatus status, long? stamp = null)
        {
            LinkStatus before = item.Status;
            item.Status = status;
            if (status.State != ConnectionState.Connected) item.Signals = null;
            string? text = status.State switch
            {
                ConnectionState.Connected when before.State != ConnectionState.Connected => item.Setup.Link.Ready ?? "연결됐습니다.",
                ConnectionState.Failed or ConnectionState.Lost => status.Reason,
                ConnectionState.Waiting when before.State == ConnectionState.Connected => status.Reason,
                _ => null,
            };
            Happened?.Invoke(new StatusHappened(item, stamp ?? Time.GetTimestamp(), before, status));
            if (text is not null) Note(item, text);
            Changed?.Invoke();
        }

        /// <summary>연결 하나의 일이 아닌 기록에 적는 이름.</summary>
        public const string TesterName = "테스터";

        public void Note(LinkItem item, string text) => Note(item.Setup.Profile.Id, item.Setup.Link.Name, text);

        private void Note(string profileId, string who, string text)
        {
            var entry = new LinkLogEntry(Time.GetLocalNow().DateTime, profileId, who, text);
            _log.Insert(0, entry);
            if (_log.Count > MaximumLog) _log.RemoveAt(MaximumLog);
            Logged?.Invoke(entry);
        }
    }
}
