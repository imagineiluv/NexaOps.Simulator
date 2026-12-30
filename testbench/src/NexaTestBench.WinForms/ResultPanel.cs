using System.Globalization;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>결과 화면의 오른쪽 설명. 고른 시나리오의 결과나 판정 항목 하나를 자세히 보인다.</summary>
internal sealed class ResultPanel : DetailPanel
{
    private readonly StatusTextWidget _caption = Quiet(MainWindow.CaptionFont);
    private readonly StatusTextWidget _title = Heading();
    private readonly SelectWidget _round = new() { MouseWheelBehavior = MouseWheelBehavior.Never };
    private readonly InputField _roundField;
    private readonly CompareGrid _compare = new();
    private readonly PropertyListWidget _items = new() { AccessibleName = "결과 설명" };
    private readonly StatusTextWidget _compareTitle = Heading("기대와 실제");
    private readonly CompareGrid _failCompare = new();
    private readonly PropertyListWidget _expected = new() { AccessibleName = "기대와 실제" };
    private readonly StatusTextWidget _timesTitle = Heading("모든 회차의 단계별 시간");
    private readonly PropertyListWidget _times = new() { AccessibleName = "모든 회차의 단계별 시간" };
    private readonly ButtonWidget _chart;
    private readonly StatusTextWidget _chartNote = Quiet(MainWindow.TextFont);
    private readonly ExpansionPanelWidget _talk = new() { Title = "통신 기록", Expanded = false, BorderStyle = BorderStyle.None };
    private readonly TextFieldWidget _talkText = new()
    {
        AccessibleName = "통신 기록", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Horizontal,
        Font = WidgetTypography.Get(WidgetTextRole.Caption, WidgetTextWeight.Regular, WidgetTextFamily.Monospace),
    };

    private IReadOnlyList<RunRecord> _runs = [];
    private bool _filling;
    private Action? _open;

    public ResultPanel()
    {
        _title.AccessibleName = "고른 결과";
        _roundField = new InputField("시험 회차", _round);
        _chart = MainWindow.Command("차트에서 보기", () => _open?.Invoke());
        _chart.Anchor = AnchorStyles.Left;
        _talk.ContentPanel.Controls.Add(_talkText);
        _talk.ExpandedChanged += (_, _) => FitWidth();
        _round.SelectedIndexChanged += (_, _) => { if (!_filling && _round.SelectedIndex >= 0) RoundChosen?.Invoke(_runs.Count - 1 - _round.SelectedIndex); };

        Add(_caption, 0);
        Add(_title, 12);
        Add(_roundField, 16);
        Add(_compare, 20);
        Add(_items, 16);
        Add(_compareTitle, 8);
        Add(_failCompare, 20);
        Add(_expected, 16);
        Add(_timesTitle, 8);
        Add(_times, 16);
        Add(_chart, 4);
        _chart.Anchor = AnchorStyles.Left;
        Add(_chartNote, 16);
        Add(_talk, 0);
        EndStack();
    }

    /// <summary>사람이 시험 회차를 골랐을 때 알린다. 0부터 센 회차를 준다.</summary>
    public event Action<int>? RoundChosen;

    internal ButtonWidget ChartButton => _chart;

    /// <summary>시나리오 한 번의 시험 결과를 보인다.</summary>
    /// <param name="block">차트를 열 수 없는 까닭. 열 수 있으면 null.</param>
    public void ShowRun(ResultRow row, int round, string? block, Action open)
    {
        RunRecord run = row.Runs[round];
        ScenarioPlan plan = run.Plan;
        SuspendLayout();
        _caption.Text = row.Scenario.Id;
        Wrap(_title, row.Scenario.Name);
        ShowRounds(row.Runs, round);

        var items = new List<PropertyListItem>();
        (string text, VisualTone tone, VectorIcon icon) = ResultGrid.ResultOf(run.Verdict);
        items.Add(new PropertyListItem("결과", text) { Tone = tone, Icon = icon, Strong = true });
        items.Add(new PropertyListItem("시각", $"{RunSession.WhenOf(run.StartedAt, TimeProvider.System)} · {ResultTable.SpanOf(run)} 동안"));
        int[] visible = [.. plan.Visible];
        int hit = Array.FindIndex(visible, index => run.Of(index)?.Result is StepResult.Fail or StepResult.Stopped);
        if (hit >= 0)
        {
            StepRecord stop = run.Of(visible[hit])!;
            items.Add(new PropertyListItem("멈춘 단계", $"{hit + 1}단계 · {StepText.NameOf(plan.Scenario.Steps[visible[hit]], plan.Profile)}") { Detail = stop.Why ?? string.Empty });
        }

        for (int position = 0; position < visible.Length; position++)
            if (run.Of(visible[position]) is { Slow: true } slow)
                items.Add(new PropertyListItem("기다린 시간", $"{position + 1}단계 {slow.Mark}") { Tone = VisualTone.Warning, Detail = slow.Why ?? string.Empty });
        string[] missed = [.. visible.Where(index => run.Of(index)?.Result == StepResult.Unchecked).Select(index => ResultTable.WantOf(plan.Scenario.Steps[index], plan.KindOf(index)))];
        if (missed.Length > 0) items.Add(new PropertyListItem("확인 못 함", string.Join('\n', missed)) { Tone = VisualTone.Warning });
        StepCount count = ResultTable.CountOf(run);
        items.Add(new PropertyListItem("판정한 단계", $"자동 {count.Auto}개 · 사람 {count.Manual}개" + (count.Unchecked > 0 ? $" · 확인 못 함 {count.Unchecked}개" : string.Empty)));
        items.Add(new PropertyListItem("판정 안 함", $"{count.Rest}개"));
        if (count.NotRun > 0) items.Add(new PropertyListItem("미실행", $"{count.NotRun}개"));
        if (run.Others.Count > 0) items.Add(new PropertyListItem("그 밖의 메시지", string.Join('\n', run.Others)) { Detail = "어느 단계에서도 기다리지 않던 메시지입니다. 판정에는 넣지 않습니다." });
        _items.Items = items;

        // NG인 단계의 기대와 실제는 아래에 따로 둔다. 비교할 값이 여럿이면 표로, 하나면 한 줄씩 적는다.
        StepRecord? failed = hit >= 0 && run.Of(visible[hit]) is { Result: StepResult.Fail } fail ? fail : null;
        bool table = failed is not null && StepDetails.IsCompared(failed);
        ShowCompare([]);
        _compareTitle.Visible = failed is not null;
        _failCompare.Visible = table;
        _failCompare.Show(table ? failed!.Checks : []);
        _expected.Visible = failed is not null && !table;
        if (_expected.Visible)
        {
            Step step = plan.Scenario.Steps[failed!.Index];
            _expected.Items =
            [
                new PropertyListItem("기대", (step.At is not null ? step.Ask : null) ?? step.Expect ?? StepText.NameOf(step, plan.Profile)),
                new PropertyListItem("실제", failed.Note ?? failed.Mark ?? "NG") { Tone = VisualTone.Danger, Strong = true },
            ];
        }

        ShowTimes(ResultTable.TimesOf(row.Runs), plan.Profile);
        ShowChart("차트에서 보기", block, open);
        IReadOnlyList<string> talk = ResultTable.TalkOf(run);
        _talk.Visible = true;
        _talk.Title = $"통신 기록 {talk.Count}줄";
        _talkText.Text = string.Join("\r\n", talk);
        FitWidth();
        ResumeLayout(performLayout: true);
    }

    /// <summary>판정 항목 하나를 보인다.</summary>
    public void ShowItem(ResultRow row, ResultItem item, string? block, Action open)
    {
        ScenarioPlan plan = item.Plan;
        SuspendLayout();
        _caption.Text = $"{row.Scenario.Id} {row.Scenario.Name} · {(row.Runs.Count > 1 ? $"{item.Round + 1}회차 " : string.Empty)}{item.Position}단계";
        Wrap(_title, item.Step.Text);
        _roundField.Visible = false;
        bool compared = StepDetails.IsCompared(item.Record);
        ShowCompare(compared ? item.Record.Checks : []);
        ShowTimes([], plan.Profile);
        _compareTitle.Visible = _failCompare.Visible = _expected.Visible = false;
        var items = StepDetails.Items(plan, item.Position - 1, item.Run).ToList();
        int kind = items.FindIndex(entry => entry.Name == "판정 방법");
        items.Insert(kind < 0 ? items.Count : kind + 1, new PropertyListItem("시각", $"시작하고 {ResultTable.Seconds(item.Record.Time)} 뒤"));
        _items.Items = items;
        ShowChart("차트에서 보기", block, open);
        _talk.Visible = false;
        FitWidth();
        ResumeLayout(performLayout: true);
    }

    /// <summary>이 기록에서 아직 시험하지 않은 시나리오.</summary>
    public void ShowNotRun(Scenario scenario, string? block, Action open)
    {
        SuspendLayout();
        _caption.Text = scenario.Id;
        Wrap(_title, scenario.Name);
        _roundField.Visible = _compareTitle.Visible = _failCompare.Visible = _expected.Visible = _talk.Visible = false;
        ShowCompare([]);
        _timesTitle.Visible = _times.Visible = false;
        _items.Items = [new PropertyListItem("결과", "미실행") { Detail = "이 기록에서는 아직 시험하지 않았습니다." }];
        ShowChart("시나리오 열기", block, open);
        FitWidth();
        ResumeLayout(performLayout: true);
    }

    private void ShowRounds(IReadOnlyList<RunRecord> runs, int round)
    {
        _runs = runs;
        _roundField.Visible = runs.Count > 1;
        if (runs.Count <= 1) return;
        _filling = true;
        _round.Items.Clear();
        // 마지막 시험을 맨 위에 둔다.
        for (int index = runs.Count - 1; index >= 0; index--)
            _round.Items.Add($"{index + 1}회차 · {ResultTable.NameOf(runs[index].Verdict)}{(index == runs.Count - 1 ? " · 마지막" : string.Empty)}");
        _round.SelectedIndex = runs.Count - 1 - round;
        _filling = false;
    }

    private void ShowTimes(IReadOnlyList<StepTimes> times, Profile profile)
    {
        _timesTitle.Visible = _times.Visible = times.Count > 0;
        _times.Items = [.. times.Select(step => new PropertyListItem($"{step.Position}단계", step.Head)
        {
            Detail = $"{StepText.NameOf(step.Step, profile)}\n{step.Rest}".TrimEnd(), Tone = step.Failed > 0 ? VisualTone.Danger : VisualTone.Neutral,
        })];
    }

    private void ShowCompare(IReadOnlyList<ValueCheck> checks)
    {
        _compare.Visible = checks.Count > 0;
        _compare.Show(checks);
    }

    private void ShowChart(string text, string? block, Action open)
    {
        _open = open;
        _chart.Text = text;
        _chart.Enabled = block is null;
        _chartNote.Visible = block is not null;
        if (block is not null) Wrap(_chartNote, block);
    }

    protected override void FitWidth()
    {
        base.FitWidth();
        _compare.Fit(InnerWidth - _compare.Margin.Horizontal);
        _failCompare.Fit(InnerWidth - _failCompare.Margin.Horizontal);
        if (!_talk.Expanded) return;
        int lines = Math.Max(1, _talkText.Lines.Length);
        _talk.Height = LogicalToDeviceUnits(56) + _talk.ContentPanel.Padding.Vertical + (lines * _talkText.Font.Height) + LogicalToDeviceUnits(24);
    }
}
