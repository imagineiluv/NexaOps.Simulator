using System.Buffers.Binary;
using System.Globalization;
using Nexa.Components.Tcp;

namespace NexaTestBench.Links;

/// <summary>비트 하나의 장치 종류와 번호.</summary>
internal readonly record struct PlcAddress(byte Device, int Number)
{
    private static readonly (string Name, byte Code, bool Hex)[] Devices =
        [("SM", 0x91, false), ("M", 0x90, false), ("L", 0x92, false), ("X", 0x9C, true), ("Y", 0x9D, true), ("B", 0xA0, true)];

    /// <summary>M100이나 X1F를 읽는다. 비트가 아닌 장치면 예외를 던진다.</summary>
    public static PlcAddress Parse(string text)
    {
        foreach ((string name, byte code, bool hex) in Devices)
            if (text.StartsWith(name, StringComparison.Ordinal) &&
                int.TryParse(text.AsSpan(name.Length), hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number is >= 0 and <= 0xFFFFFF)
                return new(code, number);
        throw new FormatException($"비트로 읽을 수 없는 PLC 주소입니다({text}).");
    }

    public static bool IsBit(byte device) => Devices.Any(item => item.Code == device);

    /// <summary>사람이 읽는 주소. 모르는 장치면 번호로 적는다.</summary>
    public static string NameOf(byte device, int number)
    {
        foreach ((string name, byte code, bool hex) in Devices)
            if (code == device) return name + number.ToString(hex ? "X" : "D", CultureInfo.InvariantCulture);
        return device switch { 0xA8 => $"D{number}", 0xB4 => $"W{number:X}", 0xAF => $"R{number}", 0xB0 => $"ZR{number:X}", _ => $"장치 {device:X2}h {number}" };
    }

    public override string ToString() => NameOf(Device, Number);
}

/// <summary>MC 프로토콜 3E 바이너리 프레임.</summary>
/// <remarks>
/// 표준은 요청의 머리가 50 00, 응답의 머리가 D0 00이고 비트 둘을 한 바이트에 담을 때 앞의 비트를 위쪽 4비트에 둔다.
/// NexaLogic은 머리와 비트를 모두 반대로 쓴다. 둘 다 읽되 어느 쪽인지 알 수 있게 <see cref="IsSwapped"/>에 남긴다.
/// </remarks>
internal static class PlcFrame
{
    public const ushort Read = 0x0401, Write = 0x1401, Words = 0x0000, Bits = 0x0001;
    public const int MaximumBits = 7168, MaximumWords = 960;

    private const byte RequestHead = 0x50, AnswerHead = 0xD0;
    private const int LengthEnd = 9;

    public static bool IsSwapped(ReadOnlySpan<byte> frame) => frame[0] == 0x00;

    public static byte[] Request(ushort command, ushort subcommand, PlcAddress start, int count, ReadOnlySpan<byte> data, TimeSpan limit)
    {
        var frame = new byte[21 + data.Length];
        Span<byte> bytes = frame;
        // 네트워크 00, PC FF, 요구 상대 03FF, 국번 00은 접속한 PLC 자신을 뜻한다.
        ((ReadOnlySpan<byte>)[RequestHead, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00]).CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[7..], (ushort)(frame.Length - LengthEnd));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[9..], (ushort)Math.Clamp(limit.TotalMilliseconds / 250, 1, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[11..], command);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[13..], subcommand);
        bytes[15] = (byte)start.Number;
        bytes[16] = (byte)(start.Number >> 8);
        bytes[17] = (byte)(start.Number >> 16);
        bytes[18] = start.Device;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[19..], (ushort)count);
        data.CopyTo(bytes[21..]);
        return frame;
    }

    /// <summary>요청과 같은 바이트 순서로 답을 만든다.</summary>
    public static byte[] Answer(ReadOnlySpan<byte> request, ushort code, ReadOnlySpan<byte> data)
    {
        var frame = new byte[11 + data.Length];
        Span<byte> bytes = frame;
        (bytes[0], bytes[1]) = IsSwapped(request) ? ((byte)0x00, AnswerHead) : (AnswerHead, (byte)0x00);
        request[2..7].CopyTo(bytes[2..]);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[7..], (ushort)(2 + data.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[9..], code);
        data.CopyTo(bytes[11..]);
        return frame;
    }

    /// <summary>비트를 두 개씩 한 바이트에 담는다.</summary>
    public static byte[] Pack(IReadOnlyList<bool> bits, bool swapped)
    {
        var bytes = new byte[(bits.Count + 1) / 2];
        for (int index = 0; index < bits.Count; index++)
            if (bits[index]) bytes[index / 2] |= (byte)((index % 2 == 0) != swapped ? 0x10 : 0x01);
        return bytes;
    }

    public static bool[] Unpack(ReadOnlySpan<byte> bytes, int count, bool swapped)
    {
        var bits = new bool[count];
        for (int index = 0; index < count; index++)
            bits[index] = (bytes[index / 2] & ((index % 2 == 0) != swapped ? 0x10 : 0x01)) != 0;
        return bits;
    }

    /// <summary>머리 9바이트의 길이를 보고 프레임을 자른다.</summary>
    public sealed class Codec(bool answers) : ITcpFrameCodec
    {
        private readonly byte _head = answers ? AnswerHead : RequestHead;

        public int MaxFrameBytes => LengthEnd + ushort.MaxValue;

        public TcpFrameParseStatus TryDecode(ReadOnlySpan<byte> buffer, out int consumedBytes, out int payloadOffset, out int payloadLength)
        {
            (consumedBytes, payloadOffset, payloadLength) = (0, 0, 0);
            if (buffer.Length < 2) return TcpFrameParseStatus.NeedMoreData;
            if ((buffer[0], buffer[1]) != (_head, 0x00) && (buffer[0], buffer[1]) != (0x00, _head)) return TcpFrameParseStatus.Invalid;
            if (buffer.Length < LengthEnd) return TcpFrameParseStatus.NeedMoreData;

            int length = BinaryPrimitives.ReadUInt16LittleEndian(buffer[7..]);
            if (length < (answers ? 2 : 6)) return TcpFrameParseStatus.Invalid;
            if (buffer.Length < LengthEnd + length) return TcpFrameParseStatus.NeedMoreData;
            consumedBytes = payloadLength = LengthEnd + length;
            return TcpFrameParseStatus.Complete;
        }

        public byte[] Encode(ReadOnlySpan<byte> payload) => payload.ToArray();
    }
}
