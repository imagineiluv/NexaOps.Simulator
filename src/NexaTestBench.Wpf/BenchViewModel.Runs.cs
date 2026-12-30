using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;

namespace NexaTestBench.Wpf;

public sealed partial class BenchViewModel
{
    private bool _series, _turningOff, _stopSeries;
    private Task? _operation;
    private int _round;
    public RunRecord? Record { get; private set; }
    public bool IsRunning => _run is not null || _series;
    public bool CanStart => Plan is { } plan && _run is null && !_turningOff && _left.Count==0 && !_disposing
        && !(plan.Scenario.Replay && plan.Mode.Caution is not null)
        && RunLinks(plan).All(item=>_desk.ProblemsOf(item).Count==0 && (plan.Scenario.Fresh || item.Status.State==ConnectionState.Connected));
    public bool CanStartButton => CanStart && !_series;
    public bool IsAnswering => _run?.Prompt==RunPrompt.Answer;
    public bool CanFinish => _run?.Prompt==RunPrompt.Finish;
    public bool CanMiss => _run?.Prompt==RunPrompt.Miss;
    public bool HasResidual => _left.Count>0;
    public bool CanTurnOff => HasResidual && _run is null && !_turningOff && SignalItem?.Status.State==ConnectionState.Connected;
    public string ResidualText => string.Join(", ",_left);
    private LinkItem? SignalItem=>Links.Select(row=>row.Item).FirstOrDefault(item=>item.Setup.Link.Signals && item.Setup.Role!=LinkRole.None);
    private LinkItem[] RunLinks(ScenarioPlan plan)=>_desk.ItemsOf(plan.Profile,plan.Mode).Where(item=>plan.Links.Contains(item.Setup.Link)).ToArray();
    public string RunStatus => _turningOff ? "신호 OFF 확인 중" : HasResidual ? $"남은 신호: {ResidualText}. 먼저 OFF를 확인하세요."
        : _run is { } run ? $"{(_series?$"회차 {_round} · ":"")}{run.Todo ?? "시험 중"} · {(run.Position is int index ? run.ElapsedOf(index):0):0.0}s"
        : Record is not null ? StepText.Of(Record.Verdict) : CanStart ? "시험 준비" : "연결과 설정을 확인하세요.";

    public Task StartAsync() => !_series ? SetOperation(RunOneAsync()) : Task.CompletedTask;

    private Task SetOperation(Task task)
    {
        _operation=task;
        return task;
    }

    public Task RepeatAsync(int count) => count is >=2 and <=100 && CanStartButton ? SetOperation(SeriesAsync(count,false)) : Task.CompletedTask;
    public Task RunRemainingAsync() => CanStartButton ? SetOperation(SeriesAsync(Scenarios.Count,true)) : Task.CompletedTask;

    private async Task SeriesAsync(int count,bool advance)
    {
        _series=true; _stopSeries=false;
        NotifyRunState();
        try
        {
            var remaining=Scenarios.SkipWhile(s=>s!=Scenario).ToArray();
            count=advance?remaining.Length:count;
            for(_round=1;_round<=count && !_stopSeries;_round++)
            {
                if(advance && _round>1)
                {
                    _scenario=remaining[_round-1];ChangePlan();Notify(nameof(Scenario));
                }
                if(!await RunOneAsync() || Record?.Verdict!=RunVerdict.Pass || HasResidual) break;
            }
        }
        finally { _series=false; NotifyRunState(); RefreshStates(); }
    }

    private async Task<bool> RunOneAsync()
    {
        if(!CanStart || Plan is not { } plan) return false;
        if(plan.NeedsCaution || plan.Scenario.Replay || plan.Scenario.Prep?.For(plan.Mode) is not null)
        {
            if(!Confirm(plan.NeedsCaution ? plan.Mode.Caution! : "시험 시작 확인",StartText(plan)) ||
               !ReferenceEquals(Plan,plan) || !CanStart) return false;
        }

        var run=new ScenarioRun(_desk,plan);
        WireRecord? wire = _book.WireOf(run.Record) is string path ? new WireRecord(path,_desk,run) : null;
        _run=run; Record=run.Record;
        run.Changed+=UpdatedRun;
        UpdatedRun();
        RefreshStates();
        bool persisted=true;
        try
        {
            await run.RunAsync();
        }
        catch(Exception error)
        {
            Notice=$"시험을 완료하지 못했습니다: {error.Message}";
        }
        finally
        {
            run.Changed-=UpdatedRun;
            wire?.Dispose();
            if(wire?.Problem is string problem) Notice=problem;
            _left=run.Record.IsOver?run.Record.LeftOn:run.SignalsOn;
            _run=null;
            if(run.Record.IsOver)
            {
                RunSession session=_book.Add(run.Record);
                if(_book.Save(session) is string error) {Notice=error;persisted=false;}
                RefreshResults();
            }
            UpdatedRun();
            RefreshStates();
        }
        return run.Record.IsOver && persisted;
    }

    private string StartText(ScenarioPlan plan)
    {
        var parts=new List<string>
        {
            $"{plan.Scenario.Id} {plan.Scenario.Name}",
            "시험을 중지해도 이미 보낸 명령이나 신호를 되돌리지 못하며 설비가 물리적으로 멈추지 않습니다.",
            "연결 대상: " + string.Join(", ",RunLinks(plan).Where(item=>item.Setup.Role!=LinkRole.None).Select(item=>$"{item.Setup.Link.Name} {item.Setup.Address}")),
        };
        if(plan.Scenario.Prep?.For(plan.Mode) is string prep) parts.Add($"시험 전 준비: {prep}");
        foreach(Step step in plan.Visible.Select(index=>plan.Scenario.Steps[index]).Where(step=>ScenarioPlan.Sends(step,plan.Mode)))
        {
            if(step.Message is string message)
            {
                MessageDefinition definition=plan.Profile.Messages[message];
                parts.Add($"메시지: {message} {definition.Title} {string.Join(" · ",step.Examples(definition).Select(example=>$"{example.Name}={example.Value}"))}");
            }
            if(step.Signal is string signal) parts.Add($"신호: {signal} {plan.Profile.Signals[signal]} {(step.On==true?"ON":"OFF")}");
        }
        if(plan.NeedsCaution) parts.Add(plan.ChecksSafety ? "송신 전 실제 PLC 안전 신호 재확인: "+string.Join(", ",plan.Profile.SafetyOn) : "프로필의 송신 전 PLC 안전 신호 확인이 설정되지 않았습니다.");
        if(plan.Scenario.Replay)
        {
            parts.Add($"로그 재생 메시지/신호 수: {ReplayGuard.SentCount(plan)}");
            var away=ReplayGuard.Away(plan,RunLinks(plan).Select(item=>item.Setup)).ToArray();
            if(away.Length>0) parts.Add("다른 PC 재생 대상: "+string.Join(", ",away.Select(link=>link.Address))+". 실제 설비가 아닌지 확인하세요.");
        }
        parts.Add("설비 주변 안전 및 시험 대상을 확인했다면 진행하세요.");
        return string.Join("\n",parts);
    }

    private void UpdatedRun()
    {
        int? selected=_run?.Position ?? SelectedRow?.Index;
        Rows=BuildRows(Plan,Record);
        NotifyMany(nameof(Rows),nameof(Record));
        SelectedRow=Rows.FirstOrDefault(row=>row.Index==selected) ?? Rows.FirstOrDefault();
        NotifyRunState();
    }

    internal void NotifyRunState() => NotifyMany(nameof(IsRunning),nameof(CanStart),nameof(CanStartButton),
        nameof(IsAnswering),nameof(CanFinish),nameof(CanMiss),nameof(HasResidual),nameof(CanTurnOff),nameof(ResidualText),nameof(RunStatus),nameof(CanChangeSelection),nameof(CanEditProfile),nameof(CanReplay));

    public void Answer(StepResult result,string? note=null) => _run?.Answer(result,note);
    public void Finish() => _run?.Finish();
    public void Miss() => _run?.Miss();
    public void Stop() { _stopSeries=true; _run?.Stop(); }
    public async Task StopAndWaitAsync() { Stop();if(_operation is { } task) await task; }

    public async Task TurnOffAsync()
    {
        if(!CanTurnOff || SignalItem is not { } plc) return;
        if(!Confirm("남은 신호 OFF 확인",$"{plc.Setup.Address}\n{ResidualText}\n켜 둔 신호를 끄고 다시 읽어 확인합니다.")) return;
        if(!CanTurnOff) return;
        _turningOff=true;
        NotifyRunState();
        try { _left=await SignalWriter.TurnOffAsync(_desk,plc,_left); }
        finally { _turningOff=false;RefreshStates(); }
    }

    public void ToggleRecord()
    {
        if(!CanChangeSelection || Plan is not { } plan) return;
        Record=Record is null ? _book.LastOf(plan.Profile,plan.Mode,plan.Scenario) : null;
        UpdatedRun();
    }
}
