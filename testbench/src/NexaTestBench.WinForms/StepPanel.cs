using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>테스터가 켠 채로 설비에 남은 신호.</summary>
/// <param name="StillOn">껐지만 다시 읽으니 아직 켜져 있다.</param>
internal sealed record LeftSignals(IReadOnlyList<string> Names, bool StillOn);

/// <summary>고른 단계의 설명과 메시지를 보인다. 시험 중에는 할 일을 알리고 답을 받으며, 시험한 뒤에는 기대와 실제를 비교한다.</summary>
internal sealed class StepPanel : DetailPanel
{
    private readonly OperatorStateBannerWidget _left;
    private readonly StatusTextWidget _position = Quiet(MainWindow.CaptionFont);
    private readonly StatusTextWidget _text = Heading();
    private readonly AnswerPanel _answer = new() { Visible = false };
    private readonly CompareGrid _compare = new();
    private readonly PropertyListWidget _items = new() { AccessibleName = "단계 설명" };
    private readonly StatusTextWidget _contentTitle = Heading();
    private readonly PropertyListWidget _contents = new();
    private readonly StatusTextWidget _rawTitle = Heading();
    private readonly PropertyListWidget _raw = new();
    private readonly ExpansionPanelWidget _written = new() { Title = "프로필에 적는 방법", Expanded = false, BorderStyle = BorderStyle.None };
    private readonly TextFieldWidget _writtenText = new()
    {
        AccessibleName = "프로필에 적는 방법", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = true,
        Font = WidgetTypography.Get(WidgetTextRole.Caption, WidgetTextWeight.Regular, WidgetTextFamily.Monospace),
    };

    public StepPanel()
    {
        _left = Banner(VisualTone.Warning);
        _text.AccessibleName = "단계";
        _written.ContentPanel.Controls.Add(_writtenText);
        _written.ExpandedChanged += (_, _) => FitWidth();

        Add(_left, 16);
        Add(_position, 0);
        Add(_text, 12);
        Add(_answer, 20);
        _answer.Margin = new Padding(0, 0, 0, 20);
        Add(_compare, 20);
        Add(_items, 20);
        Add(_contentTitle, 8);
        Add(_contents, 20);
        Add(_rawTitle, 8);
        Add(_raw, 20);
        Add(_written, 0);
        EndStack();
    }

    /// <param name="record">시험한 기록. 미리 보기면 null.</param>
    /// <param name="run">하고 있는 시험. 시험 중이 아니면 null.</param>
    /// <param name="left">설비에 켜 둔 신호. 없으면 null.</param>
    public void Show(ScenarioPlan plan, int position, RunRecord? record = null, ScenarioRun? run = null, LeftSignals? left = null)
    {
        int index = plan.Visible[position];
        Step step = plan.Scenario.Steps[index];
        StepRecord? done = record?.Of(index);
        bool preview = record is null, compared = done is not null && StepDetails.IsCompared(done);
        MessageContent? content = preview ? MessageContent.Of(step, plan.Profile) : done?.Content;
        SuspendLayout();
        ShowLeft(plan.Profile, run is null ? left : null);
        _position.Text = $"{position + 1}단계" + (preview ? $" · {ScenarioChart.Seconds(step.Time)}" : done is not null ? $" · {ScenarioChart.Seconds(done.Time)}" : string.Empty);
        Wrap(_text, step.Text);
        _answer.Show(run);
        _compare.Visible = compared;
        _compare.Show(compared ? done!.Checks : []);
        _items.Items = StepDetails.Items(plan, position, record, run);
        // 표에 이미 같은 값이 있으면 되풀이하지 않는다.
        _contentTitle.Visible = _contents.Visible = content?.Rows.Count > 0 && !compared;
        _contentTitle.Text = _contents.AccessibleName = preview ? "메시지 예시" : "메시지 내용";
        _contents.Items = content is null ? [] : StepDetails.Contents(content);
        _rawTitle.Visible = _raw.Visible = content?.Raw.Count > 0;
        _rawTitle.Text = _raw.AccessibleName = preview ? "예시 원문" : plan.KindOf(index) == StepKind.Send ? "보낸 원문" : "받은 원문";
        _raw.Items = content is null ? [] : StepDetails.Raw(content);
        _written.Visible = preview;
        _writtenText.Text = step.Written.ReplaceLineEndings("\r\n");
        FitWidth();
        ResumeLayout(performLayout: true);
    }

    /// <summary>시간이 지나 달라지는 것만 다시 본다.</summary>
    public void Tick() => _answer.Tick();

    /// <summary>지금 질문에 왼쪽부터 몇 번째 단추로 답한다. 묻고 있지 않으면 false.</summary>
    public bool Choose(int answer) => _answer.Choose(answer);

    private void ShowLeft(Profile profile, LeftSignals? left) => ShowBanner(_left, "설비에 켜 둔 신호", left is null ? null : string.Join('\n',
    [
        .. left.Names.Select(name => $"{name} {profile.Signals[name]}"),
        left.StillOn ? "껐지만 다시 읽으니 아직 ON입니다. 설비에서 신호가 꺼지지 않는 이유를 확인한 뒤 다시 끄세요." : "설비가 멈춰 있는지 확인한 뒤 끄세요.",
    ]));

    /// <summary>프로필에 적힌 글은 스크롤하지 않고 다 읽을 수 있는 높이로 맞춘다.</summary>
    protected override void FitWidth()
    {
        base.FitWidth();
        _compare.Fit(InnerWidth - _compare.Margin.Horizontal);
        if (InnerWidth <= 0 || !_written.Expanded) return;
        Padding inner = _written.ContentPanel.Padding;
        Size text = TextRenderer.MeasureText(_writtenText.Text + "\n", _writtenText.Font, new Size(InnerWidth - inner.Horizontal - LogicalToDeviceUnits(24), int.MaxValue),
            TextFormatFlags.TextBoxControl | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        _written.Height = LogicalToDeviceUnits(56) + inner.Vertical + text.Height;
    }
}
