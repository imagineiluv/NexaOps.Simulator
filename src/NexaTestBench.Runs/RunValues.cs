using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>프로필의 예시 값이 이번 시험에서 실제로 무엇이었는지 기억한다.</summary>
    /// <remarks>숫자뿐인 값은 우연히 같을 수 있어 이름까지 같을 때만 같은 값으로 본다.</remarks>
    internal sealed class RunValues
    {
        /// <summary>앞에 쓴 번호와 겹치지 않게, 프로그램을 켠 시각에서 시작해 하나씩 올린다.</summary>
        private static long _number = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        private readonly Dictionary<string, string> _real = new();

        public string? Find(string name, string example) => _real.GetValueOrDefault(KeyOf(name, example));

        /// <summary>처음 나온 값만 기억한다.</summary>
    public void Keep(string name, string example, string real, bool dynamicField = false, string origin = "send")
    {
        string key = KeyOf(name, example);
        bool added = _real.TryAdd(key, real);
        if (Watch == null) return;
        if (added && dynamicField) _dynamic.Add(key);
        bool rebound = _keys.TryGetValue(name,out var previous) && previous != key;
        if (rebound) _ambiguous.Add(name);
        decimal? before = Watch.TryGetValue(name,out var prior) ? prior : null;
        _keys[name] = key;
        string actual = _real[key];
        if (bool.TryParse(actual,out bool flag)) Watch[name] = flag ? 1 : 0;
        else if (decimal.TryParse(actual,NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,out decimal number)) Watch[name] = number;
        else Watch.Remove(name);
        if (added || rebound || previous == null)
            Bound?.Invoke(name,rebound ? "rebind" : added ? origin : "alias",before,
                Watch.TryGetValue(name,out var after) ? after : null);
    }

    private readonly Dictionary<string,string> _keys = new();
    private readonly HashSet<string> _dynamic = new(), _ambiguous = new();

    internal string? WritableType(string name)
    {
        if (_ambiguous.Contains(name) || !_keys.TryGetValue(name,out var key) || !_dynamic.Contains(key)) return null;
        string current = _real[key];
        if (bool.TryParse(current,out _)) return "bool";
        return current.Length is > 0 and <= 9 && current.All(Bcl.IsAsciiDigit) ? "uint" + current.Length : null;
    }

    internal bool TrySet(string name, decimal expected, int value)
    {
        if (Watch == null || !Watch.TryGetValue(name,out var actual) || actual != expected ||
            WritableType(name) is not string type || value < 0) return false;
        string key = _keys[name];
        if (type == "bool")
        {
            if (value > 1) return false;
            _real[key] = value == 1 ? "true" : "false";
        }
        else
        {
            string text = value.ToString(CultureInfo.InvariantCulture);
            int width = _real[key].Length;
            if (text.Length > width) return false;
            _real[key] = text.PadLeft(width,'0');
        }
        Watch[name] = value;
        return true;
    }

    internal Action<string,string,decimal?,decimal?>? Bound { get; set; }
    internal Dictionary<string,decimal>? Watch { get; set; }

        /// <summary>예시 끝의 숫자를 같은 자릿수의 새 번호로 바꾼다.</summary>
        public static string Renumber(string example)
        {
            int digits = example.Reverse().TakeWhile(Bcl.IsAsciiDigit).Count();
            string number = Interlocked.Increment(ref _number).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
            return example[..^digits] + number[^digits..];
        }

        private static string KeyOf(string name, string example) => (SecsShape.IsIndexedField(name) || example.All(Bcl.IsAsciiDigit)) ? $"{name}\n{example}" : example;
    }
}
