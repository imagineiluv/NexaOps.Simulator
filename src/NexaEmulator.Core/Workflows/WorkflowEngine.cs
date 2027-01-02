using NexaOps.Common.Labels;
using NexaOps.Common.Tcp;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaFramework.Workflow.Compilation;
using NexaFramework.Workflow.Runtime;
using NexaLogic.Plc.Simulator;
using NexaOps.Common;

namespace NexaEmulator.Workflows
{
    /// <summary>폴더의 워크플로우 파일 하나와 그 실행 상태.</summary>
    public sealed class WorkflowEntry
    {
        private readonly object _runGate = new object();
        private readonly CancellationTokenSource _removed = new CancellationTokenSource();

        // 돌고 있는 실행과, 그 뒤에 이어서 할 트리거의 이유(없으면 null). 트리거 태그의 변수 값(TriggerTarget.Lane)마다 하나씩이다.
        private readonly Dictionary<string, string?> _lanes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _paused;

        internal WorkflowEntry(string filePath, WorkflowModel? model, CompiledWorkflow? compiled, IReadOnlyList<string> errors, IReadOnlyList<string> warnings,
            IReadOnlyList<TriggerTarget>? targets = null)
        {
            FilePath = filePath;
            Model = model;
            Compiled = compiled;
            Errors = errors;
            Warnings = warnings;
            Targets = targets ?? Array.Empty<TriggerTarget>();
        }

        public string FilePath { get; }

        /// <summary>파일을 읽지 못했으면 null.</summary>
        public WorkflowModel? Model { get; }

        /// <summary>컴파일에 실패했으면 null(실행하지 않는다).</summary>
        public CompiledWorkflow? Compiled { get; }

        public IReadOnlyList<string> Errors { get; }

        /// <summary>장치에 없는 태그·항목 등. 실행은 막지 않는다.</summary>
        public IReadOnlyList<string> Warnings { get; }

        /// <summary>쓰기 트리거가 지켜보는 대상들. 쓰기 트리거가 아니면 빈 목록.</summary>
        internal IReadOnlyList<TriggerTarget> Targets { get; }

        public string Id => Model?.Id ?? Path.GetFileNameWithoutExtension(FilePath);

        public string Name => Model?.Name ?? Path.GetFileName(FilePath);

        public TriggerSpec Trigger => Model?.Trigger ?? new TriggerSpec();

        public bool IsRunnable => Compiled != null;

        public bool IsRunning
        {
            get { lock (_runGate) return _lanes.Count > 0; }
        }

        /// <summary>실행 중에 와서, 앞 실행이 끝나면 이어서 실행할 트리거가 있는지.</summary>
        public bool HasPendingRun
        {
            get { lock (_runGate) return _lanes.Values.Any(r => r != null); }
        }

        /// <summary>워크플로우를 지웠다. 돌고 있던 실행은 취소되고, 다시 실행하지 않는다.</summary>
        public bool IsRemoved => _removed.IsCancellationRequested;

        internal CancellationToken RemovedToken => _removed.Token;

        /// <summary>정지했다: 자동 실행(시작·쓰기·간격 트리거)을 하지 않는다. 화면에서 하는 실행은 된다.</summary>
        public bool IsPaused
        {
            get => _paused;
            internal set => _paused = value;
        }

        internal void MarkRemoved()
        {
            ClearPending();
            _removed.Cancel();
        }

        internal Timer? IntervalTimer { get; set; }

        /// <summary>실행을 시작한다. 같은 <paramref name="lane"/>이 이미 돌고 있으면 <paramref name="queue"/>에 따라 기억해 두거나 건너뛴다.</summary>
        internal RunAdmission Admit(string lane, string reason, bool queue)
        {
            lock (_runGate)
            {
                if (!_lanes.TryGetValue(lane, out var pending))
                {
                    _lanes[lane] = null;
                    return RunAdmission.Started;
                }

                if (!queue) return RunAdmission.Skipped;
                if (pending != null) return RunAdmission.Merged;
                _lanes[lane] = reason;
                return RunAdmission.Queued;
            }
        }

        /// <summary>
        /// 실행 하나가 끝났다. 기억해 둔 트리거가 있으면 실행 중 상태를 그대로 두고 그 이유를 돌려준다(이어서 실행한다).
        /// 없으면 실행 중 상태를 풀고 null을 돌려준다.
        /// </summary>
        internal string? EndRunOrTakePending(string lane)
        {
            lock (_runGate)
            {
                _lanes.TryGetValue(lane, out var next);
                if (next is null) _lanes.Remove(lane);
                else _lanes[lane] = null;
                return next;
            }
        }

        /// <summary>기억해 둔 트리거를 버린다(엔진이 멈추거나 워크플로우를 다시 읽을 때).</summary>
        internal void ClearPending()
        {
            lock (_runGate)
                foreach (var lane in _lanes.Keys.ToList()) _lanes[lane] = null;
        }

        public override string ToString() => Name;
    }

    internal enum RunAdmission
    {
        Started,
        Skipped,
        Queued,
        Merged,
    }

    /// <summary>실행 하나의 결과.</summary>
    public sealed class RunSummary
    {
        public RunSummary(int runId, WorkflowRunStatus status, string? fault)
        {
            RunId = runId;
            Status = status;
            Fault = fault;
        }

        public int RunId { get; }

        public WorkflowRunStatus Status { get; }

        public string? Fault { get; }
    }

    /// <summary>
    /// 장치 하나의 워크플로우를 읽고, 트리거(시작·클라이언트 쓰기·간격)에 따라 실행한다.
    /// NexaFramework.Workflow는 그래프를 한 번 실행하고 끝나므로, 이 엔진이 상주하며 트리거마다 실행 하나를 시작한다.
    /// 같은 워크플로우는 동시에 하나만 돈다. 쓰기 트리거 태그에 변수가 있으면(PORT_MOVE_REQUEST_{$port}_BLOCK) 그 값마다 하나씩이다. 실행 중에 온 트리거는 기본으로 기록만 남기고 건너뛴다.
    /// 트리거에 "실행 중이면 끝난 뒤 이어서 실행"(whileRunning: queue)을 켜면 기억했다가 앞 실행이 끝난 뒤 한 번 더 실행한다.
    /// 그동안 여러 번 와도 한 번으로 합친다. 서로 다른 워크플로우는 동시에 돈다.
    /// </summary>
    public sealed partial class WorkflowEngine : IDisposable
    {
        private static int _lastRunId;
        private readonly object _gate = new object();
        private List<WorkflowEntry> _entries = new List<WorkflowEntry>();

        // 돌고 있는 실행들(항목과 멈추는 것). 다시 읽은 뒤에도 앞 판으로 돌고 있는 실행을 지우거나 정지할 때 찾는다.
        private readonly List<RunSlot> _active = new List<RunSlot>();

        // 정지한 워크플로우 파일(전체 경로). 다시 읽어도 남는다.
        private readonly HashSet<string> _paused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource _stopping = new CancellationTokenSource();
        private bool _started;

        // 돌고 있는 실행 수와, 0이 되면 알릴 곳(StopAsync가 기다린다). 둘 다 _gate 안에서 만진다.
        private int _runCount;
        private TaskCompletionSource<bool>? _idle;

        internal WorkflowDebugSession? DebugSession { get; set; }

        public WorkflowEngine(PlcDevice device, string folder)
        {
            Plc = device ?? throw new ArgumentNullException(nameof(device)); DeviceName = device.Name;
            Folder = folder ?? throw new ArgumentNullException(nameof(folder));
        }

        internal WorkflowEngine(string deviceName, string folder, TcpEventHost tcp, System.Text.Encoding encoding, LabelStationEngine? label=null, string? labelRole=null)
        { DeviceName = deviceName; Folder = folder; Tcp = tcp; TcpEncoding = encoding; Label=label; LabelRole=labelRole; }

        public PlcDevice? Plc { get; }
        public PlcDevice Device => Plc ?? throw new InvalidOperationException("TCP device has no PLC memory.");
        public string DeviceName { get; }
        public TagCatalog Catalog => Plc?.Catalog ?? TagCatalog.Empty;
        public TcpEventHost? Tcp { get; }
        internal LabelStationEngine? Label {get;}
        internal string? LabelRole {get;}
        private System.Text.Encoding? TcpEncoding { get; }
        public event Action<TcpWorkflowTrace>? TcpTrace;
        private void Trace(TcpWorkflowTrace trace)
        {
            foreach (var observer in TcpTrace?.GetInvocationList() ?? Array.Empty<Delegate>())
                try { ((Action<TcpWorkflowTrace>)observer)(trace); }
                catch (Exception error) { AppLog.HandlerFailed("TCP trace observer", error); }
        }

        internal async Task DispatchTcpAsync(TcpEvent message, CancellationToken token)
        {
            var kind = message.Kind == TcpEventKind.Received ? TriggerKind.TcpReceived :
                message.Kind == TcpEventKind.Connected ? TriggerKind.TcpConnected : TriggerKind.TcpDisconnected;
            WorkflowEntry[] entries;
            lock (_gate) entries = _entries.Where(e => e.Trigger.Kind == kind).ToArray();
            bool ran = false;
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                RunSlot slot;
                lock (_gate)
                {
                    if (!_started || entry.IsPaused || entry.IsRemoved || !_entries.Contains(entry) || entry.Compiled == null) continue;
                    if (entry.Admit(message.SessionId, "TCP " + kind, false) != RunAdmission.Started)
                        throw new InvalidOperationException("Concurrent dispatch on the same TCP session lane.");
                    slot = Register(entry, null, message, token);
                }
                ran = true;
                await RunAdmittedAsync("TCP " + kind, slot).ConfigureAwait(false);
            }
            if (!ran) Trace(new TcpWorkflowTrace(message.ObservedAt, DeviceName, message.SessionId, null, message.Kind.ToString(), message.Text, message.WireBytes, message.Error));
        }

        public string Folder { get; }

        public IReadOnlyList<WorkflowEntry> Workflows
        {
            get { lock (_gate) return _entries.ToList(); }
        }

        /// <summary>진행 기록. 실행 스레드에서 불린다. 처리기 예외는 무시된다.</summary>
        public event EventHandler<RunEvent>? Progress;

        /// <summary>워크플로우 목록을 다시 읽었다.</summary>
        public event EventHandler? WorkflowsChanged;

        /// <summary>폴더의 *.workflow를 다시 읽고 컴파일한다. 시작한 상태면 트리거도 다시 건다.</summary>
        public void Reload()
        {
            // 읽기 전에 적어 둔다. 읽는 사이에 바뀐 파일은 다음 검사에서 다르게 보여 다시 읽힌다.
            var stamps = Stamp(Folder);
            var entries = LoadFolder(Folder, Catalog, Tcp != null, LabelRole);

            lock (_gate)
            {
                StopTimers(_entries);
                foreach (var old in _entries) old.ClearPending();
                foreach (var entry in entries) entry.IsPaused = _paused.Contains(FullPath(entry.FilePath));
                _entries = entries;
                _stamps = stamps;
                if (_started)
                {
                    InitializeConditionStates(entries);
                    StartTimers(entries);
                }
            }

            WorkflowsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// 워크플로우 파일을 지운다. 지운 뒤에 그 워크플로우의 트리거를 풀고, 돌고 있는 실행(저장 전 판으로 돌고 있는 것 포함)을
        /// 취소하고, 이어서 실행하려고 기억해 둔 트리거도 버린 다음 목록을 다시 읽는다.
        /// 파일 지우기는 <paramref name="deleteFile"/>에 맡긴다(화면은 휴지통으로 옮긴다). 없으면 영구히 지운다.
        /// 파일을 지우지 못하면 예외가 그대로 나가고 아무것도 바뀌지 않는다.
        /// </summary>
        public void Delete(string filePath, Action<string>? deleteFile = null)
        {
            if (filePath is null) throw new ArgumentNullException(nameof(filePath));
            var full = Path.GetFullPath(filePath);
            (deleteFile ?? File.Delete)(full);

            List<WorkflowEntry> removed;
            lock (_gate)
            {
                removed = Matching(full).ToList();
                StopTimers(removed);
                _paused.Remove(full);
            }

            foreach (var entry in removed) entry.MarkRemoved();
            Reload();
        }

        /// <summary>
        /// 워크플로우를 정지한다. 돌고 있는 실행(저장 전 판으로 도는 것 포함)을 취소하고, 이어서 실행하려고 기억한 트리거를 버리고,
        /// 자동 실행(시작·쓰기·간격 트리거)을 멈춘다. 화면에서 하는 실행은 된다. <see cref="Resume"/>으로 다시 켠다.
        /// 정지한 것은 목록을 다시 읽어도 남고, 엔진을 새로 만들면(설정을 다시 읽으면) 풀린다.
        /// </summary>
        public void Pause(string filePath)
        {
            if (filePath is null) throw new ArgumentNullException(nameof(filePath));
            var full = FullPath(filePath);
            List<WorkflowEntry> entries;
            List<CancellationTokenSource> runs;
            lock (_gate)
            {
                _paused.Add(full);
                entries = _entries.Where(e => SamePath(e.FilePath, full)).ToList();
                foreach (var entry in entries) entry.IsPaused = true;
                foreach (var entry in Matching(full)) entry.ClearPending();
                runs = _active.Where(s => SamePath(s.Entry.FilePath, full)).Select(s => s.Cancel).ToList();
            }

            // 취소는 잠금 밖에서 한다(취소에 걸린 콜백이 바로 돌 수 있다). 그 사이 끝난 실행은 이미 정리됐을 수 있다.
            foreach (var run in runs) TryCancel(run);
            foreach (var entry in entries)
                Notice(entry, "정지", "자동 실행을 멈춤" + (runs.Count > 0 ? "(실행 중이던 것은 취소함)" : string.Empty) + ". 재개하면 다시 켜짐.");
        }

        /// <summary>정지한 워크플로우의 자동 실행을 다시 켠다. 정지한 동안 들어온 트리거는 실행하지 않는다.</summary>
        public void Resume(string filePath)
        {
            if (filePath is null) throw new ArgumentNullException(nameof(filePath));
            var full = FullPath(filePath);
            List<WorkflowEntry> entries;
            lock (_gate)
            {
                if (!_paused.Remove(full)) return;
                entries = _entries.Where(e => SamePath(e.FilePath, full)).ToList();
                foreach (var entry in entries) entry.IsPaused = false;
                if (_started) InitializeConditionStates(entries);
            }

            foreach (var entry in entries) Notice(entry, "재개", "자동 실행을 다시 켬.");
        }

        /// <summary>트리거를 건다. 시작 트리거 워크플로우는 바로 실행한다.</summary>
        public void Start()
        {
            List<WorkflowEntry> startup;
            lock (_gate)
            {
                if (_started) return;
                _started = true;
                if (_stopping.IsCancellationRequested)
                {
                    // 앞 판의 실행이 모두 끝났으면 버리는 것을 정리한다. 남아 있으면 그 실행이 아직 쓰고 있을 수 있어 둔다.
                    if (_runCount == 0) _stopping.Dispose();
                    _stopping = new CancellationTokenSource();
                }

                if (Plc != null) Plc.BlockWritten += OnBlockWritten;
                InitializeConditionStates(_entries);
                StartTimers(_entries);
                startup = _entries.Where(e => e.Trigger.Kind == TriggerKind.Startup && !e.IsPaused).ToList();
            }

            StartWatching();
            foreach (var entry in startup) Dispatch(entry, "시작 트리거");
        }

        /// <summary>트리거를 풀고 돌고 있는 실행을 취소한다. 취소된 실행이 끝나기를 기다리지는 않는다(<see cref="StopAsync"/>).</summary>
        public void Stop()
        {
            CancellationTokenSource stopping;
            lock (_gate)
            {
                if (!_started) return;
                _started = false;
                if (Plc != null) Plc.BlockWritten -= OnBlockWritten;
                StopTimers(_entries);
                foreach (var entry in _entries) entry.ClearPending();
                stopping = _stopping;
            }

            // 취소는 잠금 밖에서 한다(취소에 걸린 콜백이 바로 돌 수 있다).
            stopping.Cancel();
            StopWatching();
        }

        /// <summary>
        /// 트리거를 풀고 돌고 있는 실행을 취소한 뒤, 실행이 모두 끝나기를 <paramref name="timeout"/>까지 기다린다.
        /// 장치를 닫기 전에 불러, 돌던 노드가 닫힌 장치를 만지다 실패로 남지 않게 한다. 시간 안에 끝났으면 true.
        /// </summary>
        public async Task<bool> StopAsync(TimeSpan timeout)
        {
            Stop();
            Task idle;
            lock (_gate)
            {
                if (_runCount == 0) return true;
                _idle ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                idle = _idle.Task;
            }

            return await Task.WhenAny(idle, Task.Delay(timeout)).ConfigureAwait(false) == idle;
        }

        /// <summary>돌고 있는 실행 수.</summary>
        public int RunningCount
        {
            get { lock (_gate) return _runCount; }
        }

        /// <summary>
        /// 워크플로우를 한 번 실행한다. 컴파일에 실패했거나 이미 돌고 있으면 null을 돌려준다.
        /// 이미 돌고 있을 때 트리거가 "실행 중이면 이어서 실행"이면 기억해 두고, 앞 실행이 끝난 뒤 따로 실행한다.
        /// 그 결과는 진행 기록에만 남는다.
        /// 쓰기 트리거 태그에 변수가 있으면 쓰인 블록이 없으므로 맞는 첫 블록의 값으로 돌고, 그 값을 이유에 적는다.
        /// </summary>
        public Task<RunSummary?> RunAsync(WorkflowEntry entry, string reason)
        {
            if (entry is null) throw new ArgumentNullException(nameof(entry));
            var target = entry.Targets.FirstOrDefault();
            return RunAsync(entry, target is null || target.Lane.Length == 0 ? reason : reason + "(맞는 첫 블록: " + target.Lane + ")", target, automatic: false);
        }

        /// <param name="automatic">
        /// 자동 트리거(시작·쓰기·간격)로 왔다. 엔진이 멈췄거나, 정지했거나, 다시 읽어 바뀐 판이면 조용히 건너뛴다.
        /// 이 확인과 실행 등록은 한 잠금 안에서 한다: 그 사이에 정지·멈춤이 끼면 등록 전인 실행을 취소하지 못하고 놓친다.
        /// </param>
        private async Task<RunSummary?> RunAsync(WorkflowEntry entry, string reason, TriggerTarget? target, bool automatic)
        {
            if (entry.IsRemoved) return null;
            if (entry.Compiled is null)
            {
                Notice(entry, "건너뜀", reason + ": 컴파일 오류가 있어 실행하지 않음. " + string.Join(" / ", entry.Errors));
                return null;
            }

            var lane = target?.Lane ?? string.Empty;
            RunAdmission admission;
            RunSlot? slot = null;
            lock (_gate)
            {
                if (automatic && (!_started || entry.IsPaused || entry.IsRemoved || !_entries.Contains(entry))) return null;
                admission = entry.Admit(lane, reason, entry.Trigger.QueuesWhileRunning);
                if (admission == RunAdmission.Started) slot = Register(entry, target);
            }

            switch (admission)
            {
                case RunAdmission.Started:
                    return await RunAdmittedAsync(reason, slot!).ConfigureAwait(false);
                case RunAdmission.Queued:
                    Notice(entry, "예약", reason + ": 앞 실행이 끝나면 이어서 실행.", lane);
                    return null;
                case RunAdmission.Merged:
                    Notice(entry, "예약", reason + ": 이어서 실행할 트리거가 이미 있어 하나로 합침.", lane);
                    return null;
                default:
                    Notice(entry, "건너뜀", reason + ": 앞 실행이 아직 끝나지 않음.", lane);
                    return null;
            }
        }

        /// <summary>돌고 있는 실행으로 올린다(정지·멈춤이 취소할 수 있게). 잠금 안에서 부른다.</summary>
        private RunSlot Register(WorkflowEntry entry, TriggerTarget? target, TcpEvent? message = null, CancellationToken eventToken = default)
        {
            var slot = new RunSlot(entry, target, new CancellationTokenSource(), _stopping.Token, message, eventToken);
            _active.Add(slot);
            _runCount++;
            return slot;
        }

        /// <summary>실행 중 상태를 잡고 등록한 뒤에 부른다. 끝나면 기억해 둔 트리거를 이어서 실행하거나, 실행 중 상태를 푼다.</summary>
        private async Task<RunSummary> RunAdmittedAsync(string reason, RunSlot slot)
        {
            var entry = slot.Entry;
            try
            {
                return await RunOnceAsync(reason, slot).ConfigureAwait(false);
            }
            finally
            {
                // 기억한 트리거를 꺼내 다음 실행을 등록하는 것도 한 잠금 안에서 한다. 정지는 같은 잠금 안에서 기억한 것을 버리므로 둘이 엇갈리지 않는다.
                string? next;
                RunSlot? nextSlot = null;
                lock (_gate)
                {
                    next = entry.EndRunOrTakePending(slot.Lane);

                    // 지운 워크플로우는 이어서 실행하지 않는다. 기억한 트리거는 지울 때 버렸으니 다시 부르면 실행 중 상태가 풀린다.
                    if (next != null && entry.IsRemoved) next = entry.EndRunOrTakePending(slot.Lane);
                    if (next != null) nextSlot = Register(entry, slot.Target);
                }

                if (next != null) _ = Task.Run(() => RunAdmittedAsync(next + " (앞 실행 중에 와서 이어서 실행)", nextSlot!));
            }
        }

        private async Task<RunSummary> RunOnceAsync(string reason, RunSlot slot)
        {
            var entry = slot.Entry;
            using var cancel = slot.Cancel;
            var stopping = slot.Stopping;
            try
            {
                var runId = Interlocked.Increment(ref _lastRunId);
                var variables = RunVariables.Create();
                if (slot.Target != null)
                    foreach (var pair in slot.Target.Variables) variables[pair.Key] = pair.Value;
                using var writes = Plc == null ? null : new ClientWriteJournal(Plc);
                if (WaitsForWrites()) writes?.Start(); // 앞 노드가 도는 동안 온 쓰기도 놓치지 않게 처음부터 받는다
                if (slot.Message is TcpEvent message)
                {
                    variables["tcpDevice"] = message.DeviceId; variables["tcpSession"] = message.SessionId;
                    variables["tcpSequence"] = message.Sequence.ToString(CultureInfo.InvariantCulture);
                    if (message.Text != null) variables["tcpText"] = message.Text;
                    variables["tcpHex"] = Hex(message.Payload); variables["tcpWireHex"] = Hex(message.WireBytes);
                    Trace(new TcpWorkflowTrace(message.ObservedAt, DeviceName, message.SessionId, runId, message.Kind.ToString(), message.Text, message.WireBytes, message.Error));
                }
                var run = new RunContext(runId, entry.Id, entry.Name, Plc, Emit, variables, call: CallAsync, lane: slot.Lane,
                    steps: new RunSteps(MaxRunSteps), writes: writes, deviceName: DeviceName, tcpEvent: slot.Message, tcpHost: Tcp, tcpEncoding: TcpEncoding, tcpTrace: Trace, label:Label, labelRole:LabelRole) { DebugSession=DebugSession };
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, entry.RemovedToken, cancel.Token, DebugSession?.Token ?? CancellationToken.None, slot.EventToken);
                var token = linked.Token;
                try
                {
                    run.Emit(RunEventKind.RunStarted, null, null, reason);
                    var runner = new WorkflowRunner(new EmulatorScopeFactory(run));
                    var result = await RunSegmentsAsync(run, runner, entry.Compiled!, token).ConfigureAwait(false);
                    var fault = result.Fault is null ? null : result.Fault.Message + (result.Fault.NodeId is null ? string.Empty : " (" + result.Fault.NodeId + ")");

                    // 실행기는 취소를 예외 대신 Canceled 결과로 돌려주기도 한다. 그때도 왜 멈췄는지 남긴다.
                    if (fault is null && result.Status == WorkflowRunStatus.Canceled) fault = CancelReason(entry, stopping, cancel);
                    run.Emit(RunEventKind.RunFinished, null, result.Status.ToString(), fault ?? string.Empty);
                    return new RunSummary(runId, result.Status, fault);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    var why = CancelReason(entry, stopping, cancel) ?? "취소함";
                    run.Emit(RunEventKind.RunFinished, null, WorkflowRunStatus.Canceled.ToString(), why);
                    return new RunSummary(runId, WorkflowRunStatus.Canceled, why);
                }
                catch (Exception ex)
                {
                    run.Emit(RunEventKind.RunFinished, null, WorkflowRunStatus.Faulted.ToString(), ErrorText.Of(ex));
                    return new RunSummary(runId, WorkflowRunStatus.Faulted, ErrorText.Of(ex));
                }
            }
            finally
            {
                lock (_gate)
                {
                    _active.Remove(slot);
                    if (--_runCount == 0 && _idle != null)
                    {
                        _idle.TrySetResult(true);
                        _idle = null;
                    }
                }
            }
        }

        /// <summary>등록한 실행 하나: 항목과 트리거 대상, 정지가 취소하는 것과, 등록할 때의 엔진 멈춤 토큰.</summary>
        private sealed class RunSlot
        {
            public RunSlot(WorkflowEntry entry, TriggerTarget? target, CancellationTokenSource cancel, CancellationToken stopping, TcpEvent? message, CancellationToken eventToken)
            {
                Entry = entry;
                Target = target;
                Cancel = cancel;
                Stopping = stopping; Message = message; EventToken = eventToken;
            }

            public WorkflowEntry Entry { get; }

            public TriggerTarget? Target { get; }

            public TcpEvent? Message { get; }
            public CancellationToken EventToken { get; }
            public string Lane => Message?.SessionId ?? Target?.Lane ?? string.Empty;

            public CancellationTokenSource Cancel { get; }

            public CancellationToken Stopping { get; }
        }

        private static void TryCancel(CancellationTokenSource source)
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 실행이 그 사이 끝나 정리했다. 멈출 것이 없다.
            }
        }

        /// <summary>
        /// 자동 트리거(시작·쓰기·간격)로 실행 하나를 시작한다. 실행은 스레드 풀에서 돈다:
        /// 쓰기 트리거는 클라이언트 쓰기를 처리하는 스레드에서 오므로, 거기서 돌리면 클라이언트 쓰기 응답이 늦어지고
        /// 답장 쓰기가 쓰기 응답보다 먼저 메모리에 들어간다(실제 PLC와 순서가 달라진다).
        /// 출발 전에 엔진이 멈췄거나, 정지했거나, 다시 읽어 바뀐 판이면 실행하지 않는다.
        /// </summary>
        private void Dispatch(WorkflowEntry entry, string reason, TriggerTarget? target = null) =>
            _ = Task.Run(() => RunAsync(entry, reason, target, automatic: true));

        /// <summary>flow.call·flow.repeat가 부를 수 있는 깊이.</summary>
        public const int MaxCallDepth = 8;

        /// <summary><see cref="MaxRunSteps"/>의 기본값.</summary>
        public const int DefaultMaxRunSteps = 500000;

        /// <summary>새로 쓴 값만 기다리는 노드가 이 장치의 워크플로우에 있는지(부른 워크플로우에 있을 수도 있어 모두 본다).</summary>
        private bool WaitsForWrites()
        {
            lock (_gate)
                return _entries.Any(e => e.Model?.Nodes.Any(n => n.TypeId == "plc.wait" && n.GetText("accept") == ClientWriteJournal.Written) == true);
        }

        /// <summary>실행 하나가 돌릴 수 있는 노드 수(부른 워크플로우 포함). 넘으면 실행이 실패한다.</summary>
        public int MaxRunSteps { get; set; } = DefaultMaxRunSteps;

        /// <summary>
        /// 노드(flow.call·flow.repeat)가 다른 워크플로우를 부른다. 부른 쪽 실행 안에서 돌고(트리거의 실행 중·정지 상태와 관계없다),
        /// 변수를 같이 쓰고, 부른 쪽이 취소되면 같이 취소된다. 진행 기록에는 따로 실행 번호를 받아 "호출"로 남는다.
        /// </summary>
        private static async Task<WorkflowRunResult> RunSegmentsAsync(RunContext run, WorkflowRunner runner,
            CompiledWorkflow workflow, CancellationToken token)
        {
            if (run.DebugSession==null)
                return await runner.RunAsync(workflow,new WorkflowRunnerOptions(),token).ConfigureAwait(false);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                using var segment=CancellationTokenSource.CreateLinkedTokenSource(token);
                run.SegmentStop=segment;
                try
                {
                    var result=await runner.RunAsync(workflow,new WorkflowRunnerOptions(),segment.Token).ConfigureAwait(false);
                    if (run.NextSegment==null) return result;
                }
                catch (OperationCanceledException) when (run.NextSegment!=null && segment.IsCancellationRequested) { }
                finally { run.SegmentStop=null; }
                token.ThrowIfCancellationRequested();
                workflow=run.NextSegment!;
                run.NextSegment=null;
                runner=new WorkflowRunner(new EmulatorScopeFactory(run));
            }
        }

        private async Task<RunSummary> CallAsync(string workflow, RunContext caller, CancellationToken token)
        {
            var key = workflow.Trim();
            WorkflowEntry? entry;
            lock (_gate)
            {
                entry = _entries.FirstOrDefault(w => string.Equals(w.Id, key, StringComparison.OrdinalIgnoreCase))
                        ?? _entries.FirstOrDefault(w => string.Equals(w.Name, key, StringComparison.OrdinalIgnoreCase));
            }

            if (entry is null) throw new InvalidOperationException("부를 워크플로우 '" + key + "' 없음(id나 이름).");
            if (entry.Compiled is null) throw new InvalidOperationException("부를 워크플로우 " + entry.Name + "에 컴파일 오류 있음: " + string.Join(" / ", entry.Errors));
            if (caller.Depth + 1 > MaxCallDepth)
                throw new InvalidOperationException("호출이 " + MaxCallDepth + "단계를 넘음(" + caller.WorkflowName + " → " + entry.Name + "). 서로 호출하는지 확인 필요.");

            var run = new RunContext(Interlocked.Increment(ref _lastRunId), entry.Id, entry.Name, Plc, Emit, caller.Variables, caller.Depth + 1, CallAsync, caller.Lane, caller.Steps, caller.WritesOrNull, DeviceName, caller.TcpEvent, Tcp, TcpEncoding, Trace, Label, LabelRole) { DebugSession=caller.DebugSession, Parent=caller };
            run.Emit(RunEventKind.RunStarted, null, null, "호출: " + caller.WorkflowName + " #" + caller.RunId.ToString(CultureInfo.InvariantCulture));
            try
            {
                var runner = new WorkflowRunner(new EmulatorScopeFactory(run));
                var result = await RunSegmentsAsync(run, runner, entry.Compiled!, token).ConfigureAwait(false);
                var fault = result.Fault is null ? null : result.Fault.Message + (result.Fault.NodeId is null ? string.Empty : " (" + result.Fault.NodeId + ")");
                if (fault is null && result.Status == WorkflowRunStatus.Canceled) fault = "부른 쪽 실행이 멈춤";
                run.Emit(RunEventKind.RunFinished, null, result.Status.ToString(), fault ?? string.Empty);

                // 단계 상한을 넘었으면 부른 쪽도 failed 포트로 이어 가지 않고 실패한다(맨 위 실행까지 멈춘다).
                run.Steps.ThrowIfExceeded();
                return new RunSummary(run.RunId, result.Status, fault);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                run.Emit(RunEventKind.RunFinished, null, WorkflowRunStatus.Canceled.ToString(), "부른 쪽 실행이 멈춤");
                throw;
            }
        }

        private static string? CancelReason(WorkflowEntry entry, CancellationToken stopping, CancellationTokenSource cancel) =>
            entry.IsRemoved ? "워크플로우를 지움" :
            cancel.IsCancellationRequested ? "정지함" :
            stopping.IsCancellationRequested ? "엔진이 멈춤" : null;

        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");
        private static string FullPath(string path) => Path.GetFullPath(path);

        private static bool SamePath(string path, string full) => string.Equals(FullPath(path), full, StringComparison.OrdinalIgnoreCase);

        /// <summary>그 파일의 지금 항목과, 앞 판으로 아직 돌고 있는 항목. 잠금 안에서 부른다.</summary>
        private IEnumerable<WorkflowEntry> Matching(string full) =>
            _entries.Concat(_active.Select(s => s.Entry)).Where(e => SamePath(e.FilePath, full)).Distinct();

        private void Notice(WorkflowEntry entry, string title, string message, string lane = "")
        {
            var run = new RunContext(Interlocked.Increment(ref _lastRunId), entry.Id, entry.Name, Plc, Emit, lane: lane, deviceName: DeviceName);
            run.Emit(RunEventKind.Notice, null, title, message);
        }

        /// <summary>트리거를 풀고 실행을 취소한다. 실행이 끝나기를 기다리려면 먼저 <see cref="StopAsync"/>를 부른다.</summary>
        public void Dispose()
        {
            Stop();
            lock (_gate) StopTimers(_entries);
        }

        /// <summary>폴더의 *.workflow를 이름 순서로 읽고 컴파일한다. 폴더가 없으면 빈 목록.</summary>
        /// <param name="catalog">태그 이름을 볼 목록. null이면 이름은 보지 않는다.</param>
        internal static List<WorkflowEntry> LoadFolder(string folder, TagCatalog? catalog, bool tcp = false, string? labelRole=null) =>
            Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.workflow").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Select(p => LoadEntry(p, catalog, tcp, labelRole)).ToList()
                : new List<WorkflowEntry>();

        private static WorkflowEntry LoadEntry(string path, TagCatalog? catalog, bool tcp, string? labelRole)
        {
            WorkflowModel model;
            try
            {
                model = WorkflowModel.Load(path);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                return new WorkflowEntry(path, null, null, new[] { ErrorText.Of(ex) }, Array.Empty<string>());
            }

            var (compiled, errors) = model.Compile();
            var incompatible = tcp ? model.Trigger.Kind == TriggerKind.Write || model.Nodes.Any(n => n.TypeId.StartsWith("plc.", StringComparison.Ordinal)) : model.Trigger.IsTcp || model.Nodes.Any(n => n.TypeId.StartsWith("tcp.", StringComparison.Ordinal));
            if (model.Nodes.Any(n=>n.TypeId=="label.print" && labelRole!="Printer" || n.TypeId=="label.read" && labelRole!="Reader")) incompatible=true;
            if (incompatible) return new WorkflowEntry(path, model, null, errors.Concat(new[] { "Workflow protocol does not match device type." }).ToArray(), Array.Empty<string>());
            return catalog is null
                ? new WorkflowEntry(path, model, compiled, errors, Array.Empty<string>())
                : new WorkflowEntry(path, model, compiled, errors, model.CheckTags(catalog), TriggerTarget.Of(model.Trigger, catalog));
        }

        /// <summary>
        /// 블록에 값이 쓰였다. 쓴 쪽 스레드(클라이언트 쓰기면 그 통신 스레드)에서 불린다.
        /// 잠금 안에서는 대상 목록만 복사하고, 조건은 잠금 밖에서 본 뒤, 실행은 스레드 풀로 넘긴다(<see cref="Dispatch"/>).
        /// 조건은 여기서 바로 본다: 이 쓰기 직후의 값으로 거짓→참을 가려야 다음 쓰기에 덮이지 않는다.
        /// </summary>
        private void OnBlockWritten(object? sender, BlockWrittenEventArgs e)
        {
            List<(WorkflowEntry Entry, TriggerTarget Target)> targets;
            lock (_gate)
            {
                if (!_started) return;
                targets = _entries.Where(entry => entry.Compiled != null)
                    .SelectMany(entry => entry.Targets.Where(t => t.Watches(e.Block)).Select(t => (entry, t))).ToList();
            }

            foreach (var (entry, target) in targets)
            {
                if (Plc == null || !target.Observe(Plc)) continue;
                if (entry.IsPaused || !(entry.Trigger.AnySource || e.Source == McWriteSource.Client)) continue;
                Dispatch(entry, "트리거: " + target.Describe(), target);
            }
        }

        private void InitializeConditionStates(IEnumerable<WorkflowEntry> entries)
        {
            if (Plc != null) foreach (var target in entries.SelectMany(e => e.Targets)) target.Reset(Plc);
        }

        private void StartTimers(IEnumerable<WorkflowEntry> entries)
        {
            foreach (var entry in entries.Where(e => e.Trigger.Kind == TriggerKind.Interval && e.Compiled != null))
            {
                var interval = Math.Max(50, entry.Trigger.IntervalMs);
                var target = entry;
                // 타이머 콜백은 이미 스레드 풀에서 돈다. Timer.Dispose는 이미 출발한 콜백을 기다리지 않으므로,
                // 멈추거나 다시 읽은 뒤 늦게 온 콜백은 RunAsync(automatic)가 걸러 낸다.
                entry.IntervalTimer = new Timer(_ =>
                {
                    if (!target.IsRunning && !target.IsPaused) _ = RunAsync(target, "간격 트리거(" + interval + "ms)", null, automatic: true);
                }, null, interval, interval);
            }
        }

        private static void StopTimers(IEnumerable<WorkflowEntry> entries)
        {
            foreach (var entry in entries)
            {
                entry.IntervalTimer?.Dispose();
                entry.IntervalTimer = null;
            }
        }

        private void Emit(RunEvent e)
        {
            var handler = Progress;
            if (handler is null) return;
            foreach (var single in handler.GetInvocationList())
            {
                try
                {
                    ((EventHandler<RunEvent>)single)(this, e);
                }
                catch (Exception ex)
                {
                    // 기록 처리기의 예외가 실행을 멈추지 않게 한다. 흔적은 남긴다.
                    AppLog.HandlerFailed("장치 " + DeviceName + " 진행 기록 처리기", ex);
                }
            }
        }
    }
    public sealed class TcpWorkflowTrace
    {
        public TcpWorkflowTrace(DateTimeOffset time, string device, string session, int? runId, string direction,
            string? text, byte[] wire, TcpLoss? error = null)
        { Time = time; Device = device; Session = session; RunId = runId; Direction = direction;
          Text = text; Hex = BitConverter.ToString(wire).Replace("-", ""); Error = error; }
        public DateTimeOffset Time { get; }
        public string Device { get; }
        public string Session { get; }
        public int? RunId { get; }
        public string Direction { get; }
        public string? Text { get; }
        public string Hex { get; }
        public TcpLoss? Error { get; }
    }
}
