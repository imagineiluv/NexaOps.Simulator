using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Design;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        private bool _series, _turningOff, _stopSeries;
        private Task? _operation;
        private int _round;
        public RunRecord? Record { get; private set; }
        public bool IsRunning => _run is not null || _series;
        public bool CanStart => Plan is { } plan && CanStartPlan(plan);
        private bool CanStartPlan(ScenarioPlan plan)=>!_disposing && LockOf(plan) is null;
        /// <summary>시험을 시작할 수 없는 사유. 시작할 수 있으면 null.</summary>
        private string? LockOf(ScenarioPlan plan)
        {
            if(plan.Profile.IsHistoricalNativeMapSnapshot)return "Historical MAP evidence is not executable.";
            if(_run is not null)return "시험 중";
            if(_turningOff)return "신호 OFF 확인 중";
            if(_left.Count>0)return "남은 신호부터 끄기";
            if(PendingRepair is not null)return "프로필 오류 수정 중";
            if(ProfileReloadPending)return ProfileReloadStatus;
            if(plan.Scenario.Replay && plan.Mode.Caution is not null)return "실제 설비에는 로그 재생 불가";
            LinkItem[] links=RunLinks(plan);
            LinkItem[] wrong=links.Where(item=>_desk.ProblemsOf(item).Count>0).ToArray();
            if(wrong.Length>0)return $"연결 설정 확인 필요: {Names(wrong)}";
            LinkItem[] off=plan.Scenario.Fresh?Array.Empty<LinkItem>():links.Where(item=>item.Status.State!=ConnectionState.Connected).ToArray();
            return off.Length>0?$"연결 필요: {Names(off)}":null;
            static string Names(LinkItem[] items)=>string.Join(", ",items.Select(item=>item.Setup.Link.Name));
        }
        /// <summary>잠긴 실행 단추에 보일 사유.</summary>
        public string? StartLock=>Plan is not { } plan?"시나리오 선택 필요":_series?"시험 중":LockOf(plan);
        /// <summary>시험 중에 잠기는 단추에 보일 사유.</summary>
        public string? ChangeLock=>CanChangeSelection?null:PendingRepair is not null?"프로필 오류 수정 중":_left.Count>0?"남은 신호부터 끄기":"시험이 끝난 뒤 사용";
        /// <summary>잠긴 편집 단추에 보일 사유.</summary>
        public string? EditLock=>CanEditProfile?null:ChangeLock??(Profile is null?"프로필 선택 필요":"연결을 모두 끊은 뒤 사용");
        public string? TurnOffLock=>CanTurnOff?null:_run is not null?"시험이 끝난 뒤 사용":_turningOff?"신호 OFF 확인 중":"신호를 켠 PLC 연결 필요";
        public bool CanStartButton => CanStart && !_series;
        public bool IsAnswering => _run?.Prompt==RunPrompt.Answer;
        public bool CanFinish => _run?.Prompt==RunPrompt.Finish;
        public bool CanMiss => _run?.Prompt==RunPrompt.Miss;
        public bool HasResidual => _left.Count>0;
        public bool CanTurnOff => HasResidual && _run is null && !_turningOff && SignalItem?.Status.State==ConnectionState.Connected;
        public string ResidualText => string.Join(", ",_left);
        private LinkItem? SignalItem=>_desk.LeftOn;
        private LinkItem[] RunLinks(ScenarioPlan plan)=>_desk.ItemsOf(plan.Profile,plan.Mode).Where(item=>plan.Links.Contains(item.Setup.Link)).ToArray();
        public string RunStatus => _turningOff ? "신호 OFF 확인 중" : HasResidual ? $"남은 신호: {ResidualText}. 먼저 OFF를 확인하세요."
            : _run is { } run ? $"{(_series?$"회차 {_round} · ":"")}{(run.IsListeningOn ? "NG · 늦게 오는지 확인 중" : $"{run.Todo ?? "시험 중"} · {(run.Position is int index ? run.ElapsedOf(index):0):0.0}초")}"
            : Record is not null ? StepText.Of(Record.Verdict) : StartLock ?? "시험 준비";

        public Task StartAsync() => !_series ? SetOperation(RunSingleMonitoredAsync()) : Task.CompletedTask;

        private async Task RunSingleMonitoredAsync()
        {
            // A rejected concurrent request must not reset the active operation monitor.
            if(Monitor.Active||_run is not null){await RunOneAsync();return;}
            BeginMonitor(RunMonitorKind.Single,MonitorScope(Plan),1,0);
            try {await RunOneAsync();}
            finally {Monitor.End();}
        }

        private Task SetOperation(Task task)
        {
            _operation=task;
            return task;
        }

        public Task RepeatAsync(int count) => count is >=2 and <=100 && CanRepeatButton ? SetOperation(RepeatSeriesAsync(count)) : Task.CompletedTask;

        private async Task RepeatSeriesAsync(int count)
        {
            _series=true; _stopSeries=false;
            BeginMonitor(RunMonitorKind.Repeat,MonitorScope(Plan),count,0,Plan);
            NotifyRunState();
            try
            {
                for(_round=1;_round<=count && !_stopSeries;_round++)
                {
                    if(!await RunOneAsync() || Record?.Verdict!=RunVerdict.Pass || HasResidual) break;
                }
            }
            finally { _series=false; Monitor.End(); NotifyRunState(); RefreshStates(); }
        }

        internal static bool RequiresStartConfirmation(ScenarioPlan plan,bool series)=>plan.Profile.NativeMapBindings is not null || plan.NeedsCaution || plan.Scenario.Replay || plan.Scenario.Prep?.For(plan.Mode) is not null || series&&plan.Scenario.Fresh;

        private async Task<bool> RunOneAsync()
        {
            if(!CheckFreshProfile() || !CanStart || Plan is not { } plan || _series&&_stopSeries) return false;
            bool asked=false;
            if(RequiresStartConfirmation(plan,_series))
            {
                if(!AskStart(QuestionFor(plan)) ||
                   !ReferenceEquals(Plan,plan) || !CheckFreshProfile() || !CanStart || _series&&_stopSeries) return false;
                asked=true;
            }

            var run=new ScenarioRun(_desk,plan) { IsConfirmed=asked };
            if(run.Refusal is string refusal) {Notice=refusal;return false;}
            WireRecord? wire = _book.WireOf(run.Record) is string path ? new WireRecord(path,_desk,run) : null;
            _run=run; Record=run.Record;
            Monitor.StartAttempt($"{plan.Scenario.Id} {plan.Scenario.Name}");
            run.Changed+=UpdatedRun;
            UpdatedRun();
            RefreshStates();
            bool persisted=true, monitorSaved=false;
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
                try
                {
                    run.Changed-=UpdatedRun;
                    wire?.Dispose();
                    if(wire?.Problem is string problem) Notice=problem;
                    _run=null;
                    if(run.Record.IsOver)
                    {
                        RunSession session=_book.Add(run.Record);
                        if(_book.Save(session) is string error) {Notice=error;persisted=false;}
                        else monitorSaved=true;
                        RefreshResults();
                    }
                    UpdatedRun();
                    RefreshStates();
                }
                finally {Monitor.CompleteAttempt(run.Record,monitorSaved,wire?.Problem is not null || wire is null,HasResidual);}
            }
            return run.Record.IsOver && persisted;
        }

        internal StartQuestion QuestionFor(ScenarioPlan plan)
        {
            var targets=RunLinks(plan).Where(item=>item.Setup.Role!=LinkRole.None).Select(item=>
            {
                var setup=item.Setup;
                string current=item.Status.State switch
                {
                    ConnectionState.Connected=>"연결됨",ConnectionState.Waiting=>setup.Role==LinkRole.Listen?"접속 대기":"접속 중",
                    ConnectionState.Lost=>"끊김",ConnectionState.Failed=>"접속 실패",_=>"연결 안 됨"
                };
                string planned=setup.Role==LinkRole.Listen?"접속 대기":"접속 시도";
                string detail=$"{setup.Address} · 현재 {current} / 시작 후 {planned}";
                if(!plan.Scenario.Fresh&&item.Status.State==ConnectionState.Connected)detail=$"{setup.Address} · 현재 {current} / 시작 전 연결 상태 확인";
                return setup.Role==LinkRole.Listen?new StartItem(setup.Link.Name,detail,"수신 역할"):
                    ReplayGuard.IsHere(setup.Host)?new StartItem(setup.Link.Name,detail,"이 PC"):new StartItem(setup.Link.Name,detail,"다른 PC",VisualTone.Warning);
            }).ToArray();
            // 신호와 메시지는 보내는 순서대로 한 목록에 둔다.
            var sent=new List<StartItem>();
            foreach(Step step in plan.Visible.Select(index=>plan.Scenario.Steps[index]).Where(step=>ScenarioPlan.Sends(step,plan.Mode)))
            {
                if(step.Message is string message)
                {
                    MessageDefinition definition=plan.Profile.Messages[message];
                    sent.Add(new(message,$"{definition.Title} {string.Join(" · ",step.Examples(definition).Select(example=>$"{example.Name}={example.Value}"))}".Trim(),"메시지",VisualTone.Info));
                }
                if(step.PlcItem is string item&&plan.Profile.PlcItems.TryGetValue(item,out var data))
                    sent.Add(new(item,$"{data.Address} / {data.Representation} / {data.Points}",$"값: {System.Text.Json.JsonSerializer.Serialize(step.PlcValue)}",VisualTone.Warning));
                if(step.Signal is string signal) sent.Add(new(signal,plan.Profile.Signals[signal],step.On==true?"ON":"OFF",step.On==true?VisualTone.Success:VisualTone.Neutral));
            }
            var groups=new List<StartGroup>();
            void Group(string label,params StartItem[] items) {if(items.Length>0)groups.Add(new(label,items));}
            Group("연결 대상",targets);Group("보내는 순서",sent.ToArray());
            if(plan.Scenario.Prep?.For(plan.Mode) is string prep) Group("시험 전 준비",new StartItem(prep));
            var parts=new List<string>{"시험을 중지해도 이미 보낸 명령이나 신호를 되돌리지 못하며 설비가 물리적으로 멈추지 않습니다."};
            if(plan.Scenario.Fresh)parts.Add(FreshText+" 시험 전 실제 준비 상태와 필요한 초기화를 별도로 확인하세요.");
            if(plan.NeedsCaution) parts.Add(plan.ChecksSafety ? "송신 전 실제 PLC 안전 신호 재확인: "+string.Join(", ",plan.Profile.SafetyOn) : "프로필의 송신 전 PLC 안전 신호 확인이 설정되지 않았습니다.");
            if(plan.Scenario.Replay)
            {
                Group("로그 재생",new StartItem($"메시지와 신호 {ReplayGuard.SentCount(plan)}개"));
                var away=ReplayGuard.Away(plan,RunLinks(plan).Select(item=>item.Setup)).ToArray();
                if(away.Length>0) parts.Add("다른 PC 재생 대상: "+string.Join(", ",away.Select(link=>link.Address))+". 실제 설비가 아닌지 확인하세요.");
            }
            parts.Add("설비 주변 안전 및 시험 대상을 확인했다면 진행하세요.");
            return new(plan.NeedsCaution?plan.Mode.Caution!:"시험 시작 확인",$"{plan.Scenario.Id} {plan.Scenario.Name}",plan.NeedsCaution?plan.Mode.Caution:null,groups,parts);
        }
        /// <summary>시작할 때 연결을 새로 여는 시나리오(프로필의 fresh)에 붙는 주의.</summary>
        private const string FreshText="시작할 때 TestBench의 연결을 끊고 새로 엽니다. 클라이언트, PLC, SECS 설비의 내부 상태는 초기화하지 않습니다.";

        private void UpdatedRun()
        {
            int? selected=_run?.Position ?? SelectedRow?.Index;
            Rows=LiveRunRows.Update(Plan,Record,Rows);
            NotifyMany(nameof(Rows),nameof(Record));
            SelectedRow=Rows.FirstOrDefault(row=>row.Index==selected) ?? Rows.FirstOrDefault();
            NotifyRunState();
        }

        internal void NotifyRunState() => NotifyMany(nameof(IsRunning),nameof(CanStart),nameof(CanStartButton),nameof(StartLock),nameof(ChangeLock),nameof(EditLock),nameof(TurnOffLock),
            nameof(IsAnswering),nameof(CanFinish),nameof(CanMiss),nameof(HasResidual),nameof(CanTurnOff),nameof(ResidualText),nameof(RunStatus),nameof(CanChangeSelection),nameof(CanEditProfile),nameof(CanCreateProfile),nameof(CanReloadProfile),nameof(CanReplay),nameof(CanStartGroupBatch),nameof(CanStartRemaining),nameof(CanRepeatButton),nameof(CanClearScenarioSkips));

        public void Answer(StepResult result,string? note=null) => _run?.Answer(result,note);
        public void Finish() => _run?.Finish();
        public void Miss() => _run?.Miss();
        public void Stop() { _stopSeries=true; Monitor.RequestStop(); _run?.Stop(); }
        public async Task StopAndWaitAsync() { Stop();if(_operation is { } task) await task; }

        public async Task TurnOffAsync()
        {
            if(!CanTurnOff || SignalItem is not { } plc) return;
            if(!Confirm("남은 신호 OFF 확인",$"{plc.Setup.Address}\n{ResidualText}\n켜 둔 신호를 끄고 다시 읽어 확인합니다.")) return;
            if(!CanTurnOff) return;
            _turningOff=true;
            NotifyRunState();
            try { await SignalWriter.TurnOffAsync(_desk,plc); }
            finally { _turningOff=false;RefreshStates(); }
        }

        public void ToggleRecord()
        {
            if(!CanChangeSelection || Plan is not { } plan) return;
            if(Record is null)
            {
                var prior=_book.LastOf(plan.Profile,plan.Mode,plan.Scenario);
                if(prior is null){ShowNotice($"지난 결과 없음: {plan.Scenario.Id} · {plan.Mode.Name}");return;}
                Record=prior;
            }
            else Record=null;
            UpdatedRun();
        }
    }
}
