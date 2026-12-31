using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>SECS 본문의 구조를 한 줄에 하나씩 적은 글로 바꾸고, 그 글을 다시 읽는다.</summary>
    /// <remarks>값은 <c>MODULEID:A28</c>처럼, 목록은 <c>L</c>로 적는다. 목록에 든 것은 그보다 들여 쓴다.</remarks>
    public static class SecsOutline
    {
        private const string List = "L";

        public static string Write(JsonNode? body)
        {
            var lines = new List<string>();
            if (body is not null) Add(body, 0);
            return string.Join("\r\n", lines);

            void Add(JsonNode? node, int depth)
            {
                lines.Add(new string(' ', depth * 2) + (node is JsonArray ? List : node is JsonObject ? node.ToJsonString() : node?.ToString()));
                foreach (JsonNode? item in node as JsonArray ?? new JsonArray()) Add(item, depth + 1);
            }
        }

        /// <summary>글을 읽는다. 비었으면 본문이 없는 메시지라서 둘 다 null이다.</summary>
        /// <returns>본문이나, 읽을 수 없는 까닭.</returns>
        public static (JsonNode? Body, string? Refused) Read(string text)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            JsonNode? body = null;
            // 아직 닫지 않은 목록. Inner는 거기 든 것의 들여쓰기이고, 아직 없으면 null이다.
            var open = new Stack<(int Indent, int? Inner, JsonArray Items)>();
            string[] lines = text.Replace("\t", "  ", StringComparison.Ordinal).Split('\n');
            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index].TrimEnd(), item = line.TrimStart();
                if (item.Length == 0) continue;
                int indent = line.Length - item.Length;
                string where = $"{index + 1}번째 줄";
                JsonNode node;
                if (item.StartsWith("{", StringComparison.Ordinal))
                {
                    try
                    {
                        if (JsonNode.Parse(item, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) is not JsonObject descriptor ||
                            SecsShape.Read(JsonSerializer.SerializeToElement(descriptor)) is not { HasRepeats: true })
                            return (null, $"{where}: invalid SECS repeat descriptor.");
                        node = descriptor;
                    }
                    catch (JsonException) { return (null, $"{where}: invalid SECS repeat descriptor."); }
                }
                else node = item == List ? new JsonArray() : JsonValue.Create(item);
                if (node is JsonValue && SecsShape.Read(JsonSerializer.SerializeToElement(item)) is null)
                    return (null, $"{where}을 이름:형식으로 적으세요({item}). 형식은 A, B, BOOLEAN, U1, U2, U4, U8, I1, I2, I4, I8, F4, F8이고, A에는 A28처럼 길이를 붙일 수 있습니다.");

                while (open.TryPeek(out var last) && last.Indent >= indent) open.Pop();
                if (open.TryPop(out var parent))
                {
                    // 같은 목록에 든 것은 들여쓰기가 같아야 어느 목록에 넣을지 헷갈리지 않는다.
                    if (parent.Inner is int inner && inner != indent) return (null, $"{where}의 들여쓰기를 같은 목록의 다른 줄과 맞추세요({item}).");
                    open.Push((parent.Indent, indent, parent.Items));
                    parent.Items.Add(node);
                }
                else if (body is not null) return (null, $"{where}이 목록 밖에 있습니다({item}). 값이 여럿이면 첫 줄에 L을 적고 그 아래에 들여 쓰세요.");
                else body = node;

                if (node is JsonArray list) open.Push((indent, null, list));
            }

            return (body, null);
        }
    }
}
