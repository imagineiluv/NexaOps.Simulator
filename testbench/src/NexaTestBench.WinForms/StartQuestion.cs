using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>시험을 시작하기 전에 묻는 내용. 실제 설비에 무엇을 보내는지와 미리 할 일을 보인다.</summary>
internal static class StartQuestion
{
    public const string CannotStop = "시험을 중지해도 이미 움직이는 설비는 멈추지 않습니다. 급하면 설비의 비상 정지를 누르세요.";

    public static bool IsNeeded(ScenarioPlan plan) => plan.NeedsCaution || plan.Scenario.Replay || PrepOf(plan) is not null;

    public static QuestionCard Of(ScenarioPlan plan, IEnumerable<LinkSetup> links)
    {
        (bool real, bool replay) = (plan.NeedsCaution, plan.Scenario.Replay);
        LinkSetup[] all = [.. links];
        LinkSetup[] away = [.. ReplayGuard.Away(plan, all)];
        var facts = new List<PropertyListItem>();
        // 이름은 처음 줄에만 적는다.
        void Add(string name, IEnumerable<PropertyListItem> rows) => facts.AddRange(rows.Select((row, index) =>
            new PropertyListItem(index == 0 ? name : string.Empty, row.Value) { Detail = row.Detail, Monospace = row.Monospace, Tone = row.Tone }));
        static PropertyListItem Row(string value, string detail = "") => new(string.Empty, value) { Detail = detail };

        Add("시나리오", [Row($"{plan.Scenario.Id} {plan.Scenario.Name}")]);
        if (PrepOf(plan) is string prep) Add("먼저 할 일", [Row(prep)]);
        if (real)
        {
            Step[] sent = [.. plan.Visible.Select(index => plan.Scenario.Steps[index]).Where(step => ScenarioPlan.Sends(step, plan.Mode))];
            Add("보낼 곳", all.Where(link => sent.Any(step => ScenarioPlan.LinksOf(plan.Profile, plan.Mode, step).Contains(link.Link))).Select(link =>
                Row($"{plan.Profile.NameOf(link.Real!)} {link.Address}", link.Link.Via is string via ? $"{via} 주소" : string.Empty)));
            Add("보낼 명령", CommandsOf(plan, sent));
            Add("바꿀 신호", sent.Where(step => step.Signal is not null).Select(step => step.Signal!).Distinct().Select(signal =>
                new PropertyListItem(string.Empty, $"{signal} {plan.Profile.Signals[signal]}") { Monospace = true }));
            Add("보내기 전 확인", SafetyOf(plan));
        }
        else if (replay)
        {
            Add("보낼 곳", all.Where(link => link.Role != LinkRole.None).Select(link =>
                new PropertyListItem(string.Empty, $"{plan.Profile.NameOf(link.Real!)} {(link.Role == LinkRole.Listen ? "접속 대기" : link.Address)}") { Detail = link.Link.Name, Tone = away.Contains(link) ? VisualTone.Warning : VisualTone.Neutral }));
            Add("보낼 것", [Row($"메시지와 신호 {ReplayGuard.SentCount(plan):N0}건", "로그에 남은 순서와 간격 그대로")]);
        }

        return new QuestionCard(
            real ? plan.Mode.Caution ?? string.Empty : replay ? "로그에 남은 메시지와 신호를 다시 보낼까요?" : "시작하기 전에 준비하세요.",
            real ? CannotStop : replay ? "제품이 실제 설비에 연결되어 있으면 설비가 움직일 수 있습니다. 제품의 설비 주소가 이 PC인지 먼저 확인하세요." : null, facts,
            [.. new[] { PrepOf(plan) is null ? null : "먼저 할 일을 마쳤습니다.", real ? "설비 주변에 사람이 없고, 비상 정지를 바로 누를 수 있습니다." : null,
                replay && !real ? "제품이 실제 설비에 연결되어 있지 않습니다." : null, away.Length > 0 ? NotInUse(away) : null }.OfType<string>()],
            real || replay ? "보내고 시작" : "시작");
    }

    /// <summary>로그를 재생할 제품이 다른 PC에 있을 때, 접속하기 전에 묻는 내용.</summary>
    public static QuestionCard OfConnecting(Profile profile, IReadOnlyList<LinkSetup> away) => new(
        "이 PC가 아닌 곳에 연결할까요?", "이 시험 방식에는 로그 재생이 있습니다. 재생을 시작하면 로그에 남은 명령이 연결한 제품에 그대로 갑니다.",
        [.. away.Select((link, index) => new PropertyListItem(index == 0 ? "연결할 곳" : string.Empty, $"{profile.NameOf(link.Real!)} {link.Address}") { Detail = link.Link.Name, Tone = VisualTone.Warning })],
        [NotInUse(away)], "연결");

    private static string NotInUse(IEnumerable<LinkSetup> away) => $"이 PC가 아닌 {string.Join(", ", away.Select(link => link.Host).Distinct())}에 있는 제품은 생산에 쓰지 않습니다.";

    private static string? PrepOf(ScenarioPlan plan) => plan.Scenario.Prep?.For(plan.Mode);

    /// <summary>이름이 같아도 내용이 다르면 따로 적는다. 시험할 때마다 바뀌는 값은 빼고 설비가 할 일만 남긴다.</summary>
    private static IEnumerable<PropertyListItem> CommandsOf(ScenarioPlan plan, IEnumerable<Step> sent) =>
        sent.Where(step => step.Message is not null).Select(step =>
        {
            MessageDefinition definition = plan.Profile.Messages[step.Message!];
            string values = string.Join(" · ", step.Examples(definition).Where(example => definition.Vary?.Contains(example.Name) != true).Select(example => $"{example.Name} {example.Value}"));
            return (Title: $"{step.Message} {definition.Title}{(step.Reply ? " 답" : string.Empty)}", Values: values);
        }).GroupBy(command => command).Select(same =>
            new PropertyListItem(string.Empty, same.Key.Title + (same.Count() > 1 ? $" · {same.Count()}번" : string.Empty)) { Detail = same.Key.Values });

    /// <summary>보내기 직전마다 다시 읽는 것과, 시작할 때 한 번만 보는 것을 나누어 적는다. 다시 읽지 않는 프로필이면 보내기 전에 알 수 있게 한다.</summary>
    private static IEnumerable<PropertyListItem> SafetyOf(ScenarioPlan plan)
    {
        string before = string.Join(", ", plan.Visible.TakeWhile(index => !ScenarioPlan.Sends(plan.Scenario.Steps[index], plan.Mode))
            .Where(index => plan.KindOf(index) == StepKind.Auto).Select(index => StepText.NameOf(plan.Scenario.Steps[index], plan.Profile)));
        if (plan.ChecksSafety)
        {
            yield return new(string.Empty, $"{string.Join(", ", plan.Profile.SafetyOn.Select(signal => $"{signal} {plan.Profile.Signals[signal]}"))} ON · {plan.Links.First(link => link.Signals).Name} 연결됨")
            {
                Detail = "보낼 때마다 PLC에서 다시 읽습니다. 하나라도 맞지 않으면 보내지 않고 시험을 중단합니다. 켜 둔 신호를 끄는 것은 막지 않습니다.",
            };
            if (before.Length > 0) yield return new(string.Empty, before) { Detail = "시작할 때 한 번 봅니다. 맞지 않으면 보내지 않습니다." };
        }
        else if (before.Length > 0)
            yield return new(string.Empty, before) { Detail = "시작할 때 한 번만 봅니다. 그 뒤에 비상이 되거나 이송 허가가 꺼져도 보냅니다.", Tone = VisualTone.Warning };
        else yield return new(string.Empty, "없음. 설비 상태를 읽지 않고 바로 보냅니다.") { Tone = VisualTone.Warning };
    }
}
