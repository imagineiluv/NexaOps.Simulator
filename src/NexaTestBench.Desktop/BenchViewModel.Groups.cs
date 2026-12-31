using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public enum ScenarioGroupKind { All, Ungrouped, Named }

    public sealed record ScenarioGroupChoice(ScenarioGroupKind Kind,string? Name=null)
    {
        public static ScenarioGroupChoice All {get;}=new(ScenarioGroupKind.All);
        public static ScenarioGroupChoice Ungrouped {get;}=new(ScenarioGroupKind.Ungrouped);
        public string Display=>Kind switch{ScenarioGroupKind.All=>"전체 그룹",ScenarioGroupKind.Ungrouped=>"그룹 없음",_=>Name??""};
        internal static string? Normalize(string? group)=>string.IsNullOrWhiteSpace(group)?null:group!.Trim();
        internal bool Includes(Scenario scenario)=>Kind==ScenarioGroupKind.All||
            Kind==ScenarioGroupKind.Ungrouped&&Normalize(scenario.Group) is null||
            Kind==ScenarioGroupKind.Named&&StringComparer.Ordinal.Equals(Name,Normalize(scenario.Group));
    }

    public sealed record ScenarioBatchSummary(string Scope,IReadOnlyList<string> RequestedIds,IReadOnlyList<string> SkippedIds,
        IReadOnlyList<string> AttemptedIds,IReadOnlyList<string> PassedIds,string Status,string? StoppedAtId=null)
    {
        public IReadOnlyList<string> NotRunIds=>RequestedIds.Where(id=>!AttemptedIds.Contains(id,StringComparer.Ordinal)).ToArray();
        public IReadOnlyList<string> NotAttemptedIds=>RequestedIds.Where(id=>!SkippedIds.Contains(id,StringComparer.Ordinal)&&!AttemptedIds.Contains(id,StringComparer.Ordinal)).ToArray();
        public string Counts=>$"배치: 대상 {RequestedIds.Count} · SKIP {SkippedIds.Count} · 실제 시도 {AttemptedIds.Count} · 정상 완료 {PassedIds.Count} · 미시도 {NotAttemptedIds.Count} · 미실행 {NotRunIds.Count}";
        public string Detail=>string.Join("\n",new[]{
            Scope,Counts,Status,StoppedAtId is null?"":$"중단 위치: {StoppedAtId}",
            $"대상: {List(RequestedIds)}",$"SKIP (미실행 / 판정 없음): {List(SkippedIds)}",
            $"실제 시도: {List(AttemptedIds)}",$"정상 완료: {List(PassedIds)}",$"미시도 (SKIP과 별개): {List(NotAttemptedIds)}",$"미실행 전체 (SKIP 포함): {List(NotRunIds)}"
        });
        private static string List(IReadOnlyList<string> ids)=>ids.Count==0?"없음":string.Join(", ",ids);
    }

    public sealed partial class BenchViewModel
    {
        private ScenarioGroupChoice _groupFilter=ScenarioGroupChoice.All;
        private readonly HashSet<string> _batchSkips=new(StringComparer.Ordinal);
        private ScenarioBatchSummary? _lastBatch;
        private long _batchContextVersion;
        public IReadOnlyList<ScenarioGroupChoice> GroupOptions=>new[] { ScenarioGroupChoice.All, ScenarioGroupChoice.Ungrouped }.Concat(Scenarios.Select(scenario=>ScenarioGroupChoice.Normalize(scenario.Group)).OfType<string>().Distinct(StringComparer.Ordinal)
                .Select(group=>new ScenarioGroupChoice(ScenarioGroupKind.Named,group))).ToArray();
        public ScenarioGroupChoice GroupFilter
        {
            get=>_groupFilter;
            set
            {
                if(value is null||_groupFilter==value||!CanChangeSelection||!GroupOptions.Contains(value))return;
                _groupFilter=value;_batchContextVersion++;
                if(_scenario is null||!VisibleScenarios.Contains(_scenario))
                {_scenario=VisibleScenarios.FirstOrDefault();ChangePlan();}
                NotifyMany(nameof(GroupFilter),nameof(VisibleScenarios),nameof(Scenario),nameof(SkipSummary),nameof(CanStartGroupBatch),nameof(CanStartRemaining));
            }
        }
        public IReadOnlyList<Scenario> VisibleScenarios=>Scenarios.Where(_groupFilter.Includes).ToArray();
        public IReadOnlyList<string> SkippedScenarioIds=>Scenarios.Where(scenario=>_batchSkips.Contains(scenario.Id)).Select(scenario=>scenario.Id).ToArray();
        public string SkippedIdsText=>SkippedScenarioIds.Count==0?"SKIP 없음":string.Join(", ",SkippedScenarioIds);
        public string SkipSummary=>$"SKIP {SkippedScenarioIds.Count}개 (이 그룹 {VisibleScenarios.Count(scenario=>IsScenarioSkipped(scenario.Id))}개)";
        public bool HasScenarioSkips=>_batchSkips.Count>0;
        public bool CanClearScenarioSkips=>CanChangeSelection&&HasScenarioSkips;
        public ScenarioBatchSummary? LastBatch=>_lastBatch;
        public bool HasBatchSummary=>LastBatch is not null;
        public string BatchSummaryText=>LastBatch is { } batch?$"{batch.Counts} · {batch.Status}":"";
        public bool IsScenarioSkipped(string id)=>_batchSkips.Contains(id);
        public bool SetScenarioSkipped(string id,bool skipped)
        {
            if(!CanChangeSelection||!Scenarios.Any(scenario=>scenario.Id==id))return false;
            bool changed=skipped?_batchSkips.Add(id):_batchSkips.Remove(id);
            if(changed){_batchContextVersion++;NotifySkipState();}
            return true;
        }
        public void ClearScenarioSkips()
        {
            if(!CanChangeSelection)return;
            if(_batchSkips.Count>0){_batchSkips.Clear();_batchContextVersion++;NotifySkipState();}
        }
        private void ResetGroupContext()
        {
            _groupFilter=ScenarioGroupChoice.All;_batchSkips.Clear();_lastBatch=null;_batchContextVersion++;
        }
        private void NotifyGroupContext()
        {
            NotifyMany(nameof(GroupOptions),nameof(GroupFilter),nameof(VisibleScenarios),nameof(LastBatch),nameof(BatchSummaryText),nameof(HasBatchSummary));
            NotifySkipState();
        }
        private void NotifySkipState()=>NotifyMany(nameof(SkippedScenarioIds),nameof(SkippedIdsText),nameof(SkipSummary),nameof(HasScenarioSkips),nameof(CanClearScenarioSkips),
            nameof(CanStartGroupBatch),nameof(CanStartRemaining),nameof(CanRepeatButton));

        private Scenario[] RemainingScenarios()=>VisibleScenarios.SkipWhile(scenario=>scenario!=Scenario).ToArray();
        public bool CanStartGroupBatch=>CanStartBatch(VisibleScenarios);
        public bool CanStartRemaining=>CanStartBatch(RemainingScenarios());
        public bool CanRepeatButton=>CanStartButton&&Scenario is { } scenario&&!IsScenarioSkipped(scenario.Id);

        private bool CanStartBatch(IReadOnlyList<Scenario> requested)
        {
            if(ProfileReloadPending||!CanChangeSelection||requested.Count==0||Profile is null||Mode is null)return false;
            var first=requested.FirstOrDefault(scenario=>!IsScenarioSkipped(scenario.Id));
            // The all-excluded selection can report omission without creating a run.
            return first is null||CanStartPlan(new ScenarioPlan(Profile.Profile,Mode,first));
        }
        public Task RunGroupAsync()=>StartScenarioBatch(VisibleScenarios.ToArray(),"그룹 전체: "+GroupFilter.Display);
        public Task RunRemainingAsync()=>StartScenarioBatch(RemainingScenarios(),"현재 단계부터 이어서: "+GroupFilter.Display);
        private Task StartScenarioBatch(Scenario[] requested,string scope)
        {
            if(!CheckFreshProfile()||!CanStartBatch(requested)||Profile is not { } profile||Mode is not { } mode)return Task.CompletedTask;
            scope=$"{profile.Profile.Id} / {mode.Id} · {scope}";
            var skipped=requested.Where(scenario=>IsScenarioSkipped(scenario.Id)).Select(scenario=>scenario.Id).ToArray();
            var candidates=requested.Where(scenario=>!IsScenarioSkipped(scenario.Id)).ToArray();
            var ids=requested.Select(scenario=>scenario.Id).ToArray();
            if(candidates.Length==0)
            {
                BeginMonitor(RunMonitorKind.Batch,scope,ids.Length,skipped.Length);Monitor.End();
                Record=null;UpdatedRun();
                PublishBatch(new(scope,ids,skipped,Array.Empty<string>(),Array.Empty<string>(),"미실행 · 모든 시나리오 SKIP"));
                return Task.CompletedTask;
            }
            var selected=Scenario;var filter=GroupFilter;long version=_batchContextVersion;_stopSeries=false;
            var groups=new List<StartGroup>{new($"실행 {candidates.Length}개",candidates.Select(s=>new StartItem(s.Id,s.Name)).ToArray())};
            if(skipped.Length>0)groups.Add(new($"SKIP {skipped.Length}개",requested.Where(s=>skipped.Contains(s.Id)).Select(s=>new StartItem(s.Id,s.Name)).ToArray()));
            var warnings=new List<string>
            {
                "시험을 중지해도 이미 보낸 명령이나 신호를 되돌리지 못하며 설비가 물리적으로 멈추지 않습니다.",
                "실패, 중지, 미확인, 남은 신호, 기록 저장 실패 중 하나라도 나오면 즉시 종료합니다.",
                "시나리오마다 하던 안전 확인과 초기 상태 확인은 그대로 합니다.",
            };
            if(skipped.Length>0)warnings.Add("SKIP한 시나리오는 실행하거나 판정하지 않습니다. SKIP은 통과가 아닙니다.");
            if(candidates.Any(s=>s.Fresh))warnings.Add($"연결을 새로 여는 시나리오({string.Join(", ",candidates.Where(s=>s.Fresh).Select(s=>s.Id))}): {FreshText}");
            if(!AskStart(new("배치 실행 확인",scope,null,groups,warnings))||_stopSeries||!CanChangeSelection||!ReferenceEquals(Profile,profile)||!ReferenceEquals(Mode,mode)||
                !ReferenceEquals(Scenario,selected)||GroupFilter!=filter||_batchContextVersion!=version||!requested.Where(s=>IsScenarioSkipped(s.Id)).Select(s=>s.Id).SequenceEqual(skipped)||
                !CheckFreshProfile()||!CanStartBatch(requested))return Task.CompletedTask;
            return SetOperation(RunScenarioBatchAsync(scope,ids,skipped,candidates));
        }

        private async Task RunScenarioBatchAsync(string scope,string[] requested,string[] skipped,Scenario[] candidates)
        {
            var attempted=new List<string>();var passed=new List<string>();
            string status="배치 완료";string? stopped=null;_series=true;_stopSeries=false;_round=0;
            BeginMonitor(RunMonitorKind.Batch,scope,requested.Length,skipped.Length);
            PublishBatch(new(scope,requested,skipped,Array.Empty<string>(),Array.Empty<string>(),"배치 진행 중"));NotifyRunState();
            try
            {
                foreach(var candidate in candidates)
                {
                    if(_stopSeries){status="사용자 중지 요청";break;}
                    _round++;_scenario=candidate;ChangePlan();Notify(nameof(Scenario));
                    bool completed=await RunOneAsync();
                    if(Record is { } actual&&ReferenceEquals(actual.Plan.Scenario,candidate))
                    {
                        attempted.Add(candidate.Id);
                        if(completed&&actual.Verdict==RunVerdict.Pass&&!HasResidual)passed.Add(candidate.Id);
                    }
                    if(!completed||Record?.Verdict!=RunVerdict.Pass||HasResidual||_stopSeries)
                    {
                        stopped=candidate.Id;
                        status=_stopSeries?"사용자 중지 요청":HasResidual?"남은 신호 확인 필요":
                            !completed&&Record is null?"실행 조건 불충족 또는 안전 확인 취소":
                            !completed?"실행/기록 저장 미완료":$"판정 {(Record is { } last?StepText.Of(last.Verdict):"없음")}에서 중단";
                        break;
                    }
                    PublishBatch(new(scope,requested,skipped,attempted.ToArray(),passed.ToArray(),"배치 진행 중"));
                }
            }
            catch(Exception error)
            {
                stopped=Scenario?.Id;status="배치 오류로 중단";Notice=$"배치 실행 실패: {error.Message}";
            }
            finally
            {
                _series=false;Monitor.End();
                PublishBatch(new(scope,requested,skipped,attempted.ToArray(),passed.ToArray(),status,stopped));
                NotifyRunState();RefreshStates();
            }
        }
        private void PublishBatch(ScenarioBatchSummary summary)
        {
            _lastBatch=summary;NotifyMany(nameof(LastBatch),nameof(BatchSummaryText),nameof(HasBatchSummary));
        }
    }
}
