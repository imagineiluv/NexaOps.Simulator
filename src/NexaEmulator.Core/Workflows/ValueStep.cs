using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NexaEmulator.Tags;

namespace NexaEmulator.Workflows
{
    /// <summary>
    /// 값 증가 노드(plc.add, var.add)의 계산: 지금 값에 더할 수를 더하고, 범위를 넘으면 처음 값부터 다시 센다.
    /// <c>++</c>는 더할 수 1, 빼기는 음수다.
    /// </summary>
    internal sealed class ValueStep
    {
        public const string By = "by";
        public const string Min = "min";
        public const string Max = "max";

        private readonly decimal _by;
        private readonly decimal _min;
        private readonly decimal? _max;

        private ValueStep(decimal by, decimal min, decimal? max)
        {
            _by = by;
            _min = min;
            _max = max;
        }

        /// <summary>자리표시를 바꾼 칸의 글로 만든다. 빈 칸은 더할 수 1, 처음 값 0, 최대 없음.</summary>
        public static ValueStep Parse(string? by, string? min, string? max)
        {
            var step = new ValueStep(Number(by, "더할 수") ?? 1, Number(min, "처음 값") ?? 0, Number(max, "최대"));
            if (!string.IsNullOrWhiteSpace(min) && step._max is null) throw new FormatException("처음 값을 쓰려면 최대도 필요.");
            if (step._min > step._max) throw new FormatException("처음 값 " + Text(step._min) + "가 최대 " + Text(step._max.Value) + "보다 큼.");
            return step;
        }

        /// <summary>값 증가를 쓸 수 있는 항목인지. 16진·2진 글자는 10진수로 잘못 더해지므로 뺀다.</summary>
        public static bool Supports(PlcItem item) =>
            item.Representation == ItemRepresentation.I || item.Representation == ItemRepresentation.SI || item.Representation == ItemRepresentation.A;

        /// <summary>다음 값과 계산을 적은 글(<c>5 + 1</c>). 빈 값은 0으로 본다.</summary>
        /// <param name="range">최대를 비웠을 때 돌아갈 항목 폭. 없으면 돌지 않는다.</param>
        public (string Value, string Shown) Next(string current, ValueTemplate.WrapRange? range)
        {
            var text = (current ?? string.Empty).Trim();
            if (text.Length == 0) text = "0";
            if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                throw new FormatException("지금 값 '" + current + "'이 수가 아니라 증가 불가.");
            decimal next;
            try
            {
                next = number + _by;
            }
            catch (OverflowException)
            {
                throw new FormatException("지금 값 " + text + "에 " + Text(_by) + "을 더하면 너무 큼.");
            }

            var shown = text + (_by < 0 ? " - " : " + ") + Text(Math.Abs(_by));
            var result = next;
            if (_max is decimal max)
            {
                if (next > max || next < _min) result = _by < 0 ? max : _min;
            }
            else if (range != null)
            {
                result = range.Wrap(next);
            }

            if (result != next) shown += ", " + Text(result) + "부터 다시";
            return (Pad(Text(result), text), shown);
        }

        /// <summary>카드에 적을 글: <c>++</c>, <c>--</c>, <c>+= 5</c>, 범위가 있으면 <c>(1~999)</c>.</summary>
        public static string Summary(string by, string min, string max)
        {
            var number = by.Trim();
            var text = number.Length == 0 || number == "1" || number == "+1" ? "++"
                : number == "-1" ? "--"
                : number.StartsWith("-", StringComparison.Ordinal) ? "-= " + number.Substring(1)
                : "+= " + number.TrimStart('+');
            return max.Trim().Length == 0 ? text : text + " (" + (min.Trim().Length == 0 ? "0" : min.Trim()) + "~" + max.Trim() + ")";
        }

        /// <summary>세 칸의 문제. 자리표시가 든 칸은 실행할 때 알 수 있으므로 이름만 본다.</summary>
        public static IEnumerable<(string Property, TagProblem Problem)> Find(string where, NodeModel node, TagCatalog catalog)
        {
            var texts = new[] { By, Min, Max }.ToDictionary(p => p, node.GetText);
            foreach (var pair in texts)
                foreach (var problem in ValueTemplate.Find(where, pair.Value, catalog))
                    yield return (pair.Key, problem);
            string? error = null;
            var property = By;
            foreach (var (name, label) in new[] { (By, "더할 수"), (Min, "처음 값"), (Max, "최대") })
            {
                if (ValueTemplate.HasBraces(texts[name])) continue;
                error = Try(() => Number(texts[name], label));
                property = name;
                if (error != null) break;
            }

            if (error is null && !texts.Values.Any(ValueTemplate.HasBraces))
            {
                error = Try(() => Parse(texts[By], texts[Min], texts[Max]));
                property = Max;
            }

            if (error != null) yield return (property, new TagProblem(where, error));
        }

        private static string? Try(Func<object?> action)
        {
            try
            {
                action();
                return null;
            }
            catch (FormatException ex)
            {
                return ex.Message;
            }
        }

        private static decimal? Number(string? text, string label)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (decimal.TryParse(text!.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)) return number;
            throw new FormatException(label + " '" + text.Trim() + "'이 수가 아님.");
        }

        /// <summary>0으로 자리를 맞춘 글자 값(0007)은 같은 자리로 적는다(0008).</summary>
        private static string Pad(string value, string current) =>
            current.Length > 1 && current[0] == '0' && current.All(c => c >= '0' && c <= '9') && value.All(c => c >= '0' && c <= '9')
                ? value.PadLeft(current.Length, '0')
                : value;

        private static string Text(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);
    }
}
