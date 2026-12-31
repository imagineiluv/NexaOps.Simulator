using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>프로필에 적은 구조로 SECS 본문을 만들고 푼다.</summary>
    internal static class SecsBody
    {
        public static Item Build(SecsShape shape, Func<SecsShape, string> valueOf)
        {
            if (shape.RepeatItem is not null) throw new InvalidOperationException("Expand explicit SECS repeat counts before sending.");
            if (shape.Items is not null) return Item.L(shape.Items.Select(item => Build(item, valueOf)));
            string value = shape.ValueOf(valueOf(shape)) ?? throw new InvalidOperationException($"{shape.Name}의 값이 {shape.Type} 형식에 맞지 않습니다({valueOf(shape)}).");
            // Keep TestBench's strict scalar validation and fixed ASCII padding. Native SML supports
            // wider arrays/hex/placeholder semantics, which are deliberately not admitted here.
            string tag = shape.Type![0] == 'A' ? "A" : shape.Type;
            return SmlText.Build(SmlText.FormatOf(tag), tag == "A" ? value.PadRight(shape.Length ?? 0) : value);
        }

        /// <summary>구조대로 값을 꺼낸다. 목록의 모양이 다르면 null.</summary>
        public static IReadOnlyList<(SecsShape Shape, Item Item)>? Read(SecsShape shape, Item? item, bool strictRepeat = false)
        {
            if (item is null || shape.RepeatItem is not null) return null;
            if (shape.Items is null) return item.Format == SecsFormat.List || (strictRepeat && !shape.MatchesRepeatScalar(item)) ? null : new (SecsShape Shape, Item Item)[] { (shape, item) };
            if (item.Format != SecsFormat.List || item.Count != shape.Items.Count) return null;
            var values = new List<(SecsShape, Item)>();
            foreach ((SecsShape part, Item inner) in shape.Items.Zip(item.Items))
            {
                if (Read(part, inner, strictRepeat) is not { } read) return null;
                values.AddRange(read);
            }

            return values;
        }

        /// <summary>이름 하나의 자리에 온 값을 찾는다. 다른 부분의 구조가 달라도 찾는다. 그 자리에 값이 없으면 null.</summary>
        public static Item? Find(SecsShape shape, Item? item, string name)
        {
            if (item is null) return null;
            if (shape.RepeatItem is not null) return null;
            if (shape.Items is null) return shape.Name == name && item.Format != SecsFormat.List ? item : null;
            return item.Format != SecsFormat.List ? null : shape.Items.Zip(item.Items).Select(pair => Find(pair.First, pair.Second, name)).FirstOrDefault(found => found is not null);
        }

        /// <summary>값을 글자로 적는다. 글자 값의 뒤에 붙은 빈칸은 뺀다.</summary>
        public static string TextOf(Item item)
        {
            if (item.Format is SecsFormat.ASCII or SecsFormat.JIS8) return item.GetString().TrimEnd(' ', '\0');
            return item.Count == 0 ? string.Empty : string.Join(", ", Enumerable.Range(0, item.Count).Select(index => item.Format switch
            {
                SecsFormat.Boolean => item.GetValueAt<bool>(index) ? "true" : "false",
                SecsFormat.F4 => item.GetValueAt<float>(index).ToString(CultureInfo.InvariantCulture),
                SecsFormat.F8 => item.GetValueAt<double>(index).ToString(CultureInfo.InvariantCulture),
                SecsFormat.I1 or SecsFormat.I2 or SecsFormat.I4 or SecsFormat.I8 => item.GetValueAt<long>(index).ToString(CultureInfo.InvariantCulture),
                _ => item.GetValueAt<ulong>(index).ToString(CultureInfo.InvariantCulture),
            }));
        }

        public static string TypeOf(Item item) => item.Format == SecsFormat.List ? item.Format.ToString() : SmlText.TagOf(item.Format);

        /// <summary>프로필에 적은 값과 같은지 본다. 숫자는 적은 모양이 달라도 값이 같으면 같다.</summary>
        public static bool IsSame(SecsShape shape, Item item, string written)
        {
            if (TypeOf(item) != (shape.Type![0] == 'A' ? "A" : shape.Type) || shape.ValueOf(written) is not string value) return false;
            string text = TextOf(item);
            return shape.Type switch
            {
                { Length: > 0 } type when type[0] == 'A' => text == value.TrimEnd(' '),
                "BOOLEAN" => text == value,
                "F4" => item.Count == 1 && item.GetValue<float>() == float.Parse(value, CultureInfo.InvariantCulture),
                "F8" => item.Count == 1 && item.GetValue<double>() == double.Parse(value, CultureInfo.InvariantCulture),
                _ => item.Count == 1 && text == decimal.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            };
        }

        /// <summary>프로필에 적은 값을 <see cref="TextOf"/>와 같은 모양의 글자로 바꾼다. 형식에 맞지 않으면 null.</summary>
        public static string? Plain(SecsShape shape, string written) => shape.ValueOf(written) is not string value ? null : shape.Type! switch
        {
            { Length: > 0 } type when type[0] == 'A' => value.TrimEnd(' '),
            "BOOLEAN" => value,
            "F4" => float.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            "F8" => double.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            _ => decimal.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        };

        /// <summary>목록의 모양과 형식을 한 줄로 적는다. 예: [A, U1, [B]]</summary>
        public static string Outline(SecsShape shape) => shape.Items is null ? shape.Type! : $"[{string.Join(", ", shape.Items.Select(Outline))}]";

        public static string RepeatOutline(SecsShape shape)
        {
            int remaining = 80;
            return Visit(shape, 0);
            string Visit(SecsShape node, int depth)
            {
                if (--remaining < 0 || depth > 16) return "…";
                if (node.Items is null) return node.Type == "A" ? "A" : node.Type![0] == 'A' ? node.Type : node.Type + "[1]";
                var parts = new List<string>();
                foreach (SecsShape child in node.Items) { if (remaining <= 0) { parts.Add("…"); break; } parts.Add(Visit(child, depth + 1)); }
                return "L[" + node.Items.Count + "](" + string.Join(", ", parts) + ")";
            }
        }

        public static string RepeatOutline(Item? item)
        {
            int remaining = 80;
            return item is null ? "본문 없음" : Visit(item, 0);
            string Visit(Item node, int depth)
            {
                if (--remaining < 0 || depth > 16) return "…";
                string type = TypeOf(node) + "[" + node.Count + "]";
                if (node.Format != SecsFormat.List) return type;
                var parts = new List<string>();
                foreach (Item child in node.Items) { if (remaining <= 0) { parts.Add("…"); break; } parts.Add(Visit(child, depth + 1)); }
                return type + "(" + string.Join(", ", parts) + ")";
            }
        }

        public static string Outline(Item? item) => item is null ? "본문 없음" : item.Format == SecsFormat.List ? $"[{string.Join(", ", item.Items.Select(Outline))}]" : TypeOf(item);
    }
}
