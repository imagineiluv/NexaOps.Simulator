using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>시험하는 동안과 끝난 뒤에 화면에 적는 말과 그 색, 그림.</summary>
internal static class RunText
{
    private static readonly VectorIcon Warning = HmiIcons.Get("exclamation-triangle");

    /// <summary>정상은 색을 쓰지 않는다. 사람이 볼 것에만 색이 남는다.</summary>
    public static VisualTone ToneOf(RunVerdict verdict) => verdict switch
    {
        RunVerdict.Pass => VisualTone.Neutral,
        RunVerdict.Fail => VisualTone.Danger,
        _ => VisualTone.Warning,
    };

    /// <summary>단계의 결과. 테스터가 한 일처럼 판정하지 않은 단계는 null.</summary>
    public static (string Text, VisualTone Tone, VectorIcon Icon)? ResultOf(StepResult result) => result switch
    {
        StepResult.Pass => ("OK", VisualTone.Neutral, ScenarioChart.Ok),
        StepResult.Fail => ("NG", VisualTone.Danger, ScenarioChart.Fail),
        StepResult.Unchecked => ("확인 못 함", VisualTone.Warning, Warning),
        StepResult.Stopped => ("중단", VisualTone.Warning, Warning),
        _ => null,
    };

    /// <summary>차트의 판정 칸. OK가 아니면 까닭을 짧게 적는다.</summary>
    public static SequenceCell? JudgeOf(StepRecord step) =>
        step.Slow ? new(step.Mark!) { Tone = VisualTone.Warning, Icon = Warning }
        : ResultOf(step.Result) is { } result ? new(step.Mark ?? result.Text) { Tone = result.Tone, Icon = result.Icon } : null;

    /// <summary>시험이 지금 무엇을 기다리는지 적는다.</summary>
    public static string WaitingOf(ScenarioRun run)
    {
        if (run.Position is not int index) return string.Empty;
        (Profile profile, Step step, StepKind kind) = (run.Plan.Profile, run.Plan.Scenario.Steps[index], run.Plan.KindOf(index));
        return kind switch
        {
            StepKind.Manual => "오른쪽 질문에 답하세요.",
            _ when run.Todo is not null => "오른쪽에 적힌 할 일을 하세요.",
            StepKind.Send when (step.Message ?? step.Signal) is not null => "테스터가 보내는 중",
            StepKind.Send or StepKind.Self => "테스터가 처리하는 중",
            StepKind.Wait => step.Label ?? "기다리는 중",
            StepKind.None => "흐름만 표시하는 중",
            _ when step.At is not null => "테스터가 확인하는 중",
            _ when step.Both => "연결을 기다리는 중",
            _ => $"{profile.NameOf(step.From!)}의 {(step.Signal is not null ? "신호를" : step.Message is not null ? "메시지를" : "동작을")} 기다리는 중",
        };
    }
}
