using System;
using System.Collections.Generic;
using System.Globalization;
using NexaEmulator.Tags;

namespace NexaTestBench.Core
{
    /// <summary>
    /// An explicit native MAP field, separate from effectively boolean signal declarations.
    /// The raw declaration is retained for repair; only validated definitions reach a runnable profile.
    /// </summary>
    public sealed class PlcItemDefinition : IEquatable<PlcItemDefinition>
    {
        private readonly PlcWordField? _field;
        private readonly ItemRepresentation _representation;

        public PlcItemDefinition(string address, string representation, int points, double multiplier = 1)
        {
            Address = address;
            RepresentationName = representation;
            Points = points;
            Multiplier = multiplier;
            try
            {
                if (!Enum.TryParse(representation, false, out _representation) ||
                    !Enum.IsDefined(typeof(ItemRepresentation), _representation) ||
                    _representation.ToString() != representation)
                    throw new FormatException("Unknown native representation.");
                string wordAddress = address;
                if (_representation == ItemRepresentation.BIT)
                {
                    int dot = address.LastIndexOf('.');
                    if (points != 1 || multiplier != 1 || dot < 1 || dot != address.Length - 2 ||
                        !int.TryParse(address.Substring(dot + 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int offset) || offset > 15)
                        throw new FormatException("A typed word-bit item requires a single bit at a word address (e.g. W1000.A).");
                    BitOffset = offset;
                    wordAddress = address.Substring(0, dot);
                }
                _field = PlcWordField.Parse(wordAddress, IsWordBit ? ItemRepresentation.I : _representation, points, multiplier);
            }
            catch (Exception error) when (error is ArgumentException || error is FormatException)
            {
                ValidationError = error.Message;
            }
        }

        public string Address { get; }
        public string RepresentationName { get; }
        public ItemRepresentation Representation => _representation;
        public int Points { get; }
        public double Multiplier { get; }
        public string? ValidationError { get; }
        public int? BitOffset { get; }
        public bool IsWordBit => BitOffset.HasValue;
        private PlcWordField Field => _field ?? throw new InvalidOperationException(ValidationError ?? "Invalid PLC item.");
        public byte DeviceCode => (byte)Field.Device;
        public int Start => Field.Start;
        public int WordCount => Field.WordCount;

        /// <summary>For word-bit items returns the desired word, to be applied with Mask, never a whole-word write.</summary>
        public ushort[] Encode(string value)
        {
            if (!IsWordBit) return Field.Encode(value);
            _ = Field;
            if (value != "0" && value != "1") throw new FormatException("Typed word-bit value must be 0 or 1.");
            return new[] { value == "1" ? Mask : (ushort)0 };
        }

        public ushort Mask => BitOffset is int bit ? (ushort)(1 << bit) : ushort.MaxValue;

        public string Decode(IReadOnlyList<ushort> words)
        {
            if (!IsWordBit) return Field.Decode(words);
            _ = Field;
            if (words.Count != 1) throw new FormatException("Incorrect word-bit word count.");
            return (words[0] & Mask) == 0 ? "0" : "1";
        }

        public string CanonicalValue(string value) => Decode(Encode(value));

        public bool Equals(PlcItemDefinition? other) =>
            other is not null && Address == other.Address && RepresentationName == other.RepresentationName &&
            Points == other.Points && Multiplier.Equals(other.Multiplier);
        public override bool Equals(object? obj) => Equals(obj as PlcItemDefinition);
        public override int GetHashCode() => Address.GetHashCode() ^ RepresentationName.GetHashCode() ^ Points ^ Multiplier.GetHashCode();
    }
}
