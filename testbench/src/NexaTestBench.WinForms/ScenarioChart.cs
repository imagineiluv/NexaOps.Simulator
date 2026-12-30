using System.Globalization;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>시나리오를 순서 차트와 신호 차트에 넣을 자료로 바꾼다.</summary>
internal static class ScenarioChart
{
    internal static readonly VectorIcon Fail = VectorIcon.FromSvg(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M2 12a10 10 0 1 0 20 0a10 10 0 1 0 -20 0"/><path d="M8 8l8 8M16 8l-8 8"/></svg>""");

    internal static readonly VectorIcon Ok = VectorIcon.FromSvg(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M4 13l5 5L20 6"/></svg>""");

    // 시험 중과 기록에서는 판정 칸에 까닭까지 적으므로 더 넓다.
    private static readonly IReadOnlyList<SequenceColumn> Preview = ColumnsOf("예시 시각", 70, limit: true), Run = ColumnsOf("시험 시각", 100, limit: true),
        NarrowPreview = ColumnsOf("예시 시각", 70, limit: false), NarrowRun = ColumnsOf("시험 시각", 84, limit: false);

    /// <summary>차트의 폭에 맞는 칸. 참여자 이름이 잘릴 만큼 좁으면 오른쪽 설명에도 나오는 제한 시간을 뺀다.</summary>
    public static IReadOnlyList<SequenceColumn> ColumnsFor(SequenceChartWidget chart, ScenarioPlan plan, bool recorded)
    {
        using var strong = new Font(chart.Font, FontStyle.Bold);
        int lane = plan.Participants.Select(item => Lane(item, plan.Mode))
            .Max(item => TextRenderer.MeasureText(item.Name, strong, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + chart.LogicalToDeviceUnits(item.Emphasized ? 20 : 4));
        IReadOnlyList<SequenceColumn> full = recorded ? Run : Preview;
        // 칸마다 8, 양 끝에 16, 스크롤 막대에 16을 더 쓴다.
        int taken = chart.LogicalToDeviceUnits(full.Sum(column => column.Width + 8) + 48);
        return chart.ClientSize.Width - taken >= lane * plan.Participants.Count() ? full : recorded ? NarrowRun : NarrowPreview;
    }

    private static IReadOnlyList<SequenceColumn> ColumnsOf(string time, int judge, bool limit)
    {
        SequenceColumn[] columns = [new(time, 16, SequenceColumnSide.Left), new(string.Empty, 44, SequenceColumnSide.Left), new("판정", judge, SequenceColumnSide.Right)];
        return limit ? [.. columns, new("제한 시간", 92, SequenceColumnSide.Right) { AlignRight = true }] : columns;
    }

    public static string Seconds(double seconds) => seconds.ToString("F1", CultureInfo.InvariantCulture) + "초";

    /// <summary>예상되는 이상이나 보류의 색과 그림. 정상이면 null.</summary>
    public static (VisualTone Tone, VectorIcon Icon, string Text)? Trouble(Step step) => step.Tone switch
    {
        "warn" => (VisualTone.Warning, HmiIcons.Get("exclamation-triangle"), "보류"),
        "fail" => (VisualTone.Danger, Fail, "이상 발생"),
        _ => null,
    };

    public static IEnumerable<SequenceParticipant> Participants(ScenarioPlan plan) => plan.Participants.Select(item => Lane(item, plan.Mode));

    public static SequenceParticipant Lane(Participant item, TestMode mode)
    {
        bool target = mode.Target.Contains(item.Id);
        return new SequenceParticipant(item.Id, item.Name) { Caption = target ? "시험 대상" : "테스터", Emphasized = target };
    }

    public static IEnumerable<SequenceStep> Steps(ScenarioPlan plan, RunRecord? record = null, ScenarioRun? run = null) =>
        plan.Visible.Select((_, position) => Row(plan, position, record, run));

    /// <summary>차트의 한 줄. 기록을 넣으면 시험한 결과를, 하고 있는 시험까지 넣으면 지금 재는 시간을 적는다.</summary>
    public static SequenceStep Row(ScenarioPlan plan, int position, RunRecord? record, ScenarioRun? run)
    {
        int index = plan.Visible[position];
        Step step = plan.Scenario.Steps[index];
        StepRecord? done = record?.Of(index);
        StepKind kind = plan.KindOf(index);
        string text = step.Label ?? (step.Signal is not null ? step.On == true ? "ON" : "OFF" : StepText.TitleOf(step, plan.Profile));
        SequenceStep item = step.At is not null ? SequenceStep.Activity(step.At, text) : SequenceStep.Message(step.From!, step.To!, text);
        item.Code = step.Signal ?? step.Message ?? string.Empty;
        item.Detail = step.Signal is null ? string.Empty : plan.Profile.Signals[step.Signal];
        item.BothWays = step.Both;
        item.LineStyle = step.Reply || step.Wait ? SequenceLineStyle.Dashed : SequenceLineStyle.Solid;
        if (record is null)
        {
            if (Trouble(step) is { } trouble) (item.Tone, item.Icon) = (trouble.Tone, trouble.Icon);
        }
        else if (done is null)
        {
            item.State = run?.Position == index ? SequenceStepState.Waiting : SequenceStepState.Upcoming;
        }
        else
        {
            item.State = done.Missed || done.Result == StepResult.Stopped ? SequenceStepState.Waiting : SequenceStepState.Reached;
            item.Tone = RunText.ResultOf(done.Result)?.Tone ?? VisualTone.Neutral;
        }

        string judge = record?.IsOver == true ? "미실행" : kind switch { StepKind.Auto => "자동", StepKind.Manual => "사람", _ => string.Empty };
        item.Cells =
        [
            new((position + 1).ToString(CultureInfo.InvariantCulture)),
            new(record is null ? Seconds(step.Time) : done is null ? string.Empty : Seconds(done.Time)),
            done is null ? new(judge) : RunText.JudgeOf(done),
            LimitCell(plan, index, record, run),
        ];
        return item;
    }

    /// <summary>지금 시간을 재고 있는 단계인지 알려 준다. 기다리는 단계는 다음 단계가 끝날 때까지 잰다. 사람이 마쳤다고 답해야 보내는 단계도 답할 때까지 잰다.</summary>
    public static bool IsTiming(ScenarioRun run, int index) =>
        run.Record.Of(index) is StepRecord done ? run.Plan.KindOf(index) == StepKind.Wait && done.Used is null : run.Position == index && (run.Plan.KindOf(index) == StepKind.Auto || run.Prompt == RunPrompt.Finish);

    private static SequenceCell? LimitCell(ScenarioPlan plan, int index, RunRecord? record, ScenarioRun? run)
    {
        if (plan.LimitOf(index) is not StepLimit limit) return null;
        StepRecord? done = record?.Of(index);
        bool timing = run is not null && IsTiming(run, index), wait = plan.KindOf(index) == StepKind.Wait;
        double? used = record is null ? limit.Used : timing ? run!.ElapsedOf(index) : done?.Used;
        // 판정은 시간이 다 된 뒤 잠깐 있다가 나온다. 그사이에 넘긴 것처럼 보이지 않게 한다.
        if (timing && !wait) used = Math.Min(used!.Value, limit.Seconds);
        bool slow = done?.Slow == true || (timing && wait && !limit.Over && used > limit.Seconds);
        return new(Plain(limit.Seconds) + "초")
        {
            Label = limit.Name ?? string.Empty,
            Value = used is double spent ? spent.ToString("F1", CultureInfo.InvariantCulture) + " /" : string.Empty,
            Progress = Share(used, limit),
            Tone = (record is null ? limit.Over : done?.Missed == true) ? VisualTone.Danger : slow ? VisualTone.Warning : VisualTone.Neutral,
        };
    }

    public static double? Share(double? used, StepLimit limit) => used is double spent ? Math.Clamp(spent / limit.Seconds, 0, 1) : null;

    public static string Plain(double number) => number.ToString(CultureInfo.InvariantCulture);

    public static IEnumerable<PioTimingSignal> Signals(ScenarioPlan plan) =>
        (plan.Scenario.Wave ?? []).Select(name => new PioTimingSignal(name, plan.Profile.Signals[name], initialLevel: false));

    /// <summary>단계마다 바뀌는 신호. 모두 끄는 단계는 차트의 신호를 전부 OFF로 바꾼다.</summary>
    public static IEnumerable<PioTimingStep> SignalSteps(ScenarioPlan plan, RunRecord? record = null) => plan.Visible.Select(index =>
    {
        Step step = plan.Scenario.Steps[index];
        var levels = new Dictionary<string, bool?>();
        if (step.Off) foreach (string name in plan.Scenario.Wave ?? []) levels[name] = false;
        else if (step.Signal is not null) levels[step.Signal] = step.On == true;
        return new PioTimingStep(levels)
        {
            State = record is null ? PioTimingStepState.Auto : record.Of(index) switch
            {
                null => record.IsOver ? PioTimingStepState.NotRun : PioTimingStepState.Expected,
                { Result: StepResult.Stopped } => PioTimingStepState.Interrupted,
                { Missed: true } => PioTimingStepState.Missed,
                _ => PioTimingStepState.Recorded,
            },
        };
    });

    /// <summary>두 끝이 모두 보이는 구간.</summary>
    public static IEnumerable<PioTimingInterval> Intervals(ScenarioPlan plan)
    {
        int[] visible = [.. plan.Visible];
        return plan.Scenario.Timers
            .Select(timer => (timer.Name, From: Array.IndexOf(visible, timer.From), To: Array.IndexOf(visible, timer.To)))
            .Where(timer => timer.From >= 0 && timer.To >= 0)
            .Select(timer => new PioTimingInterval(timer.Name, timer.From, timer.To));
    }
}
