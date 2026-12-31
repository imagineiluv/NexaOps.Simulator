using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NexaLogic.Plc.Simulator;
using NexaOps.Common;

namespace NexaEmulator.Tags
{
    /// <summary>Strict, loss-checked native word field for test expectations and writes.</summary>
    public sealed class PlcWordField
    {
        private PlcWordField(McDevice device, int start, ItemRepresentation representation, int wordCount, double multiplier)
        {
            Device = device; Start = start; Representation = representation;
            WordCount = wordCount; Multiplier = multiplier;
        }
        public McDevice Device { get; }
        public int Start { get; }
        public ItemRepresentation Representation { get; }
        public int WordCount { get; }
        public double Multiplier { get; }
        public string Address => DeviceAddress.Format(Device, Start);

        public static PlcWordField Parse(string address, ItemRepresentation representation, int wordCount, double multiplier = 1)
        {
            if (!DeviceAddress.TryParse(address, out var device, out var start) || McDeviceInfo.IsBitDevice(device))
                throw new FormatException("Expected a native word-device address.");
            if (wordCount < 1 || wordCount > Mc3EBinary.MaximumWords || start > 0xffffff - (wordCount - 1))
                throw new ArgumentOutOfRangeException(nameof(wordCount), "Invalid MC3E word span.");
            if (!Enum.IsDefined(typeof(ItemRepresentation), representation) || representation == ItemRepresentation.BIT)
                throw new ArgumentException("Expected a native word representation.", nameof(representation));
            if (representation is ItemRepresentation.I or ItemRepresentation.SI or ItemRepresentation.DBL or ItemRepresentation.SDBL && wordCount > 2 ||
                representation == ItemRepresentation.EXP && wordCount != 2)
                throw new ArgumentException("Unsupported native representation width.", nameof(wordCount));
            if (double.IsNaN(multiplier) || double.IsInfinity(multiplier) || multiplier <= 0 ||
                multiplier != 1 && representation != ItemRepresentation.I && representation != ItemRepresentation.SI)
                throw new ArgumentOutOfRangeException(nameof(multiplier));
            return new PlcWordField(device, start, representation, wordCount, multiplier);
        }

        public ushort[] Encode(string value)
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            if (Representation == ItemRepresentation.A &&
                (value.EndsWith(" ", StringComparison.Ordinal) || value.Any(c => c < 0x20 || c > 0x7e)))
                throw new FormatException("ASCII values must be printable and have no ambiguous trailing padding.");
            ushort[] words = ItemCodec.Encode(Representation, value, WordCount, Multiplier);
            string decoded = Decode(words);
            if (Representation is ItemRepresentation.I or ItemRepresentation.SI)
            {
                if (!decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal requested) ||
                    !decimal.TryParse(decoded, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal actual) ||
                    requested != actual)
                    throw new FormatException("Numeric value cannot be represented exactly by this field.");
            }
            else if (Representation == ItemRepresentation.A && !string.Equals(value, decoded, StringComparison.Ordinal))
                throw new FormatException("ASCII value cannot be represented exactly by this field.");
            else if (Representation is ItemRepresentation.DBL or ItemRepresentation.SDBL or ItemRepresentation.EXP &&
                     !string.Equals(value, decoded, StringComparison.Ordinal))
                throw new FormatException("Use the canonical native value: " + decoded);
            return words;
        }

        public string Decode(IReadOnlyList<ushort> words)
        {
            if (words is null || words.Count != WordCount) throw new FormatException("Incorrect native word count.");
            if (Representation == ItemRepresentation.A)
            {
                bool padding = false;
                foreach (ushort word in words)
                {
                    CheckByte((byte)word, ref padding);
                    CheckByte((byte)(word >> 8), ref padding);
                }
            }
            return ItemCodec.Decode(Representation, words, Multiplier);
        }
        private static void CheckByte(byte value, ref bool padding)
        {
            if (value == 0) { padding = true; return; }
            if (value < 0x20 || value > 0x7e || padding && value != 0x20)
                throw new FormatException("Invalid native ASCII data.");
        }
    }
}
