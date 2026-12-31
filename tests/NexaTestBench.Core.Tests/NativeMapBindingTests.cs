using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class NativeMapBindingTests
    {
        private static string Map(string address="18608",string representation="A",string points="10")=>
            $@"<PLCDriver><BlockMap><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""{address}"" Points=""{points}""><Item Name=""LOT"" Offset=""0"" Points=""{points}"" Representation=""{representation}""/></Block></BlockMap></PLCDriver>";
        private static NativeMapBindingSource Source(string link="PLC-A",string device="Device-A",string identity="maps/a.xml",string? xml=null)=>
            new(link,device,identity,Encoding.UTF8.GetBytes(xml??Map()));
        private static NativeMapBindingReference Ref(string alias="A.LOT",string link="PLC-A",string device="Device-A",string block="Data",string item="LOT",NativeMapBindingKind kind=NativeMapBindingKind.Typed)=>
            new(alias,link,device,block,item,kind);

        [Fact]
        public void New_native_bit_array_codec_and_explicit_readonly_aliases_are_preserved()
        {
            const string xml="<PLCDriver><BlockMap><Block Name='Data' DeviceCode='B' HeadDevice='1A0' Points='8'><Item Name='LOT' Offset='0' Points='4' Representation='BIT'/><Item Name='VIEW' Offset='0' Points='4' Representation='BIT'/></Block></BlockMap></PLCDriver>";
            var refs=new[]{Ref(),Ref("B.View",item:"VIEW") with{ReadOnly=true}};
            var snapshot=NativeMapBindingResolver.Capture(refs,new[]{Source(xml:xml)});
            var field=snapshot.Fields.Single(f=>f.Alias=="A.LOT");
            Assert.True(field.TypedDefinition!.IsBitDevice);
            Assert.Equal("1010",field.TypedDefinition!.CanonicalValue("1010"));
            Assert.True(snapshot.Fields.Single(f=>f.Alias=="B.View").TypedDefinition!.ReadOnly);
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref(),Ref("B.View",item:"VIEW")},new[]{Source(xml:xml)}));
        }
        [Fact]
        public void Deep_untrusted_map_is_rejected_before_native_tree_walk()
        {
            string xml="<PLCDriver>"+string.Concat(Enumerable.Repeat("<nested>",80))+string.Concat(Enumerable.Repeat("</nested>",80))+"</PLCDriver>";
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref()},new[]{Source(xml:xml)}));
        }
        [Fact]
        public void Snapshot_serialization_contains_relative_identity_hash_and_fields_but_not_raw_xml()
        {
            const string marker="PRIVATE_MACHINE_COMMENT_NEVER_EXPORT";
            byte[] bytes=Encoding.UTF8.GetBytes(Map()+"<!-- "+marker+" -->");
            var source=new NativeMapBindingSource("PLC-A","Device-A","maps/a.xml",bytes);
            var snapshot=NativeMapBindingResolver.Capture(new[]{Ref()},new[]{source});
            Assert.Equal(Bcl.ToHexString(Bcl.Sha256(bytes)).ToLowerInvariant(),snapshot.Fields[0].MapSha256);
            string json=System.Text.Json.JsonSerializer.Serialize(snapshot);
            Assert.Contains("maps/a.xml",json);Assert.Contains("D18608",json);
            Assert.DoesNotContain(marker,json);Assert.DoesNotContain("PLCDriver",json);
        }
        [Fact]
        public void Captures_canonical_native_values_without_manual_address_and_preserves_scope()
        {
            var snapshot=NativeMapBindingResolver.Capture(new[]{Ref()},new[]{Source()});
            var field=Assert.Single(snapshot.Fields);
            Assert.Equal("D18608",field.Address);
            Assert.Equal("A",field.Representation);Assert.Equal(10,field.Points);
            Assert.Equal(0,field.Offset);Assert.Null(field.BitOffset);
            Assert.Equal("PLC-A",field.LinkId);Assert.Equal("Device-A",field.DeviceId);
            Assert.Equal("maps/a.xml",field.MapIdentity);Assert.Equal(64,field.MapSha256.Length);
            var typed=Assert.IsType<PlcItemDefinition>(field.TypedDefinition);Assert.Equal(18608,typed.Start);Assert.Equal(10,typed.WordCount);
            Assert.Equal(64,snapshot.EffectiveBindingRevision.Length);
            Assert.Single(snapshot.ForLink("PLC-A"));Assert.Empty(snapshot.ForLink("PLC-B"));
            Assert.True(field.MatchesLegacyTyped(new PlcItemDefinition("D018608","A",10)));
            Assert.False(field.MatchesLegacyTyped(new PlcItemDefinition("D18608","A",9)));
        }

        [Fact]
        public void Same_block_item_on_distinct_device_links_remains_distinct_and_order_independent()
        {
            var a=Ref();var b=Ref("B.LOT","PLC-B","Device-B");
            var sa=Source();var sb=Source("PLC-B","Device-B","maps/b.xml",Map("24400"));
            var first=NativeMapBindingResolver.Capture(new[]{a,b},new[]{sa,sb});
            var second=NativeMapBindingResolver.Capture(new[]{b,a},new[]{sb,sa});
            Assert.Equal(first.EffectiveBindingRevision,second.EffectiveBindingRevision);
            Assert.Equal("D18608",Assert.Single(first.ForLink("PLC-A")).Address);
            Assert.Equal("D24400",Assert.Single(first.ForLink("PLC-B")).Address);
        }

        [Fact]
        public void Same_profile_references_changed_map_bytes_require_new_preview_even_when_values_equal()
        {
            var references=new[]{Ref()};
            var old=NativeMapBindingResolver.Capture(references,new[]{Source()});
            var comment=NativeMapBindingResolver.Capture(references,new[]{Source(xml:Map()+"<!-- revision -->")});
            var changed=NativeMapBindingResolver.Capture(references,new[]{Source(xml:Map("18609"))});
            Assert.Equal(old.Fields[0].Address,comment.Fields[0].Address);
            Assert.NotEqual(old.EffectiveBindingRevision,comment.EffectiveBindingRevision);
            Assert.NotEqual(old.EffectiveBindingRevision,changed.EffectiveBindingRevision);
            Assert.False(old.MatchesRevision(comment.EffectiveBindingRevision));
            Assert.Equal("D18608",old.Fields[0].Address); // historical immutable capture
            Assert.True(old.MatchesRevision(old.EffectiveBindingRevision));
            Assert.True(old.IsCurrent(new[]{Source()}));
            Assert.False(old.IsCurrent(new[]{Source(xml:Map()+"<!-- revision -->")}));
            Assert.False(old.IsCurrent(new[]{Source(xml:Map("18609"))}));
            Assert.False(old.IsCurrent(new[]{Source(xml:Map(representation:"H"))}));
            Assert.False(old.IsCurrent(new[]{Source(identity:"maps/replacement.xml")}));
            Assert.False(old.IsCurrent(new[]{Source(device:"Device-B")}));
            Assert.False(old.IsCurrent(Array.Empty<NativeMapBindingSource>()));
            Assert.False(old.IsCurrent(new[]{Source(),Source()}));
            var typed=NativeMapBindingResolver.Capture(references,new[]{Source(xml:Map(representation:"H"))});
            Assert.Equal("H",typed.Fields[0].Representation);
            Assert.NotEqual(old.EffectiveBindingRevision,typed.EffectiveBindingRevision);
        }

        [Fact]
        public void Source_bytes_are_defensively_copied_and_identity_is_not_absolute_or_traversal()
        {
            byte[] bytes=Encoding.UTF8.GetBytes(Map());
            var source=new NativeMapBindingSource("PLC-A","Device-A","maps/a.xml",bytes);
            Array.Clear(bytes,0,bytes.Length);
            Assert.Equal("D18608",Assert.Single(NativeMapBindingResolver.Capture(new[]{Ref()},new[]{source}).Fields).Address);
            foreach(string identity in new[]{@"C:\private\customer.xml",@"\\server\share\a.xml","../a.xml","maps/../a.xml","/a.xml","maps//a.xml","maps/./a.xml"})
                Assert.Throws<ArgumentException>(()=>Source(identity:identity));
        }

        [Fact]
        public void Rejects_missing_wrong_device_duplicate_source_duplicate_alias_and_case_mismatch()
        {
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref()},Array.Empty<NativeMapBindingSource>()));
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref(device:"Device-B")},new[]{Source()}));
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref()},new[]{Source(),Source(identity:"maps/b.xml")}));
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref(),Ref("a.lot")},new[]{Source()}));
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref(block:"data")},new[]{Source()}));
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref(kind:NativeMapBindingKind.Signal)},new[]{Source()}));
        }

        [Theory]
        [InlineData("<!DOCTYPE PLCDriver [<!ENTITY x SYSTEM 'file:///private/customer.txt'>]><PLCDriver>&x;</PLCDriver>")]
        [InlineData("<PLCDriver><BlockMap><Block Name='Data' DeviceCode='D' HeadDevice='18608' Points='1'><Item Name='LOT' Offset='0' Points='1' Representation='I'/><Item Name='lot' Offset='0' Points='1' Representation='I'/></Block></BlockMap></PLCDriver>")]
        [InlineData("<PLCDriver><BlockMap><Block DeviceCode='D' HeadDevice='200' Points='1'><Name>Data</Name><Item Name='LOT' Offset='0' Points='1' Representation='I'/></Block><Block Name='Data' DeviceCode='D' HeadDevice='18608' Points='1'><Item Name='LOT' Offset='0' Points='1' Representation='I'/></Block></BlockMap></PLCDriver>")]
        [InlineData("<PLCDriver><BlockMap><Block Name='Data' DeviceCode='D' HeadDevice='18608' Points='2'><Item Key='LOT' Offset='0' Points='1' Representation='I'/><Item Name='LOT' Offset='1' Points='1' Representation='I'/></Block></BlockMap></PLCDriver>")]
        [InlineData("<PLCDriver><BlockMap><Block Name='Data' DeviceCode='D' HeadDevice='18608' Points='1'><Item Name='LOT' Offset='1' Points='1' Representation='I'/></Block></BlockMap></PLCDriver>")]
        [InlineData("<PLCDriver><BlockMap><Block Name='Data' DeviceCode='D' HeadDevice='18608' Points='1'><Item Name='LOT' Offset='0' Points='1' Representation='UNKNOWN'/></Block></BlockMap></PLCDriver>")]
        [InlineData("<PLCDriver><BlockMap><Block Name='Data' DeviceCode='D' HeadDevice='18608' Points='1'><Item Name='LOT' Offset='0' Points='1' Representation='I' Multiplier='bad'/></Block></BlockMap></PLCDriver>")]
        [InlineData("<PLCDriver><BlockMap><Block Name='Data' DeviceCode='D' HeadDevice='18608' Points='1'><Item Name='LOT' Offset='0' Points='1'/></Block></BlockMap></PLCDriver>")]
        public void Rejects_unsafe_or_guessed_native_fields(string xml)=>
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref()},new[]{Source(xml:xml)}));

        [Fact]
        public void Distinct_aliases_cannot_overlap_same_link_but_other_device_is_independent()
        {
            const string xml="<PLCDriver><BlockMap><Block Name='Data' DeviceCode='D' HeadDevice='18608' Points='2'><Item Name='LOT' Offset='0' Points='2' Representation='A'/><Item Name='OTHER' Offset='1' Points='1' Representation='I'/></Block></BlockMap></PLCDriver>";
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref(),Ref("A.OTHER",item:"OTHER")},new[]{Source(xml:xml)}));
        }
        [Fact]
        public void Native_group_and_bit_address_use_native_radix_and_exact_legacy_migration()
        {
            const string xml="<PLCDriver><ItemGroupCollection><ItemGroup Name='IG'><Item Name='LOT' Offset='1' Points='1' Representation='BIT'/></ItemGroup></ItemGroupCollection><BlockMap><Block Name='Data' DeviceCode='B' HeadDevice='1A0' Points='2'><ItemGroup Name='IG'/></Block></BlockMap></PLCDriver>";
            var field=Assert.Single(NativeMapBindingResolver.Capture(new[]{Ref(kind:NativeMapBindingKind.Signal)},new[]{Source(xml:xml)}).Fields);
            Assert.Equal("B1A1",field.Address);Assert.Null(field.TypedDefinition);
            Assert.True(field.MatchesLegacySignal("B01A1"));Assert.False(field.MatchesLegacySignal("B1A2"));
        }

        [Fact]
        public void Existing_native_EQ01_sample_has_scalar_bit_word_bit_and_typed_item_without_repeated_definitions()
        {
            byte[] bytes=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"NativeSamples","EQ01_PLC_MAP.xml"));
            var source=new NativeMapBindingSource("PLC-A","Device-A","EQ01_PLC_MAP.xml",bytes);
            var refs=new[]{Ref("status",block:"EQ_STATUS",item:"RUN"),
                Ref("lot",block:"LOT_START_REQ",item:"LOT_ID"),Ref("ready",block:"EQ_SIGNAL",item:"READY",kind:NativeMapBindingKind.Signal)};
            var result=NativeMapBindingResolver.Capture(refs,new[]{source});
            Assert.Equal("D2001",result.Fields.Single(f=>f.Alias=="lot").Address);
            Assert.Equal("W1000.1",result.Fields.Single(f=>f.Alias=="status").Address);
            Assert.Equal("B1A0",result.Fields.Single(f=>f.Alias=="ready").Address);
            Assert.True(result.IsCurrent(new[]{source}));
        }
        [Fact]
        public void Explicit_word_bit_preserves_normalized_offset_and_does_not_become_legacy_signal()
        {
            string xml="<PLCDriver><BlockMap><Block Name='Data' DeviceCode='W' HeadDevice='1A0' Points='2'><Item Name='LOT' Offset='0:16' Points='1:1' Representation='BIT'/></Block></BlockMap></PLCDriver>";
            var field=Assert.Single(NativeMapBindingResolver.Capture(new[]{Ref()},new[]{Source(xml:xml)}).Fields);
            Assert.Equal("W1A1.0",field.Address);Assert.Equal(16,field.BitOffset);Assert.Equal(0,field.Offset);
            Assert.True(field.TypedDefinition!.IsWordBit);Assert.False(field.MatchesLegacySignal("W1A1.0"));
            Assert.Throws<InvalidOperationException>(()=>NativeMapBindingResolver.Capture(new[]{Ref()},new[]{Source(xml:xml.Replace("Points='1:1'","Points='0:1'"))}));
        }
    }
}
