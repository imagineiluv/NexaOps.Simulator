using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>SECS 본문의 구조. 이름과 형식이 있는 값 하나이거나, 목록이다.</summary>
    /// <remarks>프로필에는 <c>["MODULEID:A28", "MCMD:U1"]</c>처럼 적는다. 글자는 값이고 [ ]는 목록이다.</remarks>
    public sealed partial class SecsShape
    {
        private SecsShape(string name, string type) => (Name, Type) = (name, type);

        private SecsShape(IReadOnlyList<SecsShape> items) => Items = items;

        private SecsShape(string repeatName, int minimum, int maximum, SecsShape template) =>
            (RepeatName, MinimumRepeat, MaximumRepeat, RepeatItem) = (repeatName, minimum, maximum, template);

        public string? Name { get; }

        /// <summary>A, A28, B, BOOLEAN, U1, I4, F8처럼 적는 형식. 목록이면 null.</summary>
        public string? Type { get; }

        public IReadOnlyList<SecsShape>? Items { get; }

        public string? RepeatName { get; }
        public int MinimumRepeat { get; }
        public int MaximumRepeat { get; }
        public SecsShape? RepeatItem { get; }
        public bool HasRepeats => RepeatItem is not null || Items?.Any(item => item.HasRepeats) == true;

        /// <summary>앞에서부터 적은 값.</summary>
        public IEnumerable<SecsShape> Values => HasRepeats ? throw new InvalidOperationException("Expand repeat counts before reading wire fields.") : Items is null ? new[] { this } : Items.SelectMany(item => item.Values);

        /// <summary>A28처럼 정한 길이. 정하지 않았으면 null.</summary>
        public int? Length => Type is { Length: > 1 } type && type[0] == 'A' ? int.Parse(type.Substring(1), CultureInfo.InvariantCulture) : null;

        /// <summary>잘못 적었으면 null.</summary>
        internal static SecsShape? Read(JsonElement written)
        {
            SecsShape? shape = Node(written);
            if (shape?.HasRepeats == true && !shape.ValidRepeatTemplate()) return null;
            return shape;

            SecsShape? Node(JsonElement node)
            {
                if (node.ValueKind == JsonValueKind.String)
                    return NamedType().Match(node.GetString()!) is { Success: true } match ? new(match.Groups[1].Value, match.Groups[2].Value) : null;
                if (node.ValueKind == JsonValueKind.Object)
                {
                    string[] keys = node.EnumerateObject().Select(item => item.Name).ToArray();
                    if (keys.Length != 4 || !new HashSet<string>(keys, StringComparer.Ordinal).SetEquals(new[] { "repeat", "min", "max", "item" }) ||
                        !node.TryGetProperty("repeat", out JsonElement repeat) || repeat.ValueKind != JsonValueKind.String ||
                        repeat.GetString() is not string name || !Identifier.IsMatch(name) ||
                        !node.TryGetProperty("min", out JsonElement min) || min.ValueKind != JsonValueKind.Number || !min.TryGetInt32(out int minimum) ||
                        !node.TryGetProperty("max", out JsonElement max) || max.ValueKind != JsonValueKind.Number || !max.TryGetInt32(out int maximum) ||
                        minimum < 0 || maximum < 1 || minimum > maximum || maximum > RepeatLimit ||
                        !node.TryGetProperty("item", out JsonElement template) || Node(template) is not SecsShape child)
                        return null;
                    return new SecsShape(name, minimum, maximum, child);
                }
                if (node.ValueKind != JsonValueKind.Array) return null;
                SecsShape?[] items = node.EnumerateArray().Select(Node).ToArray();
                return items.Contains(null) ? null : new(items.Select(item => item!).ToArray());
            }
        }

        /// <summary>프로필에 적은 예시에서 실제로 보낼 값을 꺼낸다. 숫자 뒤에 괄호로 덧붙인 뜻은 뺀다. 형식에 맞지 않으면 null.</summary>
        public string? ValueOf(string written)
        {
            if (Type![0] == 'A') return written.All(letter => letter is >= ' ' and <= '~') && !(written.Length > Length) ? written : null;
            if (ValueAndMeaning().Match(written) is not { Success: true } match) return null;
            string value = match.Groups[1].Value;
            if (Type == "BOOLEAN") return value is "true" or "false" ? value : null;
            if (Type[0] == 'F') return Real().IsMatch(value) ? value : null;
            if (!Whole().IsMatch(value)) return null;
            int bits = Type == "B" ? 8 : 8 * (Type[1] - '0');
            BigInteger low = Type[0] == 'I' ? -(BigInteger.One << (bits - 1)) : 0, number = BigInteger.Parse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            return number >= low && number < low + (BigInteger.One << bits) ? value : null;
        }

        private static readonly Regex NamedTypePattern = new(@"^(.*\S):(A(?:[1-9][0-9]{0,3})?|B|BOOLEAN|[UI][1248]|F[48])\z", RegexOptions.CultureInvariant);

        private static Regex NamedType() => NamedTypePattern;

        private static readonly Regex ValueAndMeaningPattern = new(@"^(\S+)(?: \(.*\))?\z", RegexOptions.CultureInvariant);

        private static Regex ValueAndMeaning() => ValueAndMeaningPattern;

        private static readonly Regex WholePattern = new(@"^-?[0-9]{1,20}\z", RegexOptions.CultureInvariant);

        private static Regex Whole() => WholePattern;

        private static readonly Regex RealPattern = new(@"^-?[0-9]+(?:\.[0-9]+)?\z", RegexOptions.CultureInvariant);

        private static Regex Real() => RealPattern;
    }
}
