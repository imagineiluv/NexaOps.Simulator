using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>앞 기록과 뒤 기록 사이에 시나리오의 결과가 어떻게 바뀌었는지. 먼저 볼 것부터 적는다.</summary>
    public enum ChangeKind
    {
        NewFail,
        StillFail,
        Changed,
        Slower,
        Fixed,
        NotRun,
        Added,
        Same,
    }

    /// <summary>시나리오 하나의 앞뒤 결과.</summary>
    /// <param name="Before">앞 기록의 마지막 결과. 시험하지 않았으면 null.</param>
    /// <param name="Now">뒤 기록의 마지막 결과. 시험하지 않았으면 null.</param>
    /// <param name="Notes">바뀐 까닭과 느려진 단계.</param>
    public sealed record ScenarioChange(string Id, string Name, RunVerdict? Before, RunVerdict? Now, ChangeKind Kind, IReadOnlyList<string> Notes);

    /// <summary>시험 기록 두 개를 시나리오의 마지막 시험끼리 비교한 것.</summary>
    /// <remarks>고르는 차례와 상관없이 먼저 만든 기록이 앞이다. 둘 다 시험하지 않은 시나리오는 담지 않는다.</remarks>
    public sealed class SessionComparison
    {
        // 통신은 할 때마다 조금씩 다르다. 0.5초 넘게, 그리고 절반 넘게 늘었을 때만 느려졌다고 본다.
        private const double SlowerBy = 0.5, SlowerTimes = 1.5;

        /// <summary>느려졌다고 보는 기준을 보고서에 적는 말.</summary>
        internal const string SlowerRule = "느려짐은 0.5초 넘게, 앞의 1.5배 넘게 걸린 단계.";

        private SessionComparison(RunSession before, RunSession now)
        {
            (Before, Now) = (before, now);
            Dictionary<string, ResultRow> old = RowsOf(before), fresh = RowsOf(now);
            Changes = fresh.Keys.Union(old.Keys)
                .Select(id => (Id: id, Before: old.GetValueOrDefault(id), Now: fresh.GetValueOrDefault(id)))
                .Where(pair => pair.Before?.Last is not null || pair.Now?.Last is not null)
                .Select(pair => ChangeOf(pair.Id, pair.Before, pair.Now))
                .OrderBy(change => change.Kind).ToArray();
        }

        public RunSession Before { get; }
        public RunSession Now { get; }

        /// <summary>먼저 볼 것부터 적은 시나리오. 종류가 같으면 프로필에 적은 차례다.</summary>
        public IReadOnlyList<ScenarioChange> Changes { get; }

        /// <summary>"새로 NG 1 · 고쳐짐 2 · 같음 3"</summary>
        public string Text => string.Join(" · ", Changes.GroupBy(change => change.Kind).Select(group => $"{NameOf(group.Key)} {group.Count()}"));

        /// <summary>결과가 달라진 까닭일 수 있는, 두 기록의 다른 조건.</summary>
        public IReadOnlyList<string> Differences => new[]
        {
            Before.Imported ? $"{Before.Name} 기록은 다른 곳에서 시험해 가져온 것입니다." : null,
            Now.Imported ? $"{Now.Name} 기록은 다른 곳에서 시험해 가져온 것입니다." : null,
            Before.Equipment != Now.Equipment ? $"설비 번호가 다릅니다. {Named(Before.Equipment)} → {Named(Now.Equipment)}" : null,
            Before.Profile.EffectiveBindingRevision != Now.Profile.EffectiveBindingRevision ? "Native MAP binding revision differs." : null,
            Before.Profile.Written == Now.Profile.Written ? null
                : Before.Profile.Version == Now.Profile.Version ? "시험할 때 쓴 프로필의 내용이 다릅니다."
                : $"시험할 때 쓴 프로필이 다릅니다. {Named(Before.Profile.Version)} → {Named(Now.Profile.Version)}",
        }.OfType<string>().ToArray();

        public static SessionComparison Of(RunSession one, RunSession other) =>
            (one.CreatedAt, one.Twin).CompareTo((other.CreatedAt, other.Twin)) <= 0 ? new(one, other) : new(other, one);

        public static string NameOf(ChangeKind kind) => kind switch
        {
            ChangeKind.NewFail => "새로 NG",
            ChangeKind.StillFail => "계속 NG",
            ChangeKind.Changed => "달라짐",
            ChangeKind.Slower => "느려짐",
            ChangeKind.Fixed => "고쳐짐",
            ChangeKind.NotRun => "시험 안 함",
            ChangeKind.Added => "새로 시험",
            _ => "같음",
        };

        private static string Named(string? text) => string.IsNullOrEmpty(text) ? "없음" : text!;

        private static Dictionary<string, ResultRow> RowsOf(RunSession session) => ResultTable.RowsOf(session, ResultFilter.All).ToDictionary(row => row.Scenario.Id);

        private static ScenarioChange ChangeOf(string id, ResultRow? before, ResultRow? now)
        {
            (RunVerdict? was, RunVerdict? becomes) = (before?.Verdict, now?.Verdict);
            IReadOnlyList<string> slower = before?.Last is RunRecord old && now?.Last is RunRecord fresh ? SlowerOf(old, fresh) : Array.Empty<string>();
            ChangeKind kind = becomes switch
            {
                null => ChangeKind.NotRun,
                RunVerdict.Fail => was == RunVerdict.Fail ? ChangeKind.StillFail : ChangeKind.NewFail,
                _ when was is null => ChangeKind.Added,
                RunVerdict.Pass when was == RunVerdict.Fail => ChangeKind.Fixed,
                _ when was != becomes => ChangeKind.Changed,
                _ => slower.Count > 0 ? ChangeKind.Slower : ChangeKind.Same,
            };
            // 같은 까닭이면 한 번만 적는다.
            string? past = before?.Trouble is string text && text != now?.Trouble ? $"앞 기록: {text}" : null;
            return new(id, (now ?? before)!.Scenario.Name, was, becomes, kind, new[] { now?.Trouble, past }.OfType<string>().Concat(slower).ToArray());
        }

        /// <summary>둘 다 제때 온 단계 가운데 뚜렷이 느려진 것. 사람이 답한 단계는 사람의 시간이라 넣지 않는다.</summary>
        private static IReadOnlyList<string> SlowerOf(RunRecord before, RunRecord now)
        {
            Dictionary<(string, int), StepRecord> old = Named(before).ToDictionary(step => step.Key, step => step.Record);
            return Named(now)
                .Where(step => old.TryGetValue(step.Key, out StepRecord? was) && step.Record.Used - was.Used > SlowerBy && step.Record.Used > was.Used * SlowerTimes)
                .Select(step => $"{step.Position}단계 {step.Key.Name}: {ResultTable.Fine(old[step.Key].Used!.Value)}초 → {ResultTable.Fine(step.Record.Used!.Value)}초").ToArray();
        }

        /// <summary>시간을 잰 단계. 프로필이 바뀌어 단계가 밀려도 짝을 찾게 이름과 그 이름이 나온 차례로 부른다.</summary>
        private static List<((string Name, int Count) Key, int Position, StepRecord Record)> Named(RunRecord run)
        {
            var counts = new Dictionary<string, int>();
            var steps = new List<((string, int), int, StepRecord)>();
            for (int position = 0; position < run.Plan.Visible.Count; position++)
            {
                int index = run.Plan.Visible[position];
                string name = StepText.NameOf(run.Plan.Scenario.Steps[index], run.Plan.Profile);
                counts[name] = counts.GetValueOrDefault(name) + 1;
                if (run.Plan.KindOf(index) == StepKind.Auto && run.Of(index) is { Used: not null, Missed: false, Result: StepResult.Pass } record) steps.Add(((name, counts[name]), position + 1, record));
            }

            return steps;
        }
    }
}
