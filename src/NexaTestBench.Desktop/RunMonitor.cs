using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public enum RunMonitorKind { None, Single, Repeat, Batch }
    public sealed record RunMonitorAttempt(int Number,string Scenario,string Outcome,TimeSpan Elapsed,string Evidence)
    { public string Duration=>RunMonitorSnapshot.FormatTime(Elapsed); }
    public sealed record RunMonitorLink(string Name,string Protocol,string State);
    public sealed record RunMonitorResources(long PrivateBytes,long WorkingSetBytes,long ManagedBytes,int Handles,int Threads)
    {
        public string Display=>$"TestBench 프로세스 · 전용 {MiB(PrivateBytes):0.0} MiB / 작업 집합 {MiB(WorkingSetBytes):0.0} MiB / 관리 메모리 {MiB(ManagedBytes):0.0} MiB · 핸들 {Handles} / 스레드 {Threads}";
        internal string PrivateDeltaFrom(RunMonitorResources initial)=>"창 관찰 시작 대비 전용 메모리 "+(((double)PrivateBytes-initial.PrivateBytes)/(1024*1024)).ToString("+0.0;-0.0;0.0",System.Globalization.CultureInfo.InvariantCulture)+" MiB";
        private static double MiB(long bytes)=>bytes/(1024d*1024d);
        internal static RunMonitorResources? Read()
        {
            try {using var process=Process.GetCurrentProcess();return new(process.PrivateMemorySize64,process.WorkingSet64,GC.GetTotalMemory(false),process.HandleCount,process.Threads.Count);}
            catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException){return null;}
        }
    }
    public sealed record RunMonitorSnapshot
    {
        public RunMonitorKind Kind {get;init;}
        public string Scope {get;init;}="";
        public bool Active {get;init;}
        public bool StopRequested {get;init;}
        public int Total {get;init;}
        public int Attempted {get;init;}
        public int Running {get;init;}
        public int Succeeded {get;init;}
        public int Failed {get;init;}
        public int Cancelled {get;init;}
        public int Interrupted {get;init;}
        public int Unconfirmed {get;init;}
        public int EvidenceIssues {get;init;}
        public int Skipped {get;init;}
        public int NotRun=>Math.Max(0,Total-Attempted);
        public int Completed=>Succeeded+Failed+Cancelled+Interrupted+Unconfirmed;
        // Desktop run records do not attest recovery or original-reset identity.
        public int? Recovered=>null;
        public TimeSpan Elapsed {get;init;}
        public TimeSpan? Remaining {get;init;}
        public int EstimateSamples {get;init;}
        public string Current {get;init;}="";
        public IReadOnlyList<RunMonitorAttempt> Recent {get;init;}=Array.Empty<RunMonitorAttempt>();
        public int OlderAttempts=>Math.Max(0,Completed-Recent.Count);
        public IReadOnlyList<RunMonitorLink> Links {get;init;}=Array.Empty<RunMonitorLink>();
        public int OtherLinks {get;init;}
        public string LinkScope {get;init;}="";
        public int? RecentLogCount {get;init;}
        public string LogScope {get;init;}="현재 범위";
        public int Sessions {get;init;}
        public long LogDailyWriteThresholdBytes {get;init;}
        public RunMonitorResources? Resources {get;init;}
        public string State=>Kind==RunMonitorKind.None?"아직 시험 요청 없음":Active?(StopRequested?"중지 요청 · 종료 대기":"진행 중"):
            (Total==0||Attempted==0?"종료 · 미실행":NotRun>0?"종료 · 미실행 포함":"종료");
        public string ModeText=>Kind switch{RunMonitorKind.Single=>"단일 실행",RunMonitorKind.Repeat=>"반복 시험",RunMonitorKind.Batch=>"그룹/이어 실행",_=>"대기"};
        public string ElapsedText=>FormatTime(Elapsed);
        public string RemainingText=>Remaining is TimeSpan left?$"약 {FormatTime(left)} (완료 {EstimateSamples}회 평균 기반)":"미확정";
        public string LogText=>$"{LogScope} 메모리 로그 {(RecentLogCount is int n?n.ToString():"미확정")}건 · 전체 기록 세션 {Sessions}개";
        public string RetentionText=>$"CSV 보존 정책 {LinkLogFile.KeptDays}일 · 일일 파일 추가 저장 제한 기준 {LogDailyWriteThresholdBytes/(1024*1024)} MiB · 회전/누락 수 미계측";
        public static string FormatTime(TimeSpan duration)=>$"{(long)Math.Max(0,duration.TotalHours):00}:{duration.Minutes:00}:{duration.Seconds:00}";
    }

    internal sealed class RunMonitorTracker
    {
        private const int RecentLimit=20, SampleLimit=16;
        private readonly TimeProvider _time;
        private readonly Queue<RunMonitorAttempt> _recent=new();
        private readonly Queue<double> _samples=new();
        private long _started,_ended,_attemptStarted;
        private string? _attemptScenario;
        private bool _estimateAllowed;
        private int _total,_attempted,_succeeded,_failed,_cancelled,_interrupted,_unconfirmed,_skipped,_evidenceIssues;
        private RunMonitorKind _kind;
        private string _scope="";
        internal bool Active {get;private set;}
        internal bool StopRequested {get;private set;}
        internal RunMonitorTracker(TimeProvider time)=>_time=time;
        internal void Begin(RunMonitorKind kind,string scope,int total,int skipped,bool estimateAllowed)
        {
            _kind=kind;_scope=scope;_total=Math.Max(0,total);_skipped=Math.Max(0,Math.Min(skipped,_total));
            _attempted=_succeeded=_failed=_cancelled=_interrupted=_unconfirmed=_evidenceIssues=0;
            _recent.Clear();_samples.Clear();_attemptScenario=null;_estimateAllowed=estimateAllowed;
            _started=_ended=_time.GetTimestamp();Active=true;StopRequested=false;
        }
        internal void StartAttempt(string scenario)
        {
            if(!Active||_attemptScenario is not null||_attempted>=_total-_skipped)return;
            _attempted++;_attemptScenario=scenario;_attemptStarted=_time.GetTimestamp();
        }
        internal void RequestStop(){if(Active)StopRequested=true;}
        internal void CompleteAttempt(RunRecord? record,bool persisted,bool wireProblem,bool residual)
        {
            if(_attemptScenario is not string scenario)return;
            TimeSpan span=Since(_attemptStarted,_time.GetTimestamp());
            bool evidence=record?.IsOver==true&&persisted&&!wireProblem;
            if(!evidence)_evidenceIssues++;
            string outcome;
            if(record?.IsOver!=true){_unconfirmed++;outcome="미확인 (미완료)";}
            else if(record.Verdict==RunVerdict.Fail){_failed++;outcome="실패 (NG)";}
            else if(record.Verdict==RunVerdict.Stopped)
            {
                if(StopRequested&&record.Steps.Any(step=>step.Result==StepResult.Stopped&&step.Mark=="중지함")){_cancelled++;outcome="운영자 취소";}
                else {_interrupted++;outcome="중단";}
            }
            else if(record.Verdict==RunVerdict.Pass&&evidence&&!residual)
            {
                _succeeded++;outcome="성공 (PASS)";
                if(_estimateAllowed&&span.TotalSeconds>0){if(_samples.Count>=SampleLimit)_samples.Dequeue();_samples.Enqueue(span.TotalSeconds);}
            }
            else {_unconfirmed++;outcome=record.Verdict==RunVerdict.Pass?"PASS · 증거/잔류 확인 필요":"미확인";}
            if(_recent.Count>=RecentLimit)_recent.Dequeue();
            _recent.Enqueue(new(_attempted,scenario,outcome,span,evidence?"결과/로그 저장 확인":"저장 또는 완료 미확인"));
            _attemptScenario=null;
        }
        internal void End()
        {
            if(!Active)return;
            if(_attemptScenario is not null)CompleteAttempt(null,false,true,false);
            _ended=_time.GetTimestamp();Active=false;
        }
        internal RunMonitorSnapshot Snapshot()
        {
            long now=Active?_time.GetTimestamp():_ended;
            TimeSpan elapsed=_kind==RunMonitorKind.None?TimeSpan.Zero:Since(_started,now);
            TimeSpan? remaining=null;
            if(Active&&_kind==RunMonitorKind.Repeat&&_estimateAllowed&&!StopRequested&&_samples.Count>=3&&
                _failed+_cancelled+_interrupted+_unconfirmed==0)
            {
                // Actual observed complete rounds, conservatively include the active remainder.
                double average=_samples.Average();
                double seconds=average*Math.Max(0,_total-_attempted)+(_attemptScenario is null?0:Math.Max(0,average-Since(_attemptStarted,now).TotalSeconds));
                if(!double.IsInfinity(seconds)&&!double.IsNaN(seconds)&&seconds<=TimeSpan.MaxValue.TotalSeconds)remaining=TimeSpan.FromSeconds(seconds);
            }
            return new(){Kind=_kind,Scope=_scope,Active=Active,StopRequested=StopRequested,Total=_total,Attempted=_attempted,
                Running=_attemptScenario is null?0:1,Succeeded=_succeeded,Failed=_failed,Cancelled=_cancelled,Interrupted=_interrupted,Unconfirmed=_unconfirmed,
                Skipped=_skipped,EvidenceIssues=_evidenceIssues,Elapsed=elapsed,Remaining=remaining,EstimateSamples=_samples.Count,Current=_attemptScenario??"",Recent=_recent.Reverse().ToArray()};
        }
        private TimeSpan Since(long start,long end)=>end>=start?_time.GetElapsedTime(start,end):TimeSpan.Zero;
    }

    internal static class LiveRunRows
    {
        internal static IReadOnlyList<PlanRow> Update(ScenarioPlan? plan,RunRecord? record,IReadOnlyList<PlanRow> current)
        {
            if(plan is null||current.Count!=plan.Visible.Count)return BenchViewModel.BuildRows(plan,record);
            PlanRow[]? changed=null;
            for(int position=0;position<current.Count;position++)
            {
                PlanRow before=current[position];
                if(before.Index!=plan.Visible[position]||!ReferenceEquals(before.Step,plan.Scenario.Steps[before.Index]))
                    return BenchViewModel.BuildRows(plan,record);
                StepRecord? actual=record?.Of(before.Index);
                if(ReferenceEquals(before.ActualStep,actual))continue;
                changed??=current.ToArray();
                changed[position]=before with{Time=actual?.Time??before.Step.Time,Verdict=actual?.Result.ToString()??"",ActualStep=actual,
                    Actual=actual is null?"":$"{actual.Why}\n{actual.Note}\n{string.Join("\n",actual.Checks.Select(check=>$"{check.Name}: {check.Expected} → {check.Actual} ({check.State})"))}"};
            }
            return changed is null?current:changed;
        }
    }
}