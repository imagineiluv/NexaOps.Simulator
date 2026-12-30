using System.Globalization;

namespace NexaTestBench.Runs;

/// <summary>프로필의 예시 값이 이번 시험에서 실제로 무엇이었는지 기억한다.</summary>
/// <remarks>숫자뿐인 값은 우연히 같을 수 있어 이름까지 같을 때만 같은 값으로 본다.</remarks>
internal sealed class RunValues
{
    /// <summary>앞에 쓴 번호와 겹치지 않게, 프로그램을 켠 시각에서 시작해 하나씩 올린다.</summary>
    private static long _number = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private readonly Dictionary<string, string> _real = [];

    public string? Find(string name, string example) => _real.GetValueOrDefault(KeyOf(name, example));

    /// <summary>처음 나온 값만 기억한다.</summary>
    public void Keep(string name, string example, string real)
    {
        string key = KeyOf(name, example);
        _real.TryAdd(key, real);
        if (Watch == null) return;
        string actual = _real[key];
        if (bool.TryParse(actual,out bool flag)) Watch[name] = flag ? 1 : 0;
        else if (decimal.TryParse(actual,NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,out decimal number)) Watch[name] = number;
        else Watch.Remove(name);
    }

    internal Dictionary<string,decimal>? Watch { get; set; }

    /// <summary>예시 끝의 숫자를 같은 자릿수의 새 번호로 바꾼다.</summary>
    public static string Renumber(string example)
    {
        int digits = example.Reverse().TakeWhile(char.IsAsciiDigit).Count();
        string number = Interlocked.Increment(ref _number).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        return example[..^digits] + number[^digits..];
    }

    private static string KeyOf(string name, string example) => example.All(char.IsAsciiDigit) ? $"{name}\n{example}" : example;
}
