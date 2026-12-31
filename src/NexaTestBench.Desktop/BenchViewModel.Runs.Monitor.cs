using System;
using System.Linq;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        private RunMonitorTracker? _monitor;
        private RunMonitorTracker Monitor=>_monitor??=new(_desk.Time);
        private void BeginMonitor(RunMonitorKind kind,string scope,int total,int skipped,ScenarioPlan? plan=null)
        {
            bool estimate=kind==RunMonitorKind.Repeat&&CanEstimateRepeat(plan);
            Monitor.Begin(kind,scope,total,skipped,estimate);
        }
        internal static bool CanEstimateRepeat(ScenarioPlan? plan)=>plan is not null&&!RequiresStartConfirmation(plan,true)&&!plan.Visible.Any(index=>plan.KindOf(index)==StepKind.Manual);
        private string MonitorScope(ScenarioPlan? plan)=>plan is null?"시나리오 선택 없음":$"{plan.Profile.Id} / {plan.Mode.Name} · {plan.Scenario.Id} {plan.Scenario.Name}";
        // Read-only owner-thread projection. Never starts a transport or reads files.
        public RunMonitorSnapshot CaptureRunMonitor()
        {
            var snapshot=Monitor.Snapshot();
            var plan=_run?.Plan;
            var items=plan is null?Links.Select(row=>row.Item).ToArray():RunLinks(plan);
            var profile=plan?.Profile??Profile?.Profile;
            return snapshot with
            {
                Current=plan is not null?$"{plan.Scenario.Id} {plan.Scenario.Name} · {(PositionText)} · {RunStatus}":snapshot.Active?"다음 시험 준비 / 시작 확인":snapshot.Current,
                Links=items.Take(64).Select(item=>new RunMonitorLink(item.Setup.Link.Name,item.Setup.Link.Kind??"미정",State(item))).ToArray(),
                OtherLinks=Math.Max(0,items.Length-64),
                LinkScope=plan is not null?"실행 대상 실제 연결":"현재 선택의 연결 상태 (과거 결과와 별도)",
                RecentLogCount=profile is null?null:_desk.LogOf(profile).Count(),Sessions=_book.Sessions.Count,
                LogScope=plan is not null?"실행 대상 프로필":"현재 선택 프로필 (과거 판정과 별도)",
                LogDailyWriteThresholdBytes=_logFile.MaximumBytes,Resources=RunMonitorResources.Read()
            };
            static string State(LinkItem item)=>item.Setup.Role==LinkRole.None?"대상 제외":item.Status.State switch
            {
                ConnectionState.Connected=>"연결됨",ConnectionState.Waiting=>item.Setup.Role==LinkRole.Listen?"접속 대기":"연결 시도",
                ConnectionState.Lost=>"연결 끊김",ConnectionState.Failed=>"연결 실패",_=>"연결 안 됨"
            };
        }
    }
}