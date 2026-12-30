using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>OK가 아닌 시나리오를 목록의 순서대로 이어서 시험하거나, 한 시나리오를 여러 번 시험한다.</summary>
/// <remarks>
/// 실제 설비에 보내기 전의 확인은 시나리오마다 그대로 묻는다. OK가 아니면 설비의 상태를 알 수 없으므로 다음으로 넘어가지 않고 멈춘다.
/// 테스터가 설비를 대신하는 반복 시험만, 사람이 고르면 NG 뒤에도 이어 간다.
/// </remarks>
internal sealed partial class MainWindow
{
    private static readonly int[] Times = [5, 10, 20, 50, 100];

    private readonly ButtonWidget _runSeries, _repeat;
    private readonly StatusTextWidget _progress = new() { Tone = VisualTone.Neutral, Anchor = AnchorStyles.Left, Margin = new Padding(TextEdge, 0, 8, 0) };
    private int _times = 10;
    private bool _goOn;

    private (string Title, int At, int Count)? _series;

    /// <summary>이어서 시험할 시나리오. 지금 기록에서 마지막 결과가 OK가 아닌 것이다.</summary>
    private Scenario[] Waiting() => [.. _plan!.Profile.ScenariosOf(_plan.Mode).Where(scenario => LastOf(scenario)?.Verdict != RunVerdict.Pass)];

    internal async Task RunSeriesAsync()
    {
        if (_plan is null || _series is not null || _run is not null) return;
        Scenario[] waiting = Waiting();
        if (await RunInTurnAsync("이어서 시험", waiting, scenario => $"{scenario.Id} {scenario.Name}") is not { } end) return;
        ShowNotice($"이어서 시험: {waiting.Length}개 가운데 {end.Passed}개가 OK입니다.{(end.Stopped is null ? string.Empty : " " + end.Stopped)}", end.Stopped is null ? VisualTone.Success : VisualTone.Warning);
    }

    /// <summary>지금 시나리오를 몇 번 시험할지 묻고 되풀이한다. 가끔만 나는 NG를 찾을 때 쓴다.</summary>
    internal async Task RepeatAsync()
    {
        if (_series is not null || !CanStart) return;
        Scenario scenario = _plan!.Scenario;
        var times = new SelectWidget { MouseWheelBehavior = MouseWheelBehavior.Never };
        times.Items.AddRange([.. Times.Select(count => $"{count}번")]);
        times.SelectedIndex = Array.IndexOf(Times, _times);
        // 실제 설비는 NG 뒤의 상태를 알 수 없으므로 이어 가는 것을 고를 수 없다.
        bool real = _plan.Mode.Caution is not null;
        var after = new SelectWidget { MouseWheelBehavior = MouseWheelBehavior.Never };
        after.Items.AddRange(["멈춤", "정한 횟수까지 계속"]);
        after.SelectedIndex = _goOn ? 1 : 0;
        string note = (real ? "실제 설비를 시험하므로 OK가 아니면 거기서 멈춥니다. " : "연결이 끊기거나 시험을 중지하면 거기서 멈춥니다. ") + "결과는 번마다 기록에 남습니다." +
            (StartQuestion.IsNeeded(_plan) ? " 시작하기 전의 확인은 번마다 묻습니다." : string.Empty);
        InputField[] choices = [new("횟수", times), .. real ? Array.Empty<InputField>() : [new("NG나 확인 못 함이 나오면", after)]];
        using (after)
        using (var card = new QuestionCard($"{scenario.Id} {scenario.Name}, 몇 번 시험할까요?", note, [], [], "반복 시작", choices))
            // 묻는 동안 연결이 끊겼을 수 있다.
            if (!Ask(card) || !CanStart) return;

        _times = Times[times.SelectedIndex];
        if (!real) _goOn = after.SelectedIndex == 1;
        int at = 0;
        if (await RunInTurnAsync("반복 시험", [.. Enumerable.Repeat(scenario, _times)], _ => $"{++at}번째", goOn: !real && _goOn) is not { } end) return;
        string rest = string.Join(' ', new[] { end.Failed > 0 ? $"NG {end.Failed}번." : null, end.Unchecked > 0 ? $"확인 필요 {end.Unchecked}번." : null, end.Stopped }.OfType<string>());
        ShowNotice($"반복 시험 {scenario.Id}: {_times}번 가운데 {end.Passed}번이 OK입니다.{(rest.Length == 0 ? string.Empty : " " + rest)}", end.Passed == _times ? VisualTone.Success : VisualTone.Warning);
    }

    /// <summary>차례로 시험하고, OK인 개수와 끝까지 하지 못한 까닭을 돌려준다. 창이 닫혔으면 null.</summary>
    /// <param name="goOn">NG와 확인 필요는 세기만 하고 다음으로 넘어간다. 중단은 언제나 멈춘다.</param>
    private async Task<(int Passed, int Failed, int Unchecked, string? Stopped)?> RunInTurnAsync(string title, Scenario[] turn, Func<Scenario, string> nameOf, bool goOn = false)
    {
        int passed = 0, failed = 0, open = 0;
        string? stopped = null;
        try
        {
            foreach (Scenario scenario in turn)
            {
                string name = nameOf(scenario);
                _series = (title, passed + failed + open + 1, turn.Length);
                ShowScenario(scenario);
                if (!CanStart)
                {
                    stopped = $"{Korean.Josa(name, "을", "를")} 시작하지 못했습니다. {StartNote()}";
                    break;
                }

                await StartRunAsync();
                if (IsDisposed) return null;
                if (_record is null)
                {
                    stopped = $"{name} 앞에서 취소했습니다.";
                    break;
                }

                if (_record.Verdict == RunVerdict.Pass) passed++;
                else if (goOn && _record.Verdict == RunVerdict.Fail) failed++;
                else if (goOn && _record.Verdict == RunVerdict.Unchecked) open++;
                else
                {
                    stopped = $"{name}에서 멈췄습니다. 결과: {StepText.Of(_record.Verdict)}";
                    break;
                }
            }
        }
        finally
        {
            _series = null;
            if (!IsDisposed) ShowRunState();
        }

        return (passed, failed, open, stopped);
    }

    /// <summary>목록 아래의 진행과 단추를 지금 상태에 맞춘다.</summary>
    private void ShowSeries()
    {
        int all = _plan!.Profile.ScenariosOf(_plan.Mode).Count();
        Scenario[] waiting = Waiting();
        _progress.Text = $"OK {all - waiting.Length} / {all}";
        // 첫 시나리오를 시작할 수 있어야 누를 수 있다. 나머지는 차례가 되면 다시 본다.
        _runSeries.Enabled = _series is null && waiting.Length > 0 && CanStartNow(waiting[0] == _plan.Scenario ? _plan : new ScenarioPlan(_plan.Profile, _plan.Mode, waiting[0]));
        _repeat.Enabled = _series is null && CanStart;
    }

    private TableLayoutPanel BuildList()
    {
        // 좁은 창에서는 진행과 단추 두 개가 한 줄에 들어가지 않는다.
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bar.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        (_runSeries.Anchor, _runSeries.Margin) = (AnchorStyles.Left | AnchorStyles.Right, new Padding(16, 0, 4, 0));
        (_repeat.Anchor, _repeat.Margin) = (AnchorStyles.Left | AnchorStyles.Right, new Padding(4, 0, 16, 0));
        bar.Controls.Add(_progress, 0, 0);
        bar.SetColumnSpan(_progress, 2);
        bar.Controls.Add(_runSeries, 0, 1);
        bar.Controls.Add(_repeat, 1, 1);

        var side = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
        _list.Margin = Padding.Empty;
        side.Controls.Add(_list, 0, 0);
        side.Controls.Add(bar, 0, 1);
        return side;
    }
}
