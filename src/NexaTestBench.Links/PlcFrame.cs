using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Nexa.Components.Tcp;
using NexaLogic.Plc.Simulator;
using NexaOps.Common;

namespace NexaTestBench.Links
{
    /// <summary>비트 하나의 장치 종류와 번호.</summary>
    internal readonly struct PlcAddress : IEquatable<PlcAddress>
    {
        public PlcAddress(byte device, int number)
        {
            Device = device;
            Number = number;
        }

        public byte Device { get; }
        public int Number { get; }

        public static bool operator ==(PlcAddress left, PlcAddress right) => left.Equals(right);
        public static bool operator !=(PlcAddress left, PlcAddress right) => !left.Equals(right);
        public bool Equals(PlcAddress other) => Device == other.Device && Number == other.Number;
        public override bool Equals(object? obj) => obj is PlcAddress other && Equals(other);
        public override int GetHashCode() => (Device << 24) ^ Number;

        private static readonly (string Name, byte Code, bool Hex)[] Devices =
            new (string Name, byte Code, bool Hex)[] { ("SM", 0x91, false), Native(McDevice.M), Native(McDevice.L), Native(McDevice.X), Native(McDevice.Y), Native(McDevice.B) };
        private static (string Name, byte Code, bool Hex) Native(McDevice device) => (device.ToString(), (byte)device, McDeviceInfo.UsesHexNumberInAscii(device));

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
        public const ushort Read = Mc3EBinary.Read, Write = Mc3EBinary.Write, Words = Mc3EBinary.Words, Bits = Mc3EBinary.Bits;
        public const int MaximumBits = Mc3EBinary.MaximumBits, MaximumWords = Mc3EBinary.MaximumWords;

        public static bool IsSwapped(ReadOnlySpan<byte> frame) => Mc3EBinary.IsSwapped(frame);

        public static byte[] Request(ushort command, ushort subcommand, PlcAddress start, int count, ReadOnlySpan<byte> data, TimeSpan limit) =>
            Mc3EBinary.Request(command, subcommand, start.Device, start.Number, count, data,
                (ushort)Math.Clamp(limit.TotalMilliseconds / 250, 1, ushort.MaxValue));

        public static byte[] Answer(ReadOnlySpan<byte> request, ushort code, ReadOnlySpan<byte> data) =>
            Mc3EBinary.Answer(request, code, data);

        public static byte[] Pack(IReadOnlyList<bool> bits, bool swapped) => Mc3EBinary.PackBits(bits, swapped);

        public static bool[] Unpack(ReadOnlySpan<byte> bytes, int count, bool swapped) =>
            Mc3EBinary.UnpackBits(bytes, count, swapped);

        /// <summary>Adapter from the shared binary frame to TcpComponent framing.</summary>
        public sealed class Codec : ITcpFrameCodec
        {
            private readonly bool _answers;

            public Codec(bool answers)
            {
                _answers = answers;
            }


            public int MaxFrameBytes => Mc3EBinary.MaxFrameBytes;

            public TcpFrameParseStatus TryDecode(ReadOnlySpan<byte> buffer, out int consumedBytes, out int payloadOffset, out int payloadLength)
            {
                (consumedBytes, payloadOffset, payloadLength) = (0, 0, 0);
                if (buffer.Length < 2) return TcpFrameParseStatus.NeedMoreData;
                if (!Mc3EBinary.HasHeader(buffer, _answers, allowSwapped: true)) return TcpFrameParseStatus.Invalid;
                if (buffer.Length < Mc3EBinary.HeaderLength) return TcpFrameParseStatus.NeedMoreData;

                int length = Mc3EBinary.BodyLength(buffer);
                if (length < (_answers ? 2 : 6)) return TcpFrameParseStatus.Invalid;
                if (buffer.Length < Mc3EBinary.HeaderLength + length) return TcpFrameParseStatus.NeedMoreData;
                consumedBytes = payloadLength = Mc3EBinary.HeaderLength + length;
                return TcpFrameParseStatus.Complete;
            }

            public byte[] Encode(ReadOnlySpan<byte> payload) => payload.ToArray();
        }
    }
}
