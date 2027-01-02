using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Workflow.Runtime;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Runs
{
    /// <summary>시험이 사람에게 기다리는 것.</summary>
    public enum RunPrompt
    {
        None,

        /// <summary>맞음, 다름, 확인 못 함 가운데 하나.</summary>
        Answer,

        /// <summary>적힌 일을 마쳤다는 답.</summary>
        Finish,

        /// <summary>제한 시간이 없는 단계다. 오지 않으면 사람이 그렇게 적는다.</summary>
        Miss,
    }

    /// <summary>시나리오 하나를 처음부터 끝까지 시험한다. 테스터가 맡은 쪽의 일을 하고, 시험 대상이 한 일을 판정한다.</summary>
    /// <remarks>
    /// <see cref="LinkDesk"/>와 같은 스레드에서만 쓴다. 판정에는 통신 스레드에서 잰 시각을 쓰므로 화면이 바빠도 결과가 달라지지 않는다.
    /// 맞지 않거나 이어 갈 수 없는 단계에서 멈춘다.
    /// </remarks>
    public sealed partial class ScenarioRun
    {
        /// <summary>제한 시간 안에 온 것이 이 스레드에 전해지기를 기다리는 시간.</summary>
        private static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(100);

        /// <summary>다른 연결로 온 것끼리 앞뒤를 가릴 때 봐주는 시간. 통신 스레드가 달라 조금 어긋날 수 있다.</summary>
        private static readonly TimeSpan Blur = TimeSpan.FromMilliseconds(50);

        /// <summary>시작하기 전에 중계 서버와 연결되기를 기다리는 시간. 접속은 5초 안에 끝난다.</summary>
        private static readonly TimeSpan Hearing = TimeSpan.FromSeconds(6);

        /// <summary>제한 시간을 넘겨 NG로 판정한 뒤, 늦게라도 오는지 더 듣는 시간.</summary>
        public static readonly TimeSpan Overtime = TimeSpan.FromSeconds(5);

        private const string NotCounted = "시험 대상의 NG로 세지 않습니다.";

        private readonly LinkDesk _desk;
        private readonly TimeProvider _time;
        private readonly IReadOnlyList<LinkItem> _items;
        private readonly RunValues _values = new();
        private readonly MessageWork _messages;
        private readonly List<Arrival> _inbox = new();
        private readonly List<Edge> _edges = new();
        private readonly Dictionary<string, long> _reads = new(), _changes = new();
        private readonly Dictionary<LinkItem, long> _connected = new(), _lost = new();

        private readonly HashSet<LinkItem> _met = new(), _opened = new();
        private readonly List<string> _on = new();
        private readonly Dictionary<int, long> _stamps = new();
        private readonly CancellationTokenSource _over = new();

        private TaskCompletionSource<bool> _wake = new();
        private SynchronizationContext? _context;
        private (long Stamp, LinkItem? Item, string Name) _floor;
        private object? _given;
        private long _start;
        private static readonly ConditionalWeakTable<LinkDesk, DeskOwnership> DeskOwners = new();
        private int _invoked;
        private volatile bool _stop;
        private bool _started;
        private sealed class DeskOwnership { internal int Busy; }

        public ScenarioRun(LinkDesk desk, ScenarioPlan plan)
        {
            _desk = desk;
            _time = desk.Time;
            Plan = plan;
            _items = desk.ItemsOf(plan.Profile, plan.Mode).Where(item => plan.Links.Contains(item.Setup.Link)).ToArray();
            _messages = new(plan.Profile, plan.Mode, _values);
            Record = new(plan, _time.GetLocalNow(), _items.Select(item => string.Join(" · ",
                new string?[] { $"{item.Setup.Link.Name} {item.Setup.Address}" }.Concat(item.Setup.Options.Select(option => $"{option.Name} {option.Value}{option.Unit}")).ToArray())).ToArray()) { Version = TesterVersion.Current };
        }

        public event Action? Changed;

        public ScenarioPlan Plan { get; }

        /// <summary>답할 사람 없이 시험하면, 제한 시간이 없는 일을 기다릴 시간. 사람이 보고 있으면 null.</summary>
        /// <remarks>사람이 볼 단계는 확인 못 함으로 적는다. 사람이 없어서 생긴 일은 NG로 적지 않고 시험을 중단한다.</remarks>
        public TimeSpan? Alone { get; init; }

        /// <summary>무엇을 실제 설비에 보내는지 사람이 보고 시작해도 된다고 했다.</summary>
        public bool IsConfirmed { get; init; }

        /// <summary>지금 시작하면 안 되는 사유. 시작해도 되면 null. 창이 없어도 지켜지게 <see cref="RunAsync"/>가 스스로 본다.</summary>
        public string? Refusal =>
            !_desk.CanAdmitNativeMap(Plan.Profile) ? "Historical or stale canonical MAP evidence is not executable." :
            _desk.LeftOn is LinkItem plc ? $"설비에 켜 둔 신호 {plc.LeftOn.Count}개({string.Join(", ", plc.LeftOn)})를 끄기 전에는 시험 불가."
            : Plan.NeedsCaution && !IsConfirmed ? "실제 설비에 보내는 시험이라 사람의 확인 없이는 시작 불가."
            : null;

        /// <summary>지금까지의 기록. 시험하는 동안 단계가 늘어난다.</summary>
        public RunRecord Record { get; }

        /// <summary>The terminal report from the actual NexaFramework canonical engine.</summary>
        public WorkflowRunResult? WorkflowResult { get; private set; }

        /// <summary>지금 설비에 켜져 있는, 테스터가 켠 신호.</summary>
        public IReadOnlyList<string> SignalsOn => Plan.Mode.Caution is null ? Array.Empty<string>() : _on.ToArray();

        /// <summary>지금 하는 단계의 순번. 시작하기 전이거나 끝났으면 null.</summary>
    /// <summary>Optional debugger barrier before a visible step can perform any action.</summary>
        private int? _redirect, _segmentStart;
        public Action<StepRecord>? StepRecorded { get; init; }

        public void RedirectAtBoundary(int target)
        {
            if (BeforeStep == null || Position == null || !Plan.Visible.Contains(target))
                throw new InvalidOperationException("Invalid debug position.");
            _redirect = target;
            Record.MarkPositionChanged();
        }

        public Func<ScenarioRun,int, Task>? BeforeStep { get; init; }
        public Action<IReadOnlyDictionary<string,decimal>>? WatchChanged { get; init; }

        private PlcServerLink? VirtualPlc => SignalLink is { Setup: {Role: LinkRole.Listen, Host: "127.0.0.1"},
            Connection: PlcServerLink plc } item && item.OpenedAddress == item.Setup.Address ? plc : null;

        public string? WritableType(string target)
        {
            if (WatchChanged == null || BeforeStep == null) return null;
            if (target.StartsWith("tag.",StringComparison.Ordinal) && VirtualPlc != null &&
                SignalLink?.Signals?.ContainsKey(target.Substring(4)) == true) return "bool";
            return target.StartsWith("var.",StringComparison.Ordinal) ? _values.WritableType(target.Substring(4)) : null;
        }

        public bool TryDebugSet(string target, decimal expected, int value)
        {
            if (_stop || WritableType(target) == null) return false;
            if (target.StartsWith("tag.",StringComparison.Ordinal))
                return value is 0 or 1 && VirtualPlc!.TryDebugSet(target.Substring(4),expected == 1,value == 1);
            return _values.TrySet(target.Substring(4),expected,value);
        }

        public static bool SafeWatchName(string name) => name.Length is > 0 and <= 64 &&
                name.All(c => char.IsLetterOrDigit(c) || c is '_' or '.') &&
                !new[] { "password","secret","credential","token","authorization","key","pin","passwd","비밀번호","암호" }
                    .Any(word => name.Contains(word,StringComparison.OrdinalIgnoreCase));

        public Action<int?,string,string,decimal?,decimal?>? ValueChanged { get; init; }

        private void PublishWatch()
        {
            if (WatchChanged == null) return;
            Dictionary<string,decimal> snapshot = new()
            {
                ["step.index"] = Position ?? -1,
                ["step.completed"] = Record.Steps.Count(),
                ["step.inbox"] = _inbox.Count(a => !a.Taken)
            };
            if (SignalLink?.Signals is { } signals)
                foreach (var pair in signals.Where(p => SafeWatchName(p.Key)).Take(128))
                    snapshot["tag." + pair.Key] = pair.Value ? 1 : 0;
            if (_values.Watch is { } values)
                foreach (var pair in values.Where(p => SafeWatchName(p.Key)).Take(128))
                    snapshot["var." + pair.Key] = pair.Value;
            WatchChanged(snapshot);
        }

        public int? Position { get; private set; }

        public RunPrompt Prompt { get; private set; }

        /// <summary>NG로 판정한 단계에서 기다리던 것이 늦게라도 오는지 듣고 있다. 판정은 바뀌지 않는다.</summary>
        public bool IsListeningOn { get; private set; }

        /// <summary>사람이 지금 할 일. 앞 단계에 적은 일이 남아 있으면 그것도 넣는다.</summary>
        public string? Todo { get; private set; }

        /// <summary>앞의 기다리는 단계가 제한 시간을 넘겼으면 그 제한 시간. 사람에게 물을 때 같이 알린다.</summary>
        public StepLimit? Overdue =>
            Position is int index && PreviousOf(index) is int before && Plan.KindOf(before) == StepKind.Wait &&
            Plan.LimitOf(before) is { Over: false } limit && ElapsedOf(before) > limit.Seconds ? limit : null;

        /// <summary>단계의 제한 시간을 재기 시작한 뒤로 지난 시간(초). 기다리는 단계는 그 단계부터 잰다.</summary>
        public double ElapsedOf(int index) => _started ? SecondsSince(BaseOf(index)) : 0;

        /// <summary>사람이 판정한 결과를 적는다.</summary>
        /// <param name="result">맞음은 Pass, 다름은 Fail, 확인 못 함은 Unchecked.</param>
        public void Answer(StepResult result, string? note = null)
        {
            if (Prompt == RunPrompt.Answer) Give(new Reply(result, string.IsNullOrWhiteSpace(note) ? null : note!.Trim()));
        }

        /// <summary>적힌 일을 마쳤다.</summary>
        public void Finish()
        {
            if (Prompt == RunPrompt.Finish) Give(RunPrompt.Finish);
        }

        /// <summary>기다리던 것이 오지 않았다고 적는다.</summary>
        public void Miss()
        {
            if (Prompt == RunPrompt.Miss) Give(RunPrompt.Miss);
        }

        /// <summary>시험을 중지한다. 이미 보낸 명령은 되돌리지 않는다.</summary>
        public void Stop()
        {
            _stop = true;
            Wake();
        }

        /// <summary>시험하고 기록을 돌려준다. 한 번만 부를 수 있다. 시작하면 안 되면 아무것도 보내지 않고 예외를 던진다.</summary>
        public async Task<RunRecord> RunAsync()
        {
            if (Interlocked.Exchange(ref _invoked, 1) != 0) throw new InvalidOperationException("This scenario run has already been started.");
        if (WatchChanged != null)
        {
            _values.Watch = new();
            _values.Bound = (name,origin,before,after) =>
            {
                if (!SafeWatchName(name)) return;
                ValueChanged?.Invoke(Position,"var." + name,origin,before,after);
                PublishWatch();
            };
        }
            // A LinkDesk owns one message inbox subscription and a single IsAwaited callback.
            // Claim before any preparation or message side effects, including while awaiting connection setup.
            DeskOwnership ownership = DeskOwners.GetValue(_desk, _ => new DeskOwnership());
            if (Interlocked.CompareExchange(ref ownership.Busy, 1, 0) != 0)
                throw new InvalidOperationException("A scenario is already active on this connection desk.");
            try { InitializeSecsObservation(); return await RunOwnedAsync(); }
            finally { _secsObservation?.Complete(); Volatile.Write(ref ownership.Busy, 0); }
        }

        private async Task<RunRecord> RunOwnedAsync()
        {
            if (Refusal is string why) throw new InvalidOperationException(why);
            // Validate the canonical graph before preparation can open a connection.
            ScenarioWorkflow workflow = ScenarioWorkflowCompiler.Compile(Plan);
            if (Plan.Profile.FlowLocalOnly && (_items.Count != Plan.Links.Count || _items.Any(item =>
                item.Setup.Host != LinkSetup.ThisComputer || (item.Status.IsOpen && item.OpenedAddress != item.Setup.Address))))
                throw new InvalidOperationException("분기 / 반복 초안은 이 PC(127.0.0.1)의 연결로만, 연결한 주소가 바뀌지 않았을 때만 실행할 수 있습니다.");
            if (Plan.Visible.Any(index => Plan.Scenario.Steps[index].Skip) && !SkipLinksAreSafe())
                throw new InvalidOperationException("SKIP이 있는 시나리오는 시작하기 전에 모든 연결이 127.0.0.1에 연결되어 있어야 합니다.");
            string name = $"{Plan.Scenario.Id} {Plan.Scenario.Name}";
            _context = SynchronizationContext.Current;
            _desk.Note(Plan.Profile, $"{name} 시험을 시작했습니다.");
            _desk.Happened += Hear;
            _desk.IsAwaited = IsAwaited;
            try
            {
                await PrepareAsync();
                while (true)
                {
                    WorkflowResult = await workflow.RunAsync(new WorkflowStepExecutor(this));
                    if (_redirect is not int target || _stop) break;
                    _redirect = null;
                    _segmentStart = target;
                    workflow = ScenarioWorkflowCompiler.CompileFrom(Plan,target);
                }

                // If the engine itself failed before a Work step could report a terminal result,
                // never close a partial or ambiguous run as Pass.
                if (!WorkflowResult.IsSuccessful && !Record.Steps.Any(step => step.Result is StepResult.Fail or StepResult.Stopped))
                {
                    int? index = Plan.Visible.Where(i => Record.Of(i) is null).Select(i => (int?)i).FirstOrDefault()
                        ?? Plan.Visible.Select(i => (int?)i).LastOrDefault();
                    if (index is int stopped)
                    {
                        StepRecord prior = Record.Of(stopped) ?? new StepRecord(stopped, StepResult.Stopped, SecondsSince(_start));
                        Record.Add(prior with { Result = StepResult.Stopped, Mark = "중단", Why = $"시험을 끝까지 진행하지 못했습니다. {NotCounted}" });
                    }
                }
            }
            finally
            {
                _desk.Happened -= Hear;
                _desk.IsAwaited = null;
                _over.Cancel();
                foreach (LinkItem item in _items)
                    if (Plan.Scenario.Fresh && item.Status.State == ConnectionState.Waiting) _desk.Disconnect(item);
                (Position, Prompt, Todo) = (null, RunPrompt.None, null);
                Record.Close(_inbox.Where(arrival => !arrival.Taken).Select(arrival => arrival.Message.Summary).ToArray(), SignalsOn);
                if (SignalLink is LinkItem plc) _desk.KeepLeftOn(plc, SignalsOn);
                _desk.Note(Plan.Profile, $"{name} 시험이 끝났습니다. {StepText.Of(Record.Verdict)}.");
                Changed?.Invoke();
            }

            return Record;
        }

        // Framework internals use ConfigureAwait(false). Keep the Work actor and its protocol/UI
        // state on the SynchronizationContext captured by RunAsync, including after each node.
        private sealed class WorkflowStepExecutor : IScenarioWorkflowStepExecutor
        {
            private readonly ScenarioRun _run;

            public WorkflowStepExecutor(ScenarioRun run)
            {
                _run = run;
            }

            public ValueTask<StepResult> ExecuteAsync(int originalStepIndex, CancellationToken cancellationToken)
            {
                var completion = new TaskCompletionSource<StepResult>();
                async void ExecuteOnOwner()
                {
                    StepResult result;
                    try
                    {
                        // The domain actor owns stop semantics, including the terminal Stopped record.
                        if (cancellationToken.IsCancellationRequested) _run.Stop();
                        Outcome outcome = await _run.TryStepAsync(originalStepIndex);
                        if (_run._redirect == null)
                    {
                        _run.Keep(originalStepIndex, outcome);
                        _run.StepRecorded?.Invoke(_run.Record.Of(originalStepIndex)!);
                    }
                        if (outcome.WhenLate is not null) await _run.ListenOnAsync(originalStepIndex, outcome);
                        result = outcome.Result;
                    }
                    catch (Exception error)
                    {
                        Complete(() => completion.TrySetException(error));
                        return;
                    }
                    Complete(() => completion.TrySetResult(result));
                }

                // Completing the handoff outside the owner context allows the framework's context-free
                // continuation to advance without leaving a captured UI/actor context on its work.
                static void Complete(Action publish)
                {
                    SynchronizationContext? previous = SynchronizationContext.Current;
                    try { SynchronizationContext.SetSynchronizationContext(null); publish(); }
                    finally { SynchronizationContext.SetSynchronizationContext(previous); }
                }

                if (_run._context is not null && !ReferenceEquals(SynchronizationContext.Current, _run._context))
                    _run._context.Post(_ => ExecuteOnOwner(), null);
                else ExecuteOnOwner();
                return new ValueTask<StepResult>(completion.Task);
            }
        }

        private async Task PrepareAsync()
        {
            if (Plan.Scenario.Fresh)
            {
                foreach (LinkItem item in _items) _desk.Disconnect(item);
                foreach (LinkItem item in _items.Where(item => item.Setup.Role == LinkRole.Listen)) Open(item);
                // 한 번도 오지 않아야 하는 메시지는 첫 단계부터 들어야 한다. 셀 때에야 접속하면 앞에 온 것을 놓치고 OK로 본다.
                LinkItem[] hearing = Unwelcome().Select(ItemOf).Distinct().Where(item => item.Setup.Link.Kind == "mqtt").ToArray();
                foreach (LinkItem item in hearing) Open(item);
                // 접속하지 못하거나 사람이 중지하면 아래의 단계가 그 까닭을 적는다.
                long end = After(_time.GetTimestamp(), Hearing);
                while (hearing.Any(item => item.Status.State != ConnectionState.Connected && !CannotOpen(item)) && !_stop && _time.GetTimestamp() < end) await _time.Delay(TimeSpan.FromMilliseconds(20));
            }
            else if (SignalLink is { Setup: { Role: LinkRole.Listen }, Signals: not null } plc)
            {
                // 테스터가 PLC를 대신하면 앞 시험에서 켜 둔 신호가 남아 있을 수 있다. 다시 켜도 바뀌지 않으면 시험 대상이 알 수 없다.
                foreach (string signal in Plan.Visible.Where(index => Plan.KindOf(index) == StepKind.Send).Select(index => Plan.Scenario.Steps[index].Signal).OfType<string>().Distinct())
                {
                    bool initial = Plan.Profile.SignalsOn.Contains(signal);
                    if (plc.Signals[signal] != initial) await _desk.SetAsync(plc, signal, initial);
                }
            }

            foreach (LinkItem item in _items.Where(item => item.Status.State == ConnectionState.Connected)) _met.Add(item);
            _start = _time.GetTimestamp();
            _floor = (_start, null, "시험 시작");
            _started = true;
        }

        /// <summary>한 번도 오지 않아야 하는데 이 시나리오에 단계가 없는 JSON 메시지가 오는 모습.</summary>
        private IEnumerable<Step> Unwelcome() => Plan.Visible.Where(index => Plan.KindOf(index) == StepKind.Auto).SelectMany(index => Plan.Scenario.Steps[index].See?.Count ?? Array.Empty<(string Message, int Times)>())
            .Where(count => count.Times == 0 && Plan.Profile.Messages[count.Message].Kind == "json" && !Plan.ComingWith(count.Message).Any()).SelectMany(count => Plan.CountedAs(count.Message, 0));

        private bool SkipLinksAreSafe() => _items.Count == Plan.Links.Count &&
            _items.All(item => item.Setup.Host == LinkSetup.ThisComputer &&
                item.OpenedAddress == item.Setup.Address && item.Status.State == ConnectionState.Connected);

        private async Task<Outcome> TryStepAsync(int index)
        {
            Step step = Plan.Scenario.Steps[index];
            Position = index;
            _given = null;
            ShowTodo(index);
            Changed?.Invoke();
            try
            {
                if (_stop) throw Stopped();
                PublishWatch();
                if (BeforeStep != null)
                {
                    await BeforeStep(this,index);
                    if (_redirect != null) return new(StepResult.Stopped,_time.GetTimestamp());
                    if (_stop) throw Stopped();
                }

                if (step.Skip)
                {
                    if (!SkipLinksAreSafe()) throw new InvalidOperationException("127.0.0.1 연결이 끊겼거나 바뀌어 SKIP 단계를 지나갈 수 없습니다.");
                    // Preserve the normal informational row timing and inbox behavior; no action or prompt is admitted.
                    Outcome shown = await ShowAsync(index, step);
                    return shown with { Result = StepResult.Unchecked, Mark = "SKIP", Why = "정보 단계 SKIP. 통과가 아닙니다." };
                }
                return Plan.KindOf(index) switch
                {
                    StepKind.Auto when step.Off => await CheckOffAsync(index, step),
                    StepKind.Auto when step.See is Sight see => await SeeAsync(index, step, see),
                    StepKind.Auto when step.Message is not null => await HearMessageAsync(index, step),
                    StepKind.Auto when step.PlcItem is not null => await HearFieldAsync(index, step),
                    StepKind.Auto => await HearSignalAsync(index, step),
                    StepKind.Manual => await AskAsync(index, step),
                    StepKind.Wait => await PassTimeAsync(index),
                    StepKind.None => await ShowAsync(index, step),
                    _ => await PerformAsync(index, step),
                };
            }
            catch (Halt halt)
            {
                return new(StepResult.Stopped, _time.GetTimestamp()) { Mark = halt.Mark, Why = halt.Message };
            }
            catch (Exception error)
            {
                return new(StepResult.Stopped, _time.GetTimestamp()) { Mark = "중단", Why = $"테스터가 이 단계를 처리하지 못해 시험을 중단했습니다. {NotCounted} {error.Message}" };
            }
            finally
            {
                Prompt = RunPrompt.None;
            }
        }

        /// <summary>이미 NG로 적은 단계를 조금 더 듣는다. 늦게 오면 판정은 그대로 두고 온 때를 적는다.</summary>
        private async Task ListenOnAsync(int index, Outcome missed)
        {
            Outcome? late = null;
            IsListeningOn = true;
            Changed?.Invoke();
            try
            {
                await UntilAsync(() => (late = missed.WhenLate!()) is not null, After(missed.Stamp, Overtime));
            }
            catch (Exception)
            {
                // 사람이 중지했거나 더 들을 수 없다. NG는 앞에서 정해졌으므로 그대로 끝낸다.
            }

            IsListeningOn = false;
            if (late is not null) Keep(index, late);
        }

        /// <summary>단계의 결과를 적고, 바로 앞의 기다린 시간을 채운다.</summary>
        private void Keep(int index, Outcome outcome)
        {
            _stamps[index] = outcome.Stamp;
            StepLimit? limit = Plan.LimitOf(index);
            bool measured = limit is not null && Plan.KindOf(index) == StepKind.Auto;
            Record.Add(new StepRecord(index, outcome.Result, Seconds(_start, outcome.Stamp))
            {
                Used = !measured ? null : outcome.Missed ? limit!.Seconds : Seconds(outcome.From ?? BaseOf(index), outcome.Stamp),
                Mark = outcome.Mark, Why = outcome.Why, Note = outcome.Note, Missed = outcome.Missed, Late = outcome.Late, Checks = outcome.Checks, Content = outcome.Content,
            });

            if (PreviousOf(index) is int before && Plan.KindOf(before) == StepKind.Wait && Record.Of(before) is StepRecord wait)
            {
                double used = Seconds(_stamps[before], outcome.Stamp);
                StepLimit? most = Plan.LimitOf(before);
                // 예시부터 제한 시간을 넘긴 단계는 일부러 넘기는 시나리오다.
                bool slow = most is not null && used > most.Seconds && !most.Over;
                Record.Add(wait with
                {
                    Used = used, Slow = slow, Mark = slow ? $"{most!.Seconds:0.###}초 넘김" : null,
                    Why = slow ? $"제한 시간 {most!.Seconds:0.###}초를 넘겼습니다. 사람이 답한 때까지 잰 시간이라 판정에는 넣지 않습니다." : null,
                });
            }

            Changed?.Invoke();
        }

        private void Hear(LinkHappening happening)
        {
            switch (happening)
            {
                case StatusHappened { Now: { State: ConnectionState.Connected } } came:
                    if (came.Before.State != ConnectionState.Connected) _connected[came.Item] = came.Stamp;
                    _met.Add(came.Item);
                    break;
                case StatusHappened { Before: { State: ConnectionState.Connected } } left:
                    _lost[left.Item] = left.Stamp;
                    SecsConnectionLeft(left.Item);
                    break;
                case MessageCame came:
                    _inbox.Add(new(came.Item, came.Stamp, came.Message) { SecsUsable=RegisterSecsArrival(came.Item,came.Message) });
                    break;
                case LevelsCame { Before: not null } came:
                    foreach ((string signal, bool on) in came.Now)
                    {
                        if (came.Before[signal] == on) continue;
                        _edges.Add(new(signal, on, came.Stamp));
                        _changes[signal] = came.Stamp;
                    }

                    break;
                case LevelsCame came:
                    // 처음 읽은 값은 바뀐 것으로 세지 않는다.
                    foreach (string signal in came.Now.Keys) _changes[signal] = came.Stamp;
                    break;
                case PlcFieldCame field:
                    HearField(field);
                    break;
                case SignalsWereRead read:
                    foreach (string signal in read.Signals) _reads.TryAdd(signal, read.Stamp);
                    break;
            }

        PublishWatch();
            Wake();
        }

        private void ShowTodo(int index)
        {
            string? own = Plan.Scenario.Steps[index].Do?.For(Plan.Mode);
            // 흐름만 표시하는 단계에 적은 일은 다음 단계에서 시험 대상이 움직일 때까지 남겨 둔다.
            string? left = PreviousOf(index) is int before && PassesOn(before) ? Todo : null;
            Todo = left is null || own is null ? own ?? left : $"{left}\n{own}";
        }

        /// <summary>이 단계에 적은 일을 하면 바로 다음 단계가 자동으로 확인되는지 본다. 그러면 마쳤는지 따로 묻지 않는다.</summary>
        private bool PassesOn(int index) =>
            Plan.KindOf(index) is StepKind.None or StepKind.Self && (NextOf(index) is int next && (Plan.KindOf(next) == StepKind.Auto || (Plan.KindOf(next) is StepKind.None or StepKind.Self && PassesOn(next))));

    private int? PreviousOf(int index) => index == _segmentStart ? null : Plan.Visible.Cast<int?>().LastOrDefault(other => other < index);

        private int? NextOf(int index) => Plan.Visible.Cast<int?>().FirstOrDefault(other => other > index);

        /// <summary>제한 시간을 사람이 답한 때부터 재는 단계인지 본다. 사람이 없으면 그때를 알 수 없다.</summary>
        private bool IsTimedFromPerson(int index)
        {
            int? from = Plan.Scenario.Steps[index].Since is double since ? (int)since : PreviousOf(index);
            while (from is int passed && Plan.KindOf(passed) is StepKind.Wait or StepKind.None) from = PreviousOf(passed);
            return from is int start && Plan.KindOf(start) == StepKind.Manual;
        }

        /// <summary>제한 시간을 재기 시작하는 때. 프로필의 since나 바로 앞 단계이고, 처음이면 시험을 시작한 때다.</summary>
        private long BaseOf(int index) =>
            Plan.KindOf(index) == StepKind.Wait && _stamps.TryGetValue(index, out long own) ? own
            : Plan.Scenario.Steps[index].Since is double since && _stamps.TryGetValue((int)since, out long from) ? from
            : PreviousOf(index) is int before && _stamps.TryGetValue(before, out long last) ? last : _start;

        private long? DeadlineOf(int index, long? from = null) => Plan.LimitOf(index) is StepLimit limit ? After(from ?? BaseOf(index), Bcl.Seconds(limit.Seconds)) : null;

        private long After(long stamp, TimeSpan time) => stamp + (long)(time.TotalSeconds * _time.TimestampFrequency);

        private double Seconds(long from, long to) => Math.Max(0, _time.GetElapsedTime(from, to).TotalSeconds);

        private double SecondsSince(long stamp) => Seconds(stamp, _time.GetTimestamp());

        private void Ask(RunPrompt prompt)
        {
            if (Prompt == prompt) return;
            Prompt = prompt;
            Changed?.Invoke();
        }

        private void Give(object given)
        {
            _given = given;
            Wake();
        }

        /// <summary>기다리던 조건을 다시 보게 한다. 알린 쪽의 일이 끝난 뒤에 보도록 같은 스레드의 다음 차례로 미룬다.</summary>
        private void Wake()
        {
            if (_context is null) _wake.TrySetResult(true);
            else _context.Post(static run => ((ScenarioRun)run!)._wake.TrySetResult(true), this);
        }

        /// <summary>일이 일어날 때마다 다시 보면서 조건이 맞기를 기다린다. 때를 넘기면 false. 사람이 중지하면 <see cref="Halt"/>를 던진다.</summary>
        private async Task<bool> UntilAsync(Func<bool> met, long? deadline = null)
        {
            if (deadline is null && Alone is TimeSpan most)
            {
                if (await UntilAsync(met, After(_time.GetTimestamp(), most))) return true;
                throw new Halt("오래 기다림", $"제한 시간이 없는 단계라 {most.TotalSeconds:0.###}초를 기다리고 시험을 중단했습니다. {NotCounted}");
            }

            while (true)
            {
                if (_stop) throw Stopped();
                if (met()) return true;
                long now = _time.GetTimestamp();
                if (now >= deadline) return false;
                if (_wake.Task.IsCompleted) _wake = new();
                if (deadline is not long end)
                {
                    await _wake.Task;
                    continue;
                }

                using var enough = new CancellationTokenSource();
                await Task.WhenAny(_wake.Task, _time.Delay(_time.GetElapsedTime(now, end) + TimeSpan.FromMilliseconds(1), enough.Token));
                enough.Cancel();
            }
        }

        private Task<bool> UntilAsync(Func<bool> met, long? deadline, TimeSpan grace) => UntilAsync(met, deadline is long end ? After(end, grace) : null);

        private LinkItem? SignalLink => _items.FirstOrDefault(item => item.Setup.Link.Signals);

        private LinkItem ItemOf(string id) => _items.First(item => item.Setup.Link.Id == id);

        private LinkItem ItemOf(Step step) => ItemOf(ScenarioPlan.LinksOf(Plan.Profile, Plan.Mode, step)[0].Id);

        private bool IsLost(LinkItem item) => _met.Contains(item) && item.Status.State != ConnectionState.Connected;

        private static bool CannotOpen(LinkItem item) => !item.Status.IsOpen;

        /// <summary>이 시험에서 아직 열지 않은 연결이면 연다. 끊긴 연결을 저절로 다시 열지는 않는다.</summary>
        private void Open(LinkItem item)
        {
            if (!item.Status.IsOpen && !_met.Contains(item) && _opened.Add(item)) _desk.Connect(item);
        }

        /// <summary>연결될 때까지 기다린다. 연결하지 못하거나 끊겼으면 시험을 중단한다.</summary>
        private async Task ReachAsync(LinkItem item)
        {
            Open(item);
            await UntilAsync(() => item.Status.State == ConnectionState.Connected || IsLost(item) || CannotOpen(item), Alone is TimeSpan most ? After(_time.GetTimestamp(), most) : null);
            if (item.Status.State != ConnectionState.Connected) throw Broken(item);
        }

        private static Halt Stopped() => new("중지함", $"사람이 시험을 중지했습니다. {NotCounted}");

        private Halt Broken(LinkItem item) => IsLost(item)
            ? new("연결 끊김", $"{item.Setup.Link.Name} 연결이 끊겨 시험을 중단했습니다. {NotCounted}")
            : new("접속 못 함", $"{item.Setup.Link.Name}에 연결되지 않아 시험을 중단했습니다. {NotCounted}{WhyNot(item)}");

        private string WhyNot(LinkItem item) =>
            (item.Status.Reason ?? _desk.ProblemsOf(item).FirstOrDefault()?.Text) is string reason ? $" {reason}" : string.Empty;

        /// <summary>시험을 더 이어 갈 수 없다. 시험 대상의 잘못이 아니다.</summary>
        private sealed class Halt : Exception
        {
            public Halt(string mark, string why)
                : base(why)
            {
                Mark = mark;
            }

            public string Mark { get; }
        }

        private sealed record Reply(StepResult Result, string? Note);

        private sealed class Arrival
        {
            public Arrival(LinkItem item, long stamp, LinkMessage message)
            {
                Item = item;
                Stamp = stamp;
                Message = message;
            }

            public LinkItem Item { get; }
            public long Stamp { get; }
            public LinkMessage Message { get; }
            public bool SecsUsable { get; init; }=true;
            public bool Taken { get; set; }
        }

        private sealed class Edge
        {
            public Edge(string signal, bool on, long stamp)
            {
                Signal = signal;
                On = on;
                Stamp = stamp;
            }

            public string Signal { get; }
            public bool On { get; }
            public long Stamp { get; }
            public bool Taken { get; set; }
        }

        /// <summary>단계 하나를 마친 결과와 그때의 시각.</summary>
        private sealed record Outcome(StepResult Result, long Stamp)
        {
            /// <summary>기다리던 것이 오지 않았다. 걸린 시간을 제한 시간으로 적는다.</summary>
            public bool Missed { get; init; }

            /// <summary>제한 시간을 넘긴 뒤에 왔다. 걸린 시간을 온 때까지로 적는다.</summary>
            public bool Late { get; init; }

            /// <summary>제한 시간이 지나 NG가 된 뒤, 기다리던 것이 왔으면 그 결과를 돌려준다. 더 기다릴 사유가 없으면 null.</summary>
            public Func<Outcome?>? WhenLate { get; init; }

            /// <summary>제한 시간을 다른 때부터 쟀으면 그때.</summary>
            public long? From { get; init; }

            public string? Mark { get; init; }
            public string? Why { get; init; }
            public string? Note { get; init; }
            public IReadOnlyList<ValueCheck> Checks { get; init; } = Array.Empty<ValueCheck>();
            public MessageContent? Content { get; init; }
        }
    }
}
