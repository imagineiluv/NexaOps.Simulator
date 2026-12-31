using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using static NexaTestBench.Shared.RepeatedSecsFixture;

namespace NexaTestBench.Core.Tests
{
    public sealed class RepeatedSecsProfileTests
    {
        private static NativeWorkflowImportResult ImportNative(string scenario, string smd = NativeSmd, NativeSecsOwner owner = NativeSecsOwner.ClientEquipment) =>
            NativeWorkflowImporter.Import(new NativeWorkflowImportRequest
            {
                SecsScenario = new("repeat.scenario.yaml", scenario), SecsSmd = new("repeat.smd", smd),
                SecsOwner = owner, SecsT3Seconds = 3
            });

        [Fact]
        public void Native_outgoing_repeated_exemplar_is_an_exact_reviewable_fixture()
        {
            var result = ImportNative(NativeScenario);
            Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(x => x.Code + ": " + x.Message)));
            Assert.True(result.RequiresReview);
            Assert.Contains(result.Diagnostics, x => x.Code == "SECS.REPEAT_FIXTURE_REVIEW");
            var read = ProfileFile.Read(result.DraftJson!);
            Assert.NotNull(read.Profile);
            var p = read.Profile!;
            var message = p.Messages["S6F11"];
            Assert.True(message.Body!.HasRepeats);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Body), JsonNode.Parse(result.DraftJson!)!["messages"]!["S6F11"]!["body"]));
            var step = p.Scenarios.Single().Steps.First();
            Assert.Equal("client",step.From);
            var rows = step.Examples(message).ToArray();
            Assert.Equal("2",rows.Single(r=>r.Name=="REPORTS.#").Value);
            Assert.Equal("LOT-A",rows.Single(r=>r.Name=="REPORTS[1].VALUE").Value);
            Assert.Equal("LOT-B",rows.Single(r=>r.Name=="REPORTS[2].VALUE").Value);
            Assert.True(p.Scenarios.Single().Steps.Last().Reply);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Native_dynamic_repeat_receive_uses_explicit_native_shape_not_concrete_values(bool values)
        {
            string scenario = "name: Repeat test\nstart: manual\nsteps:\n  - receive: Event\n    answer: Ack\n    values: " + (values ? "true" : "false");
            var result = ImportNative(scenario, owner: NativeSecsOwner.TcHost);
            Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics.Select(x=>x.Code+" "+x.Message)));
            Assert.True(result.RequiresReview);
            Assert.Contains(result.Diagnostics,x=>x.Code=="SECS.REPEAT_DYNAMIC_REVIEW");
            JsonNode draft=JsonNode.Parse(result.DraftJson!)!;
            JsonNode step=draft["scenarios"]![0]!["steps"]![0]!;
            Assert.Equal("nativeShape",(string?)step["secsMatch"]);
            Assert.Equal(values,(bool?)step["secsValues"]);
            Assert.Null(step["items"]);
            Assert.Null(draft["messages"]!["S6F11"]!["vary"]);
            Assert.Null(draft["messages"]!["S6F11"]!["renew"]);
            Assert.Equal("host",(string?)draft["links"]![0]!["options"]!.AsArray().Single(x=>(string?)x![0]=="SECS role")![1]);
            Assert.NotNull(ProfileFile.Read(result.DraftJson!).Profile);
        }

        [Fact]
        public void Native_dynamic_reply_is_supported_when_observed_not_sent_by_testbench()
        {
            string native=NativeSmd.Replace("<Stream>6</Stream>","<Stream>3</Stream>")
                .Replace("<Function>11</Function>","<Function>102</Function>")
                .Replace("<Wait>True</Wait>","<Wait>False</Wait>")
                .Replace("<Function>12</Function>","<Function>101</Function>");
            // Only the fixed Ack definition is now an actual primary host request.
            int ack=native.IndexOf("<Ack>",StringComparison.Ordinal);
            native=native.Substring(0,ack)+native.Substring(ack).Replace("<Wait>False</Wait>","<Wait>True</Wait>");
            string scenario="name: Dynamic reply\nstart: manual\nsteps:\n  - send: Ack\n    reply: Event\n    values: false";
            var result=ImportNative(scenario,native,NativeSecsOwner.TcHost);
            Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics.Select(x=>x.Code+" "+x.Message)));
            JsonNode reply=JsonNode.Parse(result.DraftJson!)!["scenarios"]![0]!["steps"]![1]!;
            Assert.Equal("S3F102",(string?)reply["msg"]);
            Assert.Equal("nativeShape",(string?)reply["secsMatch"]);
            Assert.True((bool)reply["reply"]!);
            Assert.Null(reply["items"]);
        }

        [Fact]
        public void Native_dynamic_surrogate_send_is_not_manufactured_from_exemplar()
        {
            const string scenario="name: Dynamic surrogate\nstart: manual\nsteps:\n  - receive: Event\n    answer: Ack\n    values: false";
            string native=NativeSmd.Replace("H&lt;-E","TEMP-DIRECTION").Replace("H-&gt;E","H&lt;-E").Replace("TEMP-DIRECTION","H-&gt;E");
            var result=ImportNative(scenario,native,NativeSecsOwner.ClientEquipment);
            Assert.False(result.IsSuccess);
            Assert.Null(result.DraftJson);
            Assert.Contains(result.Diagnostics,x=>x.Code=="SECS.REPEAT_DYNAMIC_UNSUPPORTED");
        }

        [Fact]
        public void Native_repeat_name_override_is_not_guessed()
        {
            var result = ImportNative(NativeScenario + "\n    set: { VALUE: DIFFERENT }");
            Assert.False(result.IsSuccess);
            Assert.Null(result.DraftJson);
            Assert.Contains(result.Diagnostics,x=>x.Code=="SECS.REPEAT_OVERRIDE_UNSUPPORTED");
        }

        [Theory]
        [InlineData("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"0\"]]")]
        [InlineData("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"1\"],[\"REPORTS[1].RPTID\",\"10\"],[\"REPORTS[1].VALUE\",\"A\"]]")]
        [InlineData("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"2\"],[\"REPORTS[1].RPTID\",\"10\"],[\"REPORTS[1].VALUE\",\"A\"],[\"REPORTS[2].RPTID\",\"20\"],[\"REPORTS[2].VALUE\",\"B\"]]")]
        public void Exact_count_and_indexed_field_rows_are_accepted(string items)
        {
            var read = ProfileFile.Read(Document(items));
            Assert.Empty(read.Problems);
            Assert.NotNull(read.Profile);
        }

        [Theory]
        [InlineData("[[\"DATAID\",\"1\"]]")]
        [InlineData("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"65\"]]")]
        [InlineData("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"1\",\"2\"]]")]
        [InlineData("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"1\"],[\"REPORTS[2].RPTID\",\"10\"],[\"REPORTS[1].VALUE\",\"A\"]]")]
        [InlineData("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"1\"],[\"REPORTS[1].RPTID\",\"4294967296\"],[\"REPORTS[1].VALUE\",\"A\"]]")]
        [InlineData("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"0\"],[\"REPORTS[1].RPTID\",\"10\"]]")]
        public void Malformed_or_incomplete_repeat_never_loads_a_runtime_profile(string items) => Assert.Null(ProfileFile.Read(Document(items)).Profile);

        [Fact]
        public void Count_metadata_cannot_be_dynamic_or_value_key()
        {
            string items = "[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"0\"]]";
            Assert.Null(ProfileFile.Read(Document(items, extra:",\"vary\":[\"REPORTS.#\"]")).Profile);
            Assert.Null(ProfileFile.Read(Document(items, extra:",\"key\":[\"REPORTS.#\"]")).Profile);
        }

        [Fact]
        public void Repeat_outline_roundtrips_without_flattening()
        {
            JsonNode original = JsonNode.Parse(Body)!;
            var read = SecsOutline.Read(SecsOutline.Write(original));
            Assert.Null(read.Refused);
            Assert.True(JsonNode.DeepEquals(original, read.Body));
        }

        [Fact]
        public void Editing_same_repeat_structure_preserves_actual_count_and_fields()
        {
            const string items = "[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"2\"],[\"REPORTS[1].RPTID\",\"10\"],[\"REPORTS[1].VALUE\",\"A\"],[\"REPORTS[2].RPTID\",\"20\"],[\"REPORTS[2].VALUE\",\"B\"]]";
            ProfileDraft draft = ProfileDraft.Read(Document(items))!;
            var before = draft.Root["scenarios"]![0]!["steps"]![0]!["items"]!.DeepClone();
            draft.Change(() => draft.SetBody("S6F11", JsonNode.Parse(Body)!));
            Assert.True(JsonNode.DeepEquals(before, draft.Root["scenarios"]![0]!["steps"]![0]!["items"]));
        }
        [Fact]
        public void Nested_repeat_counts_are_explicit_per_parent_instance()
        {
            const string shape = "{\"repeat\":\"REPORTS\",\"min\":0,\"max\":64,\"item\":[\"RPTID:U4\",{\"repeat\":\"VALUES\",\"min\":0,\"max\":64,\"item\":\"VALUE:U2\"}]}";
            const string items = "[[\"REPORTS.#\",\"2\"],[\"REPORTS[1].RPTID\",\"10\"],[\"REPORTS[1].VALUES.#\",\"0\"],[\"REPORTS[2].RPTID\",\"20\"],[\"REPORTS[2].VALUES.#\",\"2\"],[\"REPORTS[2].VALUES[1].VALUE\",\"12\"],[\"REPORTS[2].VALUES[2].VALUE\",\"34\"]]";
            var read = ProfileFile.Read(Document(items, shape));
            Assert.Empty(read.Problems);
            Assert.NotNull(read.Profile);
            Assert.Null(ProfileFile.Read(Document(items.Replace("REPORTS[2].VALUES.#","REPORTS[1].VALUES.#"),shape)).Profile);
        }

        [Theory]
        [InlineData("{\"repeat\":\"R\",\"min\":0,\"max\":65,\"item\":\"V:A\"}")]
        [InlineData("{\"repeat\":\"R\",\"min\":2,\"max\":1,\"item\":\"V:A\"}")]
        [InlineData("{\"repeat\":\"R\",\"min\":0,\"max\":1,\"item\":\"V:A\",\"extra\":true}")]
        [InlineData("{\"repeat\":\"R\",\"min\":0,\"max\":1,\"item\":[\"V:A\",\"V:U4\"]}")]
        public void Invalid_template_bounds_or_ambiguous_field_paths_are_rejected(string shape) =>
            Assert.Null(ProfileFile.Read(Document("[[\"R.#\",\"0\"]]",shape)).Profile);

        [Fact]
        public void Nested_expansion_limit_cannot_be_evaded_with_individually_valid_counts()
        {
            const string shape = "{\"repeat\":\"R\",\"min\":0,\"max\":64,\"item\":{\"repeat\":\"V\",\"min\":0,\"max\":64,\"item\":\"N:U4\"}}";
            var rows = new JsonArray(new JsonArray("R.#","64"));
            for(int i=1;i<=64;i++)
            {
                rows.Add(new JsonArray($"R[{i}].V.#","64"));
                for(int j=1;j<=64;j++) rows.Add(new JsonArray($"R[{i}].V[{j}].N","1"));
            }
            Assert.Null(ProfileFile.Read(Document(rows.ToJsonString(),shape)).Profile);
        }

    }
}
