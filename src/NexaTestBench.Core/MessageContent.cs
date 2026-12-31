using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>메시지 한 건을 항목별 값과 원문으로 푼 것.</summary>
    public sealed record MessageContent(
        IReadOnlyList<KeyValuePair<string, string>> Rows, IReadOnlyList<KeyValuePair<string, string>> Raw)
    {
        private static readonly JsonSerializerOptions Indented = new()
        {
            WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>메시지를 주고받는 단계의 예시 내용을 푼다. 메시지가 없는 단계면 null.</summary>
        public static MessageContent? Of(Step step, Profile profile)
        {
            if (step.Message is null) return null;
            if(step.SecsMatch=="nativeShape" && step.NativeSecs is NativeSecsShapeContract native)
                return new(new KeyValuePair<string,string>[]
                {
                    new("메시지",step.Message),new("검사 방식","Native SMD 수신 구조"),
                    new("반복 범위","수신된 실제 개수 (0~64)"),
                    new("값 검사",native.Values?"반복 외 명시된 고정값만 검사":"구조만 검사, 실제 값 기록"),
                    new("SMD 정의",native.Selector)
                },Array.Empty<KeyValuePair<string,string>>());
            return step.Frame is FrameContent frame ? Of(Frame.Of(step.Message, frame), profile.Messages[step.Message])
                : step.Json is JsonElement json ? Of(step.Message, json)
                : new(new KeyValuePair<string, string>[] { new("메시지", step.Message) }.Concat(step.Examples(profile.Messages[step.Message]).Select(example => new KeyValuePair<string, string>(example.Name, example.Value))).ToArray(), Array.Empty<KeyValuePair<string, string>>());
        }

        public static MessageContent Of(Frame frame, MessageDefinition definition)
        {
            byte[] bytes = frame.ToBytes();
            List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>> { new("전체 길이", $"{bytes.Length}바이트"), new("구분", frame.Direction), new("메시지", frame.Name) };
            if (!frame.IsRequest) rows.Add(new("결과", ResultOf(frame)));
            rows.AddRange(frame.Body.Split('|').Select((value, column) => new KeyValuePair<string, string>(definition.FieldOf(frame.IsRequest, column), value)));
            return new(rows,
            new KeyValuePair<string, string>[] {
                new("머리 20바이트", Hex(bytes.AsSpan(0, Frame.HeaderSize))),
                new($"본문 {bytes.Length - Frame.HeaderSize}바이트", Hex(bytes.AsSpan(Frame.HeaderSize))),
            });
        }

        public static MessageContent Of(string message, JsonElement json) => new(
            new KeyValuePair<string, string>[] { new("메시지", message) }.Concat(json.EnumerateObject().Select(property => new KeyValuePair<string, string>(property.Name, Plain(property.Value)))).ToArray(),
            new KeyValuePair<string, string>[] { new("JSON", JsonSerializer.Serialize(json, Indented)) });

        /// <summary>답의 결과 칸. 0과 '0'이 수락이다.</summary>
        public static string ResultOf(Frame frame) =>
            frame.Accepted ? "0 (수락)" : $"{(frame.Result is > 32 and < 127 ? ((char)frame.Result).ToString() : frame.Result.ToString(CultureInfo.InvariantCulture))} (거절)";

        private static string Hex(ReadOnlySpan<byte> bytes) => Bcl.ToHexString(bytes) is { Length: > 0 } text
            ? string.Join(" ", text.Chunk(2).Select(pair => new string(pair)))
            : string.Empty;

        public static string Plain(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.Number => value.GetDouble().ToString(CultureInfo.InvariantCulture),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => JsonSerializer.Serialize(value, Compact),
        };
    }
}
