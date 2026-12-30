namespace NexaTestBench.Core;

public sealed partial class ScenarioPlan
{
    /// <summary>Returns the reason a row cannot be explicitly skipped, or null if its static plan is eligible.
    /// A connected run additionally checks the effective link endpoints and connection state.</summary>
    public string? SkipProblem(int index)
    {
        if (index < 0 || index >= Scenario.Steps.Count || !Visible.Contains(index))
            return "SKIP requires a visible step.";
        if (JudgedCount == 0) return "SKIP requires at least one independent judged step.";
        Step step = Scenario.Steps[index];
        if (Scenario.Replay || Scenario.Fresh || Mode.RawCaution?.ValueKind != System.Text.Json.JsonValueKind.False || Profile.SafetyOn.Count != 0)
            return "SKIP is forbidden in replay, fresh, caution or interlocked scenarios.";
        if (step.At is null || step.Check?.For(Mode) != "none" || step.Check.Values.Any(value => value != "none") ||
            step.From is not null || step.To is not null || step.Both || step.Reply || step.Link is not null ||
            step.Message is not null || step.Signal is not null || step.On is not null || step.Off || step.Wait ||
            step.Do is not null || step.Ask is not null || step.Expect is not null || step.See is not null ||
            step.Frame is not null || step.Items is not null || step.Json is not null || step.Early ||
            step.Limit is not null || step.Since is not null || step.Tone is "fail" or "warn")
            return "SKIP permits only a check:none informational at-row, not an action, criterion, signal, protocol or wait.";

        int previous = Visible.Where(other => other < index).DefaultIfEmpty(-1).Last();
        if (previous >= 0 && (Scenario.Steps[previous].Time != step.Time || Scenario.Steps[previous].Wait ||
            Scenario.Steps[previous].Do is not null))
            return "SKIP cannot bypass pacing, a wait or an action.";
        if (Scenario.Timers.Any(timer => timer.From <= index && timer.To >= index) ||
            Scenario.Steps.Any(other => other.Since == index) ||
            (index + 1 < Scenario.Steps.Count && Scenario.Steps[index + 1].Limit is not null &&
                Scenario.Steps[index + 1].Since is null) ||
            Visible.Where(other => other > index).Take(1).Any(other =>
                Scenario.Steps[other].Limit is not null && Scenario.Steps[other].Since is null))
            return "SKIP cannot be a timer, since or limit dependency.";
        if (Links.Any(link => link.Address?.For(Mode) is not string address ||
            !address.StartsWith("127.0.0.1:", StringComparison.Ordinal)))
            return "SKIP requires an isolated scenario with literal IPv4 loopback links (or no links).";
        return null;
    }
}
