using System;
using System.Collections.Generic;
using NexaEmulator.Tags;

namespace NexaTestBench.Core
{
    /// <summary>Explicit native MAP field with optional read-only alias semantics.</summary>
    public sealed class PlcItemDefinition : IEquatable<PlcItemDefinition>
    {
        private readonly PlcWordField? _field;
        private readonly PlcBitField? _bits;
        private readonly ItemRepresentation _representation;
        public PlcItemDefinition(string address, string representation, int points, double multiplier = 1, bool readOnly = false)
        {
            Address = address; RepresentationName = representation; Points = points; Multiplier = multiplier; ReadOnly = readOnly;
            try
            {
                if (!Enum.TryParse(representation, false, out _representation) ||
                    !Enum.IsDefined(typeof(ItemRepresentation), _representation) || _representation.ToString() != representation)
                    throw new FormatException("Unknown native representation.");
                if (_representation == ItemRepresentation.BIT)
                {
                    if (multiplier != 1) throw new FormatException("BIT multiplier must be 1.");
                    _bits = PlcBitField.Parse(address, points);
                }
                else _field = PlcWordField.Parse(address, _representation, points, multiplier);
            }
            catch (Exception error) when (error is ArgumentException || error is FormatException) { ValidationError = error.Message; }
        }
        public string Address { get; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string CanonicalAddress => _bits?.Address ?? Field.Address;
        public string RepresentationName { get; }
        public ItemRepresentation Representation => _representation;
        public int Points { get; }
        public double Multiplier { get; }
        public bool ReadOnly { get; }
        public string? ValidationError { get; }
        public int? BitOffset => IsWordBit ? _bits!.BitOffset : (int?)null;
        public bool IsWordBit => _bits?.IsWordBit == true;
        public bool IsBitDevice => _bits is not null && !_bits.IsWordBit;
        private PlcWordField Field => _field ?? throw new InvalidOperationException(ValidationError ?? "Invalid PLC word item.");
        public byte DeviceCode => _bits is null ? (byte)Field.Device : (byte)_bits.Device;
        public int Start => _bits?.Start ?? Field.Start;
        public int WordCount => _bits?.WordCount ?? Field.WordCount;
        public int AddressCount => IsBitDevice ? Points : WordCount;
        public long PhysicalStart => IsBitDevice ? Start : (long)Start * 16 + (BitOffset ?? 0);
        public long PhysicalEnd => PhysicalStart + (IsWordBit || IsBitDevice ? Points : WordCount * 16);
        public bool Overlaps(PlcItemDefinition other) =>
            DeviceCode == other.DeviceCode && PhysicalStart < other.PhysicalEnd && other.PhysicalStart < PhysicalEnd;
        public bool OverlapsSpan(byte device, int start, int count) =>
            DeviceCode == device && Start < (long)start + count && start < (long)Start + AddressCount;
        public ushort[] Encode(string value) => _bits is null ? Field.Encode(value) : _bits.EncodeWords(value);
        public string Decode(IReadOnlyList<ushort> words) => _bits is null ? Field.Decode(words) : _bits.DecodeWords(words);
        public bool[] EncodeBits(string value) => (_bits ?? throw new InvalidOperationException("Not a BIT field.")).EncodeBits(value);
        public string DecodeBits(IReadOnlyList<bool> bits) => (_bits ?? throw new InvalidOperationException("Not a BIT field.")).DecodeBits(bits);
        // Compatibility for original scalar fields; arrays require the whole mask vector.
        public ushort Mask => IsBitDevice || IsWordBit && WordCount != 1 ? throw new InvalidOperationException("Use native bit operations or per-word masks for arrays.") : IsWordBit ? CreateMasks()[0] : ushort.MaxValue;
        public ushort[] CreateMasks()
        {
            if (_bits is not null) return _bits.CreateMasks();
            var masks = new ushort[Field.WordCount];
            for (int i = 0; i < masks.Length; i++) masks[i] = ushort.MaxValue;
            return masks;
        }
        public string CanonicalValue(string value) => IsBitDevice ? DecodeBits(EncodeBits(value)) : Decode(Encode(value));
        public bool Equals(PlcItemDefinition? other) =>
            other is not null && Address == other.Address && RepresentationName == other.RepresentationName &&
            Points == other.Points && Multiplier.Equals(other.Multiplier) && ReadOnly == other.ReadOnly;
        public override bool Equals(object? obj) => Equals(obj as PlcItemDefinition);
        public override int GetHashCode() => Address.GetHashCode() ^ RepresentationName.GetHashCode() ^ Points ^ Multiplier.GetHashCode() ^ ReadOnly.GetHashCode();
    }
}
