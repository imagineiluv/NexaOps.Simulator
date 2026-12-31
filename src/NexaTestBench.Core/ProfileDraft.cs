using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>고치는 중인 프로필. 화면이 모르는 항목도 지우지 않고 파일에 적힌 그대로 지닌다.</summary>
    /// <remarks>고치는 동안에는 잘못된 값도 받는다. 시험에 쓸 수 있는지는 <see cref="Check"/>가 프로필을 열 때와 같은 규칙으로 알려 준다.</remarks>
    public sealed partial class ProfileDraft
    {
        private const int LineWidth = 130, MaximumUndo = 200;

        private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private readonly Stack<string> _redo = new();
        private readonly LinkedList<string> _undo = new();
        private string _saved;
        private string? _typing;

        private ProfileDraft(JsonObject root)
        {
            Root = root;
            _saved = Written;
        }

        /// <summary>지금 내용. 되돌리면 다른 객체로 바뀌므로 들고 있지 않는다.</summary>
        public JsonObject Root { get; private set; }

        /// <summary>파일에 적을 글자.</summary>
        public string Written => Write(Root, 0) + "\n";

        public bool IsChanged => Written != _saved;
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>글자를 읽어 고칠 수 있게 한다. 편집할 수 없는 모양이면 null.</summary>
        public static ProfileDraft? Read(string json)
        {
            if (json is null) throw new ArgumentNullException(nameof(json));
            try
            {
                var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject;
                return root is not null && Fits(root) ? new ProfileDraft(root) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>한 번에 되돌릴 일을 한다.</summary>
        /// <param name="typing">글자를 치는 칸의 이름. 같은 칸을 잇달아 고친 것은 한 번에 되돌린다.</param>
        public void Change(Action edit, string? typing = null)
        {
            if (edit is null) throw new ArgumentNullException(nameof(edit));
            string before = Root.ToJsonString(Plain);
            edit();
            if (Root.ToJsonString(Plain) == before) return;
            _redo.Clear();
            if (typing is null || typing != _typing || _undo.Count == 0) _undo.AddLast(before);
            if (_undo.Count > MaximumUndo) _undo.RemoveFirst();
            _typing = typing;
        }

        public bool Undo()
        {
            if (_undo.Last is not { } last) return false;
            _redo.Push(Root.ToJsonString(Plain));
            _undo.RemoveLast();
            Restore(last.Value);
            return true;
        }

        public bool Redo()
        {
            if (!_redo.TryPop(out string? next)) return false;
            _undo.AddLast(Root.ToJsonString(Plain));
            Restore(next);
            return true;
        }

        /// <summary>지금 내용을 저장한 것으로 본다.</summary>
        public void MarkSaved() => (_saved, _typing) = (Written, null);

        /// <summary>초안을 이어서 고칠 때, 원래 파일의 내용을 저장한 것으로 본다.</summary>
        public void CompareWith(ProfileDraft original)
        {
            if (original is null) throw new ArgumentNullException(nameof(original));
            _saved = original.Written;
        }

        /// <summary>내용을 통째로 바꾼다. 되돌릴 수 있다.</summary>
        public void Replace(ProfileDraft other)
        {
            if (other is null) throw new ArgumentNullException(nameof(other));
            Change(() => Root = (JsonObject)other.Root.DeepClone());
        }

        private void Restore(string json) => (Root, _typing) = ((JsonObject)JsonNode.Parse(json)!, null);

        /// <summary>화면이 다룰 수 있게 목록은 목록이고 그 안의 것은 이름과 값인지 본다.</summary>
        private static bool Fits(JsonObject root) =>
            new[] { "participants", "modes", "links", "scenarios" }.All(name => IsObjects(root[name])) &&
            root["signals"] is null or JsonObject && root["messages"] is null or JsonObject && root["plcItems"] is null or JsonObject &&
            (root["signals"] as JsonObject ?? new JsonObject()).All(item => item.Value?.GetValueKind() == JsonValueKind.String) &&
            (root["messages"] as JsonObject ?? new JsonObject()).All(item => item.Value is JsonObject) &&
            (root["plcItems"] as JsonObject ?? new JsonObject()).All(item => item.Value is JsonObject) &&
            (root["scenarios"] as JsonArray ?? new JsonArray()).All(item => IsObjects(item!["steps"]));

        private static bool IsObjects(JsonNode? node) => node is null || (node is JsonArray list && list.All(item => item is JsonObject));

        /// <summary>한 줄에 들어가는 것은 한 줄에 적는다. 사람이 파일을 견주어 보기 쉽게 한다.</summary>
        private static string Write(JsonNode? node, int depth)
        {
            string line = Line(node);
            bool parts = node is JsonObject { Count: > 0 } or JsonArray { Count: > 0 };
            if (!parts || (depth > 0 && line.Length + depth <= LineWidth)) return line;

            string inner = new(' ', depth + 1);
            IEnumerable<string> lines = node is JsonObject map
                ? map.Select(item => $"{inner}{Quote(item.Key)}: {Write(item.Value, depth + 1)}")
                : ((JsonArray)node!).Select(item => inner + Write(item, depth + 1));
            (char open, char close) = node is JsonObject ? ('{', '}') : ('[', ']');
            return new StringBuilder().Append(open).Append('\n').AppendJoin(",\n", lines).Append('\n').Append(' ', depth).Append(close).ToString();
        }

        private static string Line(JsonNode? node) => node switch
        {
            null => "null",
            JsonObject map => "{" + string.Join(", ", map.Select(item => $"{Quote(item.Key)}: {Line(item.Value)}")) + "}",
            JsonArray list => "[" + string.Join(", ", list.Select(Line)) + "]",
            _ => node.ToJsonString(Plain),
        };

        private static string Quote(string text) => JsonSerializer.Serialize(text, Plain);
    }
}
