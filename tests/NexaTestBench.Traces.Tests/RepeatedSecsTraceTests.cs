using System;
using System.Linq;
using Xunit;
using static NexaTestBench.Shared.RepeatedSecsFixture;

namespace NexaTestBench.Traces.Tests
{
    public sealed class RepeatedSecsTraceTests
    {
        [Fact]
        public void Known_repeated_messages_trace_actual_indexed_field_names_and_counts()
        {
            var read=Core.ProfileFile.Read(Document("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"0\"]]"));
            Assert.Empty(read.Problems);
            var shape=read.Profile!.Messages["S6F11"].Body;
            var result=SecsValues.Of("<L[2] <U4[1] 1> <L[2] <L[2] <U4[1] 10> <A \"LOT-A\">> <L[2] <U4[1] 20> <A \"LOT-B\">>>>",shape);
            Assert.True(result.Known);
            Assert.Equal("2",result.Values.Single(v=>v.Name=="REPORTS.#").Value);
            Assert.Equal("LOT-A",result.Values.Single(v=>v.Name=="REPORTS[1].VALUE").Value);
            Assert.Equal("LOT-B",result.Values.Single(v=>v.Name=="REPORTS[2].VALUE").Value);
            var bad=SecsValues.Of("<L[2] <U4[1] 1> <L[1] <L[2] <U4[1] 10> <U4[1] 99>>>>",shape);
            Assert.False(bad.Known);
            Assert.DoesNotContain(bad.Values,v=>v.Name=="REPORTS[1].VALUE");
            // Native SML explicitly marks unrepresentable ASCII text as lost; it is not known evidence.
            var lost=SecsValues.Of("<L[2] <U4[1] 1> <L[1] <L[2] <U4[1] 10> <A \"한글\">>>>",shape);
            Assert.False(lost.Known);
            Assert.DoesNotContain(lost.Values,v=>v.Name=="REPORTS[1].VALUE");
        }
    }
}
