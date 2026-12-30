using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Logs;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>창에서 고른 로그 한쪽. 시각은 사람이 적은 글 그대로이고, 비우면 처음이나 끝까지 본다.</summary>
    /// <param name="Places">파일이나 폴더.</param>
    public sealed record TraceSide(IReadOnlyList<string> Places, string Since = "", string Until = "")
    {
        /// <summary>두 로그를 읽어 비교한다. 큰 로그는 오래 걸리므로 화면의 스레드에서 부르지 않는다.</summary>
        /// <returns>비교한 결과나, 비교하지 못한 사유.</returns>
        public static (TraceComparison? Result, string? Problem) Compare(Profile profile, TestMode mode, TraceSide inBase, TraceSide inTest, DateTimeOffset now, TimeZoneInfo zone)
        {
            try
            {
                return (TraceComparison.Run(Read(inBase), Read(inTest), CompareRules.Of(profile)), null);
            }
            catch (Exception wrong) when (ReplayMaker.IsExpected(wrong))
            {
                return (null, wrong.Message);
            }

            Trace Read(TraceSide side) => new TraceReader(profile, mode, zone) { Since = Time(side.Since, false), Until = Time(side.Until, true) }.Read(side.Places);

            DateTimeOffset? Time(string text, bool end) => string.IsNullOrWhiteSpace(text) ? null : TimeOption.Parse(text, end, now, zone);
        }
    }
}
