using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>결과 화면을 열고, 기록을 저장하고, 보고서와 CSV를 만든다.</summary>
internal sealed partial class MainWindow
{
    private const string ResultTab = "result";
    private const string ReportFilter = "HTML 보고서 (*.html)|*.html", CsvFilter = "CSV 파일 (*.csv)|*.csv", RecordFilter = "시험 기록 (*.json)|*.json";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 800 };
    private readonly StatusTextWidget _savedNote = new() { Tone = VisualTone.Neutral, AutoEllipsis = true, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 12, 0) };

    private readonly System.Windows.Forms.Timer _logTimer = new() { Interval = 1000 };
    private readonly LinkLogFile _logFile;

    private (RunSession Session, RunRecord Record, string Text)? _fresh;
    private string? _savedText;
    private RunSession? _editing;

    internal ResultView Results => _resultView;

    /// <summary>저장할 파일을 고르는 방법. 파일 종류와 처음 이름을 받아 고른 경로를, 그만두면 null을 돌려준다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<string, string, string?> SaveAs { get; set; }

    /// <summary>저장한 보고서를 여는 방법.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<string> OpenFile { get; set; } = path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    internal string SavedText => _savedNote.Text;

    /// <summary>비교하는 창을 띄우고 닫힐 때까지 기다린다. 시험에서는 바꿔 쓴다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<CompareWindow> RunCompare { get; set; }

    /// <summary>보는 기록을 같은 시험 방식의 다른 기록과 비교한다. 시험 중에는 답을 가리지 않게 열지 않는다.</summary>
    private void CompareSessions()
    {
        if (_run is not null || _resultView.Session is not RunSession session || _resultView.Others is not { Count: > 0 } others) return;
        using var compare = new CompareWindow(session, others, _theme.Mode);
        RunCompare(compare);
    }

    /// <summary>로그를 비교하는 창을 띄우고 닫힐 때까지 기다린다. 시험에서는 바꿔 쓴다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<TraceWindow> RunLogCompare { get; set; }

    /// <summary>통신 로그 두 개를 비교한다. 보고 있는 시험에 오간 메시지의 기록이 있으면 시험 로그에 넣어 둔다.</summary>
    private void CompareLogs()
    {
        if (_run is not null || _plan is null) return;
        RunSession? session = _resultView.Session;
        (Profile profile, TestMode mode) = session is null ? (_plan.Profile, _plan.Mode) : (session.Profile, session.Mode);
        (string, string)? test = _resultView.ShownRun is RunRecord run && _book.WireOf(run) is string wire && File.Exists(wire)
            ? (wire, $"{run.Plan.Scenario.Id} {run.Plan.Scenario.Name}, {RunSession.WhenOf(run.StartedAt, _desk.Time)}{run.StartedAt.ToString(":ss", CultureInfo.InvariantCulture)} 시험") : null;
        using var compare = new TraceWindow(profile, mode, test, _theme.Mode) { SaveReport = html => SaveLogReport(profile, html) };
        // 로그의 한 시점부터 재생한 시험이면 기준 로그도 같은 범위만 봐야 앞의 일이 빠진 것으로 나오지 않는다.
        if (_resultView.ShownRun?.Plan.Scenario is { Replay: true } replayed) compare.Base.Between(replayed.LogSince, replayed.LogUntil);
        RunLogCompare(compare);
    }

    private string? SaveLogReport(Profile profile, string html)
    {
        if (SaveAs(ReportFilter, $"{profile.Id}-로그비교-{_desk.Time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.html") is not string path) return null;
        if (Write(path, html, "보고서") is string problem) return problem;
        return $"보고서 저장됨{(Opens(path) ? "." : ". 웹 브라우저로 열지 못함.")} 글라스와 LOT 번호 포함. 밖으로 보내기 전에 확인.";
    }

    private bool Opens(string path)
    {
        try
        {
            OpenFile(path);
            return true;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return false;
        }
    }

    private string? ChooseFile(string filter, string name)
    {
        using var dialog = new SaveFileDialog { Title = "저장", Filter = filter, FileName = name, OverwritePrompt = true };
        // 비교 창이 떠 있을 때 이 창에 붙이면, 닫힐 때 이 창이 먼저 눌리게 된다.
        return dialog.ShowDialog(ActiveForm ?? this) == DialogResult.OK ? dialog.FileName : null;
    }

    private void WireResults()
    {
        _resultView.BlockOf = session => _run is not null ? "시험이 끝난 뒤 볼 수 있습니다."
            : !ReferenceEquals(session.Profile, _plan?.Profile) ? $"시험할 때 쓴 프로필({session.Profile.Version ?? "버전 없음"})을 열면 볼 수 있습니다."
            : null;
        _resultView.Changed += () =>
        {
            _savedText = null;
            ShowResultFoot();
        };
        _resultView.Picked += () =>
        {
            _savedText = null;
            if (_fresh is { } fresh && fresh.Session == _resultView.Session && _resultView.Pick?.Split('/')[0] == fresh.Record.Plan.Scenario.Id) _fresh = null;
            ShowResultFoot();
        };
        _resultView.Edited += session =>
        {
            _editing = session;
            _saveTimer.Stop();
            _saveTimer.Start();
        };
        _saveTimer.Tick += (_, _) => SaveEdited();
        _resultView.NewAsked += StartSession;
        _resultView.ImportAsked += () => { if (PickRecord() is string path) ImportRecord(path); };
        _resultView.DeleteAsked += DeleteSession;
        _resultView.ChartAsked += ShowRecordChart;
        _resultView.ScenarioAsked += scenario =>
        {
            if (_run is null && scenario is not null && _plan?.Profile.Scenarios.Contains(scenario) == true) ShowScenario(scenario);
            ShowTab(ScenarioTab);
        };
    }

    /// <summary>끝난 시험을 기록에 넣고 저장한다. 결과 화면을 보는 중이면 보던 것을 바꾸지 않고 알리기만 한다.</summary>
    private void KeepResult(RunRecord record)
    {
        RunSession session = _book.Add(record);
        SaveSession(session);
        Scenario scenario = record.Plan.Scenario;
        // 창이 가장 좁을 때도 단추 옆에 다 보이게 짧게 적는다.
        string text = $"{scenario.Id} 시험 완료. 결과 {StepText.Of(record.Verdict)}.";
        if (_tabs.SelectedTabId == ResultTab && _resultView.Session is not null)
        {
            (_fresh, _savedText) = ((session, record, text), null);
            _resultView.Draw();
        }
        else
        {
            _fresh = null;
            _resultView.Open(session, scenario.Id);
        }
    }

    private void SaveSession(RunSession session)
    {
        if (_book.Save(session) is string problem) ShowNotice(problem, VisualTone.Danger);
    }

    private void SaveEdited()
    {
        _saveTimer.Stop();
        if (_editing is null) return;
        SaveSession(_editing);
        _editing = null;
    }

    /// <summary>새 기록을 만든다. 결과를 넣을 기록이 비어 있으면 그것을 연다.</summary>
    private void StartSession()
    {
        if (_run is not null || _plan is null) return;
        RunSession session = _book.Start(_plan.Profile, _plan.Mode, _desk.Time.GetLocalNow());
        if (session.File is null) SaveSession(session);
        _resultView.Open(session);
        ShowRunState();
    }

    /// <summary>가져올 기록 파일을 고르는 방법. 그만두면 null을 돌려준다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<string?> PickRecord { get; set; }

    private string? ChooseRecord()
    {
        using var dialog = new OpenFileDialog { Title = "시험 기록 가져오기", Filter = RecordFilter };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    /// <summary>저장하지 못한 결과를 한 번 더 저장해 보고, 그래도 남으면 버리고 닫을지 묻는다. 닫아도 되면 true.</summary>
    private bool MayLoseUnsaved()
    {
        SaveEdited();
        string? problem = null;
        foreach (RunSession session in _book.Unsaved) problem = _book.Save(session) ?? problem;
        IReadOnlyList<RunSession> unsaved = _book.Unsaved;
        if (problem is null || unsaved.Count == 0) return true;
        ShowNotice(problem, VisualTone.Danger);
        using var card = new QuestionCard($"저장하지 못한 시험 기록이 {unsaved.Count}개 있습니다. 저장하지 않고 닫을까요?", $"{problem}\n마지막 저장 뒤의 내용은 사라집니다. 사유를 해결한 뒤 다시 닫으면 저장합니다.",
            [.. unsaved.Select((session, index) => new PropertyListItem(index == 0 ? "시험 기록" : string.Empty, $"{session.Name} · 시험 {session.Runs.Count}번"))],
            [], "저장하지 않고 닫기") { IsDangerous = true };
        return Ask(card);
    }

    /// <summary>다른 PC나 명령줄에서 시험한 기록의 사본을 만들고 연다. 가져오지 못하면 까닭을 알리고 보던 것을 그대로 둔다. 통신 기록만 빠졌으면 연 다음에 알린다.</summary>
    internal bool ImportRecord(string path)
    {
        if (!_open.Enabled) return false;
        (RunSession? session, bool had, string? problem) = RunBook.RecordIn(path) is string record ? _book.Import(record, _profiles)
            : (null, false, "시험 기록이 아닙니다. 명령줄 시험의 결과 폴더에서는 result.json을 고르세요.");
        if (session is null)
        {
            ShowNotice($"가져오지 못한 기록: {Path.GetFileName(path)}\n{problem}", VisualTone.Danger);
            return false;
        }

        ShowNotice(null, VisualTone.Info);
        // 다른 프로그램이나 시험 방식의 기록이면 그것으로 바꿔야 목록에 보인다.
        _profilePicker.SelectedIndex = _profiles.FindIndex(profile => profile.Id == session.Profile.Id);
        _modePicker.SelectedValue = session.Mode.Id;
        _resultView.Open(session);
        ShowTab(ResultTab);
        ShowSaved(had ? $"이미 있는 기록이라 그것을 엽니다. {session.Name}" : $"{session.Name} 기록의 사본을 저장했습니다. {(problem is null ? "새로 시험한 결과는 여기에 넣지 않습니다." : "통신 기록은 일부 빠졌습니다.")}");
        if (problem is not null) ShowNotice(problem, VisualTone.Warning);
        return true;
    }

    /// <summary>파일을 버리는 방법. 잘못 지웠을 때 되찾을 수 있게 휴지통으로 옮긴다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<string> Discard { get; set; } = path =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

    /// <summary>보는 기록을 묻고 지운다.</summary>
    private void DeleteSession()
    {
        if (_run is not null || _resultView.Session is not RunSession session) return;
        ResultTally tally = ResultTable.TallyOf(session);
        var facts = new List<PropertyListItem>
        {
            new("시험 기록", session.Name),
            new("결과", session.Runs.Count == 0 ? "시험한 것이 없습니다." : $"{tally.OverallText} · 시험 {session.Runs.Count}번"),
        };
        if (session.Equipment.Length > 0) facts.Add(new("설비 번호", session.Equipment));
        if (session.Tester.Length > 0) facts.Add(new("시험자", session.Tester));
        using var card = new QuestionCard("이 시험 기록을 삭제할까요?", "파일은 휴지통으로 옮깁니다. 따로 저장한 보고서와 CSV는 그대로 남습니다.", facts, [], "삭제") { IsDangerous = true };
        if (!Ask(card) || _run is not null) return;
        // 적다 만 메모가 지운 파일을 다시 만들지 않게 먼저 저장한다.
        if (_editing == session) SaveEdited();
        if (_book.Remove(session, Discard) is string problem)
        {
            ShowNotice(problem, VisualTone.Danger);
            return;
        }

        if (_fresh?.Session == session) _fresh = null;
        if (_record is not null && session.Runs.Contains(_record)) ShowScenario(_plan!.Scenario);
        _resultView.Forget();
        ShowRunState();
        ShowSaved($"{session.Name} 기록을 휴지통으로 옮겼습니다.");
        _resultView.Main.Select();
    }

    /// <summary>화면에 보이는 연결 기록을 오래된 것부터 CSV로 저장한다.</summary>
    private void SaveLog()
    {
        if (_plan is null) return;
        LinkLogEntry[] entries = [.. _linkView.Entries.Reverse()];
        if (entries.Length == 0) return;
        string csv = "\uFEFF" + GridCsvExporter.BuildCsv(["시각", "연결", "내용"],
            [.. entries.Select(entry => new[] { entry.At.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture), entry.Who, entry.Text })]);
        if (SaveAs(CsvFilter, $"{_plan.Profile.Id}-연결기록-{_desk.Time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.csv") is not string path) return;
        string? problem = Write(path, csv, "연결 기록");
        ShowNotice(problem ?? $"{(_linkView.IsSearching ? "찾은 " : string.Empty)}연결 기록 {entries.Length}줄을 저장했습니다. {Path.GetFileName(path)}", problem is null ? VisualTone.Success : VisualTone.Danger);
    }

    /// <summary>모아 둔 연결 기록을 파일에 적는다.</summary>
    internal void FlushLog()
    {
        _logTimer.Stop();
        if (_logFile.Flush() is string problem && !IsDisposed) ShowNotice(problem, VisualTone.Warning);
    }

    /// <summary>화면에 알리지 않고 적기만 한다. 어느 스레드에서나 부를 수 있다.</summary>
    internal void KeepLog() => _logFile.Flush();

    private void OpenLogFolder()
    {
        FlushLog();
        try
        {
            Directory.CreateDirectory(_logFile.Folder);
            OpenFile(_logFile.Folder);
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        {
            ShowNotice($"폴더를 열지 못했습니다. {_logFile.Folder}", VisualTone.Danger);
        }
    }

    /// <summary>시험한 기록을 시나리오 화면의 차트로 보인다.</summary>
    private void ShowRecordChart(RunRecord record, int position)
    {
        if (_run is not null || !ReferenceEquals(record.Plan.Profile, _plan?.Profile)) return;
        ShowPlan(record.Plan, record);
        ShowTab(ScenarioTab);
        ShowStep(position);
        _chart.Select();
    }

    /// <summary>차트에 보이는 바로 그 시험을 결과 화면에서 연다. 아직 보지 않은 다른 새 결과가 있으면 알림은 남긴다.</summary>
    private void ShowResultOf()
    {
        if (_record is not RunRecord record || _book.Sessions.FirstOrDefault(session => session.Runs.Contains(record)) is not RunSession session) return;
        var fresh = _fresh;
        int round = session.RunsOf(record.Plan.Scenario).ToList().IndexOf(record);
        _resultView.Open(session, record.Plan.Scenario.Id, round);
        _fresh = fresh?.Record == record ? null : fresh;
        ShowTab(ResultTab);
    }

    private void SeeFresh()
    {
        if (_fresh is not { } fresh) return;
        _fresh = null;
        _resultView.Open(fresh.Session, fresh.Record.Plan.Scenario.Id);
        _openReport.Select();
    }

    /// <summary>보고서를 저장하고 기본 웹 브라우저로 연다. 연 때의 내용과 파일 이름을 쓴다.</summary>
    private void SaveReport()
    {
        if (_resultView.Session is not RunSession session || session.Runs.Count == 0) return;
        ResultFilter filter = _resultView.Filter;
        string html = ResultReport.Html(session, filter);
        if (SaveAs(ReportFilter, ResultTable.FileNameOf(session, filter, "html")) is not string path) return;
        if (Write(path, html, "보고서") is string problem)
        {
            ShowSaved(problem);
            return;
        }

        ShowSaved($"{Only(filter)}보고서를 저장{(Opens(path) ? "하고 웹 브라우저로 열었습니다." : "했지만 열지 못했습니다.")} {Path.GetFileName(path)}");
    }

    /// <summary>전체는 모든 회차의 모든 단계를, 거른 것은 화면에 보이는 판정 항목을 저장한다.</summary>
    private void SaveCsv()
    {
        if (_resultView.Session is not RunSession session || session.Runs.Count == 0) return;
        ResultFilter filter = _resultView.Filter;
        string csv = "﻿" + GridCsvExporter.BuildCsv(ResultTable.CsvHeaders, ResultTable.CsvRows(session, filter));
        if (SaveAs(CsvFilter, ResultTable.FileNameOf(session, filter, "csv")) is not string path) return;
        ShowSaved(Write(path, csv, "CSV") ?? $"{Only(filter)}CSV를 저장했습니다. {Path.GetFileName(path)}");
    }

    /// <summary>거른 것만 저장했으면 무엇을 담았는지 알림 앞에 적는 말.</summary>
    private static string Only(ResultFilter filter) => filter == ResultFilter.All ? string.Empty : $"{ResultTable.NameOf(filter)}만 담은 ";

    private static string? Write(string path, string text, string what)
    {
        try
        {
            File.WriteAllText(path, text, Utf8);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"{Korean.Josa(what, "을", "를")} 저장하지 못했습니다. {error.Message}";
        }
    }

    private void ShowSaved(string text)
    {
        _savedText = text;
        ShowResultFoot();
    }

    /// <summary>결과 화면 아래쪽의 알림과 단추를 지금 상태에 맞춘다.</summary>
    private void ShowResultFoot()
    {
        if (_plan is null) return;
        bool running = _run is not null;
        RunSession? session = _resultView.Session;
        ResultFilter filter = _resultView.Filter;
        bool all = filter == ResultFilter.All;
        _openReport.AccessibleDescription = _saveCsv.AccessibleDescription = all ? null : $"{ResultTable.NameOf(filter)}만 담습니다.";
        _openReport.Visible = _saveCsv.Visible = session is not null;
        _openReport.Enabled = _saveCsv.Enabled = session?.Runs.Count > 0;
        _compare.Visible = !running && _resultView.Others.Count > 0;
        _compareLogs.Visible = !running;
        _seeNew.Visible = _fresh is not null;
        _backRun.Visible = running || LeftOn is not null;
        _backRun.Text = running ? "시험 화면 열기" : "시나리오 열기";
        RunSession? current = _book.Current(_plan.Profile, _plan.Mode);
        _savedNote.Text = IsAsking ? $"{_plan.Scenario.Id} 시험이 답을 기다립니다."
            : LeftOn is not null && !running ? $"켜 둔 신호 {LeftOn.Names.Count}개가 {(LeftOn.StillOn ? "아직 ON입니다." : "남았습니다.")}"
            : _savedText ?? _fresh?.Text
            ?? (!all && session is not null ? $"보고서와 CSV에 {ResultTable.ScopeOf(session, filter)}만 담습니다."
            : current is not null ? $"시험 결과는 {current.Name} 기록에 자동으로 저장됩니다."
            : "시험을 시작하면 새 기록을 만들고 자동으로 저장합니다.");
        _resultView.Locked = running;
    }

    private ChromeBandWidget BuildResultFoot()
    {
        ChromeBandWidget band = Band(DockStyle.Bottom, FootHeight, ChromeEdge.Top, stretched: 0, _savedNote, _seeNew, _backRun, _compare, _compareLogs, _saveCsv, _openReport);
        _savedNote.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        band.Visible = false;
        return band;
    }
}
