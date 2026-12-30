using System.Globalization;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>고른 단계의 설명을 이름과 값의 목록으로 만든다.</summary>
internal static class StepDetails
{
    /// <param name="record">시험한 기록. 미리 보기면 null.</param>
    /// <param name="run">하고 있는 시험. 시험 중이 아니면 null.</param>
    public static IReadOnlyList<PropertyListItem> Items(ScenarioPlan plan, int position, RunRecord? record = null, ScenarioRun? run = null)
    {
        int index = plan.Visible[position];
        (Profile profile, TestMode mode, Scenario scenario) = (plan.Profile, plan.Mode, plan.Scenario);
        Step step = scenario.Steps[index];
        StepKind kind = plan.KindOf(index);
        StepRecord? done = record?.Of(index);
        var items = new List<PropertyListItem>();
        PropertyListItem? Add(string name, string? value)
        {
            if (value is null) return null;
            var item = new PropertyListItem(name, value);
            items.Add(item);
            return item;
        }

        if (record is null && position == 0) Add("먼저 할 일", scenario.Prep?.For(mode));
        // 묻는 중에는 위의 상자에 같은 글이 있다.
        if (run is null || done is not null || kind != StepKind.Manual)
            Add(ScenarioPlan.IsJudged(kind) ? "확인할 것" : "정상 조건", kind == StepKind.Manual ? step.Ask ?? step.Expect : step.Expect);
        if (done is { Result: StepResult.Fail } && !IsCompared(done))
        {
            PropertyListItem item = Add("실제", done.Note ?? done.Mark)!;
            (item.Tone, item.Strong) = (VisualTone.Danger, true);
        }

        if (done is not null && RunText.ResultOf(done.Result) is { } result)
        {
            PropertyListItem item = Add("결과", result.Text)!;
            (item.Tone, item.Icon, item.Detail) = (result.Tone, result.Icon, done.Why ?? string.Empty);
        }
        else if (done is { Slow: true })
        {
            PropertyListItem item = Add("기다린 시간", done.Mark)!;
            (item.Tone, item.Detail) = (VisualTone.Warning, done.Why ?? string.Empty);
        }
        else if (done is null && record?.IsOver == true) Add("결과", "미실행");

        if (run is null) Add("할 일", step.Do?.For(mode));
        Add("판정 방법", StepText.KindOf(step, kind, mode));
        if (plan.LimitOf(index) is StepLimit limit)
        {
            string name = limit.Name is null ? string.Empty : limit.Name + " · ";
            double? used = record is null ? limit.Used : done?.Used;
            PropertyListItem item = Add("제한 시간", name + ScenarioChart.Plain(limit.Seconds) + (used is double spent
                ? $"초 중 {spent.ToString("F1", CultureInfo.InvariantCulture)}초"
                : "초 안"))!;
            item.Progress = ScenarioChart.Share(used, limit);
            if (record is null ? limit.Over : done?.Missed == true) item.Tone = VisualTone.Danger;
            else if (done?.Slow == true) item.Tone = VisualTone.Warning;
        }

        if (record is null && ScenarioChart.Trouble(step) is { } trouble)
        {
            PropertyListItem item = Add("예상 상황", trouble.Text)!;
            (item.Tone, item.Icon) = (trouble.Tone, trouble.Icon);
        }

        if (step.At is not null) Add("위치", profile.NameOf(step.At));
        else Add("방향", $"{profile.NameOf(step.From!)} {(step.Both ? "↔" : "→")} {profile.NameOf(step.To!)}");
        if (step.Signal is not null) Add("신호", $"{step.Signal} {profile.Signals[step.Signal]} {(step.On == true ? "ON" : "OFF")}")!.Monospace = true;
        if (step.Link is not null) Add("연결", profile.Links.First(link => link.Id == step.Link).Name);
        if (StepText.TopicOf(step, profile, mode) is string topic) Add("토픽", topic)!.Monospace = true;
        PropertyListItem source = Add("기준", StepText.SourceOf(step))!;
        if (record is null && StepText.IsUndecided(step)) source.Tone = VisualTone.Warning;
        if (run is null) Add("정할 내용", step.SourceNote);
        if (record is { IsOver: true, Others.Count: > 0 } && record.Steps.LastOrDefault() == done)
            Add("그 밖의 메시지", string.Join('\n', record.Others))!.Detail = "어느 단계에서도 기다리지 않던 메시지입니다. 판정에는 넣지 않습니다.";
        return items;
    }

    /// <summary>기대한 값과 실제 값을 표로 나누어 보일지 정한다.</summary>
    public static bool IsCompared(StepRecord step) =>
        step.Checks.Any(check => check.State == ValueState.Different) || (step.Content is null && step.Checks.Count > 0);

    public static IReadOnlyList<PropertyListItem> Contents(MessageContent content) =>
        [.. content.Rows.Select(row => new PropertyListItem(row.Key, row.Value) { Monospace = row.Value.All(char.IsAscii) })];

    public static IReadOnlyList<PropertyListItem> Raw(MessageContent content) =>
        [.. content.Raw.Select(part => new PropertyListItem(part.Key, part.Value) { Monospace = true })];
}
