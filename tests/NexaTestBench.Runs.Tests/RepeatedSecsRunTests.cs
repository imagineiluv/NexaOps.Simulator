using System;
using System.Linq;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using Xunit;
using static NexaTestBench.Shared.RepeatedSecsFixture;

namespace NexaTestBench.Runs.Tests
{
    public sealed class RepeatedSecsRunTests
    {
        const string Items = "[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"2\"],[\"REPORTS[1].RPTID\",\"10\"],[\"REPORTS[1].VALUE\",\"SEED\"],[\"REPORTS[2].RPTID\",\"20\"],[\"REPORTS[2].VALUE\",\"SEED\"]]";
        private static (MessageWork Worker, Step Step) Prepare(bool vary=false)
        {
            var read = ProfileFile.Read(Document(Items, extra: vary ? ",\"vary\":[\"REPORTS[1].VALUE\",\"REPORTS[2].VALUE\"]" : ""));
            Assert.Empty(read.Problems);
            var profile = read.Profile!;
            return (new MessageWork(profile, profile.Modes.Single(), new RunValues()), profile.Scenarios.Single().Steps[0]);
        }

        static Item Reports(string first, string second) => Item.L(Item.U4(1), Item.L(Item.L(Item.U4(10), Item.A(first)), Item.L(Item.U4(20), Item.A(second))));

        [Fact]
        public void Build_emits_exact_repeated_list_structure_and_no_count_metadata()
        {
            var (worker, step) = Prepare();
            var sent = Assert.IsType<HsmsMessage>(worker.Build(step, null, true)).Message;
            Assert.Equal(Reports("SEED", "SEED"), sent.Root);
            Assert.True(sent.ReplyExpected);
        }

        [Fact]
        public void Two_repeated_strings_with_same_seed_capture_independent_values()
        {
            var (worker, step) = Prepare(vary:true);
            var checks = worker.Compare(step, new HsmsMessage(new SecsMessage(6,11,true,Reports("LOT-A","LOT-B"))), true);
            Assert.Equal(ValueState.Taken, checks.Single(c=>c.Name=="REPORTS[1].VALUE").State);
            Assert.Equal(ValueState.Taken, checks.Single(c=>c.Name=="REPORTS[2].VALUE").State);
            var sent = Assert.IsType<HsmsMessage>(worker.Build(step, null, true)).Message;
            Assert.Equal(Reports("LOT-A","LOT-B"), sent.Root);
        }

        [Theory]
        [InlineData("count")]
        [InlineData("type")]
        [InlineData("order")]
        [InlineData("scalar")]
        public void Count_type_order_or_scalar_cardinality_mismatch_is_not_success(string kind)
        {
            var (worker, step) = Prepare(vary:true);
            Item wire = kind switch
            {
                "count" => Item.L(Item.U4(1), Item.L(Item.L(Item.U4(10), Item.A("SEED")))),
                "type" => Item.L(Item.U4(1), Item.L(Item.L(Item.U4(10), Item.U4(7)),Item.L(Item.U4(20),Item.A("SEED")))),
                "order" => Item.L(Item.U4(1), Item.L(Item.L(Item.U4(20), Item.A("SEED")),Item.L(Item.U4(10),Item.A("SEED")))),
                _ => Item.L(Item.U4(1), Item.L(Item.L(Item.U4(10,10), Item.A("SEED")),Item.L(Item.U4(20),Item.A("SEED"))))
            };
            var checks = worker.Compare(step,new HsmsMessage(new SecsMessage(6,11,true,wire)),true);
            Assert.Contains(checks,c=>c.State==ValueState.Different);
            Assert.DoesNotContain(checks,c=>c.State==ValueState.Taken);
        }

        [Fact]
        public void Repeated_name_scope_does_not_change_legacy_non_numeric_aliases()
        {
            var values = new RunValues();
            values.Keep("A","SAME","LEGACY");
            Assert.Equal("LEGACY",values.Find("B","SAME"));
            values.Keep("REPORTS[1].VALUE","SAME","ONE");
            values.Keep("REPORTS[2].VALUE","SAME","TWO");
            Assert.Equal("ONE",values.Find("REPORTS[1].VALUE","SAME"));
            Assert.Equal("TWO",values.Find("REPORTS[2].VALUE","SAME"));
            Assert.Equal("LEGACY",values.Find("B","SAME"));
        }
    }
}
