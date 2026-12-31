using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>재생을 시작할 수 있는 시점 하나.</summary>
    /// <param name="Copy">그때의 상태 사본. 사본 없이 로그의 처음이나 적은 시각부터 시작하는 것이면 null.</param>
    /// <param name="Next">그 뒤에 처음 오간 메시지나 신호. 없거나 로그를 읽지 못했으면 null.</param>
    /// <param name="Left">그 뒤에 오간 메시지와 신호의 건수. 로그를 읽지 못했으면 null.</param>
    public sealed record ReplayPoint(StateCopy? Copy, TraceEvent? Next = null, int? Left = null)
    {
        /// <summary>고를 수 있는 시점. 사본 없이 시작하는 것이 늘 맨 앞이고, 나머지는 오래된 것부터다.</summary>
        /// <returns>시점과, 로그를 다 읽지 못했으면 그 사유. 읽지 못해도 시각을 좁히면 재생할 수 있으므로 시점은 돌려준다.</returns>
        public static (IReadOnlyList<ReplayPoint> Points, string? Problem) Find(Profile profile, TestMode mode, IReadOnlyList<string> places, TimeZoneInfo zone)
        {
            IReadOnlyList<StateCopy> copies = Array.Empty<StateCopy>();
            try
            {
                copies = StateCopy.Find(places);
                CompareRules rules = CompareRules.Of(profile);
                TraceEvent[] events = new TraceReader(profile, mode, zone).Read(places).Events.Where(one => !ReplayDraft.IsAlwaysAnswered(one) && !rules.Periodic.Contains((one.Request ?? one).Name)).ToArray();
                return (copies.Cast<StateCopy?>().Prepend(null).Select(copy =>
                {
                    int at = copy is null ? 0 : FirstFrom(events, copy.At);
                    return new ReplayPoint(copy, at < events.Length ? events[at] : null, events.Length - at);
                }).ToArray(), null);
            }
            catch (Exception wrong) when (ReplayMaker.IsExpected(wrong))
            {
                return (copies.Cast<StateCopy?>().Prepend(null).Select(copy => new ReplayPoint(copy)).ToArray(), wrong.Message);
            }
        }

        /// <summary>그 뒤에 처음 오간 것을 한 줄로 적은 글. 어느 이송의 앞인지 알아볼 수 있게 값도 적는다.</summary>
        public string NextText => Next is null ? string.Empty : $"{Next.SenderName} · {Next.Title}{(ReplayDraft.ValuesOf(Next) is { Length: > 2 } values ? $" {values}" : string.Empty)}";

        private static int FirstFrom(TraceEvent[] events, DateTimeOffset at)
        {
            (int low, int high) = (0, events.Length);
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (events[middle].At < at) low = middle + 1;
                else high = middle;
            }

            return low;
        }
    }
}
