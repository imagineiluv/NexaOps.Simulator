using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Logs;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>SECS 본문을 이름과 값으로 푼다.</summary>
    internal static class SecsValues
    {
        /// <summary>본문의 짜임새를 적는 칸의 이름. 목록의 길이나 형식이 바뀐 것도 다른 값으로 잡는다.</summary>
        public const string Shape = "본문 구조";

        /// <returns>값들과, 프로필에 적힌 구조와 같은지.</returns>
        public static (List<TraceValue> Values, bool Known) Of(string body, SecsShape? shape)
        {
            if (body.Length == 0) return (new List<TraceValue>(), shape is null);
            if (shape?.HasRepeats == true && body.Length > 1024 * 1024) return (new List<TraceValue>(), false);
            var values = new List<TraceValue>();
            if (SecsItem.Read(body, out _) is not SecsItem root) return (new List<TraceValue>(), false);
            bool known = shape is not null && !shape.HasRepeats && Matches(root, shape);
            values.Add(new TraceValue(Shape, ShapeOf(root)));
            if (shape?.HasRepeats == true)
            {
                if (shape.ObserveRepeatSml(body) is { } observed)
                {
                    values.AddRange(observed.Select(field => new TraceValue(field.Key, field.Value)));
                    return (values, true);
                }
                // Keep unverified ordinal evidence only, never name fields from an unresolved shape.
                Numbered(root, string.Empty, values);
                return (values, false);
            }
            if (known) Named(root, shape!, values);
            else Numbered(root, string.Empty, values);
            return (values, known);
        }

        private static bool Matches(SecsItem item, SecsShape shape) => shape.Items is IReadOnlyList<SecsShape> items
            ? item.Tag == "L" && item.Items.Count == items.Count && items.Zip(item.Items).All(pair => Matches(pair.Second, pair.First))
            : item.Tag == (shape.Type![0] == 'A' ? "A" : shape.Type);

        private static void Named(SecsItem item, SecsShape shape, List<TraceValue> values)
        {
            if (shape.Items is null) values.Add(new TraceValue(shape.Name!, Plain(item)));
            else for (int at = 0; at < item.Items.Count; at++) Named(item.Items[at], shape.Items[at], values);
        }

        /// <summary>이름을 모르면 자리로 부른다. 예: 값 2.1.</summary>
        private static void Numbered(SecsItem item, string place, List<TraceValue> values)
        {
            if (item.Tag != "L")
            {
                values.Add(new TraceValue(NameAt(item, place), Plain(item)));
                return;
            }

            for (int at = 0; at < item.Items.Count; at++) Numbered(item.Items[at], place.Length == 0 ? $"{at + 1}" : $"{place}.{at + 1}", values);
        }

        public static string NameAt(SecsItem item, string place) => item.Name.Length > 0 ? item.Name : place.Length == 0 ? "값" : $"값 {place}";

        /// <summary>로그마다 0x01, 1, True, T로 다르게 적는 값을 프로필에 적는 모양으로 맞춘다.</summary>
        private static string Plain(SecsItem item) => item.Tag switch
        {
            "B" when item.Value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && byte.TryParse(item.Value.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value) => value.ToString(CultureInfo.InvariantCulture),
            "BOOLEAN" or "BOOL" or "TF" => item.Value.ToUpperInvariant() switch { "T" or "TRUE" or "1" or "0X01" => "true", "F" or "FALSE" or "0" or "0X00" => "false", _ => item.Value },
            _ => item.Value,
        };

        private static string ShapeOf(SecsItem item) => item.Tag == "L" ? $"L[{string.Join(" ", item.Items.Select(ShapeOf))}]" : item.Tag;
    }
}
