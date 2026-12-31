using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>프로필 항목에 적을 수 있는 값의 모양.</summary>
    public enum ProfileForm
    {
        Text,
        Flag,
        Number,
        List,
        Names,
        Map,

        /// <summary>정해진 모양이 없어 뒤에서 따로 보는 것.</summary>
        CheckedLater,
    }

    /// <summary>프로필에 적을 수 있는 항목.</summary>
    /// <param name="Name">파일에 적는 이름.</param>
    /// <param name="Form">값의 모양.</param>
    /// <param name="Required">꼭 적어야 하는지.</param>
    /// <param name="ByMode">시험 방식마다 다르게 적을 수 있는지.</param>
    public sealed record ProfileField(string Name, ProfileForm Form, bool Required, bool ByMode);

    /// <summary>프로필의 모양을 검사한다: 모르는 항목, 빠진 항목, 다른 형식.</summary>
    /// <remarks>이름을 잘못 적으면 적지 않은 것과 같아져 제한 시간이나 안전 확인이 조용히 빠지므로 모르는 항목도 오류다.</remarks>
    internal static class ProfileShape
    {
        private static readonly ProfileField[]
            ProfileFields = Fields("schema:T! id:T! name:T! version:T equipment:T participants:L! modes:L! links:L signals:O plcItems:O nativePlcBindings:O signalsOn:S safetyOn:S signalNote:T flowSourceRevision:T flowSourceStepCount:N flowOccurrences:L messages:O scenarios:L!"),
            ParticipantFields = Fields("id:T! name:T! sub:T"),
            ModeFields = Fields("id:T! name:T! target:S! hide:S! note:T caution:?"),
            LinkFields = Fields("id:T! name:T! client:T! server:T! kind:? kindName:T via:T topic:T address:T* options:L* match:L* note:T signals:B ready:T nativeDefinition:T"),
            MessageFields = Fields("kind:T! title:T! fields:S replyFields:S topic:T vary:S body:? renew:S key:S answer:L"),
            FlowOccurrenceFields = Fields("sourceIndex:N! occurrence:N! outputIndex:N occurrenceId:T! disposition:T! outputRevision:T"),
            ScenarioFields = Fields("id:T! name:T! group:T fresh:B replay:B logSince:T logUntil:T modes:S goal:T* prep:T* wave:S timers:L steps:L!"),
            StepFields = Fields("t:N! from:T to:T at:T modes:S both:B reply:B link:T msg:T sig:T on:B plcItem:T plcValue:T label:T note:T text:T! expect:T ask:T do:T* check:T* limit:T* since:N wait:B off:B tone:T src:T srcNote:T frame:O items:L json:O see:O early:B skip:B secsMatch:T secsValues:B secsNative:O"),
            PlcItemFields = Fields("address:T! representation:T! points:N! multiplier:N readOnly:B"),
            FrameFields = Fields("dir:T! result:N! body:T! type:T reason:T"),
            SightFields = Fields("open:T closed:T on:S off:S read:S count:O for:N");

        /// <summary>목록의 항목 하나에 적을 수 있는 것을 적는 순서대로 돌려준다. 신호에는 주소뿐이라 비어 있다.</summary>
        internal static IReadOnlyList<ProfileField> FieldsOf(DraftList? list, bool step) => step ? StepFields : list switch
        {
            null => ProfileFields, DraftList.Participants => ParticipantFields, DraftList.Modes => ModeFields, DraftList.Links => LinkFields,
            DraftList.Signals => Array.Empty<ProfileField>(), DraftList.Messages => MessageFields, _ => ScenarioFields,
        };

        /// <summary>모양이 맞으면 프로필을, 아니면 null을 돌려주고 이유를 <paramref name="problems"/>에 적는다.</summary>
        public static Profile? Read(JsonElement root, ProblemList problems,NativeMapBindingSnapshot? snapshot=null,bool historical=false)
        {
            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add("JSON 객체가 아닙니다.");
                return null;
            }

            if (Get(root, "schema") is not { ValueKind: JsonValueKind.String } schema || schema.GetString() != ProfileFile.Schema)
            {
                problems.Add($"schema가 {ProfileFile.Schema}이 아닙니다.");
                return null;
            }

            HashSet<string> modes = new();
            CheckForm(root, ProfileFields, "프로필");
            if (problems.Count > 0) return null;

            foreach (JsonElement mode in List(root, "modes"))
                if (Text(mode, "id") is string id) modes.Add(id);

            CheckList("participants", ParticipantFields, "참여자 ", "name");
            CheckList("modes", ModeFields, "시험 방식 ", "name");
            CheckList("links", LinkFields, "연결 ", "name");
            CheckList("scenarios", ScenarioFields, string.Empty, "id");
            if (Get(root, "flowSourceStepCount") is JsonElement total && !total.TryGetInt32(out _))
                problems.Say("분기 / 반복 초안", "원본 단계 수가 잘못되었습니다.");
            foreach (JsonElement row in List(root, "flowOccurrences"))
            {
                CheckForm(row, FlowOccurrenceFields, "펼친 단계의 기록");
                if (row.ValueKind != JsonValueKind.Object ||
                    Get(row, "sourceIndex") is not { ValueKind: JsonValueKind.Number } source || !source.TryGetInt32(out _) ||
                    Get(row, "occurrence") is not { ValueKind: JsonValueKind.Number } occurrence || !occurrence.TryGetInt32(out _) ||
                    (Get(row, "outputIndex") is JsonElement output && (output.ValueKind != JsonValueKind.Number || !output.TryGetInt32(out _))) ||
                    Text(row, "disposition") is not ("Selected" or "NotSelected" or "NotVisible"))
                    problems.Say("펼친 단계의 기록", "단계 번호나 상태가 잘못되었습니다.");
            }
            foreach (JsonProperty plc in Map(root, "plcItems"))
            {
                CheckForm(plc.Value, PlcItemFields, $"plcItems {plc.Name}");
                if (Get(plc.Value, "points") is JsonElement points && (points.ValueKind != JsonValueKind.Number || !points.TryGetInt32(out _)))
                    problems.Say($"plcItems {plc.Name}", "points must be a whole number.");
            }
            foreach (JsonProperty message in Map(root, "messages")) CheckForm(message.Value, MessageFields, $"메시지 {message.Name}");
            foreach (JsonProperty signal in Map(root, "signals"))
                if (signal.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(signal.Value.GetString()))
                    problems.Say($"신호 {signal.Name}", "PLC 주소를 글자로 적으세요. 예: \"M104\"");
            if (problems.Count > 0) return null;

            foreach (JsonElement scenario in List(root, "scenarios"))
            {
                string id = Text(scenario, "id")!;
                JsonElement[] steps = List(scenario, "steps");
                if (steps.Length == 0) problems.Say(id, "단계가 없습니다.");
                foreach (string name in new[] { "logSince", "logUntil" })
                    if (Text(scenario, name) is not null && Moment(scenario, name) is null) problems.Say(id, $"{name}에 시차까지 적은 시각이 필요함. 예: \"2026-12-24T09:12:00.000+09:00\"");
                for (int index = 0; index < steps.Length; index++)
                {
                    string where = StepName(id, index);
                    CheckForm(steps[index], StepFields, where);
                    if (Get(steps[index], "frame") is { ValueKind: JsonValueKind.Object } frame) CheckForm(frame, FrameFields, $"{where}의 frame");
                    if (Get(steps[index], "see") is { ValueKind: JsonValueKind.Object } see) CheckForm(see, SightFields, $"{where}의 see");
                }
            }

            return problems.Count > 0 ? null : Build(root,snapshot,historical);

            void CheckList(string name, ProfileField[] fields, string word, string titleField)
            {
                JsonElement[] list = List(root, name);
                if (list.Length == 0 && name != "links") problems.Say(name, "목록이 비어 있습니다.");
                var seen = new HashSet<string>();
                for (int index = 0; index < list.Length; index++)
                {
                    string? title = Text(list[index], titleField);
                    CheckForm(list[index], fields, string.IsNullOrEmpty(title) ? $"{name}의 {index + 1}번째" : word + title);
                    if (Text(list[index], "id") is { Length: > 0 } id && !seen.Add(id)) problems.Say(name, $"id가 {id}인 항목이 두 개 이상입니다.");
                }
            }

            void CheckForm(JsonElement item, ProfileField[] fields, string where)
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    problems.Say(where, "{ } 안에 이름과 값으로 적으세요.");
                    return;
                }

                foreach (JsonProperty property in item.EnumerateObject())
                    if (!fields.Any(field => field.Name == property.Name)) problems.Say(where, $"모르는 항목이 있습니다({property.Name}). 이름을 확인하세요.");

                foreach (ProfileField field in fields)
                {
                    if (Get(item, field.Name) is not JsonElement value)
                    {
                        if (field.Required) problems.Say(where, $"꼭 적어야 하는 항목이 없습니다({field.Name}).");
                        continue;
                    }

                    if (field.Form == ProfileForm.CheckedLater) continue;
                    if (!field.ByMode || value.ValueKind != JsonValueKind.Object)
                    {
                        CheckValue(value, field, where);
                        continue;
                    }

                    JsonProperty[] each = value.EnumerateObject().ToArray();
                    if (each.Length == 0) problems.Say(where, $"{field.Name}에 적은 값이 없습니다.");
                    foreach (JsonProperty mode in each)
                        if (!modes.Contains(mode.Name)) problems.Say(where, $"{field.Name}에 적은 시험 방식이 modes에 없습니다({mode.Name}).");
                    foreach (JsonProperty mode in each) CheckValue(mode.Value, field, where);
                }
            }

            void CheckValue(JsonElement value, ProfileField field, string where)
            {
                (string how, bool fits) = field.Form switch
                {
                    ProfileForm.Text => ("글자로", value.ValueKind == JsonValueKind.String),
                    ProfileForm.Flag => ("true나 false로", value.ValueKind is JsonValueKind.True or JsonValueKind.False),
                    ProfileForm.Number => ("숫자로", value.ValueKind == JsonValueKind.Number && Bcl.IsFinite(value.GetDouble())),
                    ProfileForm.List => ("목록 [ ]으로", value.ValueKind == JsonValueKind.Array),
                    ProfileForm.Names => ("겹치지 않는 이름의 목록 [ ]으로", IsNameList(value)),
                    _ => ("{ } 안에 이름과 값으로", value.ValueKind == JsonValueKind.Object),
                };
                if (!fits) problems.Say(where, $"{field.Name} 항목은 {how} 적으세요.");
                else if (field.Form == ProfileForm.Text && field.Name != "plcValue" && string.IsNullOrWhiteSpace(value.GetString()))
                    problems.Say(where, $"{field.Name} 항목이 비어 있습니다. 쓰지 않으면 지우세요.");
            }
        }

        internal static string StepName(string scenario, int index) => $"{scenario}의 {index + 1}단계";

        private static bool IsNameList(JsonElement value) =>
            value.ValueKind == JsonValueKind.Array &&
            value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString())) &&
            value.EnumerateArray().Select(item => item.GetString()).Distinct().Count() == value.GetArrayLength();

        /// <summary>T 글자, B true나 false, N 수, L 목록, S 이름 목록, O 이름과 값. !는 꼭 적는 것, *는 시험 방식마다 다르게 적을 수 있는 것, ?는 뒤에서 따로 보는 것.</summary>
        private static ProfileField[] Fields(string text) =>
        text.Split(' ').Select(item =>
            {
                string[] parts = item.Split(':');
                ProfileForm form = parts[1][0] switch
                {
                    'T' => ProfileForm.Text, 'B' => ProfileForm.Flag, 'N' => ProfileForm.Number, 'L' => ProfileForm.List, 'S' => ProfileForm.Names, 'O' => ProfileForm.Map,
                    _ => ProfileForm.CheckedLater,
                };
                return new ProfileField(parts[0], form, parts[1].Contains('!'), parts[1].Contains('*'));
            }).ToArray();

        private static JsonElement? Get(JsonElement item, string name) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) ? value : null;

        private static string? Text(JsonElement item, string name) =>
            Get(item, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

        private static JsonElement[] List(JsonElement item, string name) =>
            Get(item, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray().ToArray() : Array.Empty<JsonElement>();

        private static JsonProperty[] Map(JsonElement item, string name) =>
            Get(item, name) is { ValueKind: JsonValueKind.Object } value ? value.EnumerateObject().ToArray() : Array.Empty<JsonProperty>();

        private static string[]? Names(JsonElement item, string name) =>
            Get(item, name) is JsonElement ? List(item, name).Select(value => value.GetString()!).ToArray() : null;

        private static bool Flag(JsonElement item, string name) => Get(item, name)?.ValueKind == JsonValueKind.True;

        private static ByMode<string>? TextByMode(JsonElement item, string name) => PerMode(item, name, value => value.GetString()!);

        private static ByMode<JsonElement[]>? ListByMode(JsonElement item, string name) =>
            PerMode<JsonElement[]>(item, name, value => value.EnumerateArray().ToArray());

        private static ByMode<T>? PerMode<T>(JsonElement item, string name, Func<JsonElement, T> read) where T : class =>
            Get(item, name) is not JsonElement value ? null
            : value.ValueKind != JsonValueKind.Object ? new ByMode<T>(read(value))
            : new ByMode<T>(value.EnumerateObject().ToDictionary(mode => mode.Name, mode => read(mode.Value)));

        private static Profile Build(JsonElement root,NativeMapBindingSnapshot? snapshot,bool historical)
        {
            var signals = new OrderedDictionary<string, string>();
            foreach (JsonProperty signal in Map(root, "signals")) signals.Add(signal.Name, signal.Value.GetString()!);
            var plcItems = new OrderedDictionary<string, PlcItemDefinition>();
            foreach (JsonProperty plc in Map(root, "plcItems"))
                plcItems.Add(plc.Name, new PlcItemDefinition(Text(plc.Value, "address")!, Text(plc.Value, "representation")!,
                    Get(plc.Value, "points")!.Value.GetInt32(), Get(plc.Value, "multiplier")?.GetDouble() ?? 1, Get(plc.Value, "readOnly")?.GetBoolean() ?? false));
            if(snapshot is not null)
            {
                foreach(var field in snapshot.Fields)
                    if(field.Kind==NativeMapBindingKind.Signal)signals.Add(field.Alias,field.Address);
                    else plcItems.Add(field.Alias,field.TypedDefinition!);
                signals.Freeze();plcItems.Freeze();
            }
            var messages = new OrderedDictionary<string, MessageDefinition>();
            foreach (JsonProperty message in Map(root, "messages"))
                messages.Add(message.Name, new MessageDefinition
                {
                    Kind = Text(message.Value, "kind")!, Title = Text(message.Value, "title")!, Topic = Text(message.Value, "topic"),
                    Fields = Names(message.Value, "fields"), ReplyFields = Names(message.Value, "replyFields"), Vary = Names(message.Value, "vary"),
                    Renew = Names(message.Value, "renew"), Key = Names(message.Value, "key"), RawBody = Get(message.Value, "body"),
                    RawAnswer = Get(message.Value, "answer") is null ? null : List(message.Value, "answer"),
                });

            return new Profile
            {
                Id = Text(root, "id")!, Name = Text(root, "name")!, Version = Text(root, "version"),
                Equipment = Text(root, "equipment"), SignalNote = Text(root, "signalNote"), FlowSourceRevision = Text(root, "flowSourceRevision"), SignalsOn = Names(root, "signalsOn") ?? Array.Empty<string>(), SafetyOn = Names(root, "safetyOn") ?? Array.Empty<string>(),
                FlowSourceStepCount = Get(root, "flowSourceStepCount")?.GetInt32(), FlowOccurrences = List(root, "flowOccurrences").Select(row => new ScenarioFlowOccurrence(
                    Get(row, "sourceIndex")!.Value.GetInt32(), Get(row, "occurrence")!.Value.GetInt32(), Get(row, "outputIndex")?.GetInt32(),
                    Text(row, "occurrenceId")!, (ScenarioFlowDisposition)Enum.Parse(typeof(ScenarioFlowDisposition), Text(row, "disposition")!))
                    { OutputRevision = Text(row, "outputRevision") }).ToArray(),
                Signals = signals, PlcItems = plcItems, NativeMapBindings=snapshot, IsHistoricalNativeMapSnapshot=historical, Messages = messages,
                Participants = List(root, "participants").Select(item => new Participant
                {
                    Id = Text(item, "id")!, Name = Text(item, "name")!, Sub = Text(item, "sub"),
                }).ToArray(),
                Modes = List(root, "modes").Select(item => new TestMode
                {
                    Id = Text(item, "id")!, Name = Text(item, "name")!, Target = Names(item, "target")!, Hide = Names(item, "hide")!,
                    Note = Text(item, "note"), RawCaution = Get(item, "caution"),
                }).ToArray(),
                Links = List(root, "links").Select(item => new ProfileLink
                {
                    Id = Text(item, "id")!, Name = Text(item, "name")!, Client = Text(item, "client")!, Server = Text(item, "server")!,
                    KindName = Text(item, "kindName"), Via = Text(item, "via"), Topic = Text(item, "topic"), Address = TextByMode(item, "address"),
                    Note = Text(item, "note"), Signals = Flag(item, "signals"), Ready = Text(item, "ready"), NativeDefinition = Text(item, "nativeDefinition"),
                    RawKind = Get(item, "kind"), RawOptions = ListByMode(item, "options"), RawMatch = ListByMode(item, "match"),
                }).ToArray(),
                Scenarios = List(root, "scenarios").Select(item => new Scenario
                {
                    Id = Text(item, "id")!, Name = Text(item, "name")!, Group = Text(item, "group"), Fresh = Flag(item, "fresh"), Replay = Flag(item, "replay"), LogSince = Moment(item, "logSince"), LogUntil = Moment(item, "logUntil"),
                    Modes = Names(item, "modes"), Goal = TextByMode(item, "goal"), Prep = TextByMode(item, "prep"), Wave = Names(item, "wave"),
                    RawTimers = Get(item, "timers") is null ? null : List(item, "timers"),
                    Steps = List(item, "steps").Select(BuildStep).ToArray(),
                }).ToArray(),
            };
        }

        private static DateTimeOffset? Moment(JsonElement item, string name) =>
            DateTimeOffset.TryParseExact(Text(item, name), "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset at) ? at : null;

        private static Step BuildStep(JsonElement item) => new()
        {
            Time = Get(item, "t")!.Value.GetDouble(), Text = Text(item, "text")!, Written = item.GetRawText(),
            From = Text(item, "from"), To = Text(item, "to"), At = Text(item, "at"), Modes = Names(item, "modes"), Link = Text(item, "link"),
            Both = Flag(item, "both"), Reply = Flag(item, "reply"), Wait = Flag(item, "wait"), Off = Flag(item, "off"),
            Message = Text(item, "msg"), Signal = Text(item, "sig"), PlcItem = Text(item, "plcItem"), PlcValue = Text(item, "plcValue"), On = Get(item, "on") is null ? null : Flag(item, "on"),
            Label = Text(item, "label"), Note = Text(item, "note"), Expect = Text(item, "expect"), Ask = Text(item, "ask"),
            Do = TextByMode(item, "do"), Check = TextByMode(item, "check"), Limit = TextByMode(item, "limit"),
            Since = Get(item, "since")?.GetDouble(), Tone = Text(item, "tone"), Source = Text(item, "src"), SourceNote = Text(item, "srcNote"),
            Items = Get(item, "items") is null ? null : List(item, "items"), Json = Get(item, "json"),
            SecsMatch = Text(item,"secsMatch"), SecsValues = Get(item,"secsValues") is null ? null : Flag(item,"secsValues"),
            NativeSecsWritten = Get(item,"secsNative") is not null,
            NativeSecs = Get(item,"secsNative") is JsonElement native && Get(item,"secsValues") is JsonElement nativeValues &&
                (nativeValues.ValueKind is JsonValueKind.True or JsonValueKind.False) &&
                NativeSecsShapeContract.TryRead(native,nativeValues.GetBoolean(),out var contract,out _) ? contract : null,
            Frame = Get(item, "frame") is not JsonElement frame ? null : new FrameContent
            {
                Direction = Text(frame, "dir")!, Result = Get(frame, "result")!.Value.GetDouble(), Body = Text(frame, "body")!,
                Type = Text(frame, "type"), Reason = Text(frame, "reason"),
            },
            Early = Flag(item, "early"), Skip = Flag(item, "skip"),
            See = Get(item, "see") is not JsonElement see ? null : new Sight
            {
                Open = Text(see, "open"), Closed = Text(see, "closed"), On = Names(see, "on") ?? Array.Empty<string>(), Off = Names(see, "off") ?? Array.Empty<string>(), Read = Names(see, "read") ?? Array.Empty<string>(),
                RawCount = Get(see, "count") is null ? null : Map(see, "count"), For = Get(see, "for")?.GetDouble(),
            },
        };
    }
}
