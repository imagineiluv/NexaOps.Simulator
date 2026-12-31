using System;
using System.Linq;
using NexaEmulator.Tags;
using NexaLogic.Plc.Simulator;
using NexaOps.Common;
using Xunit;

namespace NexaEmulator.Tests
{
    public sealed class PlcWordFieldTests
    {
        [Theory]
        [InlineData("D1000", McDevice.D, 1000)]
        [InlineData("W1000", McDevice.W, 0x1000)]
        [InlineData("ZR100", McDevice.ZR, 100)]
        public void Native_word_device_radix_is_preserved(string address, McDevice expected, int start)
        {
            var field = PlcWordField.Parse(address, ItemRepresentation.I, 1);
            Assert.Equal(expected, field.Device);
            Assert.Equal(start, field.Start);
            Assert.Equal(address, field.Address);
        }

        [Theory]
        [InlineData("B1A0")]
        [InlineData("M100")]
        [InlineData("W1000.0")]
        [InlineData("W1000.A")]
        [InlineData("D-1")]
        [InlineData("Q1000")]
        [InlineData("D16777216")]
        [InlineData("D")]
        public void Unsupported_or_out_of_range_address_is_rejected(string address) =>
            Assert.ThrowsAny<Exception>(() => PlcWordField.Parse(address, ItemRepresentation.I, 1));

        [Fact]
        public void Width_and_full_range_are_checked_before_conversion()
        {
            Assert.Equal(0xffffff, PlcWordField.Parse("D16777215", ItemRepresentation.I, 1).Start);
            Assert.ThrowsAny<Exception>(() => PlcWordField.Parse("D16777215", ItemRepresentation.I, 2));
            Assert.ThrowsAny<Exception>(() => PlcWordField.Parse("D1000", ItemRepresentation.I, 0));
            Assert.ThrowsAny<Exception>(() => PlcWordField.Parse("D1000", ItemRepresentation.I, 3));
            Assert.ThrowsAny<Exception>(() => PlcWordField.Parse("D1000", ItemRepresentation.A, Mc3EBinary.MaximumWords + 1));
            Assert.ThrowsAny<Exception>(() => PlcWordField.Parse("D1000", ItemRepresentation.BIT, 1));
            Assert.ThrowsAny<Exception>(() => PlcWordField.Parse("D1000", ItemRepresentation.A, 1, 0.1));
            foreach(double invalid in new[]{0d,-1d,double.NaN,double.PositiveInfinity})
                Assert.ThrowsAny<Exception>(() => PlcWordField.Parse("D1000", ItemRepresentation.I, 1, invalid));
        }

        [Theory]
        [InlineData(ItemRepresentation.I,1,"0",new ushort[]{0})]
        [InlineData(ItemRepresentation.I,1,"65535",new ushort[]{0xffff})]
        [InlineData(ItemRepresentation.SI,1,"-32768",new ushort[]{0x8000})]
        [InlineData(ItemRepresentation.SI,1,"32767",new ushort[]{0x7fff})]
        [InlineData(ItemRepresentation.I,2,"287454020",new ushort[]{0x3344,0x1122})]
        [InlineData(ItemRepresentation.I,2,"4294967295",new ushort[]{0xffff,0xffff})]
        [InlineData(ItemRepresentation.SI,2,"-2147483648",new ushort[]{0,0x8000})]
        [InlineData(ItemRepresentation.SI,2,"2147483647",new ushort[]{0xffff,0x7fff})]
        public void Numeric_boundaries_and_native_low_word_first(ItemRepresentation representation,int count,string value,ushort[] expected)
        {
            var field=PlcWordField.Parse("D1000",representation,count);
            Assert.Equal(expected,field.Encode(value));
            Assert.Equal(value,field.Decode(expected));
            Assert.Equal(ItemCodec.Encode(representation,value,count),field.Encode(value));
        }

        [Theory]
        [InlineData(ItemRepresentation.I,1,"-1")]
        [InlineData(ItemRepresentation.I,1,"65536")]
        [InlineData(ItemRepresentation.SI,1,"-32769")]
        [InlineData(ItemRepresentation.SI,1,"32768")]
        [InlineData(ItemRepresentation.I,2,"4294967296")]
        [InlineData(ItemRepresentation.SI,2,"2147483648")]
        [InlineData(ItemRepresentation.SI,2,"-2147483649")]
        [InlineData(ItemRepresentation.I,1,"1.5")]
        [InlineData(ItemRepresentation.I,1,"NaN")]
        [InlineData(ItemRepresentation.I,1,"1,000")]
        public void Numeric_overflow_or_loss_is_rejected(ItemRepresentation representation,int count,string value)
        {
            var field=PlcWordField.Parse("D1000",representation,count);
            Assert.ThrowsAny<Exception>(()=>field.Encode(value));
        }

        [Fact]
        public void Numeric_scale_requires_exact_native_roundtrip()
        {
            var unsigned=PlcWordField.Parse("D1000",ItemRepresentation.I,1,0.1);
            Assert.Equal(new ushort[]{123},unsigned.Encode("12.3"));
            Assert.Equal("12.3",unsigned.Decode(new ushort[]{123}));
            Assert.ThrowsAny<Exception>(()=>unsigned.Encode("12.34"));
            var signed=PlcWordField.Parse("W1000",ItemRepresentation.SI,1,0.1);
            Assert.Equal(new ushort[]{0xfffb},signed.Encode("-0.5"));
            Assert.Equal("-0.5",signed.Decode(new ushort[]{0xfffb}));
        }

        [Fact]
        public void Native_lot_id_ascii_low_byte_first_and_fixed_width()
        {
            var field=PlcWordField.Parse("D1023",ItemRepresentation.A,10);
            var expected=new ushort[]{0x4f4c,0x2d54,0x3030,0x0031,0,0,0,0,0,0};
            Assert.Equal(expected,field.Encode("LOT-001"));
            Assert.Equal("LOT-001",field.Decode(expected));
            Assert.Equal(ItemCodec.Encode(ItemRepresentation.A,"LOT-001",10),field.Encode("LOT-001"));
            Assert.Equal(Enumerable.Repeat((ushort)0,10),field.Encode(""));
            Assert.Equal("",field.Decode(new ushort[10]));
            Assert.Equal("A B",field.Decode(field.Encode("A B")));
            Assert.Equal(new string('A',20),field.Decode(field.Encode(new string('A',20))));
            Assert.ThrowsAny<Exception>(()=>field.Encode(new string('A',21)));
        }

        [Theory]
        [InlineData("한글")]
        [InlineData("ABC\0DEF")]
        [InlineData("ABC\nDEF")]
        [InlineData("ABC ")]
        public void Ascii_noncanonical_input_is_rejected(string text) =>
            Assert.ThrowsAny<Exception>(()=>PlcWordField.Parse("D1023",ItemRepresentation.A,10).Encode(text));

        [Fact]
        public void Decode_never_accepts_short_long_or_corrupt_words()
        {
            var numeric=PlcWordField.Parse("D1000",ItemRepresentation.I,2);
            Assert.ThrowsAny<Exception>(()=>numeric.Decode(new ushort[]{1}));
            Assert.ThrowsAny<Exception>(()=>numeric.Decode(new ushort[]{1,2,3}));
            var ascii=PlcWordField.Parse("D1023",ItemRepresentation.A,2);
            Assert.ThrowsAny<Exception>(()=>ascii.Decode(new ushort[]{0x0041,0x0042})); // embedded NUL before B
            Assert.ThrowsAny<Exception>(()=>ascii.Decode(new ushort[]{0xff41,0})); // non ASCII
            Assert.ThrowsAny<Exception>(()=>ascii.Decode(new ushort[]{0x0a41,0})); // control
            Assert.Equal("AB",ascii.Decode(new ushort[]{0x4241,0x2020})); // native trailing padding
        }

        [Fact]
        public void Existing_map_examples_reuse_native_location_representation_and_width()
        {
            var eq=PlcMapReader.Load(TestSupport.Sample("EQ01_PLC_MAP.xml"));
            var request=eq.Blocks.Single(b=>b.Name=="LOT_START_REQ");
            var lot=request.FindItem("LOT_ID")!;
            var field=PlcWordField.Parse(request.ItemAddress(lot),lot.Representation,lot.Points,lot.Multiplier);
            Assert.Equal("D2001",field.Address);Assert.Equal(10,field.WordCount);
            var status=eq.Blocks.Single(b=>b.Name=="EQ_STATUS");
            var mode=status.FindItem("MODE")!;
            Assert.Equal(0x1001,PlcWordField.Parse(status.ItemAddress(mode),mode.Representation,mode.Points,mode.Multiplier).Start);
            var run=status.FindItem("RUN")!;
            Assert.ThrowsAny<Exception>(()=>PlcWordField.Parse(status.ItemAddress(run),run.Representation,run.Points,run.Multiplier));
            var process=eq.Blocks.Single(b=>b.Name=="PROCESS_DATA");
            Assert.Equal(100,PlcWordField.Parse(process.Address,ItemRepresentation.I,1).Start);
            var main=PlcMapReader.Load(TestSupport.Sample("scenario/MAIN_MAP.xml"));
            var native=main.Blocks.SelectMany(b=>b.Items.Select(i=>(Block:b,Item:i))).Single(x=>x.Block.ItemAddress(x.Item)=="D1023");
            var mainLot=PlcWordField.Parse(native.Block.ItemAddress(native.Item),native.Item.Representation,native.Item.Points,native.Item.Multiplier);
            Assert.Equal(ItemRepresentation.A,mainLot.Representation);Assert.Equal(10,mainLot.WordCount);
        }
    }
}