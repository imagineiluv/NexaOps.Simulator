using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.ConsoleHost
{
    /// <summary>Per-MCP-host synthetic coverage plans; never opens external links or writes a profile.</summary>
    internal sealed class CoverageMcp
    {
        private readonly bool execution;
        private readonly object gate=new();
        private readonly Dictionary<string,LabelCoverageSession> plans=new(StringComparer.Ordinal);
        private readonly Dictionary<string,(string Plan,string Selection)> requests=new(StringComparer.Ordinal);
        public CoverageMcp(bool execution=false)=>this.execution=execution;

        private static string String(JsonObject args,string key)
            =>args[key] is JsonValue v&&v.TryGetValue<string>(out var s)&&s!=null?s:throw new ArgumentException("Expected string: "+key);
        private static int Integer(JsonObject args,string key)
            =>args[key] is JsonValue v&&v.TryGetValue<int>(out int n)?n:throw new ArgumentException("Expected integer: "+key);
        private static bool Confirmed(JsonObject args,string key)
            =>args[key] is JsonValue v&&v.TryGetValue<bool>(out bool b)&&b;
        private static void Keys(JsonObject args,params string[] allowed)
        {
            if(args.Any(p=>!allowed.Contains(p.Key,StringComparer.Ordinal)))throw new ArgumentException("Unknown coverage input member.");
        }

        public object Call(string name,JsonObject args,CancellationToken stop)
        {
            if(name=="tb_coverage_plan")
            {
                Keys(args,"json","seed","rounds","timeoutSeconds","excludeCaseIds");
                string json=String(args,"json");
                if(json.Length>65536)throw new ArgumentException("Inline profile exceeds coverage limit.");
                string[] exclusions=Array.Empty<string>();
                if(args.ContainsKey("excludeCaseIds"))
                {
                    if(args["excludeCaseIds"] is not JsonArray a || a.Count>8)throw new ArgumentException("Invalid exclusions.");
                    exclusions=a.Select(n=>n is JsonValue v&&v.TryGetValue<string>(out var value)&&value!=null?
                        value:throw new ArgumentException("Invalid exclusion ID.")).ToArray();
                }
                var profile=ProfileFile.Read(json).Profile??throw new ArgumentException("Invalid synthetic label profile.");
                var session=LabelCoverageSession.Create(profile,Integer(args,"seed"),Integer(args,"rounds"),Integer(args,"timeoutSeconds"),exclusions);
                var view=session.View();
                lock(gate)
                {
                    if(plans.TryGetValue(view.PlanFingerprint,out var existing))return existing.View();
                    if(plans.Count>=16)throw new InvalidOperationException("Coverage plan capacity reached for this session.");
                    plans.Add(view.PlanFingerprint,session);
                }
                return view;
            }
            if(name is not ("tb_coverage_run" or "tb_coverage_retest"))throw new ArgumentException("Unknown coverage tool.");
            if(!execution)throw new InvalidOperationException("Synthetic execution requires the host's explicit execution permission.");
            string selection;
            if(name=="tb_coverage_run")
            {
                Keys(args,"planFingerprint","requestId","confirm","resetConfirmed");
                selection="initial";
            }
            else
            {
                Keys(args,"planFingerprint","requestId","confirm","resetConfirmed","selection");
                selection=String(args,"selection");
                if(selection is not ("failed" or "untested"))throw new ArgumentException("Choose failed or untested.");
            }
            if(!Confirmed(args,"confirm")||!Confirmed(args,"resetConfirmed"))
                throw new ArgumentException("Explicit execution and isolated reset confirmation both required.");
            string fingerprint=String(args,"planFingerprint"),request=String(args,"requestId");
            if(!Guid.TryParseExact(request,"N",out var id)||id.ToString("N")!=request)throw new ArgumentException("Invalid request ID.");
            LabelCoverageSession plan;
            lock(gate)
            {
                if(!plans.TryGetValue(fingerprint,out var existing))throw new ArgumentException("Unknown or stale coverage plan.");
                plan=existing;
                if(requests.TryGetValue(request,out var prior))
                {
                    if(prior.Plan!=fingerprint||prior.Selection!=selection)throw new ArgumentException("Conflicting request ID.");
                }
                else
                {
                    if(requests.Count>=192)throw new InvalidOperationException("Coverage request capacity reached.");
                    requests.Add(request,(fingerprint,selection));
                }
            }
            return plan.RunAsync(fingerprint,request,selection,stop).GetAwaiter().GetResult();
        }
    }
}
