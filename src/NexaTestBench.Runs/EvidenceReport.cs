using System;
using System.Collections.Generic;
using System.Linq;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    public sealed record EvidenceCoverage(int? Total, IReadOnlyList<string> Executed,
        IReadOnlyList<string> Missing, IReadOnlyList<string> Unmatched, bool Lost)
    {
        public double? Percent => Total is > 0 && !Lost && Unmatched.Count == 0
            ? 100d * Executed.Count / Total.Value : null;

        public static EvidenceCoverage Measure(IEnumerable<string>? targets, IEnumerable<string> observations, bool lost = false)
        {
            string[] Unique(IEnumerable<string> values)
            {
                var ids=new HashSet<string>(StringComparer.Ordinal);
                return values.Where(ids.Add).ToArray();
            }
            var seen = Unique(observations);
            if (targets == null) return new EvidenceCoverage(null, seen, Array.Empty<string>(), Array.Empty<string>(), lost);
            var expected = Unique(targets);
            return new EvidenceCoverage(expected.Length, expected.Intersect(seen).ToArray(),
                expected.Except(seen).ToArray(), seen.Except(expected).ToArray(), lost);
        }
    }

    public sealed record TrialEvidence(string Scenario, int Round, string Verdict, DateTimeOffset? Started,
        double? Seconds, IReadOnlyList<string> Steps);

    public sealed record EvidenceReport(string Profile, string Mode, DateTimeOffset Created, string Filter,
        bool Partial, int ScenarioCount, IReadOnlyList<TrialEvidence> Trials, EvidenceCoverage Nodes,
        EvidenceCoverage Branches, IReadOnlyList<IReadOnlyList<string?>> Details)
    {
        public string? ProfileVersion { get; init; }
        public IReadOnlyDictionary<string,string?> Groups { get; init; }=new Dictionary<string,string?>();
        public string Schema => "nexa-evidence/1";
        public int FailedAttempts => Trials.Count(t => t.Verdict == nameof(RunVerdict.Fail));
        public int Retests => Trials.Count(t => t.Round > 1);
        public double? AverageSeconds => Trials.Average(t => t.Seconds);
        public double? MaximumSeconds => Trials.Max(t => t.Seconds);

        public static object ReadCheckpoints(string path,string scenario,int round)
        {
            if(round<1)throw new ArgumentOutOfRangeException(nameof(round));
            var session=RecordFile.Read(path,_=>null).Session??throw new ArgumentException();
            var run=session.Runs.Where(r=>r.Plan.Scenario.Id==scenario).Skip(round-1).First();
            long Us(double seconds)=>seconds>=0 && seconds<=9007199254d ?
                checked((long)Math.Round(seconds*1000000)) : throw new ArgumentException();
            var checkpoints=run.Steps.Select(s=>new {
                step=s.Index+1,kind=run.Plan.KindOf(s.Index).ToString(),result=s.Result.ToString(),
                atUs=Us(s.Time),usedUs=s.Used.HasValue?(long?)Us(s.Used.Value):null,s.Missed,s.Late
            }).ToArray();
            return new {schema="nexa-checkpoints/1",scenario,round,run.PositionChanged,
                verdict=run.IsOver?run.Verdict.ToString():"Incomplete",checkpoints};
        }

        public static EvidenceReport ReadSummary(string path)
        {
            var result=RecordFile.Read(path,_=>null);
            if (result.Session is not RunSession session || session.Runs.Count==0)
                throw new ArgumentException("A saved TestBench session with recorded trials is required.");
            return Capture(session,ResultFilter.All,includeDetails:false);
        }
        public static EvidenceReport Capture(RunSession session, ResultFilter filter,
            IEnumerable<string>? branches = null, IEnumerable<string>? branchHits = null, bool lost = false, bool includeDetails = true)
        {
            var trials = new List<TrialEvidence>();
            var scenarios = session.Scenarios.ToArray();
            string Key(string id, int index) => id + "/" + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var targets = scenarios.SelectMany(s => new ScenarioPlan(session.Profile, session.Mode, s)
                .Visible.Select(index => Key(s.Id, index)));
            foreach (var row in ResultTable.RowsOf(session, filter))
            {
                if (row.Runs.Count == 0)
                    trials.Add(new TrialEvidence(row.Scenario.Id, 0, "NotRun", null, null, Array.Empty<string>()));
                int round = 0;
                foreach (var run in row.Runs)
                {
                    var steps = run.Steps.Where(s => s.Result != StepResult.Stopped)
                        .Select(s => Key(row.Scenario.Id, s.Index)).ToArray();
                    trials.Add(new TrialEvidence(row.Scenario.Id, ++round, run.IsOver ? run.Verdict.ToString() : "Incomplete",
                        run.StartedAt, run.IsOver && steps.Length != 0 ? ResultTable.LengthOf(run) : null, steps));
                }
            }
            var nodes = EvidenceCoverage.Measure(targets, trials.SelectMany(t => t.Steps), lost);
            var edges = EvidenceCoverage.Measure(branches, branchHits ?? Array.Empty<string>(), lost || (branches != null && branchHits == null));
            bool partial = filter != ResultFilter.All || lost || session.IsUnsaved || trials.Count == 0 ||
                trials.Any(t => t.Verdict is "NotRun" or "Incomplete" or "Stopped" or "Unchecked") ||
                nodes.Percent != 100 || (branches != null && edges.Percent != 100);
            return new EvidenceReport(session.Profile.Id, session.Mode.Id, session.CreatedAt, filter.ToString(),
                partial, scenarios.Length, trials, nodes, edges, includeDetails ? ResultTable.CsvRows(session, filter) : Array.Empty<IReadOnlyList<string?>>())
            {
                ProfileVersion=session.Profile.Version,
                Groups=scenarios.ToDictionary(s=>s.Id,s=>s.Group,StringComparer.Ordinal)
            };
        }
    }
}
