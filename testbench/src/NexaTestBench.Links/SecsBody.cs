using System.Globalization;
using NexaGEM.Abstractions;
using NexaTestBench.Core;

namespace NexaTestBench.Links;

/// <summary>프로필에 적은 구조로 SECS 본문을 만들고 푼다.</summary>
internal static class SecsBody
{
    public static Item Build(SecsShape shape, Func<SecsShape, string> valueOf)
    {
        if (shape.Items is not null) return Item.L(shape.Items.Select(item => Build(item, valueOf)));
        string value = shape.ValueOf(valueOf(shape)) ?? throw new InvalidOperationException($"{shape.Name}의 값이 {shape.Type} 형식에 맞지 않습니다({valueOf(shape)}).");
        CultureInfo plain = CultureInfo.InvariantCulture;
        return shape.Type switch
        {
            "B" => Item.B(byte.Parse(value, plain)),
            "BOOLEAN" => Item.Boolean(value == "true"),
            "U1" => Item.U1(byte.Parse(value, plain)),
            "U2" => Item.U2(ushort.Parse(value, plain)),
            "U4" => Item.U4(uint.Parse(value, plain)),
            "U8" => Item.U8(ulong.Parse(value, plain)),
            "I1" => Item.I1(sbyte.Parse(value, plain)),
            "I2" => Item.I2(short.Parse(value, plain)),
            "I4" => Item.I4(int.Parse(value, plain)),
            "I8" => Item.I8(long.Parse(value, plain)),
            "F4" => Item.F4(float.Parse(value, plain)),
            "F8" => Item.F8(double.Parse(value, plain)),
            _ => Item.A(value.PadRight(shape.Length ?? 0)),
        };
    }

    /// <summary>구조대로 값을 꺼낸다. 목록의 모양이 다르면 null.</summary>
    public static IReadOnlyList<(SecsShape Shape, Item Item)>? Read(SecsShape shape, Item? item)
    {
        if (item is null) return null;
        if (shape.Items is null) return item.Format == SecsFormat.List ? null : [(shape, item)];
        if (item.Format != SecsFormat.List || item.Count != shape.Items.Count) return null;
        var values = new List<(SecsShape, Item)>();
        foreach ((SecsShape part, Item inner) in shape.Items.Zip(item.Items))
        {
            if (Read(part, inner) is not { } read) return null;
            values.AddRange(read);
        }

        return values;
    }

    /// <summary>이름 하나의 자리에 온 값을 찾는다. 다른 부분의 구조가 달라도 찾는다. 그 자리에 값이 없으면 null.</summary>
    public static Item? Find(SecsShape shape, Item? item, string name)
    {
        if (item is null) return null;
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

    public static string TypeOf(Item item) => item.Format switch
    {
        SecsFormat.ASCII => "A",
        SecsFormat.Binary => "B",
        SecsFormat.Boolean => "BOOLEAN",
        SecsFormat.JIS8 => "J",
        _ => item.Format.ToString(),
    };

    /// <summary>프로필에 적은 값과 같은지 본다. 숫자는 적은 모양이 달라도 값이 같으면 같다.</summary>
    public static bool IsSame(SecsShape shape, Item item, string written)
    {
        if (TypeOf(item) != (shape.Type![0] == 'A' ? "A" : shape.Type) || shape.ValueOf(written) is not string value) return false;
        string text = TextOf(item);
        return shape.Type switch
        {
            ['A', ..] => text == value.TrimEnd(' '),
            "BOOLEAN" => text == value,
            "F4" => item.Count == 1 && item.GetValue<float>() == float.Parse(value, CultureInfo.InvariantCulture),
            "F8" => item.Count == 1 && item.GetValue<double>() == double.Parse(value, CultureInfo.InvariantCulture),
            _ => item.Count == 1 && text == decimal.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>프로필에 적은 값을 <see cref="TextOf"/>와 같은 모양의 글자로 바꾼다. 형식에 맞지 않으면 null.</summary>
    public static string? Plain(SecsShape shape, string written) => shape.ValueOf(written) is not string value ? null : shape.Type! switch
    {
        ['A', ..] => value.TrimEnd(' '),
        "BOOLEAN" => value,
        "F4" => float.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        "F8" => double.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        _ => decimal.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>목록의 모양과 형식을 한 줄로 적는다. 예: [A, U1, [B]]</summary>
    public static string Outline(SecsShape shape) => shape.Items is null ? shape.Type! : $"[{string.Join(", ", shape.Items.Select(Outline))}]";

    public static string Outline(Item? item) => item is null ? "본문 없음" : item.Format == SecsFormat.List ? $"[{string.Join(", ", item.Items.Select(Outline))}]" : TypeOf(item);
}
