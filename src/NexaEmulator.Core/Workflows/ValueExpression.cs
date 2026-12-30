using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NexaEmulator.Workflows
{
    /// <summary>
    /// 값 칸의 계산식 <c>{=…}</c>. 예: <c>{=EQ_STATUS.QTY * 2 + $n}</c>, <c>{=if(EQ_STATUS.TEMP > 80, 'NG', 'OK')}</c>.
    /// 값은 글자로 다루고, 계산과 크기 비교를 할 때만 수로 읽는다. 참은 1, 거짓은 0이다.
    /// 이름에 -나 빈칸이 있으면 <c>[EQ-01.STEP-1]</c>처럼 대괄호로 감싼다.
    /// </summary>
    internal sealed class ValueExpression
    {
        public const string DefaultTime = "yyyyMMddHHmmss";

        private const int MaxDepth = 64;
        private const int MaxText = 4000;

        private delegate string Eval(Func<ValueTemplate.Placeholder, string> read);

        private static readonly Dictionary<string, Function> Functions = CreateFunctions();

        private readonly List<Name> _names = new List<Name>();
        private readonly string _source;
        private Eval _root = _ => string.Empty;
        private int _at;
        private int _depth;

        private ValueExpression(string source, string written)
        {
            _source = source;
            Written = written;
        }

        /// <summary>중괄호 안에 적힌 글 그대로.</summary>
        public string Written { get; }

        /// <summary>식이 읽는 항목과 변수.</summary>
        public IEnumerable<ValueTemplate.Placeholder> References => _names.Select(n => n.Reference);

        public override string ToString() => "{" + Written + "}";

        /// <summary>중괄호 안의 글이 식이거나 시각(<c>now</c>, <c>now:HHmmss</c>)이면 읽는다. 아니면 null. 틀린 식이면 <see cref="FormatException"/>.</summary>
        public static ValueExpression? TryParse(string inner)
        {
            var text = inner.Trim();
            if (text == "now" || text.StartsWith("now:", StringComparison.Ordinal))
            {
                var format = text.Length > 4 ? text.Substring(4) : DefaultTime;
                Time(format);
                return new ValueExpression(string.Empty, inner) { _root = _ => Time(format) };
            }

            if (!text.StartsWith("=", StringComparison.Ordinal)) return null;
            var start = inner.IndexOf('=') + 1;
            var expression = new ValueExpression(inner.Substring(start), inner);
            expression._root = expression.ParseAll();
            return expression;
        }

        public string Evaluate(Func<ValueTemplate.Placeholder, string> read)
        {
            try
            {
                return _root(read);
            }
            catch (OverflowException)
            {
                throw new FormatException(this + ": 계산 결과가 너무 큼.");
            }
            catch (FormatException ex) when (!ex.Message.StartsWith("{", StringComparison.Ordinal))
            {
                throw new FormatException(this + ": " + ex.Message);
            }
        }

        /// <summary>이름만 바꾼 중괄호 안의 글.</summary>
        public string Rewrite(TagRename rename)
        {
            var result = new StringBuilder(_source);
            foreach (var name in Enumerable.Reverse(_names))
            {
                if (ValueTemplate.IsVariable(name.Reference.Tag)) continue;
                var (tag, item) = rename(name.Reference.Tag, name.Reference.Item);
                if (tag == name.Reference.Tag && item == name.Reference.Item) continue;
                var text = item is null ? tag : tag + "." + item;
                result.Remove(name.Start, name.Length).Insert(name.Start, IsPlain(text) ? text : "[" + text + "]");
            }

            return Written.Substring(0, Written.Length - _source.Length) + result;
        }

        // ───────── 읽기 ─────────

        private Eval ParseAll()
        {
            var value = Compare();
            Space();
            if (_at < _source.Length) throw Wrong("'" + _source.Substring(_at) + "'를 읽지 못함");
            return value;
        }

        private Eval Compare()
        {
            if (++_depth > MaxDepth) throw Wrong("괄호가 너무 깊음");
            var left = Concat();
            Space();
            foreach (var symbol in new[] { "==", "!=", "<>", ">=", "<=", "=", ">", "<", "≠", "≥", "≤" })
            {
                if (!Take(symbol)) continue;
                var (first, second, op) = (left, Concat(), Condition.Normalize(symbol));
                left = read => Bool(Condition.Evaluate(first(read), op, second(read)));
                break;
            }

            _depth--;
            return left;
        }

        private Eval Concat()
        {
            var left = Sum();
            while (Take("&"))
            {
                var (first, second) = (left, Sum());
                left = read =>
                {
                    var text = first(read) + second(read);
                    return text.Length <= MaxText ? text : throw new FormatException("글자가 " + MaxText + "자를 넘음.");
                };
            }

            return left;
        }

        private Eval Sum()
        {
            var left = Product();
            while (true)
            {
                if (Take("+")) left = Math2(left, Product(), (a, b) => a + b);
                else if (Take("-")) left = Math2(left, Product(), (a, b) => a - b);
                else return left;
            }
        }

        private Eval Product()
        {
            var left = Unary();
            while (true)
            {
                if (Take("*")) left = Math2(left, Unary(), (a, b) => a * b);
                else if (Take("/")) left = Math2(left, Unary(), (a, b) => a / NotZero(b));
                else if (Take("%")) left = Math2(left, Unary(), Remainder);
                else return left;
            }
        }

        private Eval Unary()
        {
            var negative = false;
            while (true)
            {
                if (Take("-")) negative = !negative;
                else if (!Take("+")) break;
            }

            var value = Atom();
            return negative ? read => Text(-Number(value(read))) : value;
        }

        private Eval Atom()
        {
            Space();
            if (_at >= _source.Length) throw Wrong("값이 빠짐");
            var c = _source[_at];
            if (c == '(')
            {
                _at++;
                var inside = Compare();
                if (!Take(")")) throw Wrong("닫는 ')' 없음");
                return inside;
            }

            if (c == '\'' || c == '"')
            {
                var end = _source.IndexOf(c, _at + 1);
                if (end < 0) throw Wrong("닫는 따옴표 없음");
                var text = _source.Substring(_at + 1, end - _at - 1);
                _at = end + 1;
                return _ => text;
            }

            if (c >= '0' && c <= '9')
            {
                var start = _at;
                while (_at < _source.Length && (_source[_at] >= '0' && _source[_at] <= '9' || _source[_at] == '.')) _at++;
                var number = _source.Substring(start, _at - start);
                if (_at < _source.Length && IsNameChar(_source[_at]) || !decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
                    throw Wrong("'" + _source.Substring(start) + "'를 읽지 못함. 숫자로 시작하는 이름은 [이름.항목]처럼 입력 필요");
                return _ => number;
            }

            if (c == '[')
            {
                var end = _source.IndexOf(']', _at);
                if (end < 0) throw Wrong("닫는 ']' 없음");
                return Read(_at, end + 1 - _at, _source.Substring(_at + 1, end - _at - 1));
            }

            if (c == '$' || IsNameStart(c) || c == '{')
            {
                var start = _at;
                _at++;
                if (c == '{') _at = start;
                while (_at < _source.Length)
                {
                    if (_source[_at] == '{' && c != '$')
                    {
                        var close = _source.IndexOf('}', _at);
                        if (close < 0) throw Wrong("닫는 '}' 없음");
                        _at = close + 1;
                    }
                    else if (IsNameChar(_source[_at]) || _source[_at] == '.') _at++;
                    else break;
                }

                var name = _source.Substring(start, _at - start);
                var after = _at;
                if (Take("(")) return Call(name);
                return Read(start, after - start, name);
            }

            throw Wrong("'" + c + "'를 읽지 못함");
        }

        private Eval Read(int start, int length, string name)
        {
            // {$이름}만 적은 것은 변수다.
            if (name.StartsWith("{$", StringComparison.Ordinal) && name.IndexOf('}') == name.Length - 1) name = name.Substring(1, name.Length - 2);
            var reference = ValueTemplate.Placeholder.Name(name);
            _names.Add(new Name(start, length, reference));
            _at = start + length;
            return read => read(reference);
        }

        private Eval Call(string name)
        {
            if (!Functions.TryGetValue(name, out var function))
                throw Wrong("함수 '" + name + "' 없음. 가능: " + string.Join(", ", Functions.Keys));
            var arguments = new List<Eval>();
            if (!Take(")"))
            {
                do arguments.Add(Compare());
                while (Take(","));
                if (!Take(")")) throw Wrong(name + "의 닫는 ')' 없음");
            }

            if (arguments.Count < function.Min || arguments.Count > function.Max)
                throw Wrong(name + "에 넣는 값은 " + (function.Max == int.MaxValue ? function.Min + "개 이상" : function.Min == function.Max ? function.Min + "개" : function.Min + "~" + function.Max + "개") + " 필요");
            var list = arguments.ToArray();
            return read => function.Run(list.Select(a => (Func<string>)(() => a(read))).ToArray());
        }

        private bool Take(string symbol)
        {
            Space();
            if (string.CompareOrdinal(_source, _at, symbol, 0, symbol.Length) != 0) return false;
            _at += symbol.Length;
            return true;
        }

        private void Space()
        {
            while (_at < _source.Length && char.IsWhiteSpace(_source[_at])) _at++;
        }

        private FormatException Wrong(string message) => new FormatException(this + ": " + message + ".");

        private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_';

        private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        private static bool IsPlain(string name)
        {
            if (name.Length == 0 || !IsNameStart(name[0])) return false;
            var depth = 0;
            foreach (var c in name)
            {
                if (c == '{') depth++;
                else if (c == '}') depth--;
                else if (depth == 0 && !IsNameChar(c) && c != '.') return false;
            }

            return true;
        }

        // ───────── 계산 ─────────

        private static Eval Math2(Eval left, Eval right, Func<decimal, decimal, decimal> run) => read => Text(run(Number(left(read)), Number(right(read))));

        private static decimal NotZero(decimal value) => value != 0 ? value : throw new FormatException("0으로 나눌 수 없음.");

        /// <summary>나머지. 나누는 수가 양수면 늘 0 이상이다(-1 % 10은 9).</summary>
        private static decimal Remainder(decimal a, decimal b)
        {
            var rest = a % NotZero(b);
            return rest != 0 && rest < 0 != b < 0 ? rest + b : rest;
        }

        private static string Bool(bool value) => value ? "1" : "0";

        private static bool Truth(string text)
        {
            var value = text.Trim();
            if (value.Length == 0 || value.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
            return value.Equals("true", StringComparison.OrdinalIgnoreCase) || Number(value) != 0;
        }

        private static decimal Number(string text) =>
            decimal.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? number
                : throw new FormatException("값 '" + text + "'이 수가 아니라 계산 불가.");

        private static int Whole(string text, int min, int max, string label)
        {
            var number = Number(text);
            return number == decimal.Truncate(number) && number >= min && number <= max
                ? (int)number
                : throw new FormatException(label + " '" + text + "' 사용 불가. " + min + "~" + max + "의 정수 필요.");
        }

        private static long Long(string text)
        {
            var number = Number(text);
            return number == decimal.Truncate(number) ? (long)number : throw new FormatException("값 '" + text + "'이 정수가 아님.");
        }

        // 1/3 같은 값이 28자리로 나오지 않게 한다.
        private static string Text(decimal value) => Math.Round(value, 10).ToString("0.##########", CultureInfo.InvariantCulture);

        private static string Time(string format)
        {
            try
            {
                return DateTime.Now.ToString(format, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                throw new FormatException("시각 형식 '" + format + "'이 잘못됨. yyyyMMddHHmmss처럼 입력 필요.");
            }
        }

        private static string Cut(string text, int start, int length) =>
            start >= text.Length ? string.Empty : text.Substring(start, Math.Min(length, text.Length - start));

        private static Dictionary<string, Function> CreateFunctions()
        {
            const int many = int.MaxValue;
            var map = new Dictionary<string, Function>(StringComparer.OrdinalIgnoreCase);
            void Add(string name, int min, int max, Func<Func<string>[], string> run) => map.Add(name, new Function(min, max, run));

            Add("if", 3, 3, a => Truth(a[0]()) ? a[1]() : a[2]());
            Add("and", 1, many, a => Bool(a.All(x => Truth(x()))));
            Add("or", 1, many, a => Bool(a.Any(x => Truth(x()))));
            Add("not", 1, 1, a => Bool(!Truth(a[0]())));

            Add("min", 1, many, a => Text(a.Min(x => Number(x()))));
            Add("max", 1, many, a => Text(a.Max(x => Number(x()))));
            Add("abs", 1, 1, a => Text(Math.Abs(Number(a[0]()))));
            Add("round", 1, 2, a => Text(Math.Round(Number(a[0]()), a.Length > 1 ? Whole(a[1](), 0, 10, "자릿수") : 0, MidpointRounding.AwayFromZero)));
            Add("floor", 1, 1, a => Text(Math.Floor(Number(a[0]()))));
            Add("ceil", 1, 1, a => Text(Math.Ceiling(Number(a[0]()))));
            Add("random", 2, 2, a =>
            {
                var (min, max) = (Whole(a[0](), int.MinValue, int.MaxValue, "최소"), Whole(a[1](), int.MinValue, int.MaxValue, "최대"));
                if (min > max) throw new FormatException("random의 최소 " + min + "가 최대 " + max + "보다 큼.");
                return WorkflowRandom.Next(min, max).ToString(CultureInfo.InvariantCulture);
            });
            Add("pick", 1, many, a => a[WorkflowRandom.Next(0, a.Length - 1)]());

            Add("len", 1, 1, a => a[0]().Length.ToString(CultureInfo.InvariantCulture));
            Add("left", 2, 2, a => Cut(a[0](), 0, Whole(a[1](), 0, MaxText, "글자 수")));
            Add("right", 2, 2, a =>
            {
                var text = a[0]();
                var count = Math.Min(Whole(a[1](), 0, MaxText, "글자 수"), text.Length);
                return text.Substring(text.Length - count);
            });
            Add("mid", 3, 3, a => Cut(a[0](), Whole(a[1](), 1, MaxText, "시작 자리") - 1, Whole(a[2](), 0, MaxText, "글자 수")));
            Add("upper", 1, 1, a => a[0]().ToUpperInvariant());
            Add("lower", 1, 1, a => a[0]().ToLowerInvariant());
            Add("trim", 1, 1, a => a[0]().Trim());
            Add("replace", 3, 3, a =>
            {
                var (text, from, to) = (a[0](), a[1](), a[2]());
                var result = from.Length == 0 ? text : text.Replace(from, to);
                return result.Length <= MaxText ? result : throw new FormatException("글자가 " + MaxText + "자를 넘음.");
            });
            Add("pad", 2, 2, a =>
            {
                var number = Long(a[0]());
                return number.ToString("D" + Whole(a[1](), 1, 30, "자릿수"), CultureInfo.InvariantCulture);
            });

            Add("hex", 1, 2, a => Long(a[0]()).ToString("X" + (a.Length > 1 ? Whole(a[1](), 1, 16, "자릿수") : 1), CultureInfo.InvariantCulture));
            Add("dec", 1, 1, a =>
            {
                var text = a[0]().Trim();
                return long.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number)
                    ? number.ToString(CultureInfo.InvariantCulture)
                    : throw new FormatException("값 '" + text + "'이 16진수가 아님.");
            });
            Add("bit", 2, 2, a => ((Long(a[0]()) >> Whole(a[1](), 0, 63, "비트 자리")) & 1).ToString(CultureInfo.InvariantCulture));
            Add("setbit", 3, 3, a =>
            {
                var (value, mask) = (Long(a[0]()), 1L << Whole(a[1](), 0, 62, "비트 자리"));
                return (Truth(a[2]()) ? value | mask : value & ~mask).ToString(CultureInfo.InvariantCulture);
            });
            Add("now", 0, 1, a => Time(a.Length > 0 ? a[0]() : DefaultTime));
            return map;
        }

        private sealed class Function
        {
            public Function(int min, int max, Func<Func<string>[], string> run)
            {
                Min = min;
                Max = max;
                Run = run;
            }

            public int Min { get; }

            public int Max { get; }

            public Func<Func<string>[], string> Run { get; }
        }

        /// <summary>식에서 이름이 있는 자리.</summary>
        private sealed class Name
        {
            public Name(int start, int length, ValueTemplate.Placeholder reference)
            {
                Start = start;
                Length = length;
                Reference = reference;
            }

            public int Start { get; }

            public int Length { get; }

            public ValueTemplate.Placeholder Reference { get; }
        }
    }
}
