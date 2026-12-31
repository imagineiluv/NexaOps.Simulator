using System;
using NexaEmulator.Tags;
using NexaLogic.Plc.Simulator;
using NexaOps.Common;
using Xunit;

namespace NexaEmulator.Tests
{
    public sealed class PlcBitFieldTests
    {
        [Theory]
        [InlineData("B1A0", McDevice.B, 0x1A0)]
        [InlineData("M100", McDevice.M, 100)]
        [InlineData("X0F", McDevice.X, 15)]
        public void Native_bit_device_array_keeps_radix_and_exact_point_order(string address, McDevice device, int start)
        {
            var field = PlcBitField.Parse(address, 3);
            Assert.False(field.IsWordBit);
            Assert.Equal(device, field.Device);
            Assert.Equal(start, field.Start);
            Assert.Equal(3, field.Points);
            Assert.Equal(new[] {false,true,true}, field.EncodeBits("011"));
            Assert.Equal("011", field.DecodeBits(new[] {false,true,true}));
        }

        [Fact]
        public void Cross_word_field_uses_first_point_first_and_masks_only_owned_bits()
        {
            var field = PlcBitField.Parse("W1000.F", 3);
            Assert.True(field.IsWordBit);
            Assert.Equal(0x1000, field.Start);
            Assert.Equal(15, field.BitOffset);
            Assert.Equal(2, field.WordCount);
            Assert.Equal(new ushort[]{0x8000,0x0003}, field.CreateMasks());
            Assert.Equal(new ushort[]{0x8000,0x0002}, field.EncodeWords("101"));
            Assert.Equal("101",field.DecodeWords(new ushort[]{0xffff,0xfffe}));
            Assert.Equal("000",field.DecodeWords(new ushort[]{0x7fff,0xfffc}));
        }

        [Fact]
        public void Single_word_field_preserves_existing_hex_bit_offset_semantics()
        {
            var field = PlcBitField.Parse("D100.A", 2);
            Assert.Equal("D100.A",field.Address);
            Assert.Equal(10, field.BitOffset);
            Assert.Equal(new ushort[]{0x0c00}, field.CreateMasks());
            Assert.Equal(new ushort[]{0x0400}, field.EncodeWords("10"));
            Assert.Equal("10",field.DecodeWords(new ushort[]{0xf7ff}));
        }

        [Fact]
        public void Full_physical_bit_ranges_detect_overlap_not_adjacent_bits()
        {
            var bit = PlcBitField.Parse("W1000.F",3);
            Assert.True(bit.Overlaps(PlcBitField.Parse("W1001.1",1)));
            Assert.False(bit.Overlaps(PlcBitField.Parse("W1001.2",1)));
            Assert.False(bit.Overlaps(PlcBitField.Parse("W1000.E",1)));
            Assert.False(bit.Overlaps(PlcBitField.Parse("D4096.F",3)));
            Assert.True(bit.Overlaps(PlcWordField.Parse("W1001",ItemRepresentation.I,1)));
            Assert.False(bit.Overlaps(PlcWordField.Parse("W1002",ItemRepresentation.I,1)));
            Assert.True(PlcBitField.Parse("B1A0",3).Overlaps(PlcBitField.Parse("B1A2",1)));
            Assert.False(PlcBitField.Parse("B1A0",3).Overlaps(PlcBitField.Parse("B1A3",1)));
        }

        [Theory]
        [InlineData("D100")]
        [InlineData("B1A0.1")]
        [InlineData("W1000.10")]
        [InlineData("W1000.G")]
        [InlineData("M-1")]
        [InlineData("B1000000")]
        [InlineData("D16777216.F")]
        [InlineData("W")]
        public void Invalid_or_ambiguous_address_is_rejected(string address) =>
            Assert.Throws<FormatException>(() => PlcBitField.Parse(address, 1));

        [Fact]
        public void Count_range_and_full_span_are_checked()
        {
            Assert.Throws<ArgumentOutOfRangeException>(()=>PlcBitField.Parse("B0",0));
            Assert.Throws<ArgumentOutOfRangeException>(()=>PlcBitField.Parse("B0",Mc3EBinary.MaximumBits+1));
            Assert.Throws<ArgumentOutOfRangeException>(()=>PlcBitField.Parse("BFFFFFF",2));
            Assert.Throws<ArgumentOutOfRangeException>(()=>PlcBitField.Parse("WFFFFFF.F",2));
            Assert.Equal(1,PlcBitField.Parse("WFFFFFF.F",1).WordCount);
            Assert.Equal(Mc3EBinary.MaximumWords,PlcBitField.Parse("W0.0",Mc3EBinary.MaximumWords*16).WordCount);
            Assert.Throws<ArgumentOutOfRangeException>(()=>PlcBitField.Parse("W0.F",Mc3EBinary.MaximumWords*16));
            Assert.Throws<ArgumentOutOfRangeException>(()=>PlcBitField.Parse("W0.0",int.MaxValue));
        }

        [Theory]
        [InlineData("")]
        [InlineData("0")]
        [InlineData("0111")]
        [InlineData("01x")]
        [InlineData(" 011")]
        [InlineData("011 ")]
        public void Invalid_bit_values_do_not_normalize_or_truncate(string value)
        {
            var field=PlcBitField.Parse("W1000.F",3);
            Assert.Throws<FormatException>(()=>field.EncodeBits(value));
            Assert.Throws<FormatException>(()=>field.EncodeWords(value));
        }

        [Fact]
        public void Exact_decode_width_and_device_unit_are_enforced()
        {
            var word=PlcBitField.Parse("W1000.F",3);
            Assert.Throws<FormatException>(()=>word.DecodeWords(new ushort[]{0}));
            Assert.Throws<FormatException>(()=>word.DecodeWords(new ushort[]{0,0,0}));
            Assert.Throws<FormatException>(()=>word.DecodeBits(new[]{false,true}));
            var bit=PlcBitField.Parse("B100",3);
            Assert.Throws<InvalidOperationException>(()=>bit.CreateMasks());
            Assert.Throws<InvalidOperationException>(()=>bit.EncodeWords("010"));
            Assert.Throws<InvalidOperationException>(()=>bit.DecodeWords(new ushort[]{0}));
        }
    }
}
