using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>메시지의 모양과, 그 메시지를 쓰는 단계의 내용을 맞춘다.</summary>
    public sealed partial class ProfileDraft
    {
        /// <summary>SECS 본문에 든 값의 이름과 형식. 본문이 없거나 읽을 수 없으면 비어 있다.</summary>
        public static IReadOnlyList<(string Name, string Type)> ValuesOf(JsonNode? message) =>
            ShapeOf(message) is SecsShape shape
                ? shape.HasRepeats ? shape.DefaultRepeatRows().Select(row => (row.Name, SecsShape.IsCountField(row.Name) ? "repeat count" : "repeat field")).ToArray()
                : shape.Values.Select(value => (value.Name!, value.Type!)).Select(item => ((string Name, string Type))item).ToArray()
                : Array.Empty<(string Name, string Type)>();

        /// <summary>메시지의 종류를 바꾼다. 새 종류에서 쓰지 않는 항목을 지우고, 쓰는 단계의 내용도 새로 채운다.</summary>
        /// <remarks>되돌릴 수 있게 <see cref="Change"/> 안에서 부른다.</remarks>
        public void SetKind(string message, string kind)
        {
            JsonObject item = MessageOf(message)!;
            item["kind"] = kind;
            foreach (string name in new[] { "fields", "replyFields", "body", "topic", "vary", "renew", "key", "answer" }) item.Remove(name);
            if (kind == "frame") item["fields"] = new JsonArray("명령 번호");
            JsonObject[] uses = UsesOf(message).ToArray();
            foreach (JsonObject step in uses) Empty(step);
            foreach (JsonObject step in uses) Fill(step);
        }

        /// <summary>SECS 본문의 구조를 바꾸고, 쓰는 단계의 값을 이름대로 옮긴다. 이름만 바뀐 값은 자리로 찾는다.</summary>
        /// <remarks>되돌릴 수 있게 <see cref="Change"/> 안에서 부른다.</remarks>
        public void SetBody(string message, JsonNode? body)
        {
            JsonObject item = MessageOf(message)!;
            bool wasRepeat = ShapeOf(item)?.HasRepeats == true;
            if (body is null) item.Remove("body");
            else item["body"] = body;
            SecsShape? newShape = ShapeOf(item);
            if (wasRepeat || newShape?.HasRepeats == true)
            {
                // Repeated instances are user-owned examples, not inferable from the template. Preserve existing rows
                // exactly even if a shape edit makes them invalid; Check() identifies which count/path must be repaired.
                foreach (JsonObject step in UsesOf(message))
                    if (step["items"] is null && TextOf(step,"secsMatch") is null) step["items"] = DefaultRows(newShape);
                return;
            }
            SecsShape[] values = (ShapeOf(item)?.Values ?? Array.Empty<SecsShape>()).ToArray();
            foreach (JsonObject step in UsesOf(message)) if(TextOf(step,"secsMatch") is null) step["items"] = Moved(step["items"]);
            if (item["answer"] is JsonNode answer) item["answer"] = Moved(answer);

            JsonArray Moved(JsonNode? items)
            {
                JsonArray[] old = (items as JsonArray ?? new JsonArray()).OfType<JsonArray>().Where(cells => cells.Count > 1).ToArray();
                return new JsonArray(values.Select((value, index) =>
                {
                    JsonArray? was = old.FirstOrDefault(cells => cells[0]?.ToString() == value.Name) ??
                        (index < old.Length && values.All(other => other.Name != old[index][0]?.ToString()) ? old[index] : null);
                    return was is null ? ExampleOf(value) : new JsonArray(new JsonNode?[] { value.Name }.Concat(was.Skip(1).Select(cell => cell?.DeepClone())).ToArray());
                }).Cast<JsonNode?>().ToArray());
            }
        }

        /// <summary>시나리오에 없는 요청에 이 메시지로 저절로 답하게 하거나 그만두게 한다. 값은 이 메시지를 보내는 단계나 예시에서 가져온다.</summary>
        /// <remarks>되돌릴 수 있게 <see cref="Change"/> 안에서 부른다.</remarks>
        public void SetAnswer(string message, bool on)
        {
            JsonObject item = MessageOf(message)!;
            if (!on)
            {
                item.Remove("answer");
                return;
            }

            JsonArray? used = UsesOf(message).Select(step => step["items"]).OfType<JsonArray>().FirstOrDefault();
            SecsShape? shape = ShapeOf(item);
            if (shape?.HasRepeats == true)
            {
                item["answer"] = used is null ? DefaultRows(shape) : new JsonArray(used.OfType<JsonArray>().Where(cells => cells.Count > 1)
                    .Select(cells => (JsonNode?)new JsonArray(cells[0]?.DeepClone(), cells[1]?.DeepClone())).ToArray());
                return;
            }
            item["answer"] = new JsonArray((shape?.Values ?? Array.Empty<SecsShape>()).Select(value =>
                used?.OfType<JsonArray>().FirstOrDefault(cells => cells.Count > 1 && cells[0]?.ToString() == value.Name) is JsonArray cells ? new JsonArray(value.Name, cells[1]?.DeepClone()) : ExampleOf(value)).Cast<JsonNode?>().ToArray());
        }

        /// <summary>테스터가 저절로 보낼 답으로 정할 수 있는 메시지인지 본다. S1F1과 S1F13에는 정하지 않아도 답한다.</summary>
        public static bool CanAnswer(string message)
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            return IsAnswer(message) && !message.EndsWith("F0", StringComparison.Ordinal) && message is not ("S1F2" or "S1F14");
        }

        /// <summary>단계에서 쓸 메시지를 바꾸고 내용을 새로 채운다.</summary>
        public void SetMessage(JsonObject step, string message)
        {
            if (step is null) throw new ArgumentNullException(nameof(step));
            string? direction = TextOf(step["frame"], "dir");
            Empty(step);
            step["msg"] = message;
            Fill(step, direction ?? "REQ");
        }

        /// <summary>같은 메시지를 쓰는 다른 단계의 본문. 없으면 칸마다 예시 값을 넣는다.</summary>
        public string ExampleBody(JsonObject step, string message, string direction) =>
            UsesOf(message).Where(other => !ReferenceEquals(other, step) && TextOf(other["frame"], "dir") == direction)
                .Select(other => TextOf(other["frame"], "body")).FirstOrDefault(body => !string.IsNullOrEmpty(body)) ??
            string.Join("|", Enumerable.Repeat("값1", Math.Max(1, NamesOf(MessageOf(message), direction == "REQ" ? "fields" : "replyFields").Count)));

        private static void Empty(JsonObject step)
        {
            foreach (string name in new[] { "frame", "items", "json", "reply" }) step.Remove(name);
        }

        /// <summary>비운 단계에 메시지의 종류에 맞는 내용을 넣는다. 같은 메시지를 쓰는 단계가 있으면 그 내용에서 시작한다.</summary>
        private void Fill(JsonObject step, string direction = "REQ")
        {
            string message = TextOf(step, "msg")!;
            JsonObject? item = MessageOf(message);
            switch (TextOf(item, "kind"))
            {
                case "secs":
                    if(TextOf(step,"secsMatch") is null) step["items"] = Alike("items") ?? DefaultRows(ShapeOf(item));
                    Set(step, "reply", IsAnswer(message));
                    break;
                case "json":
                    // 비워 두면 고칠 곳으로 나온다.
                    step["json"] = Alike("json") ?? new JsonObject();
                    Set(step, "reply", UsesOf(message).Any(other => !ReferenceEquals(other, step) && FlagOf(other, "reply")));
                    break;
                default:
                    step["frame"] = new JsonObject { ["dir"] = direction, ["result"] = 0, ["body"] = ExampleBody(step, message, direction) };
                    Set(step, "reply", direction != "REQ");
                    break;
            }

            JsonNode? Alike(string name) => UsesOf(message).FirstOrDefault(other => !ReferenceEquals(other, step) && other[name] is not null)?[name]!.DeepClone();
        }

        /// <summary>함수 번호가 짝수면 답이다.</summary>
        internal static bool IsAnswer(string message) =>
            message.Split('F') is { Length: 2 } parts && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number % 2 == 0;

        private static SecsShape? ShapeOf(JsonNode? message) =>
            (message as JsonObject)?["body"] is JsonNode body ? SecsShape.Read(JsonSerializer.SerializeToElement(body)) : null;

        private static JsonArray DefaultRows(SecsShape? shape) => shape?.HasRepeats == true
            ? new JsonArray(shape.DefaultRepeatRows().Select(row => (JsonNode?)new JsonArray(row.Name, row.Value)).ToArray())
            : new JsonArray((shape?.Values ?? Array.Empty<SecsShape>()).Select(ExampleOf).Cast<JsonNode?>().ToArray());

        private static JsonArray ExampleOf(SecsShape value) =>
            new(value.Name, value.Type![0] == 'A' ? "VALUE1"[..Math.Min(6, value.Length ?? 6)] : value.Type == "BOOLEAN" ? "true" : "1");

        private JsonObject? MessageOf(string id) => (Root["messages"] as JsonObject)?[id] as JsonObject;

        private IEnumerable<JsonObject> UsesOf(string message) =>
            Enumerable.Range(0, ItemsOf(DraftList.Scenarios).Count).SelectMany(StepsOf).Where(step => TextOf(step, "msg") == message);
    }
}
