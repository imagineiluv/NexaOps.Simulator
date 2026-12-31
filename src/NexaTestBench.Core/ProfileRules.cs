using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>모양이 맞는 프로필의 뜻을 검사한다.</summary>
    internal static partial class ProfileRules
    {
        internal static readonly OrderedDictionary<string, string> LinkKinds = new()
        {
            ["tcp"] = "TCP", ["mc3e"] = "Mitsubishi MC 3E", ["hsms"] = "HSMS", ["mqtt"] = "MQTT",
        };

        private static readonly string[] StepKinds = new[] { "auto", "manual", "send", "self", "wait", "none" };

        /// <summary>메시지 형식마다 내용을 적는 항목과 보낼 수 있는 연결.</summary>
        private static readonly OrderedDictionary<string, (string Body, string[] Carriers)> MessageKinds = new()
        {
            ["frame"] = ("frame", new[] { "tcp" }), ["secs"] = ("items", new[] { "hsms" }), ["json"] = ("json", new[] { "tcp", "mqtt" }),
        };

        public static void Check(Profile profile, ProblemList problems)
        {
            CheckNames(profile, problems);
            if (problems.Count > 0) return;
            CheckModes(profile, problems);
            if (profile.FlowLocalOnly && (profile.FlowSourceRevision!.Length != 64 || profile.FlowSourceRevision.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f')) ||
                profile.Modes.Count != 1 || profile.Scenarios.Count != 1 || profile.SafetyOn.Count != 0 ||
                profile.Modes[0].RawCaution?.ValueKind != JsonValueKind.False || profile.Scenarios[0].Replay || profile.Scenarios[0].Fresh ||
                LinkSetup.For(profile, profile.Modes[0]).Any(link => link.Role != LinkRole.None && link.Host != LinkSetup.ThisComputer)))
                problems.Say("분기 / 반복 초안", "주의 확인이 없는 시험 방식 하나, 시나리오 하나, 원본 확인값이 있고 이 PC(127.0.0.1)에만 연결해야 합니다.");
            if (profile.FlowLocalOnly && !ValidFlowManifest(profile) || !profile.FlowLocalOnly && (profile.FlowOccurrences.Count > 0 || profile.FlowSourceStepCount is not null))
                problems.Say("분기 / 반복 초안", "펼친 단계의 기록이 없거나 지금 단계와 맞지 않습니다. 원본을 고친 뒤 초안을 다시 만드세요.");
        }

        /// <summary>없는 이름을 가리키는 곳, 함께 쓸 수 없는 항목, 적어도 쓰이지 않는 항목을 찾는다.</summary>
        private static bool ValidFlowManifest(Profile profile)
        {
            if (profile.Scenarios.Count != 1 || profile.FlowOccurrences.Count is < 1 or > 512) return false;
            if (profile.FlowSourceStepCount is not int sourceCount || sourceCount is < 1 or > ScenarioFlowDraftCompiler.MaximumSteps ||
                !profile.FlowOccurrences.Select(row => row.SourceIndex).Distinct().Order().SequenceEqual(Enumerable.Range(0, sourceCount))) return false;
            foreach (var group in profile.FlowOccurrences.GroupBy(row => row.SourceIndex))
            {
                if (group.Any(row => row.Disposition != ScenarioFlowDisposition.Selected) ? group.Count() != 1 :
                    !group.Select(row => row.Occurrence).SequenceEqual(Enumerable.Range(1, group.Count()))) return false;
            }
            IReadOnlyList<Step> steps = profile.Scenarios[0].Steps;
            if (steps.Count > ScenarioFlowDraftCompiler.MaximumSteps ||
                profile.FlowOccurrences.Select(row => row.OccurrenceId).Distinct().Count() != profile.FlowOccurrences.Count) return false;
            ScenarioFlowOccurrence[] selected = profile.FlowOccurrences.Where(row => row.Disposition == ScenarioFlowDisposition.Selected).ToArray();
            if (!selected.Select(row => row.OutputIndex).SequenceEqual(Enumerable.Range(0, steps.Count).Select(index => (int?)index))) return false;
            foreach (ScenarioFlowOccurrence row in profile.FlowOccurrences)
            {
                if (row.SourceIndex is < 0 or >= ScenarioFlowDraftCompiler.MaximumSteps ||
                    row.OccurrenceId != $"step-{row.SourceIndex}-occ-{row.Occurrence}") return false;
                if (row.Disposition != ScenarioFlowDisposition.Selected)
                {
                    if (row.OutputIndex is not null || row.OutputRevision is not null || row.Occurrence != 0) return false;
                    continue;
                }
                if (row.Occurrence is < 1 or > ScenarioFlowDraftCompiler.MaximumRepeat ||
                    row.OutputIndex is not int index || index < 0 || index >= steps.Count ||
                    steps[index].SourceNote?.EndsWith($"flow:{profile.FlowSourceRevision}:{row.OccurrenceId}", StringComparison.Ordinal) != true ||
                    row.OutputRevision != ScenarioFlowDraftCompiler.Hash(System.Text.Json.Nodes.JsonNode.Parse(steps[index].Written)!.ToJsonString()))
                    return false;
            }
            return true;
        }

        private static void CheckNames(Profile profile, ProblemList problems)
        {
            HashSet<string> participants = new HashSet<string>(profile.Participants.Select(item => item.Id)), modes = new HashSet<string>(profile.Modes.Select(item => item.Id));

            foreach (TestMode mode in profile.Modes) CheckMode(mode);
            foreach (ProfileLink link in profile.Links) CheckLink(link);
            foreach (string signal in profile.SignalsOn)
                if (!profile.Signals.ContainsKey(signal)) problems.Say("프로필", $"signalsOn에 적은 신호가 signals에 없습니다({signal}).");
            foreach (string signal in profile.SafetyOn)
                if (!profile.Signals.ContainsKey(signal)) problems.Say("프로필", $"safetyOn에 적은 신호가 signals에 없습니다({signal}).");
            bool bits = profile.Links.Any(link => link.Signals && link.Kind == "mc3e");
            foreach ((string name, string address) in profile.Signals)
            {
                if (bits && !BitAddress().IsMatch(address)) problems.Say($"신호 {name}", $"비트로 읽을 수 없는 PLC 주소입니다({address}). M100이나 X1F처럼 적으세요.");
                string? twin = profile.Signals.Where(item => item.Key != name && item.Value == address).Select(item => item.Key).FirstOrDefault();
                if (twin is not null && string.CompareOrdinal(twin, name) < 0) problems.Say($"신호 {name}", $"{twin}과 PLC 주소가 같습니다({address}).");
            }

            CheckPlcItems(profile, problems);
            foreach ((string name, MessageDefinition message) in profile.Messages) CheckMessage(name, message);
            foreach (Scenario scenario in profile.Scenarios)
            {
                CheckModeNames(scenario.Modes, scenario.Id);
                foreach (string signal in scenario.Wave ?? Array.Empty<string>())
                    if (!profile.Signals.ContainsKey(signal)) problems.Say(scenario.Id, $"wave에 적은 신호가 signals에 없습니다({signal}).");
                foreach (JsonElement timer in scenario.RawTimers ?? Array.Empty<JsonElement>())
                    if (!IsTimer(timer, scenario.Steps.Count)) problems.Say(scenario.Id, "timers는 [이름, 시작 단계, 끝 단계] 목록으로 적으세요. 단계는 0부터 셉니다.");
                for (int index = 0; index < scenario.Steps.Count; index++) CheckStep(scenario, index);
            }

            void CheckMode(TestMode mode)
            {
                string where = $"시험 방식 {mode.Name}";
                if (mode.Target.Count == 0) problems.Say(where, "시험 대상(target)을 하나 이상 적으세요.");
                foreach (string id in mode.Target.Concat(mode.Hide)) CheckParticipant(id, where);
                foreach (string id in mode.Target)
                    if (mode.Hide.Contains(id)) problems.Say(where, $"시험 대상은 hide로 숨길 수 없습니다({id}).");

                // 빠뜨리면 실제 설비의 안전 확인이 꺼지므로 둘 중 하나를 꼭 적게 한다.
                bool stated = mode.RawCaution?.ValueKind == JsonValueKind.False ||
                    (mode.Caution?.Trim() is { Length: > 0 } caution && caution is not ("true" or "false"));
                if (!stated) problems.Say(where, "caution이 필요합니다. 실제 설비에 보내면 확인 창의 제목을, 아니면 false를 적으세요.");
                if (!profile.ScenariosOf(mode).Any()) problems.Say(where, "이 방식에서 쓸 수 있는 시나리오가 없습니다.");
            }

            void CheckLink(ProfileLink link)
            {
                string where = $"연결 {link.Name}";
                CheckParticipant(link.Client, where);
                CheckParticipant(link.Server, where);
                if (link.Client == link.Server) problems.Say(where, "client와 server가 같습니다.");
                if (link.RawKind?.ValueKind != JsonValueKind.Null && !(link.Kind is string kind && LinkKinds.ContainsKey(kind)))
                    problems.Say(where, $"kind는 {string.Join(", ", LinkKinds.Keys)} 가운데 하나여야 합니다. 연결하지 않는 사이면 null을 적으세요.");
                if ((link.Kind == "mqtt") != (link.Via is not null))
                    problems.Say(where, link.Via is not null ? "via는 mqtt에만 적습니다." : "mqtt에는 중계 서버의 이름을 via에 적으세요.");
                if (link.Topic is not null && link.Kind != "mqtt") problems.Say(where, "topic은 mqtt에만 적습니다.");
                if (link.Signals && profile.Signals.Count == 0 && (link.Kind != "mc3e" || profile.PlcItems.Count == 0)) problems.Say(where, "신호를 주고받는 연결이면 신호 이름과 PLC 주소를 signals에 적으세요.");

                // 테스터가 모르는 이름을 그냥 넘기면 적은 제한 시간을 쓰는 것으로 잘못 알게 된다.
                IReadOnlyList<string>? known = link.Kind is string used && LinkKinds.ContainsKey(used) ? LinkOptionNames.Of(used) : null;
                foreach (JsonElement[] list in link.RawOptions?.Values ?? Array.Empty<JsonElement[]>())
                    foreach (JsonElement option in list)
                    {
                        JsonElement[] cells = Cells(option);
                        string? unit = cells.Length == 3 && !IsText(cells[2], string.Empty) ? MessageContent.Plain(cells[2]) : null;
                        if (!IsNamed(cells) || cells.Length is < 2 or > 3 || IsText(cells[1], string.Empty) ||
                            list.Count(other => Cells(other) is { Length: > 0 } row && IsText(row[0], cells[0].GetString()!)) > 1)
                            problems.Say(where, "options는 [이름, 값, 단위] 목록으로 적으세요. 단위가 없으면 [이름, 값]입니다.");
                        else if (known?.Contains(cells[0].GetString()!) == false)
                            problems.Say(where, known.Count == 0 ? $"{link.Kind}에는 options를 적지 않습니다."
                                : $"options에 쓸 수 없는 이름입니다({cells[0].GetString()}). {link.Kind}에는 {string.Join(", ", known)}만 적습니다.");
                        else if (known is not null && IsText(cells[0], LinkOptionNames.SecsRole))
                        {
                            if (unit is not null || MessageContent.Plain(cells[1]) is not ("host" or "equipment"))
                                problems.Say(where, "SECS role must be host or equipment (no unit).");
                        }
                        else if (known is not null && IsText(cells[0], LinkOptionNames.Session))
                        {
                            if (unit is not null || !int.TryParse(MessageContent.Plain(cells[1]), NumberStyles.None, CultureInfo.InvariantCulture, out int session) || session > ushort.MaxValue)
                                problems.Say(where, "options의 세션 번호는 단위 없이 0부터 65535까지의 정수로 적으세요.");
                        }
                        else if (known is not null && unit != "초")
                            problems.Say(where, $"options의 {Korean.Josa(cells[0].GetString()!, "은", "는")} 초 단위로 적으세요. 예: [\"{cells[0].GetString()}\", \"3\", \"초\"]");
                        else if (unit is not null && !(NumberOf(cells[1]) > 0))
                            problems.Say(where, $"options의 {Korean.Josa(cells[0].GetString()!, "은", "는")} 0보다 큰 수로 적으세요.");
                    }

                foreach (JsonElement match in (link.RawMatch?.Values ?? Array.Empty<JsonElement[]>()).SelectMany(list => list))
                    if (Cells(match) is not { Length: 2 } cells || !IsNamed(cells)) problems.Say(where, "match는 [이름, 값] 목록으로 적으세요.");
                foreach (TestMode mode in profile.Modes)
                    if (ScenarioPlan.InUse(link, mode) && !IsAddress(link.Address?.For(mode)))
                        problems.Say(where, $"{mode.Name}에서 쓸 주소를 포트까지 적으세요. 예: 192.0.2.20:7000");
            }

            void CheckMessage(string name, MessageDefinition message)
            {
                string where = $"메시지 {name}";
                if (!MessageKinds.ContainsKey(message.Kind))
                {
                    problems.Say(where, "kind는 frame, secs, json 가운데 하나여야 합니다.");
                    return;
                }

                if (message.Kind == "frame")
                {
                    if (message.Fields is not { Count: > 0 }) problems.Say(where, "frame에는 본문 칸의 이름을 fields에 적으세요.");
                    if (!FourLetters().IsMatch(name)) problems.Say(where, "frame의 메시지 이름은 영문과 숫자 4자까지입니다.");
                }
                else if (message.Fields is not null || message.ReplyFields is not null) problems.Say(where, "fields와 replyFields는 frame에만 적습니다.");
                if (message.Kind == "secs" && !StreamFunction().IsMatch(name)) problems.Say(where, "secs의 메시지 이름은 S6F13처럼 적으세요.");

                Step[] uses = profile.Scenarios.SelectMany(scenario => scenario.Steps).Where(step => step.Message == name).ToArray();
                CheckBody();
                CheckAnswer();
                bool repeated = message.Body?.HasRepeats == true;
                HashSet<string?> known = message.Kind switch
                {
                    "frame" => new HashSet<string?>((message.Fields ?? Array.Empty<string>()).Concat(message.ReplyFields ?? Array.Empty<string>())),
                    "secs" => new HashSet<string?>(uses.SelectMany(step => step.Items ?? Array.Empty<JsonElement>()).Select(item =>
                        Cells(item) is { Length: > 0 } row && row[0].ValueKind == JsonValueKind.String ? row[0].GetString() : null)),
                    _ => new HashSet<string?>(uses.Where(step => step.Json is not null).SelectMany(step => step.Json!.Value.EnumerateObject()).Select(item => item.Name)),
                };
                if (repeated)
                {
                    foreach (string field in (message.Vary ?? Array.Empty<string>()).Concat(message.Renew ?? Array.Empty<string>()).Concat(message.Key ?? Array.Empty<string>()))
                        if (SecsShape.IsCountField(field)) problems.Say(where, $"SECS repeat count is structural metadata, not vary/renew/key: {field}.");
                    foreach (string key in message.Key ?? Array.Empty<string>())
                        if (uses.Any(step => !ExamplesOf(step, message).Any(example => example.Name == key)))
                            problems.Say(where, $"SECS repeat key must be present in every use: {key}.");
                }
                if (uses.Length > 0 || message.Kind == "frame")
                    foreach (string vary in message.Vary ?? Array.Empty<string>())
                        if (!known.Contains(vary)) problems.Say(where, $"vary에 적은 이름이 메시지 내용에 없습니다({vary}).");
                foreach (string renew in message.Renew ?? Array.Empty<string>())
                {
                    if (message.Vary?.Contains(renew) != true)
                    {
                        problems.Say(where, $"renew에 적은 이름은 vary에도 적으세요({renew}).");
                        continue;
                    }

                    foreach (string value in uses.SelectMany(step => ExamplesOf(step, message)).Where(pair => pair.Name == renew).Select(pair => pair.Value).Distinct())
                        if (value.Length == 0 || value[^1] is not (>= '0' and <= '9')) problems.Say(where, $"renew에 적은 {renew}의 예시 값은 숫자로 끝나야 합니다({value}).");
                }

                if (uses.Length > 0 || message.Kind == "frame")
                    foreach (string key in message.Key ?? Array.Empty<string>())
                    {
                        if (!known.Contains(key)) problems.Say(where, $"key에 적은 이름이 메시지 내용에 없습니다({key}).");
                        // 빠진 단계에서는 구별하지 못하고 아무 메시지나 받는다.
                        else if (message.Kind == "json" && uses.Any(step => step.Json is JsonElement json && !json.TryGetProperty(key, out _)))
                            problems.Say(where, $"key에 적은 이름은 이 메시지를 쓰는 모든 단계의 내용에 있어야 합니다({key}).");
                    }

                void CheckAnswer()
                {
                    if (message.RawAnswer is not JsonElement[] answer) return;
                    if (message.Kind != "secs") problems.Say(where, "answer는 secs에만 적습니다.");
                    else if (!ProfileDraft.IsAnswer(name) || name.EndsWith("F0", StringComparison.Ordinal)) problems.Say(where, "answer는 답인 메시지에만 적습니다. S5F2처럼 함수 번호가 2 이상의 짝수입니다.");
                    else if (name is "S1F2" or "S1F14") problems.Say(where, "answer를 지우세요. S1F1과 S1F13에는 테스터가 언제나 답합니다.");
                    else if (!answer.All(item => Cells(item) is { Length: 2 } cells && IsFilledText(cells[0]) && cells.All(IsPlain))) problems.Say(where, "answer는 [이름, 값] 목록으로 적으세요. 본문이 없는 답이면 [ ]입니다.");
                    else if (message.RawBody is null && answer.Length > 0) problems.Say(where, "answer에 값을 적으려면 본문의 구조를 body에 적으세요.");
                    else CheckItems(name, "answer", answer, message.Body, text => problems.Say(where, text));
                }

                void CheckBody()
                {
                    if (message.Kind != "secs")
                    {
                        if (message.RawBody is not null) problems.Say(where, "body는 secs에만 적습니다.");
                        return;
                    }

                    if (message.RawBody is null)
                    {
                        if (uses.Any(step => step.Items is { Length: > 0 })) problems.Say(where, "secs에는 본문의 구조를 body에 적으세요. 예: [\"MODULEID:A28\", \"MCMD:U1\"]");
                        return;
                    }

                    if (message.Body is not SecsShape body)
                    {
                        problems.Say(where, "body는 \"이름:형식\"이나 그 목록 [ ]으로 적으세요. 형식은 A, B, BOOLEAN, U1, U2, U4, U8, I1, I2, I4, I8, F4, F8이고, A에는 A28처럼 길이를 붙일 수 있습니다.");
                        return;
                    }

                    if (!body.HasRepeats) foreach (IGrouping<string, SecsShape> same in body.Values.GroupBy(value => value.Name!).Where(group => group.Count() > 1))
                        problems.Say(where, $"body에 같은 이름이 두 번 있습니다({same.Key}).");
                }
            }

            static IEnumerable<(string? Name, string Value)> ExamplesOf(Step step, MessageDefinition message)
            {
                if (message.Kind == "frame")
                {
                    if (step.Frame is not FrameContent frame) return Array.Empty<(string? Name, string Value)>();
                    string?[] replyNames = new[] { message.Fields?.FirstOrDefault(), "표시" };
                    IReadOnlyList<string?> names = frame.IsRequest ? message.Fields ?? Array.Empty<string>() : message.ReplyFields ?? (IReadOnlyList<string?>)replyNames;
                    return frame.Body.Split('|').Select((value, column) => (column < names.Count ? names[column] : null, value));
                }

                return message.Kind == "secs"
                    ? (step.Items ?? Array.Empty<JsonElement>()).Select(Cells).Where(cells => cells.Length > 1 && cells[0].ValueKind == JsonValueKind.String && IsPlain(cells[1])).Select(cells => (cells[0].GetString(), MessageContent.Plain(cells[1])))
                    : step.Json is JsonElement json ? json.EnumerateObject().Where(item => IsPlain(item.Value)).Select(item => ((string?)item.Name, MessageContent.Plain(item.Value))) : Array.Empty<(string?, string)>();
            }

            void CheckStep(Scenario scenario, int index)
            {
                Step step = scenario.Steps[index];
                string where = ProfileShape.StepName(scenario.Id, index);
                void Say(string text) => problems.Say(where, text);
                MessageDefinition? definition = step.Message is null ? null : profile.Messages.GetValueOrDefault(step.Message);

                if (step.Time < 0) Say("시각 t는 0보다 작을 수 없습니다.");
                else if (index > 0 && step.Time < scenario.Steps[index - 1].Time) Say("시각 t가 앞 단계보다 빠릅니다.");
                CheckModeNames(step.Modes, where);
                if (step.At is not null ? step.From is not null || step.To is not null : step.From is null || step.To is null)
                    Say("주고받는 단계면 from과 to를, 한쪽에서 하는 일이면 at만 적으세요.");
                else if (step.At is null && step.From == step.To) Say("from과 to가 같습니다.");
                foreach (string? id in new[] { step.At, step.From, step.To })
                    if (id is not null) CheckParticipant(id, where);

                if (step.At is not null && (step.Message ?? step.Signal ?? step.PlcItem) is not null) Say("at과 msg, sig는 함께 적을 수 없습니다. 주고받는 단계면 from과 to를 적으세요.");
                if (new[] { step.Message, step.Signal, step.PlcItem, step.Label }.Count(name => name is not null) != 1)
                    Say(step.PlcItem is not null ? "Choose exactly one of msg, sig, plcItem or label." : "msg, sig, label 가운데 하나만 적으세요. 메시지에 덧붙일 말은 note에 적습니다.");
                // 양쪽 화살표에 명령이나 신호를 적으면 누가 보내는지 알 수 없어 안전 확인에서 빠진다.
                if (step.Both && (step.At ?? step.Message ?? step.Signal ?? step.PlcItem) is not null)
                    Say("both는 label만 적은 단계에 씁니다. 메시지와 신호는 보내는 단계와 받는 단계로 나누세요.");
                if ((step.Signal is not null) != (step.On is not null))
                    Say(step.Signal is not null ? "신호를 켜면 on에 true를, 끄면 false를 적으세요." : "on은 sig와 함께 적으세요.");
                if (step.Link is not null && (step.At ?? step.Signal ?? step.PlcItem) is not null)
                    Say("link는 메시지를 주고받는 단계에만 적습니다. 신호는 signals를 적은 연결로 갑니다.");
                else if (step.Link is not null && !profile.Links.Any(link => link.Id == step.Link && link.Joins(step.From, step.To)))
                    Say($"link에 적은 연결이 두 참여자 사이에 없습니다({step.Link}).");
                if (step.Message is not null && definition is null)
                {
                    Say($"메시지가 messages에 없습니다({step.Message}).");
                    return;
                }

                if ((step.PlcItem is null) != (step.PlcValue is null))
                    Say("plcItem and plcValue must be declared together.");
                if (step.PlcItem is string plcName)
                {
                    if (!profile.PlcItems.TryGetValue(plcName, out PlcItemDefinition plcItem))
                        Say($"plcItem is not declared in plcItems ({plcName}).");
                    else if (plcItem.ValidationError is null && step.PlcValue is string plcValue)
                    {
                        try
                        {
                            if (plcItem.CanonicalValue(plcValue) != plcValue)
                                Say("plcValue must use the exact canonical native value.");
                        }
                        catch (Exception error) when (error is ArgumentException || error is FormatException || error is OverflowException)
                        {
                            Say($"plcValue cannot be represented exactly ({plcName}): {error.Message}");
                        }
                    }
                    if (step.Early || step.Reply || step.Off || step.Wait || step.Do is not null || step.Ask is not null ||
                        step.See is not null || step.Check?.Values.Any(check => check != "auto" && check != "send") == true)
                        Say("plcItem steps require an explicit exact-value send or automatic comparison, without manual, replay or boolean controls.");
                    if (scenario.Replay) Say("Typed plcItem steps cannot be replayed from older boolean-only evidence.");
                }
                if (step.Signal is not null && !profile.Signals.ContainsKey(step.Signal)) Say($"신호가 signals에 없습니다({step.Signal}).");
                else if (step.Signal is not null && scenario.Wave is not null && !scenario.Wave.Contains(step.Signal))
                    Say($"신호가 wave에 없어 신호 차트에 보이지 않습니다({step.Signal}).");
                // 다른 단계에 적으면 끄지 않은 신호를 꺼진 것으로 셀 수 있다.
                if (step.Off && !(step.At is not null && scenario.Steps.Take(index).Any(earlier => earlier.Signal is not null && earlier.On == true)))
                    Say("off는 앞에서 켠 신호를 모두 끄는 at 단계에만 씁니다.");
                if (step.See is not null) CheckSight(step, step.See, Say);
                if(step.SecsMatch is not null && scenario.Replay)
                    Say("Native shape receive cannot be replayed from older evidence.");
                CheckContent(step, definition, Say);

                foreach (string limit in step.Limit?.Values ?? Array.Empty<string>())
                    if (ScenarioPlan.LimitPattern().Match(limit) is not { Success: true } match ||
                        !(double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) > 0))
                        Say($"제한 시간을 읽을 수 없습니다({limit}). 초 단위로 \"3초\"나 \"T1 3초\"처럼 붙여 적으세요.");
                if (step.Since is double since && !(Bcl.IsInteger(since) && since >= 0 && since < index))
                    Say("since는 앞 단계의 순번이어야 합니다. 첫 단계가 0입니다.");
                else if (step.Since is not null && step.Limit is null) Say("since는 limit과 함께 적으세요.");
                if (step.Wait && (step.At is null || step.Check is not null)) Say("wait은 at만 적은 단계에 쓰고 check와 함께 쓸 수 없습니다.");
                if (step.Tone is not (null or "ok" or "warn" or "fail")) Say("tone은 ok, warn, fail 가운데 하나여야 합니다.");
                foreach (string check in step.Check?.Values ?? Array.Empty<string>())
                    if (!StepKinds.Contains(check)) Say($"check에 적을 수 없는 값입니다({check}). {string.Join(", ", StepKinds)} 가운데 하나로 적으세요.");
            }

            // 테스터가 무엇을 보고 판정하는지 적는다. 말로만 적은 단계를 보지도 않고 OK로 세지 않기 위해서다.
            void CheckSight(Step step, Sight see, Action<string> say)
            {
                if ((step.Message ?? step.Signal ?? step.PlcItem) is not null || step.Off || step.Wait) say("see는 label만 적은 단계에 씁니다. 메시지와 신호는 적은 내용으로 판정합니다.");
                if ((see.Open ?? see.Closed) is null && !see.Signals.Any() && see.RawCount is not { Length: > 0 })
                    say("see에 볼 것을 적으세요. open, closed, on, off, read, count 가운데 하나입니다.");
                foreach (string? id in new[] { see.Open, see.Closed })
                    if (id is not null && profile.Links.All(link => link.Id != id)) say($"see에 적은 연결이 links에 없습니다({id}).");
                if (see.Open is not null && see.Open == see.Closed) say($"see의 open과 closed에 같은 연결을 적을 수 없습니다({see.Open}).");
                foreach (string signal in see.Signals.Distinct())
                    if (!profile.Signals.ContainsKey(signal)) say($"see에 적은 신호가 signals에 없습니다({signal}).");
                foreach (string signal in see.On)
                    if (see.Off.Contains(signal)) say($"see의 on과 off에 같은 신호를 적을 수 없습니다({signal}).");
                foreach (JsonProperty count in see.RawCount ?? Array.Empty<JsonProperty>())
                    if (!profile.Messages.ContainsKey(count.Name) || count.Value.ValueKind != JsonValueKind.Number || !(Bcl.IsInteger(count.Value.GetDouble()) && count.Value.GetDouble() >= 0))
                        say($"see의 count에는 메시지의 이름과 받은 횟수를 적으세요({count.Name}). 예: {{\"RGET\": 1}}");
                if ((see.RawCount is null) != (see.For is null) || see.For <= 0) say("see의 count는 지켜볼 시간 for와 함께 적으세요. 예: {\"count\": {\"RGET\": 1}, \"for\": 5}");
            }

            void CheckContent(Step step, MessageDefinition? definition, Action<string> say)
            {
                string? need = definition is not null && MessageKinds.TryGetValue(definition.Kind, out var kind) ? kind.Body : null;
                bool nativeShape = step.SecsMatch == "nativeShape";
                if(step.SecsMatch is not null || step.SecsValues is not null || step.NativeSecsWritten)
                {
                    if(!nativeShape || step.SecsValues is null || step.NativeSecs is not NativeSecsShapeContract native ||
                        need != "items" || definition is null || !native.CompatibleWith(definition.Body) || native.Code != step.Message)
                        say("Native shape receive requires one valid selected SMD snapshot, matching SECS message/shape and explicit values policy.");
                    else if(step.Source is null || step.Source.IndexOf("sha256:"+native.SourceSha256,StringComparison.Ordinal)<0)
                        say("Native SMD snapshot source digest does not match the step provenance.");
                    if(step.Items is not null || step.Frame is not null || step.Json is not null ||
                        definition?.Vary is not null || definition?.Renew is not null || definition?.Key is not null ||
                        definition?.RawAnswer is not null)
                        say("Native shape receive does not use exact item rows, capture/renew/key, or automatic answer metadata.");
                    if(step.NativeSecs is NativeSecsShapeContract incoming && ((incoming.Code is "S1F1" or "S1F13") ||
                        incoming.Wait && !step.Reply && profile.Messages.GetValueOrDefault($"S{incoming.Stream}F{incoming.Function+1}")?.RawAnswer is not null))
                        say("Native shape receive cannot use transport handshake or configured automatic replies.");
                    if(step.Do is not null || step.Ask is not null || step.Skip || step.See is not null)
                        say("Native shape receive requires a direct automatic wire observation, not a manual, skipped or unrelated check.");
                }
                (string Name, bool Written)[] bodies = new (string Name, bool Written)[] { ("frame", step.Frame is not null), ("items", step.Items is not null), ("json", step.Json is not null) };
                if (need is not null && !(nativeShape && need == "items") && !bodies.Any(body => body.Name == need && body.Written)) say($"메시지 {step.Message}의 내용을 {need}에 적으세요.");
                foreach ((string name, bool written) in bodies)
                    if (written && name != need)
                        say($"이 단계에서 쓰지 않는 항목입니다({name}). " +
                            (need is not null ? $"{step.Message}의 내용은 {need}에 적으세요." : "메시지 이름을 msg에 적으세요."));

                bool? answer = null;
                if (need == "frame" && step.Frame is FrameContent frame)
                {
                    if (frame.Direction is not ("REQ" or "REP" or "RSP")) say("frame의 dir은 REQ, REP, RSP 가운데 하나여야 합니다.");
                    if (!Bcl.IsInteger(frame.Result) || frame.Result is < 0 or > 255 || (frame.IsRequest && frame.Result != 0))
                        say("frame의 result는 보낼 때(REQ) 0, 답할 때 0부터 255까지의 정수로 적으세요. 0과 48이 수락입니다.");
                    if (new[] { frame.Type, frame.Reason }.Any(text => text is not null && !FourLetters().IsMatch(text)))
                        say("frame의 type과 reason은 영문과 숫자 4자까지입니다.");
                    int parts = frame.Body.Split('|').Length;
                    (string key, IReadOnlyList<string>? columns) = frame.IsRequest ? ("fields", definition!.Fields) : ("replyFields", definition!.ReplyFields);
                    if (columns is not null && parts != columns.Count)
                        say($"frame의 body가 {parts}칸입니다. {step.Message}의 {key}는 {columns.Count}칸입니다.");
                    answer = !frame.IsRequest;
                }
                else if (need == "items")
                {
                    if (step.Items is not null) CheckItems(step.Message!, "items", step.Items, definition!.Body, say);
                    // 함수 번호가 짝수면 답이다.
                    answer = step.Message!.Split('F') is { Length: > 1 } parts && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number % 2 == 0;
                }
                else if (need == "json" && step.Json is JsonElement json)
                {
                    string[] names = json.EnumerateObject().Select(item => item.Name).ToArray();
                    if (names.Length == 0) say("json에 내용이 없습니다.");
                    else if (names.All(modes.Contains)) say("json은 시험 방식마다 다르게 적을 수 없습니다.");
                }

                // 답을 지시로 잘못 적으면 시험 대상이 정하는 값으로 보고 비교하지 않는다.
                if (answer is bool isAnswer && isAnswer != step.Reply)
                    say(isAnswer ? $"{step.Message} 답입니다. reply에 true를 적으세요." : $"{Korean.Josa(step.Message!, "은", "는")} 답이 아닙니다. reply를 지우세요.");
            }

            static void CheckItems(string message, string key, JsonElement[] items, SecsShape? body, Action<string> say)
            {
                if (!items.All(item => Cells(item) is { Length: > 1 } cells && IsFilledText(cells[0]) && cells.All(IsPlain)))
                {
                    say("items는 [이름, 값] 목록으로 적으세요. 정상인 값이 여럿이면 [이름, 값, 값]으로 적습니다.");
                    return;
                }

                if (body is null) return;
                if (body.HasRepeats)
                {
                    var rows = items.Select(item => new Example(item[0].GetString()!, item.EnumerateArray().Skip(1).Select(MessageContent.Plain).ToArray())).ToArray();
                    try { body.Expand(rows); }
                    catch (InvalidOperationException error) { say($"{message} {key}: {error.Message}"); }
                    return;
                }
                SecsShape[] values = body.Values.ToArray();
                if (!values.Select(value => value.Name).SequenceEqual(items.Select(item => item[0].GetString())))
                {
                    say($"{key}에는 메시지 {message}의 body와 같은 이름을 같은 순서로 적으세요({string.Join(", ", values.Select(value => value.Name))}).");
                    return;
                }

                foreach ((SecsShape value, JsonElement item) in values.Zip(items))
                    foreach (string written in item.EnumerateArray().Skip(1).Select(MessageContent.Plain))
                        if (value.ValueOf(written) is null) say($"{value.Name}의 값을 {value.Type} 형식에 맞게 적으세요({written}).");
            }

            void CheckParticipant(string id, string where)
            {
                if (!participants.Contains(id)) problems.Say(where, $"참여자가 participants에 없습니다({id}).");
            }

            void CheckModeNames(IReadOnlyList<string>? names, string where)
            {
                if (names is null) return;
                if (names.Count == 0) problems.Say(where, "modes에 시험 방식을 하나 이상 적으세요.");
                foreach (string name in names)
                    if (!modes.Contains(name)) problems.Say(where, $"시험 방식이 modes에 없습니다({name}).");
            }
        }

        /// <summary>시험 방식마다 판정, 연결, 안전 확인이 빠지는 곳을 찾는다.</summary>
        private static void CheckPlcItems(Profile profile, ProblemList problems)
        {
            if (profile.PlcItems.Count == 0) return;
            if (!profile.Links.Any(link => link.Kind == "mc3e" && link.Signals))
                problems.Say("plcItems", "Typed PLC items require a native mc3e signal link.");
            if (profile.PlcItems.Count > 5000)
            {
                problems.Say("plcItems", "At most 5000 typed items are supported.");
                return;
            }
            long totalWords = 0;
            var writable = new List<(byte Device, long First, long End, string Name)>();
            foreach (var signal in profile.Signals)
            {
                var legacy = new PlcItemDefinition(signal.Value, "BIT", 1);
                if (legacy.ValidationError is null)
                    writable.Add((legacy.DeviceCode, legacy.PhysicalStart, legacy.PhysicalEnd, signal.Key));
            }
            foreach ((string name, PlcItemDefinition item) in profile.PlcItems)
            {
                string where = $"plcItems {name}";
                if (string.IsNullOrWhiteSpace(name) || profile.Signals.ContainsKey(name))
                    problems.Say(where, "Typed item names must be nonempty and distinct from signals.");
                if (item.ValidationError is string error)
                {
                    problems.Say(where, $"Invalid address, representation, points or multiplier: {error}");
                    continue;
                }
                totalWords += item.IsBitDevice ? (item.Points + 15) / 16 : item.WordCount;
                if (totalWords > 20000)
                {
                    problems.Say(where, "The total typed PLC word span exceeds 20000 points.");
                    break;
                }
                if (!item.ReadOnly) writable.Add((item.DeviceCode, item.PhysicalStart, item.PhysicalEnd, name));
            }
            foreach (var bank in writable.GroupBy(x => x.Device))
            {
                long end = -1;
                string prior = string.Empty;
                foreach (var span in bank.OrderBy(x => x.First).ThenByDescending(x => x.End))
                {
                    if (span.First < end)
                        problems.Say($"plcItems {span.Name}", $"Writable physical span overlaps {prior}. Declare disjoint items or explicit read-only aliases.");
                    if (span.End > end) { end = span.End; prior = span.Name; }
                }
            }

        }

        private static void CheckModes(Profile profile, ProblemList problems)
        {
            HashSet<Step> asked = new(ReferenceEqualityComparer.Instance), looked = new(ReferenceEqualityComparer.Instance), heard = new(ReferenceEqualityComparer.Instance);
            var carried = new Dictionary<string, string>();
            ProfileLink[] signalLinks = profile.Links.Where(link => link.Signals).ToArray();
            foreach (TestMode mode in profile.Modes)
                foreach (Scenario scenario in profile.ScenariosOf(mode))
                {
                    var plan = new ScenarioPlan(profile, mode, scenario);
                    string here = $"{scenario.Id}({mode.Name})";
                    if (plan.JudgedCount == 0) problems.Say(here, "판정할 단계가 없습니다. modes로 빼거나 check를 적으세요.");
                    CheckSignalOrder(plan, problems);

                    // 시험 대상끼리 주고받아 판정하지 않는 신호에는 연결이 없어도 된다.
                    int live = signalLinks.Count(link => ScenarioPlan.InUse(link, mode));
                    if (live != 1 && plan.Visible.Any(index => (scenario.Steps[index].Signal is not null || scenario.Steps[index].PlcItem is not null || scenario.Steps[index].See?.Signals.Any() == true) && plan.KindOf(index) != StepKind.None))
                    {
                        problems.Say(here, live > 0 ? "신호 연결이 둘 이상입니다. \"signals\": true를 연결 하나에만 적으세요."
                            : signalLinks.Length == 0 ? "신호를 씁니다. 신호를 주고받는 연결 하나에 \"signals\": true를 적으세요."
                            : $"신호 연결({string.Join(", ", signalLinks.Select(link => link.Name))})의 한쪽만 시험 대상이어야 테스터가 신호를 볼 수 있습니다. " +
                              "양쪽이 모두 시험 대상이면 신호 단계의 check에 none을 적으세요.");
                        continue;
                    }

                    if (live != 1 && plan.ChecksSafety) problems.Say(here, "보내기 직전에 safetyOn의 신호를 읽으려면 신호 연결이 하나 있어야 합니다. PLC와 주고받는 연결 하나에만 \"signals\": true를 적으세요.");
                    foreach (int index in plan.Visible)
                    {
                        Step step = scenario.Steps[index];
                        StepKind kind = plan.KindOf(index);
                        if (kind == StepKind.Manual) asked.Add(step);
                        if (kind is StepKind.Auto or StepKind.Send or StepKind.Self) looked.Add(step);
                        if (kind == StepKind.Auto && (step.Message ?? step.Signal ?? step.PlcItem) is not null) heard.Add(step);
                        CheckStep(plan, index, carried, problems);
                        if (step.Skip && plan.SkipProblem(index) is string skipProblem)
                            problems.Say(ProfileShape.StepName(scenario.Id, index), skipProblem);
                    }
                }

            if (problems.Count > 0) return;
            foreach (Scenario scenario in profile.Scenarios)
                for (int index = 0; index < scenario.Steps.Count; index++)
                {
                    Step step = scenario.Steps[index];
                    string where = ProfileShape.StepName(scenario.Id, index);
                    if (step.Skip && !profile.Modes.Any(mode => profile.ScenariosOf(mode).Contains(scenario) && ScenarioPlan.IsVisible(step, mode)))
                        problems.Say(where, "SKIP은 시험 방식 하나 이상에서 보이는 단계에만 씁니다.");
                    if (step.Ask is not null && !asked.Contains(step)) problems.Say(where, "ask는 사람이 판정하는 단계에만 씁니다. 사람이 판정하려면 check에 manual을 적으세요.");
                    if (step.See is not null && !looked.Contains(step)) problems.Say(where, "see는 테스터가 판정하거나 처리하는 단계에만 씁니다.");
                    if (step.Early && !heard.Contains(step)) problems.Say(where, "early는 시험 대상이 보내는 메시지나 신호에만 적습니다.");
                }
        }

        /// <summary>이미 켠 신호를 다시 켜거나 이미 끈 신호를 다시 끄는 단계를 찾는다.</summary>
        private static void CheckSignalOrder(ScenarioPlan plan, ProblemList problems)
        {
            var levels = new Dictionary<string, (bool On, int Index, bool All)>();
            foreach (int index in plan.Visible)
            {
                Step step = plan.Scenario.Steps[index];
                if (step.Off)
                {
                    foreach (string signal in levels.Where(item => item.Value.On).Select(item => item.Key).ToArray()) levels[signal] = (false, index, true);
                    continue;
                }

                if (step.Signal is null) continue;
                bool on = step.On == true;
                if (levels.TryGetValue(step.Signal, out var was) && was.On == on)
                    problems.Say($"{ProfileShape.StepName(plan.Scenario.Id, index)}({plan.Mode.Name})",
                        $"{step.Signal} 신호는 {was.Index + 1}단계에서 이미 {(on ? "켰습니다" : "껐습니다")}." +
                        (was.All ? " off는 켜진 신호를 모두 끕니다. 하나씩 끄려면 off 대신 sig와 \"on\": false를 적으세요." : string.Empty));
                levels[step.Signal] = (on, index, false);
            }
        }

        /// <summary>JSON에는 정해진 이름이 없다. 무엇을 셀지 알 수 없으면 다른 메시지를 세거나 하나도 세지 않고 OK로 볼 수 있다.</summary>
        private static void CheckCount(ScenarioPlan plan, Sight see, Action<string> say)
        {
            foreach ((string name, int times) in see.Count)
            {
                MessageDefinition message = plan.Profile.Messages[name];
                if (message.Kind != "json") continue;
                IReadOnlyList<Step> sent = plan.CountedAs(name, times);
                if (sent.Count == 0)
                    say(times > 0 ? $"see의 count에 적은 JSON 메시지를 이 시험 방식에서 시험 대상이 보내는 단계가 시나리오에 없습니다({name})."
                        : $"see의 count에 0으로 적은 JSON 메시지를 이 시험 방식에서 시험 대상이 보내는 단계가 어느 시나리오에도 없어 어떻게 오는지 알 수 없습니다({name}).");
                // 다른 시나리오에서 빌려 온 값은 그 시험에서 새로 붙인 번호를 모른다. 그대로 비교하면 온 것을 세지 않고 OK로 본다.
                else if (!plan.ComingWith(name).Any() && message.Key?.FirstOrDefault(key => plan.Profile.Messages.Values.Any(other => other.Renew?.Contains(key) == true)) is string renewed)
                    say($"한 번도 오지 않을 JSON 메시지를 보낼 때마다 바뀌는 값({renewed})으로 구별할 수 없습니다({name}). 메시지의 key에 늘 같은 값의 이름만 적으세요.");
                else if (message.Key is not { Count: > 0 } && (sent.Any(step => ScenarioPlan.LinksOf(plan.Profile, plan.Mode, step)[0].Kind != "mqtt") ||
                    plan.Profile.Messages.Any(other => other.Key != name && other.Value.Kind == "json" && other.Value.Topic == message.Topic)))
                    say($"see의 count로 셀 JSON 메시지를 다른 메시지와 구별할 수 없습니다({name}). 메시지의 key에 구별할 값의 이름을 적으세요.");
            }
        }

        private static void CheckStep(ScenarioPlan plan, int index, Dictionary<string, string> carried, ProblemList problems)
        {
            (Profile profile, TestMode mode, Scenario scenario) = (plan.Profile, plan.Mode, plan.Scenario);
            Step step = scenario.Steps[index];
            StepKind kind = plan.KindOf(index);
            string? written = step.Check?.For(mode);
            bool judged = ScenarioPlan.IsJudged(kind), sends = ScenarioPlan.Sends(step, mode);
            IReadOnlyList<ProfileLink> links = ScenarioPlan.LinksOf(profile, mode, step);
            // 테스터와 시험 대상이 마주 보는 단계만 테스터가 직접 볼 수 있다.
            bool facing = step.At is null && mode.Target.Contains(step.From) != mode.Target.Contains(step.To);
            void Say(string text) => problems.Say($"{ProfileShape.StepName(scenario.Id, index)}({mode.Name})", text);
            if(step.SecsMatch == "nativeShape")
            {
                string[] roles=links.Count==1 ? links[0].OptionsFor(mode).Where(option=>option.Name==LinkOptionNames.SecsRole).Select(option=>option.Value).ToArray()
                    : Array.Empty<string>();
                if(kind!=StepKind.Auto || sends || !facing || links.Count!=1 || links[0].Kind!="hsms" || roles.Length!=1 ||
                    step.NativeSecs?.AllowsIncomingTo(roles[0])!=true)
                    Say("Native shape receive requires one incoming automatic HSMS observation with an explicit matching local SECS host/equipment role.");
                if(step.NativeSecs is NativeSecsShapeContract native && native.Wait && !step.Reply &&
                    !plan.Visible.Any(later=>later>index && scenario.Steps[later] is Step response && response.Reply &&
                        response.Message==$"S{native.Stream}F{native.Function+1}" && response.From==step.To && response.To==step.From &&
                        response.Link==step.Link && ScenarioPlan.Sends(response,mode) && response.SecsMatch is null))
                    Say("Native shape primary with W=true needs an explicit concrete outgoing secondary in this mode.");
            }

            // 명령을 보내는 단계는 사람을 기다리지 않는다. 신호는 do를 적으면 사람이 마쳤다고 답한 뒤에 바꾼다.
            if (sends && (written is not (null or "send") || step.Wait || step.Off))
                Say("테스터가 명령이나 신호를 보내는 단계는 check, wait, off로 바꿀 수 없습니다. 확인할 것은 다음 단계에 적으세요.");
            if (kind == StepKind.Send && step.Signal is null && step.PlcItem is null && step.Do?.For(mode) is not null)
                Say("테스터가 바로 보내는 단계라 do를 적을 수 없습니다. 먼저 할 일은 시나리오의 prep에 적으세요.");
            if ((written == "send" && !(facing && !mode.Target.Contains(step.From))) || written == "wait" || (written == "self" && step.At is null))
                Say($"check에 {Korean.Josa(written, "을", "를")} 적을 수 없는 단계입니다. 판정하지 않으려면 none을 적으세요.");
            if (step.Off && mode.Caution is not null && kind != StepKind.Auto)
                Say("신호를 끄는 단계(off)는 check를 auto로 적어 다시 읽은 값으로 판정하세요.");
            if (sends && mode.Caution is not null && step.Signal is string safety && profile.SafetyOn.Contains(safety))
                Say($"실제 설비의 안전 신호는 테스터가 바꿀 수 없습니다({safety}).");

            // 연결이 없으면 어디로 보내는지 확인하지 못하고, 받지 않은 것을 OK로 셀 수 있다.
            if (step.PlcItem is string itemName)
            {
                if (!facing || links.Count != 1 || kind is not (StepKind.Auto or StepKind.Send))
                    Say("plcItem requires one active mc3e signal link between from and to and an exact automatic comparison or send.");
                else if (kind == StepKind.Send && profile.PlcItems[itemName].ReadOnly)
                    Say("PLC read-only alias cannot be sent.");
                else if (kind == StepKind.Send && profile.PlcItems[itemName].IsWordBit && mode.Target.Contains(links[0].Server))
                    Say("Remote MC3E word-bit writes cannot be guaranteed atomic; write this field only in listener/server mode.");
            }
            if (step.Signal is not null && kind != StepKind.None &&
                !links.Any(link => link.Client == step.From || link.Client == step.To || link.Server == step.From || link.Server == step.To))
                Say($"신호를 주고받는 쪽이 신호 연결과 다릅니다({step.Signal}). from과 to를 확인하세요.");
            if (step.Signal is null && step.PlcItem is null && facing && (step.Message is not null ? links.Count != 1 : kind is StepKind.Auto or StepKind.Send && links.Count == 0))
                Say($"{profile.NameOf(step.From!)} → {profile.NameOf(step.To!)} 구간에 쓸 연결이 " +
                    (links.Count > 0 ? "둘 이상입니다. 쓸 연결의 id를 link에 적으세요." : "없습니다. links에 적으세요."));
            else if (step.Message is not null && facing)
            {
                MessageDefinition message = profile.Messages[step.Message];
                string[] carriers = MessageKinds[message.Kind].Carriers;
                if (!carriers.Contains(links[0].Kind)) Say($"{message.Kind} 메시지는 {string.Join(", ", carriers)} 연결로만 보낼 수 있습니다.");
                else if (links[0].Kind == "tcp" && !carried.TryAdd(links[0].Id, message.Kind) && carried[links[0].Id] != message.Kind)
                    Say($"{links[0].Name} 연결에 frame과 json을 함께 쓸 수 없습니다. 연결을 나누세요.");
                else if (links[0].Kind == "mqtt" && message.Topic is null)
                    Say($"MQTT로 보내는 메시지입니다. 메시지 {step.Message}의 topic에 토픽을 적으세요.");
            }

            if (judged && step.At is null && step.Signal is null && step.PlcItem is null && !facing)
                Say("테스터가 직접 볼 수 없는 구간이라 판정할 수 없습니다. check에 none을 적거나, 확인할 쪽의 at 단계로 나누세요.");
            if (kind == StepKind.Auto && (step.Message ?? step.Signal ?? step.PlcItem) is null && !step.Off && step.See is null)
                Say("자동으로 판정할 것을 see에 적으세요. 테스터가 볼 수 없으면 check에 manual을 적으세요.");
            if (step.See is Sight see && kind is StepKind.Auto or StepKind.Send or StepKind.Self)
            {
                foreach (string? id in new[] { see.Open, see.Closed })
                    if (id is not null && !ScenarioPlan.InUse(profile.Links.First(link => link.Id == id), mode)) Say($"see에 적은 연결을 이 시험 방식에서 쓰지 않습니다({id}).");
                // 실제 PLC의 신호를 바꾸는 일은 시작 전 확인 창에 나와야 한다.
                if (kind != StepKind.Auto && see.On.Count + see.Off.Count > 0 && profile.Links.Any(link => link.Signals && ScenarioPlan.InUse(link, mode) && mode.Target.Contains(link.Server)))
                    Say("실제 PLC의 신호를 see로 바꿀 수 없습니다. 바꿀 신호는 sig로 한 단계씩 적으세요.");
                if (kind == StepKind.Auto) CheckCount(plan, see, Say);
            }

            if (judged && step.Expect is null && step.Ask is null) Say("판정할 기준을 expect에 적으세요.");
            if (step.Wait && !plan.Visible.Contains(index + 1)) Say("기다림을 끝낼 다음 단계가 이 시험 방식에 없습니다.");

            if (step.PlcItem is not null && kind == StepKind.Auto && plan.LimitOf(index) is null) Say("A typed PLC receive step requires a deadline.");
            if (plan.LimitOf(index) is not StepLimit limit) return;
            int start = step.Since is double since ? (int)since : step.Wait ? index : index - 1;
            // 사람이 답한 때까지 잰 시간으로는 시험 대상이 늦었는지 알 수 없다.
            if (kind == StepKind.Manual) Say("사람이 판정하는 단계에는 limit을 적을 수 없습니다. 확인할 시간은 expect에 적으세요.");
            if (start >= 0 && !plan.Visible.Contains(start) && !(step.Since is null && plan.Visible[0] == index))
                Say(step.Since is null
                    ? $"바로 앞 {start + 1}단계가 이 시험 방식에서 보이지 않습니다. 시간을 재기 시작할 단계의 순번을 since에 적으세요."
                    : $"since에 적은 {start + 1}단계가 이 시험 방식에서 보이지 않습니다. 보이는 단계로 바꾸거나, limit을 시험 방식마다 나눠 이 방식에는 적지 마세요.");
            if (kind == StepKind.Auto && limit.Over) Say("예시 시각 t가 제한 시간을 넘습니다.");
        }

        private static bool IsTimer(JsonElement timer, int steps) =>
            Cells(timer) is { Length: 3 } cells && IsFilledText(cells[0]) && !string.IsNullOrWhiteSpace(cells[0].GetString()) &&
            IndexOf(cells[1]) is int start && IndexOf(cells[2]) is int end && start < steps && end < steps && start < end;

        private static int? IndexOf(JsonElement value) =>
            value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int index) && index >= 0 ? index : null;

        private static JsonElement[] Cells(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : Array.Empty<JsonElement>();

        private static bool IsPlain(JsonElement value) =>
            value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;

        private static bool IsText(JsonElement value, string text) => value.ValueKind == JsonValueKind.String && value.GetString() == text;

        private static bool IsFilledText(JsonElement value) => value.ValueKind == JsonValueKind.String && value.GetString()!.Length > 0;

        private static bool IsNamed(JsonElement[] cells) =>
            cells.Length > 0 && cells.All(IsPlain) && IsFilledText(cells[0]) && !string.IsNullOrWhiteSpace(cells[0].GetString());

        private static double NumberOf(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) => number,
            _ => double.NaN,
        };

        private static bool IsAddress(string? text) =>
            text is not null && Address().Match(text) is { Success: true } match &&
            int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and < 65536;

        private static readonly Regex AddressPattern = new(@"^[A-Za-z0-9.-]+:([0-9]+)\z", RegexOptions.CultureInvariant);

        private static Regex Address() => AddressPattern;

        private static readonly Regex FourLettersPattern = new(@"^[\x21-\x7e]{1,4}\z", RegexOptions.CultureInvariant);

        private static Regex FourLetters() => FourLettersPattern;

        private static readonly Regex BitAddressPattern = new(@"^(?:(?:SM|M|L)[0-9]{1,7}|[XYB][0-9A-F]{1,6})\z", RegexOptions.CultureInvariant);

        private static Regex BitAddress() => BitAddressPattern;

        private static readonly Regex StreamFunctionPattern = new(@"^S([1-9]|[1-9][0-9]|1[01][0-9]|12[0-7])F([0-9]|[1-9][0-9]|1[0-9][0-9]|2[0-4][0-9]|25[0-5])\z", RegexOptions.CultureInvariant);

        private static Regex StreamFunction() => StreamFunctionPattern;
    }
}
