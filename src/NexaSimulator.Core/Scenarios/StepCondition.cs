using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;

namespace NexaSimulator.Scenarios
{
    /// <summary>
    /// 단계의 <c>if</c>: 앞에서 받은 값 하나를 정한 값과 견준다. 예: <c>{received:S2F41_Start/RCMD} == START</c>.
    /// </summary>
    public sealed class StepCondition
    {
        private static readonly Regex Shape = new Regex(@"^\s*\{received:(?<message>[^{}/]+)/(?<item>[^{}]+)\}\s*(?<operator>==|!=|>=|<=|>|<)(?<value>.*)$",
            RegexOptions.CultureInvariant | RegexOptions.Singleline);

        private StepCondition(string message, string item, string comparison, string value)
        {
            Message = message.Trim();
            Item = item.Trim();
            Operator = comparison;
            Value = value.Trim();
        }

        /// <summary>견주는 방법. 크기는 수일 때만 견준다.</summary>
        public static IReadOnlyList<string> Operators { get; } = new[] { "==", "!=", ">", ">=", "<", "<=" };

        /// <summary>앞 단계가 이름으로 받는 메시지.</summary>
        public string Message { get; }

        /// <summary>그 메시지의 항목. <see cref="ReceivedValues"/>와 같이 적는다.</summary>
        public string Item { get; }

        public string Operator { get; }

        public string Value { get; }

        /// <summary>같음과 다름이 아니라 크기를 견주는지.</summary>
        public bool IsOrder => Operator != "==" && Operator != "!=";

        /// <summary>화면에 보일 짧은 글. 예: "RCMD = START".</summary>
        public string Brief => Item + " " + Sign(Operator) + " " + (Value.Length == 0 ? "빈 값" : Value);

        /// <summary>파일에 적는 글을 만든다. 크기를 수가 아닌 값과 견주면 <see cref="FormatException"/>.</summary>
        public static string Format(string message, string item, string comparison, string value) =>
            Parse(ReceivedValues.Reference(message, item) + " " + comparison + " " + value).ToString();

        /// <summary>읽는다. 틀리면 까닭을 적은 <see cref="FormatException"/>.</summary>
        public static StepCondition Parse(string text)
        {
            var match = Shape.Match(text ?? string.Empty);
            if (!match.Success) throw new FormatException("if는 \"{received:메시지/항목} == 값\"으로 적는다(==, !=, >, >=, <, <=): " + text);
            var condition = new StepCondition(match.Groups["message"].Value, match.Groups["item"].Value, match.Groups["operator"].Value, match.Groups["value"].Value);
            if (condition.Value.StartsWith("=", StringComparison.Ordinal)) throw new FormatException("if의 견주는 표시는 ==, !=, >, >=, <, <= 가운데 하나다: " + text);
            if (ReceivedValues.IsIn(condition.Value)) throw new FormatException("if의 오른쪽에는 정한 값만 적는다. 받은 값은 왼쪽에 하나만 쓴다: " + text);
            if (condition.IsOrder && !IsNumber(condition.Value)) throw new FormatException("if에서 크기를 견주려면 오른쪽에 수를 적는다: " + text);
            return condition;
        }

        public static string Sign(string comparison) => comparison == "==" ? "=" : comparison == "!=" ? "≠" : comparison == ">=" ? "≥" : comparison == "<=" ? "≤" : comparison;

        public override string ToString() => ReceivedValues.Reference(Message, Item) + " " + Operator + " " + Value;

        /// <summary>돌리기 전에 고칠 곳을 찾는다. 맞으면 null.</summary>
        /// <param name="known">앞 단계가 이름으로 받는 메시지.</param>
        internal (string Text, string ShortText)? Check(IReadOnlyDictionary<string, SmdMessage> known)
        {
            if (ReceivedValues.Check(ReceivedValues.Reference(Message, Item), known) is { } wrong) return wrong;
            var format = ReceivedValues.FormatOf(known[Message], Item);
            // 글이거나 어떤 항목이 올지 모르면 돌 때 본다.
            if (format is null || format == "A" || format == "J" || Value.Length == 0) return null;
            var words = Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.All(w => IsNumber(w) || (format == "BOOLEAN" && bool.TryParse(w, out _)))) return null;
            return (Item + "(" + format + ")을 '" + Value + "'과 견줄 수 없다. 수를 적는다.", "견줄 값의 형식이 다름: " + Value);
        }

        /// <summary>받은 값으로 조건을 본다. 받지 않았거나 견줄 수 없으면 <see cref="SmdException"/>.</summary>
        /// <param name="actual">받은 값.</param>
        internal bool Holds(ReceivedBodies received, out string actual)
        {
            var found = received.Find(Message, Item);
            actual = SmlText.ValueOf(found);
            var text = found.Format == SecsFormat.ASCII || found.Format == SecsFormat.JIS8;
            if (IsOrder)
            {
                if (!(Compare(actual, Value) is { } order)) throw new SmdException("받은 " + Message + "의 " + Item + " 값 '" + actual + "'은 수 하나가 아니어서 크기를 견줄 수 없다.");
                return Operator == ">" ? order > 0 : Operator == ">=" ? order >= 0 : Operator == "<" ? order < 0 : order <= 0;
            }

            // 글은 적힌 대로 본다(007과 7은 다르다). 길이를 맞추느라 앞뒤에 붙은 빈칸만 뺀다.
            var same = text ? string.Equals(actual.Trim(), Value, StringComparison.Ordinal) : SameNumbers(actual, Value, found.Format == SecsFormat.Boolean);
            return same == (Operator == "==");
        }

        /// <summary>수의 목록이 같은지. 0x04와 4, True와 1은 같다.</summary>
        private static bool SameNumbers(string actual, string wanted, bool truth)
        {
            var left = actual.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var right = wanted.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return left.Length == right.Length && left.Zip(right, (a, b) => Compare(Of(a), Of(b)) == 0).All(same => same);

            string Of(string word) => truth && bool.TryParse(word, out var yes) ? (yes ? "1" : "0") : word;
        }

        private static bool IsNumber(string text) => Compare(text, text) != null;

        /// <summary>수의 크기를 견준다. 어느 쪽이 수가 아니면 null. U8의 큰 수가 뭉개지지 않게 정수와 소수는 decimal로 본다.</summary>
        private static int? Compare(string a, string b)
        {
            if (Exact(a) is { } left && Exact(b) is { } right) return left.CompareTo(right);
            return Real(a) is { } x && Real(b) is { } y ? x.CompareTo(y) : (int?)null;
        }

        private static decimal? Exact(string text)
        {
            var word = text.Trim();
            if (word.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return ulong.TryParse(word.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : (decimal?)null;
            return decimal.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : (decimal?)null;
        }

        private static double? Real(string text) =>
            Exact(text) is { } exact ? (double)exact : double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : (double?)null;
    }
}
