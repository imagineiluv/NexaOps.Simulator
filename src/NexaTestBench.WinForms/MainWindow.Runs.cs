using System.ComponentModel;
using System.Globalization;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>시험을 시작하고, 진행을 보이고, 끝난 뒤 남은 신호를 끈다.</summary>
internal sealed partial class MainWindow
{
    private readonly RunBook _book;
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 100 };

    private ScenarioRun? _run;
    private RunRecord? _record;
    private string? _turnedOff;
    private bool _stillOn, _turningOff, _closing;
    private (int?, RunPrompt)? _asking;

    internal ScenarioRun? Run => _run;
    internal RunRecord? Record => _record;
    internal RunBook Book => _book;

    /// <summary>설비에 켜 둔 채 남은 신호. 없으면 null. 시험이 연결에 적어 둔 것을 그대로 보인다.</summary>
    internal LeftSignals? LeftOn => _desk.LeftOn is LinkItem plc ? new(plc.LeftOn, _stillOn) : null;

    /// <summary>지금 설비에 켜져 있는, 테스터가 켠 신호.</summary>
    internal IReadOnlyList<string> SignalsOn => _run?.SignalsOn ?? LeftOn?.Names ?? [];

    /// <summary>시험을 끝까지 하지 못하게 한 오류를 남기는 방법.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<Exception> Failed { get; set; } = _ => { };

    /// <summary>창을 덮고 묻는 방법. 실행하라고 했을 때만 true를 돌려준다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<QuestionCard, bool> Ask { get; set; }

    /// <summary>사람이 테스터의 창을 보고 있는지 알아보는 방법.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<bool> IsWatched { get; set; } = () => ActiveForm is not null;

    /// <summary>작업 표시줄의 단추를 깜빡이는 방법. 창을 앞으로 가져오지는 않는다. 다른 프로그램에 글을 적는 중일 수 있다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action Flash { get; set; }

    private bool IsAsking => _run?.Prompt is RunPrompt.Answer or RunPrompt.Finish;

    /// <summary>켜 둔 신호가 남았는데 끌 연결이 없다.</summary>
    private bool IsCutOff => _desk.LeftOn is LinkItem plc && plc.Status.State != ConnectionState.Connected;

    private bool HasLinkProblem => LinksOf(_plan!).Any(item => _desk.ProblemsOf(item).Count > 0);

    private bool CanStart => _plan is not null && CanStartNow(_plan);

    private bool CanStartNow(ScenarioPlan plan) => _run is null && LeftOn is null && !LinksOf(plan).Any(item => _desk.ProblemsOf(item).Count > 0) &&
        (plan.Scenario.Fresh || LinksOf(plan).All(item => item.Status.State == ConnectionState.Connected));

    /// <summary>지금 시나리오를 시험한다. 실제 설비에 보내거나 미리 할 일이 있으면 먼저 묻는다.</summary>
    internal async Task StartRunAsync()
    {
        if (!CanStart) return;
        Stop();
        ScenarioPlan plan = _plan!;
        bool asked = StartQuestion.IsNeeded(plan);
        if (asked)
        {
            using QuestionCard card = StartQuestion.Of(plan, LinksOf(plan).Select(item => item.Setup));
            // 묻는 동안 연결이 끊겼을 수 있다.
            if (!Ask(card) || !CanStart) return;
        }

        var run = new ScenarioRun(_desk, plan) { IsConfirmed = asked };
        if (run.Refusal is string refusal)
        {
            ShowNotice(refusal, VisualTone.Warning);
            return;
        }

        // 끝난 뒤 제품의 로그와 한 건씩 비교할 수 있게 오간 것을 모두 남긴다.
        WireRecord? wire = _book.WireOf(run.Record) is string file ? new WireRecord(file, _desk, run) : null;
        _run = run;
        ShowPlan(plan, run.Record);
        // 이어서 시험하는 동안 다른 화면을 보고 있으면 화면을 빼앗지 않는다.
        if (_series is not { At: > 1 } || _tabs.SelectedTabId == ScenarioTab)
        {
            ShowTab(ScenarioTab);
            _chart.Select();
        }

        run.Changed += ShowRun;
        _clock.Start();
        try
        {
            await run.RunAsync();
        }
        catch (Exception error)
        {
            Failed(error);
            if (!IsDisposed) ShowNotice($"시험을 이어 가지 못했습니다. {error.Message}", VisualTone.Danger);
        }

        wire?.Dispose();
        run.Changed -= ShowRun;
        if (IsDisposed) return;
        if (wire?.Problem is string unwritten) ShowNotice($"오간 메시지를 끝까지 적지 못했습니다. 이 시험은 로그와 비교할 수 없습니다. {unwritten}", VisualTone.Warning);
        EndRun(run.Record);
    }

    internal async Task TurnOffAsync()
    {
        if (_desk.LeftOn is not LinkItem plc || _turningOff || IsCutOff) return;
        int count = plc.LeftOn.Count;
        _turningOff = true;
        ShowRunState();
        IReadOnlyList<string> still = await SignalWriter.TurnOffAsync(_desk, plc);
        _turningOff = false;
        if (IsDisposed) return;
        _stillOn = plc.Status.State == ConnectionState.Connected;
        _turnedOff = still.Count == 0 ? $"신호 {count}개가 OFF인 것을 확인했습니다." : null;
        ShowStep(Position);
        ShowLinks();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing) return;
        if (_run is not null)
        {
            e.Cancel = true;
            using var card = new QuestionCard("시험 중입니다. 시험을 중지하고 닫을까요?", _plan!.Mode.Caution is null ? null : StartQuestion.CannotStop, [], [], "중지하고 닫기") { IsDangerous = true };
            if (_closing || !Ask(card) || _run is null) return;
            // 시험이 끝나면 그때 다시 닫는다. 켜 둔 신호가 남았거나 결과를 저장하지 못했으면 다시 묻는다.
            _closing = true;
            _run.Stop();
            return;
        }

        if (LeftOn is not null)
        {
            using var card = new QuestionCard(
                $"설비에 켜 둔 신호 {LeftOn.Names.Count}개가 남았습니다. 끄지 않고 닫을까요?", "닫은 뒤에는 테스터로 이 신호를 끌 수 없습니다.",
                [.. LeftOn.Names.Select((name, index) => new PropertyListItem(index == 0 ? "켜 둔 신호" : string.Empty, $"{name} {_plan!.Profile.Signals[name]}") { Monospace = true })],
                [], "끄지 않고 닫기") { IsDangerous = true };
            e.Cancel = !Ask(card);
        }

        if (!e.Cancel) e.Cancel = !MayLoseUnsaved();
    }

    private void EndRun(RunRecord record)
    {
        _clock.Stop();
        (_run, _asking, _stillOn) = (null, null, false);
        KeepResult(record);
        ShowRows();
        ShowStep(Position);
        ShowTab(_tabs.SelectedTabId!);
        ShowLinks();
        // 답한 단추가 사라지면 초점이 엉뚱한 곳으로 간다.
        if (_tabs.SelectedTabId == ScenarioTab) _chart.Select();
        if (!_closing) return;
        _closing = false;
        Close();
    }

    /// <summary>시험이 한 걸음 나아갔다.</summary>
    private void ShowRun()
    {
        if (_run is null || IsDisposed) return;
        CallPerson();
        ShowRows();
        if (_run.Position is int index)
        {
            int position = PositionOf(index);
            if (position != Position && _detail.ContainsFocus) _chart.Select();
            ShowStep(position, keepScroll: position == Position);
        }

        ShowLinks();
    }

    /// <summary>다른 창을 보고 있는 사람에게 답이 필요하다고 알린다. 한 질문에 한 번만 알린다.</summary>
    private void CallPerson()
    {
        (int?, RunPrompt)? asking = IsAsking ? (_run!.Position, _run.Prompt) : null;
        if (asking is not null && asking != _asking && !IsWatched()) Flash();
        _asking = asking;
    }

    private void ShowRows()
    {
        for (int position = 0; position < _plan!.Visible.Count; position++) _chart.UpdateStep(position, ScenarioChart.Row(_plan, position, _record, _run));
        ShowSignals();
    }

    /// <summary>재고 있는 시간만 다시 적는다.</summary>
    private void ShowElapsed()
    {
        if (_run?.Position is not int index) return;
        int now = PositionOf(index);
        for (int position = Math.Max(0, now - 1); position <= now; position++)
            if (ScenarioChart.IsTiming(_run, _plan!.Visible[position])) _chart.UpdateStep(position, ScenarioChart.Row(_plan, position, _record, _run));
        _detail.Tick();
    }

    private void ShowSignals()
    {
        if (!HasWave) return;
        int current = _signals.CurrentStep;
        _signals.LegendText = _record?.IsOver == true ? "시험한 단계까지 잰 신호" : "굵은 선은 지난 신호, 가는 선은 앞으로 올 신호";
        _signals.SetSteps(ScenarioChart.Signals(_plan), ScenarioChart.SignalSteps(_plan, _record), ScenarioChart.Intervals(_plan));
        _signals.CurrentStep = Math.Min(current, _plan.Visible.Count - 1);
    }

    /// <summary>목록, 제목 옆의 결과, 아래쪽 단추를 지금 시험 상태에 맞춘다.</summary>
    private void ShowRunState()
    {
        if (_plan is null) return;
        bool running = _run is not null, free = !running && LeftOn is null;
        _list.Locked = running;
        _list.Show(_plan.Profile.ScenariosOf(_plan.Mode), _plan.Scenario, scenario => LastOf(scenario)?.Verdict);
        _chart.SelectionEnabled = !running;
        _profilePicker.Enabled = _modePicker.Enabled = _open.Enabled = _edit.Enabled = _replay.Enabled = free;
        _modeNote.Text = LeftOn is null ? _plan.Mode.Note ?? string.Empty : "켜 둔 신호를 끈 뒤에 프로그램과 시험 방식을 바꿀 수 있습니다.";
        _tabs.SetTabDetail(ScenarioTab, !running ? PlayingAs : IsAsking ? "답 필요" : "시험 중");
        // 최소화해도 작업 표시줄에서 보이게 맨 앞에 적는다.
        Text = IsAsking ? $"답 필요 · {_plan.Scenario.Id} · {WindowName}" : WindowName;
        ShowSummary();
        ShowSeries();
        ShowResultFoot();
        if (_run is not null)
        {
            int position = _run.Position is int index ? PositionOf(index) : 0;
            _runNote.Text = (_series is { } series ? $"{series.Title} {series.At} / {series.Count} · " : string.Empty) + $"{position + 1} / {_plan.Visible.Count} 단계 · {RunText.WaitingOf(_run)}" + (_run.Prompt == RunPrompt.Answer ? " (키 1 맞음, 2 다름, 3 확인 못 함)" : string.Empty);
            _runWarning.Visible = _plan.Mode.Caution is not null;
            return;
        }

        bool next = _record?.Verdict == RunVerdict.Pass && CanStart && NextScenario() is not null;
        bool link = IsCutOff || (LeftOn is null && !CanStart), off = LeftOn is not null && !IsCutOff;
        _startNote.Text = StartNote();
        (_toLinks.Visible, _turnOff.Visible) = (link, off);
        _turnOff.Enabled = !_turningOff;
        _turnOff.Text = _turningOff ? "끄는 중" : "신호 모두 끄기";
        _start.Enabled = CanStart;
        _start.Text = _record is null ? "시험 시작" : "다시 시험";
        // 먼저 할 일이 따로 있으면 그 단추만 진하게 보인다.
        _start.Variant = next || link || off ? ButtonVariant.Secondary : ButtonVariant.Primary;
        _nextScenario.Visible = next;
        _toResult.Visible = _record is not null && _book.Sessions.Any(session => session.Runs.Contains(_record));
    }

    private void ShowSummary()
    {
        _verdict.Visible = _run is null && _record is not null;
        if (_run is not null) _count.Text = $"판정한 단계 {_run.Record.JudgedCount} / {_plan!.JudgedCount}";
        else if (_record is null) _count.Text = $"판정하는 단계 {_plan!.JudgedCount}개";
        else
        {
            VisualTone tone = RunText.ToneOf(_record.Verdict);
            _verdict.Text = StepText.Of(_record.Verdict);
            _verdict.Tone = tone == VisualTone.Neutral ? null : tone;
            _count.Text = $"{RunSession.WhenOf(_record.StartedAt, _desk.Time)} 시험";
        }

        _toggleRecord.Visible = _run is null && (_record is not null || LastOf(_plan!.Scenario) is not null);
        _toggleRecord.Text = _record is null ? "지난 결과 보기" : "기록 닫기";
    }

    /// <summary>시작할 수 없으면 그 까닭을, 시작할 수 있으면 먼저 알아야 할 것을 적는다.</summary>
    private string StartNote()
    {
        if (_turningOff) return "신호를 끄고 다시 읽는 중입니다.";
        if (LeftOn is not null) return IsCutOff ? $"다시 연결해 신호 {LeftOn.Names.Count}개를 끄세요." : $"켜 둔 신호 {LeftOn.Names.Count}개가 {(LeftOn.StillOn ? "아직 ON입니다." : "남았습니다.")}";
        if (_turnedOff is not null) return _turnedOff;
        if (HasLinkProblem) return "연결 설정을 확인하세요.";
        if (!CanStart) return "먼저 연결하세요.";
        if (!_plan!.Scenario.Fresh || _record is not null) return string.Empty;
        return LinksOf(_plan).Any(item => item.Status.State == ConnectionState.Connected)
            ? "시작하면 연결을 끊고 다시 연결합니다." : "시작하면 연결부터 합니다.";
    }

    private void ToggleRecord()
    {
        if (_record is not null) ShowScenario(_plan!.Scenario);
        else if (LastOf(_plan!.Scenario) is RunRecord last)
        {
            ShowPlan(_plan, last);
            if (last.Steps.LastOrDefault() is StepRecord end) ShowStep(PositionOf(end.Index));
        }
    }

    private void ShowNextScenario()
    {
        if (NextScenario() is Scenario next) ShowScenario(next);
    }

    /// <summary>아직 OK가 아닌 다음 시나리오. 끝까지 없으면 처음부터 찾는다.</summary>
    private Scenario? NextScenario()
    {
        Scenario[] all = [.. _plan!.Profile.ScenariosOf(_plan.Mode)];
        int now = Array.IndexOf(all, _plan.Scenario);
        return all.Skip(now + 1).Concat(all.Take(now)).FirstOrDefault(scenario => LastOf(scenario)?.Verdict != RunVerdict.Pass);
    }

    private RunRecord? LastOf(Scenario scenario) => _book.LastOf(_plan!.Profile, _plan.Mode, scenario);

    private LinkItem[] LinksOf(ScenarioPlan plan) => [.. _desk.ItemsOf(plan.Profile, plan.Mode).Where(item => plan.Links.Contains(item.Setup.Link))];

    internal LinkHold HoldOf(LinkItem item) =>
        _run is not null ? LinkHold.Run : item.LeftOn.Count > 0 ? LinkHold.Signals : LinkHold.None;

    private int PositionOf(int index) => _plan!.Visible.TakeWhile(visible => visible != index).Count();
}
