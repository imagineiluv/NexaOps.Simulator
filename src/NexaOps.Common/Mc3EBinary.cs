using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace NexaOps.Common
{
    /// <summary>
    /// One binary MC 3E wire codec shared by the legacy Emulator client (net48)
    /// and modern TestBench (net10). Transport, timeout and compatibility policy
    /// remain with each caller. This source deliberately uses only C# 9.
    /// </summary>
    public static class Mc3EBinary
    {
        public const int HeaderLength = 9;
        public const ushort Read = 0x0401, Write = 0x1401, Words = 0, Bits = 1;
        public const int MaximumBits = 7168, MaximumWords = 960;
        public const int MaxFrameBytes = HeaderLength + ushort.MaxValue;

        public static bool IsSwapped(ReadOnlySpan<byte> frame) => frame[0] == 0;

        public static bool HasHeader(ReadOnlySpan<byte> frame, bool answers, bool allowSwapped)
        {
            if (frame.Length < 2) return false;
            byte head = answers ? (byte)0xD0 : (byte)0x50;
            return (frame[0] == head && frame[1] == 0) ||
                   (allowSwapped && frame[0] == 0 && frame[1] == head);
        }

        public static ushort BodyLength(ReadOnlySpan<byte> frame) =>
            BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(7));

        public static ushort EndCode(ReadOnlySpan<byte> frame) =>
            BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(9));

        public static byte[] Request(ushort command, ushort subcommand, byte device, int start,
            int count, ReadOnlySpan<byte> data, ushort monitorTicks)
        {
            var frame = new byte[21 + data.Length];
            Span<byte> bytes = frame;
            bytes[0] = 0x50;
            bytes[2] = 0x00; bytes[3] = 0xFF; bytes[4] = 0xFF; bytes[5] = 0x03; bytes[6] = 0x00;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(7), (ushort)(frame.Length - HeaderLength));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(9), monitorTicks);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(11), command);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(13), subcommand);
            bytes[15] = (byte)start; bytes[16] = (byte)(start >> 8); bytes[17] = (byte)(start >> 16); bytes[18] = device;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(19), (ushort)count);
            data.CopyTo(bytes.Slice(21));
            return frame;
        }

        public static byte[] Answer(ReadOnlySpan<byte> request, ushort code, ReadOnlySpan<byte> data)
        {
            var frame = new byte[11 + data.Length];
            Span<byte> bytes = frame;
            if (IsSwapped(request)) bytes[1] = 0xD0; else bytes[0] = 0xD0;
            request.Slice(2, 5).CopyTo(bytes.Slice(2));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(7), (ushort)(2 + data.Length));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(9), code);
            data.CopyTo(bytes.Slice(11));
            return frame;
        }

        public static byte[] PackBits(IReadOnlyList<bool> bits, bool swapped = false)
        {
            var bytes = new byte[(bits.Count + 1) / 2];
            for (int index = 0; index < bits.Count; index++)
                if (bits[index]) bytes[index / 2] |= (byte)((index % 2 == 0) != swapped ? 0x10 : 0x01);
            return bytes;
        }

        public static bool[] UnpackBits(ReadOnlySpan<byte> bytes, int count, bool swapped = false)
        {
            var bits = new bool[count];
            for (int index = 0; index < count; index++)
                bits[index] = (bytes[index / 2] & ((index % 2 == 0) != swapped ? 0x10 : 0x01)) != 0;
            return bits;
        }

        public static byte[] PackWords(IReadOnlyList<ushort> words)
        {
            var bytes = new byte[words.Count * 2];
            for (int i = 0; i < words.Count; i++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), words[i]);
            return bytes;
        }

        public static ushort[] UnpackWords(ReadOnlySpan<byte> bytes)
        {
            var words = new ushort[bytes.Length / 2];
            for (int i = 0; i < words.Length; i++) words[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(i * 2));
            return words;
        }
    }
}
