using System;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>기록 보내기가 멈추는 규칙(화면 없이).</summary>
    public class ReplayRuleTests
    {
        [Fact]
        public void Every_pair_of_result_and_comparison_stops_as_before()
        {
            foreach (SendState state in Enum.GetValues(typeof(SendState)))
            foreach (ReplyComparison comparison in Enum.GetValues(typeof(ReplyComparison)))
            {
                var goesOn = (state == SendState.Ok || state == SendState.Unjudged) && comparison != ReplyComparison.Different;
                Assert.True(goesOn != ReplayRule.StopsAfter(state, comparison, stopRequested: false), state + ", " + comparison);
                Assert.True(ReplayRule.StopsAfter(state, comparison, stopRequested: true), state + ", " + comparison + ", 멈춤");
            }

            // 값을 더하면 멈출지 이어 보낼지 여기서 정한다.
            Assert.Equal(5, Enum.GetValues(typeof(SendState)).Length);
            Assert.Equal(5, Enum.GetValues(typeof(ReplyComparison)).Length);
        }

        [Fact]
        public void The_reply_is_compared_with_the_recorded_one()
        {
            var reply = new SecsMessage(6, 12, false, Item.B(0));
            Assert.Equal(ReplyComparison.NoReply, ReplayRule.Compare(Entry(6, 12, Item.B(0)), null));
            Assert.Equal(ReplyComparison.NoBaseline, ReplayRule.Compare(null, reply));
            Assert.Equal(ReplyComparison.NoReply, ReplayRule.Compare(null, null));
            Assert.Equal(ReplyComparison.BaselineUnreadable, ReplayRule.Compare(new LogEntry(null, LogDirection.Received, 6, 12, false, 1, problem: "본문을 읽지 못함"), reply));
            Assert.Equal(ReplyComparison.Same, ReplayRule.Compare(Entry(6, 12, Item.B(0)), reply));
            Assert.Equal(ReplyComparison.Different, ReplayRule.Compare(Entry(6, 12, Item.B(1)), reply));
            Assert.Equal(ReplyComparison.Different, ReplayRule.Compare(Entry(6, 12, null), reply));
            Assert.Equal(ReplyComparison.Different, ReplayRule.Compare(Entry(6, 0, Item.B(0)), reply));
            Assert.Equal(ReplyComparison.Same, ReplayRule.Compare(Entry(1, 2, null), new SecsMessage(1, 2, false, null)));
        }

        private static LogEntry Entry(byte stream, byte function, Item? body) =>
            new LogEntry(null, LogDirection.Received, stream, function, false, 1, body is null ? null : new NamedItem(body, string.Empty));
    }
}
