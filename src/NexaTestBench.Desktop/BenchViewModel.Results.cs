using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Design;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    public sealed record ResultDisplay(ResultRow Row)
    {
        public string Id=>Row.Scenario.Id;
        public string Name=>Row.Scenario.Name;
        public string Verdict=>ResultTable.NameOf(Row.Verdict);
        public VisualTone Tone=>StateMark.ToneOf(Row.Verdict);
        public string Time=>Row.Last is { } run?ResultTable.SpanOf(run):"";
        public string Reason=>Row.Trouble ?? Row.More;
        public string Order=>TableMemory.OrderOf(Id);
        public double? Seconds=>Row.Last is { } run?ResultTable.LengthOf(run):null;
    }
    public sealed record ResultChoice(ResultFilter Filter) { public string Name=>ResultTable.NameOf(Filter); }
    public sealed record ResultStepDisplay(ResultItem Item)
    {
        public int Number=>Item.Position;
        public string Round=>(Item.Round+1).ToString();
        public string Name=>StepText.NameOf(Item.Step,Item.Plan.Profile);
        public string Verdict=>Item.Record is { Result:StepResult.Unchecked,Mark:"SKIP" }?"SKIP · 확인 못 함":ResultTable.ResultTextOf(Item.Result,Item.Kind);
        public VisualTone Tone=>StateMark.ToneOf(Item.Result);
        public string Want=>Item.Want;
        public string Got=>Item.Got;
        public string Limit=>Item.Used;
        /// <summary>표에 다 보이지 않는 것. 사유, 다른 값, 확인할 것, 적은 메모.</summary>
        public string Detail=>string.Join("\n",new[]{Item.Record.Why}
            .Concat(Item.Record.Checks.Select(check=>$"{check.Name}: 기대 {ResultTable.ValueOf(check.Expected)}, 실제 {ResultTable.ValueOf(check.Actual)} · {ResultTable.CheckStateOf(check.State)}"))
            .Concat(new[]{TroubleHelp.Of(Item.Record.Mark) is { } trouble?$"확인할 것: {trouble.Action}":null,Item.Record.Note is { Length:>0 } note?$"메모: {note}":null})
            .Where(line=>!string.IsNullOrEmpty(line)));
    }
    public sealed partial class BenchViewModel
    {
        private RunSession? _selectedSession;
        private ResultChoice _resultFilter=new(NexaTestBench.Runs.ResultFilter.All);
        private ResultDisplay? _selectedResult;
        private ResultStepDisplay? _selectedResultStep;
        private string _sessionFilter="";
        private IReadOnlyList<ResultDisplay> _results=Array.Empty<ResultDisplay>();
        private IReadOnlyList<ResultStepDisplay> _resultSteps=Array.Empty<ResultStepDisplay>();
        private bool _refreshingResult;
        public IReadOnlyList<RunSession> Sessions=>Profile is null || Mode is null ? Array.Empty<RunSession>() : _book.Sessions
            .Where(session=>session.Profile.Id==Profile.Profile.Id && session.Mode.Id==Mode.Id && session.Matches(SessionFilter)).Reverse().ToArray();
        public RunSession? SelectedSession
        {
            get=>_selectedSession;
            set { if(_refreshingResult || ReferenceEquals(_selectedSession,value))return; _selectedSession=value;_selectedResult=null;_selectedResultStep=null;RefreshResultView(); }
        }
        public string SessionFilter {get=>_sessionFilter;set{_sessionFilter=value;RefreshResults();}}
        public IReadOnlyList<ResultChoice> ResultFilters {get;}=ResultTable.Filters.Select(filter=>new ResultChoice(filter)).ToArray();
        public ResultChoice ResultFilter {get=>_resultFilter;set{if(_refreshingResult || value is null || value==_resultFilter)return;_resultFilter=value;RefreshResultView();}}
        public IReadOnlyList<ResultDisplay> Results=>_results;
        public ResultDisplay? SelectedResult
        {
            get=>_selectedResult;
            set
            {
                if(_refreshingResult || ReferenceEquals(_selectedResult,value))return;
                if(value is not null && !_results.Contains(value))return;
                _selectedResult=value;
                _selectedResultStep=null;
                RebuildResultSteps();
                _refreshingResult=true;
                try { NotifyMany(nameof(SelectedResult),nameof(ResultSteps),nameof(SelectedResultStep),nameof(ResultDetail),nameof(ResultTimes),nameof(ResultTalk),nameof(HasSelectedRun),nameof(ShowRunLock)); }
                finally { _refreshingResult=false; }
            }
        }
        public IReadOnlyList<ResultStepDisplay> ResultSteps=>_resultSteps;
        public ResultStepDisplay? SelectedResultStep
        {
            get=>_selectedResultStep;
            set
            {
                if(_refreshingResult || ReferenceEquals(_selectedResultStep,value))return;
                if(value is not null && !_resultSteps.Contains(value))return;
                _selectedResultStep=value;Notify();Notify(nameof(ResultDetail));
            }
        }
        public string ResultDetail=>SelectedSession is null?"시험 기록을 선택하거나 시험을 실행하세요."
            : SelectedResult is null?"선택한 필터에 결과가 없습니다. 다른 결과 필터를 선택하세요."
            : SelectedResult.Row.Last is null?"이 시나리오는 아직 시험하지 않았습니다."
            : SelectedResultStep is null?"표시할 판정 단계가 없습니다. 필터를 확인하세요."
            : !string.IsNullOrEmpty(SelectedResultStep.Detail)?SelectedResultStep.Detail
            : SelectedResultStep.Got.Length>0?SelectedResultStep.Got:"기록된 비교 값이나 상세 사유가 없습니다.";

        private void RebuildResultSteps()
        {
            var previous=_selectedResultStep?.Item;
            _resultSteps=_selectedResult?.Row.Items.Select(item=>new ResultStepDisplay(item)).ToArray() ?? Array.Empty<ResultStepDisplay>();
            _selectedResultStep=_resultSteps.FirstOrDefault(step=>previous is not null && ReferenceEquals(step.Item.Run,previous.Run) && step.Item.Index==previous.Index)
                ?? _resultSteps.FirstOrDefault(step=>step.Item.Result==StepResult.Fail)
                ?? _resultSteps.FirstOrDefault();
        }
        /// <summary>고른 단계나 고른 시험이 OK로 끝나지 않았으면 그 원인과 할 일.</summary>
        internal Trouble? SelectedTrouble=>TroubleHelp.Of(SelectedResultStep?.Item.Record.Mark) ?? TroubleHelp.Of(SelectedResult?.Row.Last);
        public string? CompareLock=>CanCompareSession?null:HasSession?"다른 시험 기록 필요":"시험 기록 필요";
        public string? ShowRunLock=>HasSelectedRun?null:"시험한 시나리오 선택 필요";
        public IReadOnlyList<StepTimes> ResultTimes=>SelectedResult is { } result ? ResultTable.TimesOf(result.Row.Runs):Array.Empty<StepTimes>();
        internal string? SelectedWirePath=> (SelectedResultStep?.Item.Run ?? SelectedResult?.Row.Last) is { } record && _book.WireOf(record) is string path && File.Exists(path)?path:null;
        public string ResultTalk=>SelectedResult?.Row.Last is { } run?string.Join("\n",ResultTable.TalkOf(run)):"";
        public string ResultSummary=>SelectedSession is { } session?ResultTable.TallyOf(session).Text:"시험 기록 없음";
        public StateMark? ResultMark=>SelectedSession is { } session?StateMark.Of(ResultTable.TallyOf(session)):null;
        /// <summary>기록이 있어야 저장, 삭제, 내보내기를 할 수 있다.</summary>
        public bool HasSession=>SelectedSession is not null;
        public bool CanCompareSession=>HasSession && Sessions.Count>1;
        /// <summary>차트에 보일 시험이 있는지. 시험하지 않은 시나리오에는 없다.</summary>
        public bool HasSelectedRun=>SelectedResult?.Row.Last is not null;

        private void RefreshResults()
        {
            var sessions=Sessions;
            RunSession? selected=SelectedSession is not null && sessions.Contains(SelectedSession)?SelectedSession:sessions.FirstOrDefault();
            if(!ReferenceEquals(_selectedSession,selected)){_selectedResult=null;_selectedResultStep=null;}
            _selectedSession=selected;
            _refreshingResult=true;
            try { NotifyMany(nameof(Sessions),nameof(SessionFilter)); }
            finally { _refreshingResult=false; }
            RefreshResultView();
        }
        /// <summary>시나리오 ID마다 마지막 시험의 판정. 지금 결과를 쌓는 기록에서만 찾는다.</summary>
        public IReadOnlyDictionary<string,StateMark> ScenarioMarks { get; private set; }=new Dictionary<string,StateMark>();
        private Dictionary<string,StateMark> MarksOf()
        {
            var marks=new Dictionary<string,StateMark>(StringComparer.Ordinal);
            if(Profile is null || Mode is null)return marks;
            foreach(Scenario scenario in Scenarios)
                if(_book.LastOf(Profile.Profile,Mode,scenario) is { } run)marks[scenario.Id]=StateMark.Of(run);
            return marks;
        }
        private void RefreshResultView()
        {
            ScenarioMarks=MarksOf();
            string? previous=_selectedResult?.Id;
            _results=SelectedSession is { } session?ResultTable.RowsOf(session,ResultFilter.Filter).Select(row=>new ResultDisplay(row)).ToArray():Array.Empty<ResultDisplay>();
            _selectedResult=_results.FirstOrDefault(row=>row.Id==previous)
                ?? _results.Where(row=>row.Row.Last is not null).OrderByDescending(row=>row.Row.Last!.StartedAt).FirstOrDefault()
                ?? _results.FirstOrDefault();
            if(_selectedResult?.Id!=previous)_selectedResultStep=null;
            RebuildResultSteps();
            _refreshingResult=true;
            try
            {
                NotifyMany(nameof(ScenarioMarks),nameof(SelectedSession),nameof(ResultFilter),nameof(Results),nameof(ResultSummary),nameof(ResultMark),nameof(HasSession),nameof(CanCompareSession),nameof(CompareLock),nameof(ShowRunLock),nameof(HasSelectedRun),
                    nameof(SelectedResult),nameof(ResultSteps),nameof(SelectedResultStep),nameof(ResultDetail),nameof(ResultTimes),nameof(ResultTalk));
            }
            finally { _refreshingResult=false; }
        }        public string ResultCsv()=>SelectedSession is { } session?CsvText.Build(ResultTable.CsvHeaders,ResultTable.CsvRows(session,ResultFilter.Filter)):"";
        public string ResultHtml()=>SelectedSession is { } session?ResultReport.Html(session,ResultFilter.Filter):"";
        public string? ResultFileName(string extension)=>SelectedSession is { } session?ResultTable.FileNameOf(session,ResultFilter.Filter,extension):null;
        public SessionComparison? CompareSession(RunSession other)=>SelectedSession is { } selected && other!=selected?SessionComparison.Of(selected,other):null;
        public void NewSession()
        {
            if(!CanChangeSelection || Profile is null || Mode is null)return;
            SelectedSession=_book.Start(Profile.Profile,Mode,_desk.Time.GetLocalNow());
            RefreshResults();
        }
        public bool SaveMetadata()
        {
            if(SelectedSession is not { } session || IsRunning)return false;
            if(_book.Save(session) is string error){Notice=error;return false;}
            RefreshResults();return true;
        }
        /// <summary>저장하지 못한 결과를 한 번 더 저장해 보고, 그래도 남으면 버리고 닫을지 묻는다. 닫아도 되면 true.</summary>
        internal bool MayLoseUnsaved()
        {
            string? problem=null;
            foreach(RunSession session in _book.Unsaved)problem=_book.Save(session) ?? problem;
            IReadOnlyList<RunSession> unsaved=_book.Unsaved;
            if(problem is null || unsaved.Count==0)return true;
            Notice=problem;
            return Confirm("저장하지 않고 닫기",$"저장하지 못한 시험 기록 {unsaved.Count}개: {string.Join(", ",unsaved.Select(session=>session.Name))}\n{problem}\n닫으면 마지막 저장 뒤의 내용은 사라집니다. 사유를 해결한 뒤 다시 닫으면 저장합니다.\n저장하지 않고 닫을까요?");
        }
        public void ImportResult(string path)=>TryImportResult(path);
        internal bool TryImportResult(string path,bool includeWireRecords=true)
        {
            if(!CanChangeSelection)return false;
            var result=_book.Import(path,Profiles.Select(source=>source.Profile),includeWireRecords);
            if(result.Session is not { } session){Notice=result.Problem ?? "";return false;}
            var source=Profiles.FirstOrDefault(p=>p.Profile.Id==session.Profile.Id);
            if(source is not null)
            {
                Profile=source;Mode=Modes.FirstOrDefault(mode=>mode.Id==session.Mode.Id);
            }
            SessionFilter="";SelectedSession=session;RefreshResults();
            // 기록은 가져왔고 통신 기록만 빠졌을 때에도 알린다.
            Notice=result.Problem ?? "";
            return true;
        }
        public void DeleteSession()
        {
            if(!CanChangeSelection || SelectedSession is not { } session || !Confirm("시험 기록 삭제",$"{session.FullName}\n이 기록을 삭제할까요?"))return;
            if(_book.Remove(session,File.Delete) is string problem)Notice=problem;
            _selectedSession=null;RefreshResults();
        }
        public bool ShowResultChart()
        {
            if(!CanChangeSelection)return false;
            RunRecord? run=SelectedResultStep?.Item.Run ?? SelectedResult?.Row.Last;
            if(run is null)return false;
            var source=Profiles.FirstOrDefault(p=>p.Profile.Written==run.Plan.Profile.Written);
            if(source is null){Notice="이 기록의 원래 프로필 버전을 열어야 차트에 표시할 수 있습니다.";return false;}
            int? index=SelectedResultStep?.Item.Index;
            Profile=source; Mode=Modes.FirstOrDefault(mode=>mode.Id==run.Plan.Mode.Id);Scenario=Scenarios.FirstOrDefault(s=>s.Id==run.Plan.Scenario.Id);
            Record=run;UpdatedRun();if(index is int found)SelectedRow=Rows.FirstOrDefault(row=>row.Index==found);
            return true;
        }
    }
}
