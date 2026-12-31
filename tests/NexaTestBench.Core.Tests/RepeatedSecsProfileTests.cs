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
