using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.WinForms;

/// <summary>연결을 시나리오와 같은 순서 차트에 넣을 자료로 바꾼다. 화살표는 접속하는 방향이다.</summary>
internal static class LinkChart
{
    public static IReadOnlyList<SequenceColumn> Columns { get; } =
    [
        new("주소", 168, SequenceColumnSide.Right),
        new("상태", 112, SequenceColumnSide.Right),
    ];

    public static IEnumerable<SequenceParticipant> Participants(Profile profile, TestMode mode, IReadOnlyList<LinkItem> items) =>
        profile.Participants.Where(participant => items.Any(item => item.Setup.Link.Client == participant.Id || item.Setup.Link.Server == participant.Id))
            .Select(participant => ScenarioChart.Lane(participant, mode));

    public static SequenceStep Row(LinkItem item, bool hasProblem)
    {
        LinkSetup setup = item.Setup;
        (string text, VisualTone tone, VectorIcon? icon) = StatusOf(item, hasProblem);
        SequenceStep row = SequenceStep.Message(setup.Link.Client, setup.Link.Server, setup.Link.Name);
        row.Detail = setup.KindName;
        row.BothWays = setup.Link.Via is not null;
        row.State = item.Status.State == ConnectionState.Connected ? SequenceStepState.Reached : tone == VisualTone.Danger ? SequenceStepState.Waiting : SequenceStepState.Upcoming;
        row.Tone = tone;
        row.Cells = [setup.Role == LinkRole.None ? null : new(setup.Address) { Monospace = true }, new(text) { Tone = tone, Icon = icon }];
        return row;
    }

    public static (string Text, VisualTone Tone, VectorIcon? Icon) StatusOf(LinkItem item, bool hasProblem) =>
        item.Setup.Role == LinkRole.None ? ("필요 없음", VisualTone.Neutral, null)
        : hasProblem ? ("설정 확인", VisualTone.Danger, ScenarioChart.Fail)
        : item.Status.State switch
        {
            ConnectionState.Connected => ("연결됨", VisualTone.Neutral, ScenarioChart.Ok),
            ConnectionState.Waiting => (item.Setup.Role == LinkRole.Listen ? "기다리는 중" : "접속하는 중", VisualTone.Neutral, null),
            ConnectionState.Failed => ("접속 실패", VisualTone.Danger, ScenarioChart.Fail),
            ConnectionState.Lost => ("끊김", VisualTone.Danger, ScenarioChart.Fail),
            _ => ("연결 안 됨", VisualTone.Neutral, null),
        };
}
