using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Runs
{
    /// <summary>프로필의 단계와 실제 메시지를 잇는다. 보낼 메시지를 만들고, 받은 메시지를 기대한 값과 비교한다.</summary>
    internal sealed class MessageWork
    {
        private readonly Profile _profile;
        private readonly TestMode _mode;
        private readonly RunValues _values;

        public MessageWork(Profile profile, TestMode mode, RunValues values)
        {
            _profile = profile;
            _mode = mode;
            _values = values;
        }

        /// <summary>받은 메시지가 이 단계에서 기다리던 것인지 본다. 메시지에 구별할 값을 정했으면 그 값도 본다.</summary>
        public bool IsExpected(Step step, LinkMessage message) => IsSameKind(step, message) && _profile.Messages[step.Message!] is var definition &&
            (definition.Key is not { Count: > 0 } key || step.Examples(definition).Where(example => key.Contains(example.Name)).All(example => MayBe(step, definition, example, message)));

        /// <summary>받은 JSON을 이 단계의 메시지로 셀지 본다. 구별할 값을 정했으면 그 값을 읽을 수 있어야 한다.</summary>
        public bool IsCounted(Step step, JsonMessage message) => IsExpected(step, message) &&
            (_profile.Messages[step.Message!].Key is not { Count: > 0 } || ReadObject(message.Text) is not null);

        /// <summary>이름과, 묻는 메시지인지 답인지만 본다. MQTT로 받은 JSON은 토픽도 본다.</summary>
        public bool IsSameKind(Step step, LinkMessage message) => message switch
        {
            FrameMessage frame => step.Frame is FrameContent expected && frame.Frame.Name == step.Message && frame.Frame.IsRequest == expected.IsRequest,
            // 상대가 요청을 이해하지 못하면 같은 스트림의 0번으로 답한다.
            HsmsMessage { Message: SecsMessage secs } => SecsName.Of(step.Message!) is var name && secs.Stream == name.Stream && (secs.Function == name.Function || (step.Reply && secs.Function == 0)),
            JsonMessage { Topic: string topic } => step.Json is not null && topic == StepText.TopicOf(step, _profile, _mode),
            _ => step.Json is not null,
        };

        /// <summary>구별할 값이 이 단계에 적은 것과 같은지 본다. 값을 찾을 수 없으면 형식이 틀린 것을 알리도록 맞는 것으로 본다.</summary>
        private bool MayBe(Step step, MessageDefinition definition, Example example, LinkMessage message)
        {
            string? actual;
            Func<string, string?> plain = value => value;
            switch (message)
            {
                case FrameMessage { Frame: Frame frame }:
                    int column = step.Examples(definition).TakeWhile(other => other.Name != example.Name).Count();
                    actual = frame.Body.Split('|').ElementAtOrDefault(column);
                    break;
                case HsmsMessage { Message: SecsMessage secs } when secs.Function != 0 && definition.Body is SecsShape body:
                    SecsShape concrete = body.Expand(step.Examples(definition).ToArray()).Body;
                    SecsShape shape = concrete.Values.First(value => value.Name == example.Name);
                    actual = SecsBody.Find(concrete, secs.Root, example.Name) is Item found ? SecsBody.TextOf(found) : null;
                    plain = value => SecsBody.Plain(shape, value);
                    break;
                case JsonMessage { Text: string text } when ReadObject(text) is JsonElement received:
                    // 이름과 값으로 적은 내용이라, 구별할 이름이 없으면 다른 메시지다.
                    if (!received.TryGetProperty(example.Name, out JsonElement value)) return false;
                    actual = MessageContent.Plain(value);
                    break;
                default:
                    return true;
            }

            if (actual is null) return true;
            if (example.Values.Count == 1 && _values.Find(example.Name, example.Value) is string known) return plain(known) == actual;
            return definition.Vary?.Contains(example.Name) == true || example.Values.Any(value => plain(value) == actual);
        }

        /// <summary>보낼 메시지를 만든다. 앞에서 기억한 값을 넣고, 처음 나오는 번호는 새로 붙인다.</summary>
        /// <param name="question">답할 SECS 메시지. 먼저 보내는 메시지면 null.</param>
        /// <param name="wantsAnswer">SECS에서 상대에게 답을 요청할지 정한다.</param>
        public LinkMessage Build(Step step, SecsMessage? question, bool wantsAnswer)
        {
            if(step.SecsMatch=="nativeShape") throw new InvalidOperationException("Native shape receive cannot build an outgoing SECS message.");
            MessageDefinition definition = _profile.Messages[step.Message!];
            Example[] examples = step.Examples(definition).ToArray();
            SecsExpansion? expanded = definition.Body?.Expand(examples);
            if (expanded is not null) examples = expanded.WireExamples.ToArray();
            string[] sent = examples.Select(example => ValueToSend(example, definition)).ToArray();
            if (step.Frame is FrameContent content) return new FrameMessage(Frame.Of(step.Message!, content) with { Body = string.Join("|", sent) });
            if (step.Json is JsonElement json)
            {
                var written = JsonObject.Create(json)!;
                foreach ((Example example, string value) in examples.Zip(sent))
                    if (value != example.Value) written[example.Name] = json.GetProperty(example.Name).ValueKind == JsonValueKind.String ? value : JsonNode.Parse(value);
                return new JsonMessage(written.ToJsonString(Plain), StepText.TopicOf(step, _profile, _mode));
            }

            Item? body = expanded is not null ? SecsBody.Build(expanded.Body, value => sent[Array.FindIndex(examples, example => example.Name == value.Name)]) : null;
            (byte stream, byte function) = SecsName.Of(step.Message!);
            return new HsmsMessage(question?.CreateReply(body) ?? new SecsMessage(stream, function, wantsAnswer, body));
        }

        /// <summary>받은 메시지를 기대한 값과 하나씩 비교한다. 시험 대상이 정하는 값은 기억해 뒤 단계에서 쓴다.</summary>
        public IReadOnlyList<ValueCheck> Compare(Step step, LinkMessage message, bool mustAskAnswer)
        {
            if(step.SecsMatch=="nativeShape") return CompareNative(step,message,mustAskAnswer);
            MessageDefinition definition = _profile.Messages[step.Message!];
            Example[] examples = step.Examples(definition).ToArray();
            SecsExpansion? expanded = definition.Body?.Expand(examples);
            if (expanded is not null) examples = expanded.WireExamples.ToArray();
            var checks = new List<ValueCheck>();
            void Check(string name, string expected, string actual, bool same) => checks.Add(new(name, expected, actual, same ? ValueState.Same : ValueState.Different));
            void Value(Example example, string actual, Func<string, bool> isSame) => checks.Add(CheckValue(example, definition, actual, isSame));

            switch (message)
            {
                case FrameMessage { Frame: Frame frame } when step.Frame is FrameContent content:
                    Frame expected = Frame.Of(step.Message!, content);
                    if (!content.IsRequest) Check("결과", MessageContent.ResultOf(expected), MessageContent.ResultOf(frame), expected.Accepted == frame.Accepted);
                    if (content.Type is not null) Check("종류", expected.Type, frame.Type, expected.Type == frame.Type);
                    if (content.Reason is not null) Check("사유", expected.Reason, frame.Reason, expected.Reason == frame.Reason);
                    string[] parts = frame.Body.Split('|');
                    if (parts.Length != examples.Length) Check("본문의 칸 수", $"{examples.Length}칸", $"{parts.Length}칸", same: false);
                    for (int index = 0; index < examples.Length; index++)
                        Value(examples[index], index < parts.Length ? parts[index] : string.Empty, value => index < parts.Length && parts[index] == value);
                    break;

                case HsmsMessage { Message: SecsMessage secs }:
                    if (secs.Function != SecsName.Of(step.Message!).Function)
                    {
                        Check("메시지", step.Message!, $"S{secs.Stream}F{secs.Function} (요청을 처리하지 못함)", same: false);
                        break;
                    }

                    if (mustAskAnswer) Check("답 요청(W-bit)", "있음", secs.ReplyExpected ? "있음" : "없음", secs.ReplyExpected);
                    if (expanded is null)
                    {
                        if (secs.Root is { Count: > 0 }) Check("본문", "본문 없음", SecsBody.Outline(secs.Root), same: false);
                    }
                    else if (SecsBody.Read(expanded.Body, secs.Root, definition.Body!.HasRepeats) is not { } read)
                    {
                        bool repeat = definition.Body!.HasRepeats;
                        Check("본문의 구조", repeat ? SecsBody.RepeatOutline(expanded.Body) : SecsBody.Outline(expanded.Body),
                            repeat ? SecsBody.RepeatOutline(secs.Root) : SecsBody.Outline(secs.Root), same: false);
                    }
                    else
                    {
                        // A malformed repeated report cannot capture any of its varying values.
                        if (definition.Body!.HasRepeats)
                        {
                            foreach (((SecsShape part, Item item), Example example) in read.Zip(examples))
                            {
                                string actual = SecsBody.TextOf(item);
                                string? known = example.Values.Count == 1 ? _values.Find(example.Name, example.Value) : null;
                                bool varies = definition.Vary?.Contains(example.Name) == true;
                                bool accepted = known is not null ? SecsBody.IsSame(part, item, known)
                                    : varies ? actual.Length > 0 : example.Values.Any(value => SecsBody.IsSame(part, item, value));
                                if (!accepted) Check(example.Name, known ?? (varies ? "빈 값이 아님" : string.Join(" 또는 ", example.Values)), actual, false);
                            }
                            if (checks.Any(check => check.State == ValueState.Different)) break;
                        }
                        foreach (((SecsShape part, Item item), Example example) in read.Zip(examples))
                        {
                            string type = SecsBody.TypeOf(item);
                            if (type == (part.Type![0] == 'A' ? "A" : part.Type)) Value(example, SecsBody.TextOf(item), value => SecsBody.IsSame(part, item, value));
                            else Check(example.Name, $"{example.Value} · {part.Type}", $"{SecsBody.TextOf(item)} · {type}", same: false);
                        }
                    }

                    break;

                case JsonMessage { Text: string text }:
                    if (ReadObject(text) is not JsonElement received)
                    {
                        Check("JSON", "읽을 수 있는 JSON 하나", text, same: false);
                        break;
                    }

                    foreach (Example example in examples)
                    {
                        JsonElement written = step.Json!.Value.GetProperty(example.Name);
                        bool has = received.TryGetProperty(example.Name, out JsonElement found);
                        string actual = has ? MessageContent.Plain(found) : string.Empty;
                        Value(example, actual, value => has && found.ValueKind == written.ValueKind && (value == example.Value ? JsonElement.DeepEquals(found, written) : actual == value));
                    }

                    break;
            }

            return checks;
        }

        /// <summary>실제로 주고받은 메시지를 화면에 보일 줄로 푼다.</summary>
        public MessageContent ContentOf(Step step, LinkMessage message)
        {
            if(step.SecsMatch=="nativeShape") return NativeContent(step,message);
            MessageDefinition definition = _profile.Messages[step.Message!];
            switch (message)
            {
                case FrameMessage frame: return MessageContent.Of(frame.Frame, definition);
                case JsonMessage { Text: string text }:
                    return ReadObject(text) is JsonElement json ? MessageContent.Of(step.Message!, json) : new(new KeyValuePair<string, string>[] { new("메시지", step.Message!) }, new KeyValuePair<string, string>[] { new("받은 글자", text) });
                default:
                    SecsMessage secs = ((HsmsMessage)message).Message;
                    var rows = new List<KeyValuePair<string, string>> { new("메시지", $"S{secs.Stream}F{secs.Function}") };
                    if (definition.Body is SecsShape shape)
                    {
                        if (!shape.HasRepeats)
                        {
                            if (SecsBody.Read(shape, secs.Root) is { } fixedRead)
                                rows.AddRange(fixedRead.Select(item => new KeyValuePair<string, string>(item.Shape.Name!, SecsBody.TextOf(item.Item))));
                            return new(rows, secs.Root is null ? Array.Empty<KeyValuePair<string, string>>() : new KeyValuePair<string, string>[] { new("SECS", secs.Root.ToString()) });
                        }
                        var examples = step.Examples(definition).ToArray();
                        SecsExpansion expanded = shape.Expand(examples);
                        if (SecsBody.Read(expanded.Body, secs.Root, shape.HasRepeats) is { } read)
                        {
                            var fields = read.ToDictionary(item => item.Shape.Name!, item => SecsBody.TextOf(item.Item));
                            rows.AddRange(examples.Select(example => new KeyValuePair<string, string>(example.Name,
                                shape.HasRepeats && SecsShape.IsCountField(example.Name) ? example.Value : fields[example.Name])));
                        }
                    }
                    return new(rows, secs.Root is null ? Array.Empty<KeyValuePair<string, string>>() : new KeyValuePair<string, string>[] { new("SECS", secs.Root.ToString()) });
            }
        }

        // Native dynamic matching is receive-only and never shares the exact fixture's value
        // capture/renew dictionary. Local role is immutable metadata from the opened actual HSMS session.
        private IReadOnlyList<ValueCheck> CompareNative(Step step,LinkMessage message,bool mustAskAnswer)
        {
            var checks=new List<ValueCheck>();
            void Check(string name,string expected,string actual,bool same)=>checks.Add(new(name,expected,actual,same?ValueState.Same:ValueState.Different));
            if(step.NativeSecs is not NativeSecsShapeContract native || message is not HsmsMessage incoming)
            {Check("Native SMD","Validated native SECS receive","Missing native contract or SECS body",false);return checks;}
            SecsMessage secs=incoming.Message;
            string actualCode=$"S{secs.Stream}F{secs.Function}";
            Check("Native SMD message",native.Code,actualCode,native.Code==actualCode);
            Check("HSMS W-bit",native.Wait?"W=true":"W=false",secs.ReplyExpected?"W=true":"W=false",
                native.Wait==secs.ReplyExpected&&(!mustAskAnswer||secs.ReplyExpected));
            bool actualSession=incoming.SessionEpoch is Guid epoch&&epoch!=Guid.Empty;
            Check("Opened HSMS session","Actual received session epoch",actualSession?"Observed":"Missing",actualSession);
            string? expectedRole=NativeRoleOf(step);
            bool correctRole=expectedRole is not null&&incoming.LocalSecsRole==expectedRole&&native.AllowsIncomingTo(incoming.LocalSecsRole);
            Check("Opened local SECS role",expectedRole??"Explicit SECS host/equipment",
                incoming.LocalSecsRole??"Unknown",correctRole);
            if(checks.Any(c=>c.State==ValueState.Different))return checks;

            NativeSecsObservation observed=native.Observe(secs.Root);
            bool structure=observed.Valid||observed.Fields.Count>0;
            Check("Native SMD receive shape","Bounded native template (actual repeat count 0..64)",
                structure?"Matched":observed.Problem??"Not matched",structure);
            foreach(NativeSecsLiteralCheck literal in observed.Literals)
                Check(literal.Name,literal.Expected,literal.Actual,literal.Matches);
            if(structure&&!observed.Valid&&observed.Literals.All(l=>l.Matches))
                Check("Native SMD comparison","Matched",observed.Problem??"Not matched",false);
            return checks;
        }

        private MessageContent NativeContent(Step step,LinkMessage message)
        {
            var rows=new List<KeyValuePair<string,string>>
            {
                new("메시지",step.Message??string.Empty),new("검사 방식","Native SMD 수신 구조")
            };
            if(step.NativeSecs is NativeSecsShapeContract native&&message is HsmsMessage incoming&&
                native.Code==$"S{incoming.Message.Stream}F{incoming.Message.Function}"&&
                incoming.SessionEpoch is Guid epoch&&epoch!=Guid.Empty&&incoming.LocalSecsRole is string role&&role==NativeRoleOf(step)&&native.AllowsIncomingTo(role))
            {
                NativeSecsObservation observed=native.Observe(incoming.Message.Root);
                rows.AddRange(observed.Fields);
                if(!observed.Valid)rows.Add(new("Native SMD 검사",observed.Problem??"Not matched"));
            }
            return new(rows,Array.Empty<KeyValuePair<string,string>>());
        }

        private string? NativeRoleOf(Step step)
        {
            var links=ScenarioPlan.LinksOf(_profile,_mode,step);
            if(links.Count!=1||links[0].Kind!="hsms")return null;
            string[] roles=links[0].OptionsFor(_mode).Where(option=>option.Name==LinkOptionNames.SecsRole).Select(option=>option.Value).ToArray();
            return roles.Length==1&&(roles[0] is "host" or "equipment") ? roles[0] : null;
        }

        private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private string ValueToSend(Example example, MessageDefinition definition)
        {
            string value = _values.Find(example.Name, example.Value) ?? (definition.Renew?.Contains(example.Name) == true ? RunValues.Renumber(example.Value) : example.Value);
            _values.Keep(example.Name, example.Value, value, definition.Renew?.Contains(example.Name) == true);
            return value;
        }

        private ValueCheck CheckValue(Example example, MessageDefinition definition, string actual, Func<string, bool> isSame)
        {
            string shown = actual.Length == 0 ? "(빈 값)" : actual;
            if (example.Values.Count == 1 && _values.Find(example.Name, example.Value) is string known) return new(example.Name, known, shown, isSame(known) ? ValueState.Same : ValueState.Different);
            if (definition.Vary?.Contains(example.Name) == true)
            {
                if (actual.Length == 0) return new(example.Name, "빈 값이 아님", shown, ValueState.Different);
                _values.Keep(example.Name, example.Value, actual, dynamicField: true, origin: "receive");
                return new(example.Name, "받은 값 사용", shown, ValueState.Taken);
            }

            if (example.Values.Count == 1) _values.Keep(example.Name, example.Value, example.Value, origin: "example");
            return new(example.Name, string.Join(" 또는 ", example.Values), shown, example.Values.Any(isSame) ? ValueState.Same : ValueState.Different);
        }

        private static JsonElement? ReadObject(string text)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(text);
                return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>S6F11처럼 적은 이름의 스트림과 기능 번호.</summary>
    internal static class SecsName
    {
        public static (byte Stream, byte Function) Of(string name)
        {
            string[] parts = name[1..].Split('F');
            return (byte.Parse(parts[0]), byte.Parse(parts[1]));
        }
    }
}
