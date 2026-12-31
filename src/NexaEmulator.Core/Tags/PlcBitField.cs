using System;
using System.Collections.Generic;
using System.Globalization;
using NexaLogic.Plc.Simulator;
using NexaOps.Common;

namespace NexaEmulator.Tags
{
    /// <summary>
    /// Lossless native BIT span, either a bit device or a bit slice of word memory.
    /// The first character is the first physical bit; no numeric coercion is performed.
    /// </summary>
    public sealed class PlcBitField
    {
        private PlcBitField(McDevice device, int start, int bitOffset, int points, int wordCount)
        {
            Device = device;
            Start = start;
            BitOffset = bitOffset;
            Points = points;
            WordCount = wordCount;
        }

        public McDevice Device { get; }
        public int Start { get; }
        public int BitOffset { get; }
        public int Points { get; }
        public int WordCount { get; }
        public bool IsWordBit => BitOffset >= 0;
        public string Address => DeviceAddress.Format(Device, Start) +
            (IsWordBit ? "." + BitOffset.ToString("X", CultureInfo.InvariantCulture) : string.Empty);

        public static PlcBitField Parse(string address, int points)
        {
            if (address is null) throw new ArgumentNullException(nameof(address));
            int dot = address.LastIndexOf('.');
            int offset = -1;
            string nativeAddress = address;
            if (dot >= 0)
            {
                if (dot < 1 || dot != address.Length - 2 ||
                    !int.TryParse(address.Substring(dot + 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out offset) ||
                    offset > 15)
                    throw new FormatException("Expected one hexadecimal word-bit offset.");
                nativeAddress = address.Substring(0, dot);
            }

            if (!DeviceAddress.TryParse(nativeAddress, out var device, out int start) ||
                start > 0xffffff || McDeviceInfo.IsBitDevice(device) != (offset < 0))
                throw new FormatException("Expected a native bit address or a word address with a bit offset.");
            if (points < 1) throw new ArgumentOutOfRangeException(nameof(points));

            if (offset < 0)
            {
                if (points > Mc3EBinary.MaximumBits || (long)start + points - 1 > 0xffffff)
                    throw new ArgumentOutOfRangeException(nameof(points), "Invalid MC3E bit span.");
                return new PlcBitField(device, start, offset, points, 0);
            }
            long words = ((long)offset + points + 15) / 16;
            if (words > Mc3EBinary.MaximumWords || (long)start + words - 1 > 0xffffff)
                throw new ArgumentOutOfRangeException(nameof(points), "Invalid MC3E word-bit span.");
            return new PlcBitField(device, start, offset, points, (int)words);
        }

        public bool[] EncodeBits(string value)
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            if (value.Length != Points) throw new FormatException("Incorrect native bit count.");
            foreach (char bit in value)
                if (bit != '0' && bit != '1') throw new FormatException("Expected only 0 and 1.");
            return ItemCodec.ParseBits(value, Points);
        }

        public string DecodeBits(IReadOnlyList<bool> bits)
        {
            if (bits is null || bits.Count != Points) throw new FormatException("Incorrect native bit count.");
            return ItemCodec.DecodeBits(bits);
        }

        public ushort[] CreateMasks()
        {
            RequireWordDevice();
            var masks = new ushort[WordCount];
            for (int i = 0; i < Points; i++)
            {
                int bit = BitOffset + i;
                masks[bit / 16] |= (ushort)(1 << (bit % 16));
            }
            return masks;
        }

        public ushort[] EncodeWords(string value)
        {
            RequireWordDevice();
            bool[] bits = EncodeBits(value);
            var words = new ushort[WordCount];
            for (int i = 0; i < bits.Length; i++)
            {
                int bit = BitOffset + i;
                if (bits[i]) words[bit / 16] |= (ushort)(1 << (bit % 16));
            }
            return words;
        }

        public string DecodeWords(IReadOnlyList<ushort> words)
        {
            RequireWordDevice();
            if (words is null || words.Count != WordCount) throw new FormatException("Incorrect native word count.");
            var bits = new bool[Points];
            for (int i = 0; i < Points; i++)
            {
                int bit = BitOffset + i;
                bits[i] = (words[bit / 16] & (1 << (bit % 16))) != 0;
            }
            return DecodeBits(bits);
        }

        private long FirstPhysicalBit => IsWordBit ? (long)Start * 16 + BitOffset : Start;
        private long EndPhysicalBit => FirstPhysicalBit + Points;

        public bool Overlaps(PlcBitField other)
        {
            if (other is null) throw new ArgumentNullException(nameof(other));
            return Device == other.Device && FirstPhysicalBit < other.EndPhysicalBit &&
                other.FirstPhysicalBit < EndPhysicalBit;
        }

        public bool Overlaps(PlcWordField other)
        {
            if (other is null) throw new ArgumentNullException(nameof(other));
            return IsWordBit && Device == other.Device && FirstPhysicalBit < ((long)other.Start + other.WordCount) * 16 &&
                (long)other.Start * 16 < EndPhysicalBit;
        }

        private void RequireWordDevice()
        {
            if (!IsWordBit) throw new InvalidOperationException("Bit-device fields require native bit operations.");
        }
    }
}
