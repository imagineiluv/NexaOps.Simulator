using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;
using Xunit;
using static NexaTestBench.Shared.RepeatedSecsFixture;

namespace NexaTestBench.Core.Tests
{
    public sealed class DynamicSecsContractTests
    {
        private const string Digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        private static string Selected(string source = NativeSmd)
        {
            var native = XDocument.Parse(source).Root!.Elements().Single(e=>e.Element("Header")!.Element("MessageName")!.Value=="Event");
            return new XElement("SECSMessage",native).ToString(SaveOptions.DisableFormatting);
        }

        private static Item BodyWith(int count, uint data = 1, string value = "ACTUAL") => Item.L(
            Item.U4(data),Item.L(Enumerable.Range(0,count).Select(i=>Item.L(Item.U4((uint)(i+1)),Item.A(value+i))).ToList()));

        [Fact]
        public void Incoming_direction_is_the_opposite_of_explicit_local_SECS_role_not_socket_role()
        {
            Assert.True(NativeSecsShapeContract.TryCreate(Selected(),Digest,"Event",false,out var contract,out _));
            Assert.True(contract!.AllowsIncomingTo("host"));
            Assert.False(contract.AllowsIncomingTo("equipment"));
            Assert.False(contract.AllowsIncomingTo("listen"));
            Assert.False(contract.AllowsIncomingTo("dial"));
            Assert.False(contract.AllowsIncomingTo(null));
            string bidirectional=Selected().Replace("H&lt;-E","H&lt;-&gt;E");
            Assert.True(NativeSecsShapeContract.TryCreate(bidirectional,Digest,"Event",false,out var both,out _));
            Assert.True(both!.AllowsIncomingTo("host"));
            Assert.True(both.AllowsIncomingTo("equipment"));
            Assert.False(both.AllowsIncomingTo(null));
        }

        [Fact]
        public void Dynamic_native_contract_is_available_on_profile_core()
        {
            Assert.NotNull(typeof(ProfileFile).Assembly.GetType("NexaTestBench.Core.NativeSecsShapeContract"));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(64)]
        public void Actual_repetition_counts_and_values_follow_native_template_not_exemplar(int count)
        {
            Assert.True(NativeSecsShapeContract.TryCreate(Selected(),Digest,"Event",true,out var contract,out var problem),problem);
            var received=BodyWith(count);
            Assert.Empty(SmdCheck.Compare(received,SmdFile.Parse(Selected()).Messages.Single().Body,true));
            var observed=contract!.Observe(received);
            Assert.True(observed.Valid,observed.Problem);
            Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture),observed.Fields.Single(v=>v.Key=="REPORTS.#").Value);
            Assert.Single(observed.Literals);
            Assert.Equal("DATAID",observed.Literals[0].Name);
            if(count>0)Assert.Equal("ACTUAL"+(count-1),observed.Fields.Single(v=>v.Key==$"REPORTS[{count}].VALUE").Value);
        }

        [Fact]
        public void Native_values_true_checks_fixed_outside_repeat_only_and_values_false_checks_shape()
        {
            Assert.True(NativeSecsShapeContract.TryCreate(Selected(),Digest,"Event",true,out var exact,out _));
            Assert.True(NativeSecsShapeContract.TryCreate(Selected(),Digest,"Event",false,out var shape,out _));
            Item actual=BodyWith(2,99);
            var native=SmdFile.Parse(Selected()).Messages.Single().Body;
            Assert.NotEmpty(SmdCheck.Compare(actual,native,true));
            Assert.Empty(SmdCheck.Compare(actual,native,false));
            Assert.False(exact!.Observe(actual).Valid);
            Assert.True(shape!.Observe(actual).Valid);
            Assert.Empty(shape.Observe(actual).Literals);
            Assert.DoesNotContain("LOT-A",shape.Snapshot);
            Assert.DoesNotContain("LOT-B",exact.Snapshot);
        }

        [Fact]
        public void Native_ASCII_maximum_is_not_exact_fixture_padding_length()
        {
            Assert.True(NativeSecsShapeContract.TryCreate(Selected(),Digest,"Event",false,out var contract,out _));
            var native=SmdFile.Parse(Selected()).Messages.Single().Body;
            foreach(string text in new[]{"",new string('X',15),new string('X',16)})
            {
                // With the appended index, 16 is accepted and 17 is rejected.
                Item actual=BodyWith(1,value:text);
                bool nativeValid=SmdCheck.Compare(actual,native,false).Count==0;
                Assert.Equal(nativeValid,contract!.Observe(actual).Valid);
            }
        }

        [Fact]
        public void Bad_wire_structure_or_over_limit_never_produces_known_named_values()
        {
            Assert.True(NativeSecsShapeContract.TryCreate(Selected(),Digest,"Event",false,out var contract,out _));
            Item[] bads={
                BodyWith(65),
                Item.L(Item.U4(1),Item.L(Item.L(Item.A("bad order"),Item.U4(1)))),
                Item.L(Item.U4(1),Item.L(Item.L(Item.U4(1,2),Item.A("bad count")))),
                Item.L(Item.U4(1),Item.L(Item.L(Item.U4(1)))),
                Item.L(Item.U4(1),Item.A("not a list")),
                Item.L(Item.U4(1),Item.L(Item.L(Item.U4(1),Item.A("x"),Item.B(0))))
            };
            foreach(Item bad in bads){var obs=contract!.Observe(bad);Assert.False(obs.Valid);Assert.Empty(obs.Fields);}
        }

        [Fact]
        public void Nested_actual_repetitions_are_bounded_by_total_nodes_not_only_each_local_count()
        {
            string source=Selected().Replace("<A ItemName=\"VALUE\" Count=\"16\" Fixed=\"False\">LOT-A</A>",
                "<L ItemName=\"VALUES\" Count=\"1\" Fixed=\"False\"><U4 ItemName=\"V\" Count=\"1\" Fixed=\"True\">1</U4></L>")
                .Replace("<A ItemName=\"VALUE\" Count=\"16\" Fixed=\"False\">LOT-B</A>",
                "<L ItemName=\"VALUES\" Count=\"1\" Fixed=\"False\"><U4 ItemName=\"V\" Count=\"1\" Fixed=\"True\">2</U4></L>");
            Assert.True(NativeSecsShapeContract.TryCreate(source,Digest,"Event",false,out var contract,out var problem),problem);
            Item nested=Item.L(Item.U4(1),Item.L(Item.L(Item.U4(10),Item.L()),Item.L(Item.U4(20),Item.L(Item.U4(7),Item.U4(8)))));
            var observed=contract!.Observe(nested);
            Assert.True(observed.Valid);
            Assert.Equal("0",observed.Fields.Single(row=>row.Key=="REPORTS[1].VALUES.#").Value);
            Assert.Equal("2",observed.Fields.Single(row=>row.Key=="REPORTS[2].VALUES.#").Value);
            Assert.Equal("8",observed.Fields.Single(row=>row.Key=="REPORTS[2].VALUES[2].V").Value);
            Item tooLarge=Item.L(Item.U4(1),Item.L(Enumerable.Range(0,64).Select(_=>Item.L(Item.U4(1),Item.L(
                Enumerable.Range(0,64).Select(i=>Item.U4((uint)i)).ToList()))).ToList()));
            Assert.False(contract.Observe(tooLarge).Valid);
            Assert.Empty(contract.Observe(tooLarge).Fields);
        }

        [Fact]
        public void Empty_native_ASCII_is_actual_evidence_and_shape_only_placeholder_is_not_evaluated()
        {
            string source=Selected().Replace("Count=\"1\" Fixed=\"True\">1</U4>","Count=\"1\" Fixed=\"True\">{seq}</U4>");
            Assert.True(NativeSecsShapeContract.TryCreate(source,Digest,"Event",false,out var contract,out _));
            Assert.DoesNotContain("{seq}",contract!.Snapshot);
            var actual=Item.L(Item.U4(100),Item.L(Item.L(Item.U4(1),Item.A(""))));
            Assert.True(contract.Observe(actual).Valid);
            Assert.Equal("",contract.Observe(actual).Fields.Single(row=>row.Key=="REPORTS[1].VALUE").Value);
            Assert.Empty(contract.Observe(actual).Literals);
        }

        [Fact]
        public void Snapshot_is_normalized_selected_provenance_and_changed_digest_is_rejected()
        {
            Assert.True(NativeSecsShapeContract.TryCreate(Selected(),Digest,"Event",true,out var contract,out _));
            Assert.Equal(Digest,contract!.SourceSha256);
            Assert.Equal("Event",contract.Selector);
            Assert.DoesNotContain("Ack",contract.Snapshot);
            Assert.DoesNotContain("LOT-A",contract.Snapshot);
            using var json=JsonDocument.Parse(contract.ToJson().ToJsonString());
            Assert.True(NativeSecsShapeContract.TryRead(json.RootElement,true,out var roundtrip,out var problem),problem);
            Assert.Equal(contract.SnapshotSha256,roundtrip!.SnapshotSha256);
            JsonObject altered=contract.ToJson();
            altered["snapshot"]=contract.Snapshot.Replace(">1<",">9<");
            using var changed=JsonDocument.Parse(altered.ToJsonString());
            Assert.False(NativeSecsShapeContract.TryRead(changed.RootElement,true,out _,out _));
            Assert.False(NativeSecsShapeContract.TryRead(json.RootElement,false,out _,out _));
        }

        [Fact]
        public void Malformed_or_ambiguous_native_definition_is_refused_without_raw_body_in_diagnostic()
        {
            var bads=new[]{
                NativeSmd, // full source file is not an execution snapshot
                "<!DOCTYPE SECSMessage [<!ENTITY secret SYSTEM 'file:///not-authorized'>]>"+Selected(),
                Selected().Replace("ItemName=\"VALUE\" Count=\"16\"","ItemName=\"VALUE\" Unsupported=\"secret-value\" Count=\"16\""),
                Selected().Replace("ItemName=\"REPORTS\"","ItemName=\"\""),
                Selected().Replace("ItemName=\"VALUE\" Count=\"16\" Fixed=\"False\">LOT-B","ItemName=\"OTHER\" Count=\"16\" Fixed=\"False\">LOT-B"),
                Selected().Replace("Count=\"1\" Fixed=\"True\">1</U4>","Count=\"1\" Fixed=\"True\">{seq}</U4>")
            };
            foreach(string bad in bads)
            {
                Assert.False(NativeSecsShapeContract.TryCreate(bad,Digest,"Event",true,out var result,out var problem));
                Assert.Null(result);Assert.NotNull(problem);Assert.DoesNotContain("secret-value",problem!);
            }
            Assert.False(NativeSecsShapeContract.TryCreate(Selected(),"wrong","Event",true,out _,out _));
            Assert.False(NativeSecsShapeContract.TryCreate(Selected(),Digest,"Wrong",true,out _,out _));
        }
    }
}