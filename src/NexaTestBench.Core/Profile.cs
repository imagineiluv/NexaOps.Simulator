using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>값 하나, 또는 시험 방식마다 다른 값.</summary>
    /// <remarks>시험 방식마다 적은 값에 없는 방식은 그 항목을 적지 않은 것으로 본다. 나머지 방식에 쓰는 기본값은 없다.</remarks>
    public sealed class ByMode<T> where T : class
    {
        private readonly T? _single;
        private readonly IReadOnlyDictionary<string, T>? _each;

        public ByMode(T single) => _single = single;

        public ByMode(IReadOnlyDictionary<string, T> each) => _each = each;

        public IEnumerable<T> Values => _each is null ? new[] { _single! } : _each.Values;

        public T? For(TestMode mode) => _each is null ? _single : _each.GetValueOrDefault(mode.Id);
    }

    /// <summary>프로그램 하나를 시험하는 데 필요한 참여자, 연결, 메시지, 시나리오.</summary>
    public sealed class Profile
    {
        public string Id { get; init; } = null!;
        public string Name { get; init; } = null!;
        public string? Version { get; init; }
        public string? Equipment { get; init; }
        public string? SignalNote { get; init; }
        /// <summary>Exact source revision for a generated, loopback-only bounded flow draft.</summary>
        public string? FlowSourceRevision { get; init; }
        public int? FlowSourceStepCount { get; init; }
        public bool FlowLocalOnly => FlowSourceRevision is not null;
        public IReadOnlyList<ScenarioFlowOccurrence> FlowOccurrences { get; init; } = Array.Empty<ScenarioFlowOccurrence>();
        public IReadOnlyList<Participant> Participants { get; init; } = null!;
        public IReadOnlyList<TestMode> Modes { get; init; } = null!;
        public IReadOnlyList<ProfileLink> Links { get; init; } = null!;

        /// <summary>신호 이름과 PLC 주소. 적은 순서를 지킨다.</summary>
        public OrderedDictionary<string, string> Signals { get; init; } = null!;

        public OrderedDictionary<string, PlcItemDefinition> PlcItems { get; init; } = new();
        public NativeMapBindingSnapshot? NativeMapBindings { get; internal init; }
        public string? EffectiveBindingRevision => NativeMapBindings?.EffectiveBindingRevision;
        public bool IsHistoricalNativeMapSnapshot { get; internal init; }
        public bool SameRevision(Profile other)=>Id==other.Id&&Written==other.Written&&EffectiveBindingRevision==other.EffectiveBindingRevision;

        /// <summary>테스터가 PLC를 대신할 때 처음부터 켜 둘 신호.</summary>
        public IReadOnlyList<string> SignalsOn { get; init; } = Array.Empty<string>();

        /// <summary>실제 설비에 보내기 직전마다 다시 읽어 ON인지 볼 신호. 비상이 아님, 이송 허가처럼 하나라도 OFF면 보내지 않아야 하는 것을 적는다.</summary>
        public IReadOnlyList<string> SafetyOn { get; init; } = Array.Empty<string>();

        public OrderedDictionary<string, MessageDefinition> Messages { get; init; } = null!;
        public IReadOnlyList<Scenario> Scenarios { get; init; } = null!;

        /// <summary>파일에 적힌 그대로의 글자. 저장할 때 쓴다.</summary>
        public string Written { get; internal set; } = string.Empty;

        public string NameOf(string participant) =>
            Participants.FirstOrDefault(item => item.Id == participant)?.Name ?? participant;

        public IEnumerable<Scenario> ScenariosOf(TestMode mode) =>
            Scenarios.Where(scenario => scenario.Modes is null || scenario.Modes.Contains(mode.Id));
    }

    public sealed class Participant
    {
        public string Id { get; init; } = null!;
        public string Name { get; init; } = null!;
        public string? Sub { get; init; }
    }

    public sealed class TestMode
    {
        public string Id { get; init; } = null!;
        public string Name { get; init; } = null!;

        /// <summary>시험 대상인 참여자.</summary>
        public IReadOnlyList<string> Target { get; init; } = null!;

        public IReadOnlyList<string> Hide { get; init; } = null!;
        public string? Note { get; init; }

        /// <summary>시작 전 확인 창의 제목. 실제 설비에 보내지 않는 방식이면 null.</summary>
        public string? Caution => RawCaution?.ValueKind == JsonValueKind.String ? RawCaution.Value.GetString() : null;

        internal JsonElement? RawCaution { get; init; }
    }

    public sealed class ProfileLink
    {
        public string Id { get; init; } = null!;
        public string Name { get; init; } = null!;
        public string Client { get; init; } = null!;
        public string Server { get; init; } = null!;

        /// <summary>통신 종류. 연결하지 않는 사이면 null.</summary>
        public string? Kind => RawKind?.ValueKind == JsonValueKind.String ? RawKind.Value.GetString() : null;

        public string? KindName { get; init; }
        public string? Via { get; init; }
        public string? Topic { get; init; }
        public ByMode<string>? Address { get; init; }
        public string? Note { get; init; }
        public bool Signals { get; init; }
        public string? Ready { get; init; }
        public string? NativeDefinition { get; init; }

        internal JsonElement? RawKind { get; init; }
        internal ByMode<JsonElement[]>? RawOptions { get; init; }
        internal ByMode<JsonElement[]>? RawMatch { get; init; }

        /// <summary>이 시험 방식의 통신 설정.</summary>
        public IReadOnlyList<LinkOption> OptionsFor(TestMode mode) =>
            (RawOptions?.For(mode) ?? Array.Empty<JsonElement>()).Select(option => new LinkOption(option[0].GetString()!, MessageContent.Plain(option[1]),
                option.GetArrayLength() > 2 && MessageContent.Plain(option[2]) is { Length: > 0 } unit ? unit : null)).ToArray();

        /// <summary>시험 대상 프로그램에 맞춰야 하는 설정. {host}와 {port}는 그대로 둔다.</summary>
        internal IEnumerable<(string Name, string Value)> MatchesFor(TestMode mode) =>
            (RawMatch?.For(mode) ?? Array.Empty<JsonElement>()).Select(match => (match[0].GetString()!, MessageContent.Plain(match[1])));

        internal bool Joins(string? one, string? other) =>
            (Client == one || Client == other) && (Server == one || Server == other);
    }

    public sealed class MessageDefinition
    {
        public string Kind { get; init; } = null!;
        public string Title { get; init; } = null!;
        public IReadOnlyList<string>? Fields { get; init; }
        public IReadOnlyList<string>? ReplyFields { get; init; }
        public string? Topic { get; init; }

        /// <summary>시험할 때마다 바뀌는 값의 이름.</summary>
        public IReadOnlyList<string>? Vary { get; init; }

        /// <summary>테스터가 먼저 보낼 때 시험마다 새 번호를 붙일 값의 이름.</summary>
        public IReadOnlyList<string>? Renew { get; init; }

        /// <summary>이름이 같은 다른 메시지와 구별할 값의 이름. 이 값이 단계에 적은 것과 다르면 기다리던 메시지가 아니다.</summary>
        public IReadOnlyList<string>? Key { get; init; }

        /// <summary>시나리오에 없는 요청이 왔을 때 테스터가 저절로 보낼 답의 값. 저절로 답하지 않으면 null이고, 본문이 없는 답이면 비어 있다.</summary>
        public IReadOnlyList<Example>? Answer => RawAnswer is null ? null : RawAnswer.Select(item => new Example(MessageContent.Plain(item[0]), new[] { MessageContent.Plain(item[1]) })).ToArray();

        /// <summary>SECS 본문의 구조. 본문이 없는 메시지면 null.</summary>
        public SecsShape? Body => RawBody is JsonElement body ? SecsShape.Read(body) : null;

        internal JsonElement? RawBody { get; init; }
        internal JsonElement[]? RawAnswer { get; init; }

        /// <summary>frame 본문의 칸 이름.</summary>
        public string FieldOf(bool request, int column)
        {
            IReadOnlyList<string> names = request ? Fields! : ReplyFields ?? new[] { Fields![0], "표시" };
            return column < names.Count ? names[column] : $"항목 {column + 1}";
        }
    }

    public sealed class Scenario
    {
        public string Id { get; init; } = null!;
        public string Name { get; init; } = null!;
        public string? Group { get; init; }
        public bool Fresh { get; init; }

        /// <summary>통신 로그에서 만든 시나리오인지. 로그에 남은 것을 그대로 다시 보내므로 보낼 곳을 먼저 확인한다.</summary>
        public bool Replay { get; init; }

        /// <summary>원래 로그에서 재생한 범위의 시작. 처음부터 재생했으면 null. 원래 로그와 비교할 때 같은 범위만 본다.</summary>
        public DateTimeOffset? LogSince { get; init; }

        /// <summary>원래 로그에서 재생한 범위의 끝. 끝까지 재생했으면 null.</summary>
        public DateTimeOffset? LogUntil { get; init; }

        public IReadOnlyList<string>? Modes { get; init; }
        public ByMode<string>? Goal { get; init; }
        public ByMode<string>? Prep { get; init; }

        /// <summary>신호 차트에 보일 신호. 없으면 차트를 보이지 않는다.</summary>
        public IReadOnlyList<string>? Wave { get; init; }

        public IReadOnlyList<Step> Steps { get; init; } = null!;

        /// <summary>신호 차트 아래에 보일 구간.</summary>
        public IEnumerable<StepTimer> Timers => (RawTimers ?? Array.Empty<JsonElement>()).Select(timer =>
            new StepTimer(timer[0].GetString()!, timer[1].GetInt32(), timer[2].GetInt32()));

        internal JsonElement[]? RawTimers { get; init; }
    }

    /// <summary>단계 둘 사이의 구간. 순번은 0부터 센다.</summary>
    public sealed record StepTimer(string Name, int From, int To);

    /// <summary>시나리오의 한 단계. 주고받는 단계는 From과 To를, 한쪽에서 하는 일은 At을 쓴다.</summary>
    public sealed class Step
    {
        /// <summary>시험 전에 보일 예시 시각(초).</summary>
        public double Time { get; init; }

        public string? From { get; init; }
        public string? To { get; init; }
        public string? At { get; init; }
        public IReadOnlyList<string>? Modes { get; init; }
        public bool Both { get; init; }
        public bool Reply { get; init; }
        public string? Link { get; init; }
        public string? Message { get; init; }
        public string? Signal { get; init; }
        public string? PlcItem { get; init; }
        public string? PlcValue { get; init; }
        /// <summary>Explicit receive-only matching of a selected native SMD repeating shape; null keeps exact fixture matching.</summary>
        public string? SecsMatch { get; init; }
        public bool? SecsValues { get; init; }
        public NativeSecsShapeContract? NativeSecs { get; init; }
        internal bool NativeSecsWritten { get; init; }
        public bool? On { get; init; }
        public string? Label { get; init; }
        public string? Note { get; init; }
        public string Text { get; init; } = null!;
        public string? Expect { get; init; }
        public string? Ask { get; init; }
        public ByMode<string>? Do { get; init; }
        public ByMode<string>? Check { get; init; }
        public ByMode<string>? Limit { get; init; }
        public double? Since { get; init; }
        public bool Wait { get; init; }
        public bool Off { get; init; }
        public string? Tone { get; init; }
        public string? Source { get; init; }
        public string? SourceNote { get; init; }
        public FrameContent? Frame { get; init; }

        /// <summary>메시지나 신호가 아닌 단계에서 테스터가 볼 것.</summary>
        public Sight? See { get; init; }

        /// <summary>앞 단계보다 먼저 와도 정상인 메시지나 신호면 true.</summary>
        public bool Early { get; init; }

        /// <summary>Explicitly mark an eligible informational row as unchecked, never a passed criterion.</summary>
        public bool Skip { get; init; }

        /// <summary>메시지가 싣는 값의 이름과 예시. 받을 때는 예시 가운데 하나와 같아야 하고, 보낼 때는 첫 예시를 보낸다.</summary>
        public IEnumerable<Example> Examples(MessageDefinition definition) =>
            Frame is FrameContent frame ? frame.Body.Split('|').Select((value, column) => new Example(definition.FieldOf(frame.IsRequest, column), new[] { value }))
            : Json is JsonElement json ? json.EnumerateObject().Select(property => new Example(property.Name, new[] { MessageContent.Plain(property.Value) }))
            : (Items ?? Array.Empty<JsonElement>()).Select(item => new Example(MessageContent.Plain(item[0]), item.EnumerateArray().Skip(1).Select(MessageContent.Plain).ToArray()));

        /// <summary>json 메시지의 예시.</summary>
        public JsonElement? Json { get; init; }

        internal JsonElement[]? Items { get; init; }

        /// <summary>프로필에 적힌 그대로의 글자.</summary>
        public string Written { get; init; } = null!;
    }

    /// <summary>메시지가 싣는 값 하나의 이름과, 정상인 값.</summary>
    public sealed record Example(string Name, IReadOnlyList<string> Values)
    {
        public string Value => Values[0];
    }

    /// <summary>테스터가 통신 기록과 신호에서 볼 것. 적은 것이 모두 맞아야 한다.</summary>
    public sealed class Sight
    {
        /// <summary>연결되어 있어야 하는 연결.</summary>
        public string? Open { get; init; }

        /// <summary>끊겨야 하는 연결.</summary>
        public string? Closed { get; init; }

        public IReadOnlyList<string> On { get; init; } = null!;
        public IReadOnlyList<string> Off { get; init; } = null!;

        /// <summary>CIM이 읽어야 하는 신호.</summary>
        public IReadOnlyList<string> Read { get; init; } = null!;

        /// <summary>시험을 시작한 뒤로 시험 대상이 보낸 메시지의 이름과 횟수.</summary>
        public IEnumerable<(string Message, int Times)> Count => (RawCount ?? Array.Empty<JsonProperty>()).Select(item => (item.Name, item.Value.GetInt32()));

        /// <summary>횟수를 지켜볼 시간(초).</summary>
        public double? For { get; init; }

        public IEnumerable<string> Signals => On.Concat(Off).Concat(Read);

        internal JsonProperty[]? RawCount { get; init; }
    }

    public sealed class FrameContent
    {
        public string Direction { get; init; } = null!;
        public double Result { get; init; }
        public string Body { get; init; } = null!;
        public string? Type { get; init; }
        public string? Reason { get; init; }

        public bool IsRequest => Direction == "REQ";

        /// <summary>0과 48('0')이 수락이고 나머지는 거절이다.</summary>
        public bool Accepted => Result is 0 or 48;
    }
}
