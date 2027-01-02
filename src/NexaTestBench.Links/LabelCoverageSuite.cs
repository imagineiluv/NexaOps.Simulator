using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    public sealed record CoverageCase(string CaseId,int Round,string? WrongCode,string Status,string Reason,
        string Preconditions,string Input,string Expected,int ExpectedRemaining,int CaseTimeoutSeconds,string Postcondition,
        IReadOnlyList<string> ExpectedPath,IReadOnlyList<string> ActualPath,IReadOnlyList<string> ExpectedBranches,IReadOnlyList<string> ObservedBranches) { public bool PathTruncated { get; init; } }
    public sealed record CoverageAttempt(string CaseId,int Round,int Attempt,string RequestId,string RunId,string Status,string Reason,
        string? Actual,int? Remaining,IReadOnlyList<string> ActualPath) { public bool PathTruncated { get; init; } }
    public sealed record CoverageReport(string PlanFingerprint,int Seed,int Rounds,int TimeoutSeconds,
        IReadOnlyList<CoverageCase> Cases,IReadOnlyList<CoverageAttempt> Attempts)
    {
        public string Scope => "Synthetic label loopback only; no equipment execution. Session-memory ledger.";
        public int Executed => Attempts.Select(a=>(a.CaseId,a.Round)).Distinct().Count();
        public int Passed => Count("passed");
        public int Failed => Count("failed");
        public int NotRun => Count("not-run");
        public int Interrupted => Count("interrupted");
        public int Excluded => Count("excluded");
        public int Unsupported => Count("unsupported");
        public int Unverified => Cases.Count-Passed;
        public int FailedAttempts => Attempts.Count(a=>a.Status=="failed");
        private int Count(string s)=>Cases.Count(c=>c.Status==s);
    }

    public sealed class LabelCoverageSession
    {
        // The bounded ledger must fit the MCP response envelope, even after repeated requests.
        private const int MaxRounds=2, MaxAttempts=3, MaxRequests=12, MaxObservedNodes=8;
        private readonly LabelSuite suite;
        private readonly object gate=new();
        private readonly string fingerprint;
        private readonly int seed, rounds, timeout;
        private readonly List<CoverageCase> cases=new();
        private readonly List<CoverageAttempt> attempts=new();
        private readonly Dictionary<string,(string Selection,CoverageReport Report)> receipts=new();
        private bool running;
        private static IReadOnlyList<string> Frozen(IEnumerable<string> values)=>Array.AsReadOnly(values.ToArray());
        private static readonly IReadOnlyList<string> Empty=Frozen(Array.Empty<string>());
        private readonly Dictionary<string,LabelCase> definitions;
        private readonly Dictionary<string,string> nodes;

        private LabelCoverageSession(Profile source,int seed,int rounds,int timeout,IEnumerable<string> exclude)
        {
            if (rounds<1||rounds>MaxRounds||timeout<10||timeout>120) throw new ArgumentException("Rounds must be 1-2; timeout must be 10-120 seconds.");
            if (source.NativeMapBindings!=null || source.FlowLocalOnly || source.Written.Length>65536)
                throw new ArgumentException("Use a bounded inline synthetic label profile.");
            var profile=ProfileFile.Read(source.Written).Profile??throw new ArgumentException("Invalid label profile.");
            suite=new LabelSuite(profile);
            this.seed=seed; this.rounds=rounds; this.timeout=timeout;
            definitions=LabelSuite.Cases.Concat(LabelSuite.ExtendedCases)
                .ToDictionary(c=>c.Id,c=>c with {Path=c.Path.ToArray()},StringComparer.Ordinal);
            var excluded=exclude.ToArray();
            if (excluded.Length!=excluded.Distinct(StringComparer.Ordinal).Count()||excluded.Any(id=>!definitions.ContainsKey(id)))
                throw new ArgumentException("Invalid or duplicate excluded case.");
            var sorted=excluded.OrderBy(id=>id,StringComparer.Ordinal).ToArray();
            fingerprint=Hash("label-coverage/1|"+Hash(profile.Written)+"|"+seed.ToString(CultureInfo.InvariantCulture)+"|"+rounds+"|"+timeout+"|"+string.Join(",",sorted));
            var normal=definitions["normal"].Path;
            var reconnect=definitions["reconnect"].Path;
            nodes=new(StringComparer.Ordinal) {
                [normal[0]]="print", [normal[1]]="read", [normal[2]]="match",
                [definitions["misread"].Expected]="mismatch",
                [definitions["no-read"].Expected]="no-read",
                [definitions["timeout"].Expected]="timeout",
                [reconnect[1]]="disconnect",[reconnect[2]]="reconnect"
            };
            for(int r=1;r<=rounds;r++)
                foreach(var c in definitions.Values)
                {
                    var path=Frozen(c.Path.Select(n=>nodes[n]));
                    bool skip=sorted.Contains(c.Id);
                    string? wrong=c.Id=="misread"?"SYN-"+Hash(seed.ToString(CultureInfo.InvariantCulture)+"|"+r).Substring(0,12):null;
                    if(wrong==suite.PrintedCode)wrong+="-X";
                    cases.Add(new(c.Id,r,wrong,skip?"excluded":"not-run",skip?"Explicit plan exclusion.":"Not attempted.",
                        "Fresh local printer and reader; no retained labels.",string.Join(" > ",path),nodes[c.Expected],c.Remaining,10,
                        "Check final remaining labels and label identity against immutable case.",path,Empty,Branches(path),Empty));
                }
            foreach(var item in new[]{"sensor-stuck","interlock","boundary","alarm-recovery","plc-seeded-fault","secs-seeded-fault"})
                cases.Add(new(item,0,null,"unsupported","Not implemented by this isolated label suite; requires separate reviewed protocol expectation.",
                    "", "", "",0,0,"",Empty,Empty,Empty,Empty));
        }

        public static LabelCoverageSession Create(Profile profile,int seed,int rounds,int timeoutSeconds,IEnumerable<string> excludedIds)
            =>new(profile,seed,rounds,timeoutSeconds,excludedIds);

        private static string Hash(string value)
        {
            using var sha=SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","").ToLowerInvariant();
        }

        private static IReadOnlyList<string> Branches(IReadOnlyList<string> path)=>Frozen(
            Enumerable.Range(1,Math.Max(0,path.Count-1)).Select(i=>path[i-1]+">"+path[i]));
        public CoverageReport View()
        {
            lock(gate)return new(fingerprint,seed,rounds,timeout,Array.AsReadOnly(cases.ToArray()),Array.AsReadOnly(attempts.ToArray()));
        }
        public Task<CoverageReport> RunAsync(string hash,string request,string selection,CancellationToken stop)
            =>RunWithAsync(hash,request,selection,suite.RunAsync,stop);
        internal async Task<CoverageReport> RunWithAsync(string hash,string request,string selection,
            Func<string,string?,CancellationToken,Task<LabelEvidence>> runner,CancellationToken stop)
        {
            if(hash!=fingerprint || !Guid.TryParseExact(request,"N",out var key) || key.ToString("N")!=request ||
                selection is not ("initial" or "failed" or "untested"))throw new ArgumentException("Invalid coverage identity or selection.");
            int[] selected;
            lock(gate)
            {
                if(receipts.TryGetValue(request,out var receipt))
                {
                    if(receipt.Selection!=selection)throw new ArgumentException("Conflicting request ID.");
                    return receipt.Report;
                }
                if(running)throw new InvalidOperationException("Coverage execution already active.");
                if(receipts.Count>=MaxRequests)throw new InvalidOperationException("Request ledger capacity reached.");
                if(selection=="initial"&&receipts.Count!=0)throw new ArgumentException("Initial run already requested; choose explicit retest.");
                if(selection!="initial"&&receipts.Count==0)throw new ArgumentException("Initial run required.");
                selected=Enumerable.Range(0,cases.Count).Where(i=>{
                    var c=cases[i];
                    bool match=selection=="failed"?c.Status=="failed":selection=="initial"?c.Status=="not-run":
                        c.Status is "not-run" or "interrupted";
                    return match&&attempts.Count(a=>a.CaseId==c.CaseId&&a.Round==c.Round)<MaxAttempts;
                }).ToArray();
                running=true;
            }
            try
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(TimeSpan.FromSeconds(timeout));
                foreach(int i in selected)
                {
                    if(limit.IsCancellationRequested)break;
                    var c=cases[i]; var def=definitions[c.CaseId];
                    string status="failed",reason="Unexpected runner evidence.",runId=Guid.NewGuid().ToString("N");
                    string? actual=null; int? remaining=null; IReadOnlyList<string> path=Empty; bool truncated=false;
                    try
                    {
                        var evidence=await runner(c.CaseId,c.WrongCode,limit.Token).ConfigureAwait(false);
                        // Never manufacture a branch: project only the states the runner actually observed.
                        truncated=evidence.Path.Length>MaxObservedNodes;
                        path=Frozen(evidence.Path.Take(MaxObservedNodes).Select(n=>nodes.TryGetValue(n,out var node)?node:"unmatched"));
                        actual=nodes.TryGetValue(evidence.Actual,out var final)?final:"unmatched";
                        remaining=evidence.Remaining;
                        bool identity=Guid.TryParseExact(evidence.RunId,"N",out _)&&
                            !attempts.Any(a=>a.RunId==evidence.RunId);
                        if(identity)runId=evidence.RunId;
                        if(limit.IsCancellationRequested){status="interrupted";reason="Run canceled or deadline elapsed before verification.";}
                        else if(truncated){reason="Observed path exceeds evidence limit; retained prefix only, no verified outcome.";}
                        else if(identity&&evidence.Id==c.CaseId&&evidence.Passed&&evidence.Path.SequenceEqual(def.Path)&&
                            evidence.Actual==def.Expected&&evidence.Remaining==def.Remaining)
                        {status="passed";reason="Observed path, outcome and remaining labels match isolated expectation.";}
                    }
                    catch(OperationCanceledException){status="interrupted";reason="Canceled or bounded case timeout; no verified outcome.";}
                    catch(Exception ex) when(ex is System.IO.IOException||ex is System.Net.Sockets.SocketException||ex is InvalidOperationException||ex is TimeoutException||ex is ArgumentException)
                    {reason="Synthetic runner failed before verified outcome.";}
                    lock(gate)
                    {
                        int attempt=attempts.Count(a=>a.CaseId==c.CaseId&&a.Round==c.Round)+1;
                        attempts.Add(new(c.CaseId,c.Round,attempt,request,runId,status,reason,actual,remaining,path){PathTruncated=truncated});
                        cases[i]=c with {Status=status,Reason=reason,ActualPath=path,ObservedBranches=Branches(path),PathTruncated=truncated};
                    }
                }
                lock(gate)
                {
                    var report=View(); receipts.Add(request,(selection,report)); return report;
                }
            }
            finally{lock(gate)running=false;}
        }
    }
}
