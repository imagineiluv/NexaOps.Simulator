using System;
using System.Linq;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    public sealed record CycleConditions(string Scenario, string InputId, int? Seed, int? Load, int? Repetitions, string Method);
    public sealed record CycleBatch(string Schema, string Version, CycleConditions Conditions, bool? FunctionalPass, CycleTrace[] Runs);
    public sealed record CycleStats(string Version, bool? FunctionalPass, int Count, int Timed, int Failed, int Cancelled,
        int Incomplete, int Excluded, double? MedianUs);
    public sealed record CycleComparison(CycleStats Baseline, CycleStats Candidate, string[] Limitations, double? ChangePercent)
    {
        public static CycleAnalysis[] AnalyzeBatch(CycleBatch batch)
        {
            bool Valid(string id) => id is { Length: >0 and <=96 } &&
                id.All(c=>char.IsLetterOrDigit(c) || c is '-' or '_' or '.');
            if (batch.Schema!="nexa-cycle-batch/1" || !Valid(batch.Version) ||
                batch.Conditions is not CycleConditions c || !Valid(c.Scenario) || !Valid(c.InputId) ||
                c.Seed==null || c.Load is null or <=0 || c.Repetitions is null or <=0 or >128 ||
                c.Method!="median" || batch.Runs is not { Length: <=128 }) throw new ArgumentException();
            return batch.Runs.Select(CycleAnalysis.Analyze).ToArray();
        }

        public static CycleComparison Compare(CycleBatch baseline, CycleBatch candidate)
        {
            CycleStats Measure(CycleBatch batch)
            {
                var runs=AnalyzeBatch(batch);
                var times=runs.Where(r=>r.Eligible && r.ElapsedUs>0).Select(r=>r.ElapsedUs).OrderBy(t=>t).ToArray();
                int n=times.Length;
                double? median=n==0 ? null : (times[(n-1)/2]+times[n/2])/2d;
                return new CycleStats(batch.Version,batch.FunctionalPass,runs.Length,n,
                    runs.Count(r=>r.Verdict is "Timeout" or "Fail"),runs.Count(r=>r.Verdict=="Cancelled"),
                    runs.Count(r=>r.Verdict=="Incomplete"),runs.Count(r=>r.Verdict=="Pass" && (!r.Eligible || r.ElapsedUs==0)),median);
            }
            var a=Measure(baseline);
            var b=Measure(candidate);
            var reasons=new System.Collections.Generic.List<string>();
            if (baseline.Conditions!=candidate.Conditions) reasons.Add("conditions_mismatch");
            void Check(CycleStats stats,CycleConditions conditions,string side)
            {
                if (stats.FunctionalPass!=true) reasons.Add(side+(stats.FunctionalPass==false?"_functional_failure":"_functional_unknown"));
                if (stats.Failed>0) reasons.Add(side+"_trial_failure");
                if (stats.Count!=conditions.Repetitions || stats.Timed!=stats.Count || stats.Timed<3)
                    reasons.Add(side+"_insufficient_data");
            }
            Check(a,baseline.Conditions,"baseline");
            Check(b,candidate.Conditions,"candidate");
            return new CycleComparison(a,b,reasons.ToArray(),reasons.Count==0 ? (b.MedianUs-a.MedianUs)*100/a.MedianUs : null);
        }
    }
}
