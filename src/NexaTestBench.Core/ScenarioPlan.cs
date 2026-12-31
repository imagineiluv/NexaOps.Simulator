using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>단계를 판정하는 방법. <see cref="Auto"/>와 <see cref="Manual"/>만 OK와 NG를 만든다.</summary>
    public enum StepKind
    {
        /// <summary>테스터가 받은 것을 보고 자동으로 판정한다.</summary>
        Auto,

        /// <summary>사람이 확인해 판정한다.</summary>
        Manual,

        /// <summary>테스터가 보낸다.</summary>
        Send,

        /// <summary>테스터가 대신하는 쪽에서 처리한다.</summary>
        Self,

        /// <summary>시간이 흐르는 구간.</summary>
        Wait,

        /// <summary>흐름만 표시한다.</summary>
        None,
    }

    /// <summary>제한 시간과, 프로필의 예시 시각으로 계산한 사용 시간.</summary>
    public sealed record StepLimit(string? Name, double Seconds, double? Used)
    {
        public bool Over => Used >= Seconds;
    }

    /// <summary>시험 방식 하나에서 본 시나리오. 보이는 단계, 판정 방법, 연결, 제한 시간을 정한다.</summary>
    public sealed partial class ScenarioPlan
    {
        private IReadOnlyList<ProfileLink>? _links;

        public ScenarioPlan(Profile profile, TestMode mode, Scenario scenario)
        {
            Profile = profile;
            Mode = mode;
            Scenario = scenario;
            Visible = Enumerable.Range(0, scenario.Steps.Count).Where(index => IsVisible(scenario.Steps[index], mode)).ToArray();
            Participants = profile.Participants.Where(participant => Visible.Select(index => scenario.Steps[index]).Any(step =>
                step.At == participant.Id || step.From == participant.Id || step.To == participant.Id)).ToArray();
        }

        public Profile Profile { get; }
        public TestMode Mode { get; }
        public Scenario Scenario { get; }

        /// <summary>이 시험 방식에서 보이는 단계의 순번. 프로필에 적은 순번이며 0부터 센다.</summary>
        public IReadOnlyList<int> Visible { get; }

        /// <summary>보이는 단계에 나오는 참여자.</summary>
        public IReadOnlyList<Participant> Participants { get; }

        /// <summary>이 시나리오가 실제로 쓰는 연결.</summary>
        public IReadOnlyList<ProfileLink> Links => _links ??= Profile.Links.Where(link => InUse(link, Mode) && Visible.Select(index => Scenario.Steps[index]).Any(step =>
            LinksOf(Profile, Mode, step).Contains(link) || step.See?.Open == link.Id || step.See?.Closed == link.Id || (link.Signals && (step.Off || step.See?.Signals.Any() == true || ChecksSafety)) || CountedLinks(step).Contains(link))).ToArray();

        /// <summary>실제 설비에 명령이나 신호를 보내는지 알려 준다. 시작 전에 사람이 확인해야 한다.</summary>
        public bool NeedsCaution => Mode.Caution is not null && Visible.Any(index => KindOf(index) == StepKind.Send && (Scenario.Steps[index].Message ?? Scenario.Steps[index].Signal ?? Scenario.Steps[index].PlcItem) is not null);

        /// <summary>실제 설비에 보내기 직전마다 프로필의 안전 신호를 다시 읽는지 알려 준다.</summary>
        public bool ChecksSafety => NeedsCaution && Profile.SafetyOn.Count > 0;

        public int JudgedCount => Visible.Count(index => IsJudged(KindOf(Scenario.Steps[index], Mode)));

        public StepKind KindOf(int index) => KindOf(Scenario.Steps[index], Mode);

        public StepLimit? LimitOf(int index) => LimitOf(Scenario, index, Mode, Visible);

        /// <summary>시험 대상이 이 메시지를 테스터에 보내는, 보이는 단계.</summary>
        public IEnumerable<Step> ComingWith(string message) => Visible.Select(index => Scenario.Steps[index]).Where(step =>
            step.Message == message && Mode.Target.Contains(step.From) && !Mode.Target.Contains(step.To) && LinksOf(Profile, Mode, step).Count > 0);

        /// <summary>받은 횟수를 셀 JSON 메시지가 어떻게 오는지 보일 단계.</summary>
        /// <remarks>한 번도 오지 않아야 하는 메시지는 이 시나리오에 단계가 없을 수 있다. 그때는 같은 시험 방식의 다른 시나리오에서 찾는다.</remarks>
        public IReadOnlyList<Step> CountedAs(string message, int times)
        {
            Step[] own = ComingWith(message).ToArray();
            return own.Length > 0 || times > 0 ? own
                : Profile.ScenariosOf(Mode).Where(other => other != Scenario).SelectMany(other => new ScenarioPlan(Profile, Mode, other).ComingWith(message)).ToArray();
        }

        private IEnumerable<ProfileLink> CountedLinks(Step step) => step.See is not Sight see || KindOf(step, Mode) != StepKind.Auto ? Array.Empty<ProfileLink>()
            : see.Count.Where(count => Profile.Messages[count.Message].Kind == "json").SelectMany(count => CountedAs(count.Message, count.Times)).Select(counted => LinksOf(Profile, Mode, counted)[0]);

        public static bool IsJudged(StepKind kind) => kind is StepKind.Auto or StepKind.Manual;

        /// <summary>테스터가 명령이나 신호를 내보내는 단계인지 알려 준다.</summary>
        /// <remarks>안전 확인과 남은 신호를 이것으로 정하므로 프로필의 check로 바꿀 수 없다.</remarks>
        public static bool Sends(Step step, TestMode mode) =>
            step.At is null && (step.Message is not null || step.Signal is not null || step.PlcItem is not null) && !mode.Target.Contains(step.From) &&
            (mode.Target.Contains(step.To) || step.Signal is not null);

        public static StepKind KindOf(Step step, TestMode mode)
        {
            if (Sends(step, mode)) return StepKind.Send;
            if (step.Check?.For(mode) is string check) return ParseKind(check);
            if (step.Wait) return StepKind.Wait;
            if (step.At is not null) return mode.Target.Contains(step.At) ? StepKind.Manual : StepKind.Self;

            bool from = mode.Target.Contains(step.From), to = mode.Target.Contains(step.To);
            if (step.Both) return from || to ? StepKind.Auto : StepKind.None;
            if (from) return StepKind.Auto;
            return to || step.Signal is not null ? StepKind.Send : StepKind.None;
        }

        /// <summary>테스터가 한쪽 끝만 맡아 실제로 쓰는 연결인지 알려 준다.</summary>
        public static bool InUse(ProfileLink link, TestMode mode) =>
            link.Kind is not null && !mode.Hide.Contains(link.Client) && !mode.Hide.Contains(link.Server) &&
            mode.Target.Contains(link.Client) != mode.Target.Contains(link.Server);

        /// <summary>단계가 실제로 지나가는 연결. 신호는 신호 연결로, 나머지는 두 참여자를 잇는 연결로 간다.</summary>
        public static IReadOnlyList<ProfileLink> LinksOf(Profile profile, TestMode mode, Step step)
        {
            if (step.At is not null) return Array.Empty<ProfileLink>();
            ProfileLink[] used = profile.Links.Where(link => InUse(link, mode)).ToArray();
            if (step.Signal is not null) return used.Where(link => link.Signals).ToArray();
            if (step.PlcItem is not null) return used.Where(link => link.Signals && link.Kind == "mc3e" && link.Joins(step.From, step.To)).ToArray();
            ProfileLink[] between = used.Where(link => link.Joins(step.From, step.To) && (step.Link is null || link.Id == step.Link)).ToArray();
            ProfileLink[] commands = between.Where(link => !link.Signals).ToArray();
            return commands.Length > 0 ? commands : between;
        }

        internal static bool IsVisible(Step step, TestMode mode) =>
            (step.Modes is null || step.Modes.Contains(mode.Id)) &&
            !(step.At is not null ? mode.Hide.Contains(step.At) : mode.Hide.Contains(step.From) || mode.Hide.Contains(step.To));

        internal static StepKind ParseKind(string check) => (StepKind)Enum.Parse(typeof(StepKind), check, ignoreCase: true);

        /// <summary>제한 시간을 바로 앞 단계나 since 단계부터 잰다. 처음 보이는 단계는 시작한 때부터, 기다리는 단계는 다음 단계까지 잰다.</summary>
        internal static StepLimit? LimitOf(Scenario scenario, int index, TestMode mode, IReadOnlyList<int> visible)
        {
            IReadOnlyList<Step> steps = scenario.Steps;
            Step step = steps[index];
            if (step.Limit?.For(mode) is not string text || LimitPattern().Match(text) is not { Success: true } match) return null;

            bool first = step.Since is null && !step.Wait && visible.Count > 0 && visible[0] == index;
            int startIndex = step.Since is double since ? (int)since : step.Wait ? index : index - 1;
            double? start = first ? 0 : startIndex >= 0 && startIndex < steps.Count ? steps[startIndex].Time : null;
            double? end = !step.Wait ? step.Time : index + 1 < steps.Count ? steps[index + 1].Time : null;
            return new StepLimit(
                match.Groups[1].Success ? match.Groups[1].Value : null,
                double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                end - start is double used ? Math.Floor((used * 10) + 0.5) / 10 : null);
        }

        /// <summary>"3초"나 "T1 3초".</summary>
        private static readonly Regex LimitPatternPattern = new(@"^(?:([^0-9\s]\S*)\s+)?([0-9]+(?:\.[0-9]+)?)초\z", RegexOptions.CultureInvariant);

        internal static Regex LimitPattern() => LimitPatternPattern;
    }
}
