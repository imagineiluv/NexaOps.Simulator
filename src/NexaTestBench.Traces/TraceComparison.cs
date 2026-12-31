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
    public enum DifferenceKind
    {
        Missing, Extra, Value, Number, Order, NoReply, ExtraReply, Slow, Gone, Unread,
    }

    /// <summary>심한 순서로 뒤에 온다.</summary>
    public enum TraceVerdict
    {
        Same,

        /// <summary>사람이 의도한 차이로 정해 넘겼다.</summary>
        Accepted,

        /// <summary>느려졌거나 주기 메시지가 없어졌다. OK로 센다.</summary>
        Caution,

        /// <summary>본문이 가려졌거나 로그가 끝나 알 수 없다. OK로 세지 않는다.</summary>
        Unknown,

        Different,
    }

    /// <summary>기준과 시험의 다른 점 하나.</summary>
    /// <param name="Field">다른 값의 이름. 값의 차이가 아니면 null.</param>
    /// <param name="Text">사람에게 보일 한 문장.</param>
    /// <param name="Accepted">넘겼으면 그 까닭.</param>
    public sealed record TraceDifference(DifferenceKind Kind, TraceVerdict Verdict, string Text, string? Field = null, string? Base = null, string? Test = null, string? Accepted = null);

    /// <summary>짝지은 한 줄. 요청과 그 답을 함께 본다. 한쪽에만 있으면 다른 쪽은 null이다.</summary>
    public sealed class TraceRow
    {
        internal TraceRow(TraceEvent? inBase, TraceEvent? inTest) => (Base, Test) = (inBase, inTest);

        public TraceEvent? Base { get; }

        public TraceEvent? Test { get; internal set; }

        public TraceEvent Any => Base ?? Test!;

        public IReadOnlyList<TraceDifference> Differences => _differences;

        public TraceVerdict Verdict => _differences.Count == 0 ? TraceVerdict.Same : _differences.Max(difference => difference.Verdict);

        internal void Add(TraceDifference difference, CompareRules rules)
        {
            // 읽지 못했거나 로그가 먼저 끝난 것은 무엇이 다른지 모르므로 넘길 수 없다.
            AcceptedDifference? rule = difference.Verdict == TraceVerdict.Unknown && difference.Kind != DifferenceKind.Value ? null : rules.Accepted.FirstOrDefault(rule => rule.Covers(Any.Name, difference));
            _differences.Add(rule is null ? difference : difference with { Verdict = TraceVerdict.Accepted, Accepted = rule.Reason });
        }

        private readonly List<TraceDifference> _differences = new();
    }

    /// <summary>기준 로그와 시험 로그를 한 건씩 맞춰 본 결과.</summary>
    public sealed class TraceComparison
    {
        internal TraceComparison(Trace inBase, Trace inTest, IReadOnlyList<TraceRow> rows, IReadOnlyList<TraceDifference> whole, int periodic, IReadOnlyList<ProfileLink> notCompared)
        {
            (Base, Test, Rows, Whole, Periodic, NotCompared) = (inBase, inTest, rows, whole, periodic, notCompared);
            TraceDifference[] all = whole.Concat(rows.SelectMany(row => row.Differences)).ToArray();
            Verdict = all.Any(one => one.Verdict == TraceVerdict.Different) ? TraceVerdict.Different : all.Any(one => one.Verdict == TraceVerdict.Unknown) ? TraceVerdict.Unknown : TraceVerdict.Same;
            Counts = all.GroupBy(one => (one.Verdict, one.Kind)).OrderByDescending(group => group.Key.Verdict).ThenBy(group => group.Key.Kind).Select(group => (group.Key.Verdict, group.Key.Kind, group.Count())).Select(item => ((TraceVerdict Verdict, DifferenceKind Kind, int Count))item).ToArray();
        }

        public Trace Base { get; }

        public Trace Test { get; }

        /// <summary>기준 로그의 시각 순서. 시험에만 있는 것은 그 앞의 짝 바로 뒤에 둔다.</summary>
        public IReadOnlyList<TraceRow> Rows { get; }

        /// <summary>한 줄에 붙일 수 없는 차이. 읽지 못한 줄이나 없어진 주기 메시지.</summary>
        public IReadOnlyList<TraceDifference> Whole { get; }

        /// <summary>주기 메시지라 한 건씩 보지 않은 수. 두 로그를 더한 것이다.</summary>
        public int Periodic { get; }

        /// <summary>두 로그 모두에 비교할 기록이 없는 연결. OK여도 이 연결이 같다는 뜻은 아니다.</summary>
        public IReadOnlyList<ProfileLink> NotCompared { get; }

        /// <summary>OK, NG, 확인 못 함 가운데 하나.</summary>
        public TraceVerdict Verdict { get; }

        public IReadOnlyList<(TraceVerdict Verdict, DifferenceKind Kind, int Count)> Counts { get; }

        public int CountOf(TraceVerdict verdict) => Counts.Where(count => count.Verdict == verdict).Sum(count => count.Count);

        /// <summary>처음으로 달라진 줄. 뒤의 차이는 여기서 이어졌을 수 있다.</summary>
        public TraceRow? FirstDifferent => Rows.FirstOrDefault(row => row.Verdict == TraceVerdict.Different);

        public static TraceComparison Run(Trace inBase, Trace inTest, CompareRules rules)
        {
            // 테스터의 기록에는 통신을 맺고 확인하는 메시지가 없다. 한쪽에만 있는 것으로 보이지 않게 두 로그에서 모두 뺀다.
            if (inBase.FromTester || inTest.FromTester) (inBase, inTest) = (Kept(inBase), Kept(inTest));
            // 고른 시점부터 재생할 때 테스터가 맨 먼저 보낸 온라인 요청은, 그 시점부터 자른 로그에는 없다. 테스터가 보낸 것이라 제품의 차이가 아니다.
            if (inTest.FromTester && Opening(inTest) is TraceEvent asked && Opening(inBase) is null) inTest = inTest with { Events = inTest.Events.Where(one => one != asked && one.Request != asked).ToArray() };
            return new Comparer(inBase, inTest, rules).Run();

            TraceEvent? Opening(Trace trace) => trace.Events.FirstOrDefault(one => !one.IsSignal && !rules.Periodic.Contains((one.Request ?? one).Name)) is { Name: "S1F17", FromTarget: false } first ? first : null;

            static Trace Kept(Trace trace) => trace with { Events = trace.Events.Where(one => (one.Request ?? one).Name is not ("S1F1" or "S1F13")).ToArray() };
        }
    }
}
