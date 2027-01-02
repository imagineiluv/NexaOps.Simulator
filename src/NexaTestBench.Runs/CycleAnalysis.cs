using System;
using System.Collections.Generic;
using System.Linq;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    public sealed record CycleRow(string Id, string Device, string Kind, long StartUs, long EndUs,
        long DurationUs, long ReadyDelayUs, long JoinWaitUs, bool OnCriticalPath, string[] After);
    public sealed record CycleAnalysis(string Verdict, long ElapsedUs, long? SimulatedUs, bool Eligible,
        string[] CriticalPath, CycleRow[] Timeline)
    {
        public static CycleAnalysis Analyze(CycleTrace trace)
        {
            const long limit = 9007199254740991L;
            bool Valid(string id) => id is { Length: >0 and <=48 } &&
                id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.');
            if (trace.Schema != "nexa-cycle/1" || trace.Segments is not { Length: >0 and <=128 } ||
                trace.SimulatedUs is <0 or >limit ||
                trace.Verdict is not ("Pass" or "Fail" or "Timeout" or "Cancelled" or "Incomplete"))
                throw new ArgumentException();
            var rows = new Dictionary<string,CycleRow>(StringComparer.Ordinal);
            var parent = new Dictionary<string,string?>();
            CycleRow? last = null;
            // Require causal order, including for zero-duration events. Never infer dependencies from timestamps.
            foreach (var segment in trace.Segments)
            {
                if (segment == null || !Valid(segment.Id) || !Valid(segment.Device) || rows.ContainsKey(segment.Id) ||
                    segment.Kind is not ("Processing" or "Communication" or "Retry" or "Synchronization" or "Pause" or "Warmup") ||
                    segment.StartUs is not long start || segment.EndUs is not long end || start < 0 || end < start || end > limit ||
                    segment.After is not { Length: <=32 } || segment.After.Distinct().Count() != segment.After.Length ||
                    segment.After.Any(id => !Valid(id) || !rows.ContainsKey(id)))
                    throw new ArgumentException();
                var predecessors = segment.After.Select(id => rows[id]).OrderByDescending(r => r.EndUs)
                    .ThenBy(r => r.Id, StringComparer.Ordinal).ToArray();
                var blocker = predecessors.FirstOrDefault();
                long ready = blocker?.EndUs ?? 0;
                if (ready > start) throw new ArgumentException();
                var row = new CycleRow(segment.Id,segment.Device,segment.Kind,start,end,end-start,start-ready,
                    predecessors.Length > 1 ? ready - predecessors.Last().EndUs : 0,false,segment.After);
                rows.Add(segment.Id,row);
                parent.Add(segment.Id,blocker?.Id);
                if (last == null || end > last.EndUs || (end == last.EndUs && start >= last.StartUs)) last = row;
            }
            var path = new List<string>();
            for (string? id = last!.Id; id != null; id = parent[id]) path.Add(id);
            path.Reverse();
            var critical = new HashSet<string>(path);
            var timeline = trace.Segments.Select(s => rows[s.Id] with { OnCriticalPath = critical.Contains(s.Id) })
                .OrderBy(r => r.StartUs).ToArray();
            // A pause on another branch may still distort the observed schedule.
            bool eligible = trace.Verdict == "Pass" && !timeline.Any(r => r.Kind is "Pause" or "Warmup");
            return new CycleAnalysis(trace.Verdict,last.EndUs,trace.SimulatedUs,eligible,path.ToArray(),timeline);
        }
    }
}
