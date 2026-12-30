using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>시험하는 동안 사람이 할 일과 물을 것을 보이고 답을 받는다.</summary>
/// <remarks>맞음, 다름, 확인 못 함은 모양을 같게 둔다. 어느 하나를 고르게 이끌지 않기 위해서다.</remarks>
internal sealed class AnswerPanel : DetailPanel
{
    private readonly OperatorStateBannerWidget _slow, _todo, _ask;
    private readonly TableLayoutPanel _answers;
    private readonly FlowLayoutPanel _finish, _miss, _notes;
    private readonly StatusTextWidget _missText = Quiet(MainWindow.TextFont), _noteTitle = Heading("무엇이 달랐나요?");
    private readonly TextFieldWidget _note = new() { AccessibleName = "무엇이 달랐는지", PlaceholderText = "예: 알람이 표시되지 않음", Multiline = true, Font = MainWindow.TextFont };
    private ScenarioRun? _run;
    private int? _position;
    private bool _differs;

    public AnswerPanel()
    {
        Padding = Padding.Empty;
        (_slow, _todo, _ask) = (Banner(VisualTone.Warning), Banner(VisualTone.Neutral), Banner(VisualTone.Neutral));
        _note.Height = 72;
        _answers = Answers(("맞음", () => Answer(StepResult.Pass)), ("다름", AskNote), ("확인 못 함", () => Answer(StepResult.Unchecked)));
        _finish = Buttons(("마침", () => _run?.Finish()));
        _miss = Buttons(("오지 않음으로 기록", () => _run?.Miss()));
        _notes = Buttons(("NG로 기록", () => Answer(StepResult.Fail)));
        ButtonWidget back = MainWindow.Command("돌아가기", () => { _differs = false; ShowPrompt(); _answers.Controls[1].Focus(); }, weight: ButtonWeight.Soft);
        back.Anchor = AnchorStyles.None;
        _notes.Controls.Add(back);
        // 답은 어느 것도 권하지 않게 같은 모양으로 두고, 할 일이 하나뿐일 때만 진하게 보인다.
        ((ButtonWidget)_finish.Controls[0]).Variant = ((ButtonWidget)_notes.Controls[0]).Variant = ButtonVariant.Primary;

        Add(_slow, 8);
        Add(_todo, 8);
        Add(_ask, 12);
        Add(_answers, 0);
        Add(_finish, 0);
        Add(_noteTitle, 4);
        Add(_note, 12);
        Add(_notes, 0);
        Add(_missText, 8);
        Add(_miss, 0);
        EndStack();
    }

    /// <summary>시험이 지금 기다리는 것을 보인다. 시험 중이 아니면 null을 넣어 감춘다.</summary>
    public void Show(ScenarioRun? run)
    {
        if (run != _run || run?.Position != _position) (_differs, _note.Text) = (false, string.Empty);
        (_run, _position) = (run, run?.Position);
        ShowPrompt();
    }

    /// <summary>시간이 지나 달라지는 것만 다시 본다.</summary>
    public void Tick()
    {
        if (_run is not null && _run.Prompt == RunPrompt.Answer && _run.Overdue is not null != _slow.Visible) ShowPrompt();
    }

    private void ShowPrompt()
    {
        SuspendLayout();
        bool asks = _run?.Prompt == RunPrompt.Answer;
        Step? step = _run?.Position is int index ? _run.Plan.Scenario.Steps[index] : null;
        ShowBanner(_slow, "오래 걸렸습니다", asks && _run!.Overdue is StepLimit limit ? $"기다린 시간이 {ScenarioChart.Plain(limit.Seconds)}초를 넘었습니다. 정상이 아니면 다름을 고르세요." : null);
        ShowBanner(_todo, "할 일", _run?.Todo);
        ShowBanner(_ask, _differs ? "확인할 것" : "확인하고 답하세요", asks ? step!.Ask ?? step.Expect ?? string.Empty : null);
        _answers.Visible = asks && !_differs;
        _noteTitle.Visible = _note.Visible = _notes.Visible = asks && _differs;
        _finish.Visible = _run?.Prompt == RunPrompt.Finish;
        _missText.Visible = _miss.Visible = _run?.Prompt == RunPrompt.Miss;
        Wrap(_missText, "제한 시간이 없어 올 때까지 기다립니다.");
        Visible = _run?.Todo is not null || (_run is not null && _run.Prompt != RunPrompt.None);
        ResumeLayout(performLayout: true);
    }

    /// <summary>답하는 단추를 누른 것과 같이 한다. 지금 답을 묻고 있지 않으면 false.</summary>
    /// <param name="answer">왼쪽부터 0, 1, 2.</param>
    public bool Choose(int answer)
    {
        if (_run?.Prompt != RunPrompt.Answer || _differs) return false;
        ((ButtonWidget)_answers.Controls[answer]).PerformClick();
        return true;
    }

    private void AskNote()
    {
        _differs = true;
        ShowPrompt();
        _note.Focus();
    }

    private void Answer(StepResult result) => _run?.Answer(result, result == StepResult.Fail ? _note.Text : null);

    /// <summary>단추를 같은 폭으로 놓는다. 좁아서 글이 긴 마지막 단추에 모자라면 앞의 단추들이 똑같이 줄어든다.</summary>
    private static TableLayoutPanel Answers(params (string Text, Action Run)[] buttons)
    {
        // 단추 사이를 따로 된 칸으로 두어야 가운데 단추만 좁아지지 않는다.
        var row = new TableLayoutPanel { AutoSize = true, ColumnCount = (buttons.Length * 2) - 1, RowCount = 1 };
        for (int index = 0; index < buttons.Length; index++)
        {
            ButtonWidget button = MainWindow.Command(buttons[index].Text, buttons[index].Run, weight: ButtonWeight.Large);
            (button.Anchor, button.Margin) = (AnchorStyles.Left | AnchorStyles.Right, Padding.Empty);
            if (index > 0) row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 8));
            row.ColumnStyles.Add(index < buttons.Length - 1 ? new ColumnStyle(SizeType.Percent, 1) : new ColumnStyle(SizeType.Absolute, 86));
            row.Controls.Add(button, index * 2, 0);
        }

        return row;
    }

    private static FlowLayoutPanel Buttons(params (string Text, Action Run)[] buttons)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.AddRange([.. buttons.Select(button => MainWindow.Command(button.Text, button.Run, weight: ButtonWeight.Large))]);
        return row;
    }
}
