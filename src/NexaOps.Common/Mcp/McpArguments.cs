using System;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace NexaOps.Common.Mcp
{
    /// <summary>
    /// MCP 도구의 인자 설명(JSON 스키마)을 만들고, 모델이 보낸 인자를 읽는다. 작은 모델은 수나 참·거짓을 글로 보내는 일이 있어 그것도 받는다.
    /// 틀리면 고칠 말을 적은 <see cref="ArgumentException"/>을 낸다(도구 오류로 돌려준다).
    /// </summary>
    public static class McpArguments
    {
        public static string? Str(JsonObject args, string name)
        {
            var node = args[name];
            if (node is null) return null;
            if (node is JsonValue value) return value.TryGetValue<string>(out var text) ? text : value.ToJsonString();
            throw new ArgumentException(name + "는 글로 적는다.");
        }

        public static string Need(JsonObject args, string name, string example)
        {
            var text = Str(args, name);
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException(name + "를 적는다(예: " + example + ").");
            return text!.Trim();
        }

        public static bool Flag(JsonObject args, string name, bool fallback)
        {
            var node = args[name];
            if (node is null) return fallback;
            if (node is JsonValue value)
            {
                if (value.TryGetValue<bool>(out var flag)) return flag;
                if (value.TryGetValue<string>(out var text) && bool.TryParse(text.Trim(), out flag)) return flag;
            }

            throw new ArgumentException(name + "는 true나 false다.");
        }

        public static int Number(JsonObject args, string name, int fallback, int min, int max)
        {
            var node = args[name];
            if (node is null) return fallback;
            if (node is JsonValue value && (value.TryGetValue<int>(out var number) ||
                                            value.TryGetValue<string>(out var text) && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)))
            {
                if (number < min || number > max) throw new ArgumentException(name + "는 " + min.ToString(CultureInfo.InvariantCulture) + "~" + max.ToString(CultureInfo.InvariantCulture) + "다.");
                return number;
            }

            throw new ArgumentException(name + "는 정수다.");
        }

        public static TimeSpan? Seconds(JsonObject args, string name)
        {
            var node = args[name];
            if (node is null) return null;
            if (node is JsonValue value && (value.TryGetValue<double>(out var seconds) ||
                                            value.TryGetValue<string>(out var text) && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)))
            {
                if (!(seconds > 0 && seconds <= 3600)) throw new ArgumentException(name + "는 0보다 크고 3600 이하인 초다.");
                return TimeSpan.FromSeconds(seconds);
            }

            throw new ArgumentException(name + "는 초(수)다.");
        }

        public sealed class Property
        {
            public Property(string name, string type, string description, bool required, string[]? values)
            {
                Name = name;
                Type = type;
                Description = description;
                Required = required;
                Values = values;
            }

            public string Name { get; }

            public string Type { get; }

            public string Description { get; }

            public bool Required { get; }

            public string[]? Values { get; }
        }

        public static Property P(string name, string type, string description, bool required = false, string[]? values = null) =>
            new Property(name, type, description, required, values);

        public static JsonObject Schema(params Property[] properties)
        {
            var map = new JsonObject();
            var required = new JsonArray();
            foreach (var property in properties)
            {
                var schema = new JsonObject { ["type"] = property.Type, ["description"] = property.Description };
                if (property.Values != null) schema["enum"] = new JsonArray(property.Values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
                map[property.Name] = schema;
                if (property.Required) required.Add((JsonNode?)JsonValue.Create(property.Name));
            }

            var result = new JsonObject { ["type"] = "object", ["properties"] = map };
            if (required.Count > 0) result["required"] = required;
            return result;
        }
    }
}
