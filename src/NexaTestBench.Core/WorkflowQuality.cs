using System;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NexaEmulator.Workflows;

namespace NexaTestBench.Core {

public static class WorkflowQuality
{
    public sealed record Finding(string Rule,string Severity,string[] Nodes,string Reason);
    public sealed record Report(string Runner,int SubflowCount,int InterlockCount,Finding[] Findings,bool Truncated,string Limits,bool Executed,bool Saved);
    public static Report Check(string json,CancellationToken token,string? interlocks = null,string? subflows = null)
    {
        token.ThrowIfCancellationRequested();
        if (json.Length > 1024*1024) throw new ArgumentException("Workflow is too large.");
        var root = JsonNode.Parse(json)!.AsObject();
        var graph = (root["graph"] ?? root).AsObject();
        var nodes = graph["nodes"]!.AsArray();
        var links = graph["edges"]!.AsArray();
        if (nodes.Count is 0 or >256 || links.Count>1024) throw new ArgumentException("Expected 1–256 nodes and up to 1024 edges.");
        string Text(JsonNode? obj,string key) => (string?)obj?[key] ?? "";
        var known = new Dictionary<string,JsonNode>();
        var edges = new List<(string From,string Port,string To)>();
        var findings = new List<Finding>();
        bool truncated=false;
        int encodedFindingBytes=0;
        void Add(string rule,string severity,string reason,params string[] ids)
        {
            if(truncated)return;
            var finding=new Finding(rule,severity,ids,reason);
            // Keep room for the JSON envelope and scope text inside the local MCP result limit.
            // A finding is never silently shortened; an omitted tail is explicitly partial.
            int bytes=JsonSerializer.SerializeToUtf8Bytes(finding).Length+1;
            if(findings.Count>=200||encodedFindingBytes+bytes>48000){truncated=true;return;}
            findings.Add(finding);encodedFindingBytes+=bytes;
        }
        foreach (var n in nodes)
        {
            string id = Text(n,"id");
            if (string.IsNullOrWhiteSpace(id) || id.Length>128 || known.ContainsKey(id))
                throw new ArgumentException("Use unique, nonempty workflow IDs.");
            known.Add(id,n!);
        }
        foreach (var e in links)
        {
            var from = Text(e!["from"],"nodeId");
            var to = Text(e["to"],"nodeId");
            var port = Text(e["from"],"portId");
            if (!known.ContainsKey(from) || !known.ContainsKey(to))
                Add("PLC.EDGE","error","Missing endpoint on "+Text(e,"id"),from,to);
            else edges.Add((from,port,to));
        }
        var outgoing = edges.ToLookup(e=>e.From);
        var targets = edges.Select(e=>e.To).ToHashSet();
        var starts = known.Keys.Where(id=>!targets.Contains(id)).ToArray();
        HashSet<string> Reach(IEnumerable<string> seeds)
        {
            var seen = new HashSet<string>(seeds);
            var queue = new Queue<string>(seen);
            while (queue.TryDequeue(out var current))
                foreach (var e in outgoing[current]) if (seen.Add(e.To)) queue.Enqueue(e.To);
            return seen;
        }
        var reachable = Reach(starts);
        var writers = new Dictionary<string,HashSet<string>>();
        var parallelInRegions=new Dictionary<string,Func<string,string,bool>>(StringComparer.Ordinal);
        string Region(string id)=>id.Contains('/')?id.Substring(0,id.LastIndexOf('/')+1):"";
        static bool WriteKind(string type)=>type is "plc.write" or "plc.copy" or "plc.add" or "plc.toggle" or "plc.pulse" or "plc.ramp";
        static bool Fixed(string value)=>value.Length>0&&!value.Contains('{')&&!value.Contains('}');
        bool Overlap(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||
            a.StartsWith(b+".",StringComparison.OrdinalIgnoreCase)||b.StartsWith(a+".",StringComparison.OrdinalIgnoreCase);
        HashSet<string> WriteTargets(JsonNode? props,string type)
        {
            string tag=Text(props,"tag").Trim(),item=Text(props,"item").Trim(),list=Text(props,"writes");
            var writes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(Fixed(tag)&&(item.Length==0||Fixed(item))&&(type!="plc.write"||string.IsNullOrWhiteSpace(list)||item.Length>0||props?["value"]!=null))
                writes.Add(tag+(item.Length>0?"."+item:""));
            if(type=="plc.write")
                foreach(Match m in Regex.Matches(list,@"(?:^|[;\n])\s*([\w]+(?:\.[\w]+)?)\s*=",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                {
                    string target=m.Groups[1].Value;
                    if(!target.Contains('.')&&tag.Length>0){if(!Fixed(tag))continue;target=tag+"."+target;}
                    writes.Add(target);
                }
            return writes;
        }
        void AnalyzeRegion(string[] region,JsonNode? document)
        {
            token.ThrowIfCancellationRequested();
            var local=new HashSet<string>(region,StringComparer.Ordinal);
            var links=edges.Where(e=>local.Contains(e.From)&&local.Contains(e.To)).ToList();
            var next=links.ToLookup(e=>e.From);
            var targetsIn=links.Select(e=>e.To).ToHashSet();
            var roots=region.Where(id=>!targetsIn.Contains(id)).ToArray();
            HashSet<string> Follow(IEnumerable<string> seed)
            {
                var visited=new HashSet<string>(seed);var queue=new Queue<string>(visited);
                while(queue.TryDequeue(out var id))
                {
                    token.ThrowIfCancellationRequested();
                    foreach(var e in next[id])if(visited.Add(e.To))queue.Enqueue(e.To);
                }
                return visited;
            }
            var reach=Follow(roots);
            var descendants=region.ToDictionary(id=>id,id=>Follow(next[id].Select(e=>e.To)));
            var branchNodes=region.Select(id=>new BranchJoins.Node(id,next[id].Select(e=>e.Port).Distinct().Count()>1,Text(known[id],"joinPolicy")=="any")).ToList();
            var requiredPorts=new Dictionary<string,Dictionary<string,string>>();
            foreach(var join in BranchJoins.Find(branchNodes,links,requiredPorts))
                Add("PLC.JOIN","error",$"All-input join waits for exclusive outputs {join.Port} and {join.OtherPort}. Review joinPolicy.",join.Branch,join.Node);
            var waits=new Dictionary<string,string>();
            var reported=new HashSet<string>();
            var trigger=document?["metadata"]?["extensions"]?["nexa.plcemu"]?["trigger"];
            string reqTag=Text(trigger,"tag").Trim(),reqItem=Text(trigger,"item").Trim();
            string requestSignal=reqTag+(reqItem.Length>0?"."+reqItem:"");
            bool requestTrigger=Text(trigger,"on")=="write"&&Fixed(reqTag)&&Text(trigger,"op")=="eq"&&trigger?["value"]?.ToString()=="1";
            foreach(var id in region)
            {
                token.ThrowIfCancellationRequested();
                var node=known[id];var props=node["properties"];string type=Text(node,"typeId");
                if(!reach.Contains(id))Add("PLC.UNREACHABLE","error","No path from any root node.",id);
                else if(region.Length>1&&!targetsIn.Contains(id)&&!next[id].Any())Add("PLC.ISOLATED","warning","Independent root runs without an ordering edge.",id);
                if(descendants[id].Contains(id)&&!reported.Contains(id))
                {
                    var cycle=descendants[id].Where(x=>descendants[x].Contains(id)).ToHashSet();
                    reported.UnionWith(cycle);
                    if(!cycle.Any(x=>next[x].Any(e=>!cycle.Contains(e.To))))Add("PLC.NO_EXIT","warning","Cycle has no outgoing edge. Verify termination.",cycle.Order().ToArray());
                }
                if(type=="plc.wait")
                {
                    if(!next[id].Any(e=>e.Port=="timeout"))Add("PLC.TIMEOUT","review","No timeout branch. Verify safe termination or add recovery.",id);
                    string tag=Text(props,"tag").Trim(),item=Text(props,"item").Trim();
                    if(Fixed(tag)&&(item.Length==0||Fixed(item))&&Text(props,"accept")!="written"&&string.IsNullOrWhiteSpace(Text(props,"also")))
                        waits[id]=tag+(item.Length>0?"."+item:"");
                    if(props?["timeoutMs"]!=null && int.TryParse(props["timeoutMs"]!.ToString(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int timeout)&&timeout<0)
                        Add("PLC.WAIT_BOUND","review","Negative timeout may leave an indefinite or invalid wait. Verify bounded termination.",id);
                }
                if(type=="delay"&&props?["ms"]!=null&&int.TryParse(props["ms"]!.ToString(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int ms))
                {
                    if(ms<0||(props["maxMs"]!=null&&int.TryParse(props["maxMs"]!.ToString(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int max)&&max<ms))
                        Add("PLC.DELAY_BOUND","review","Delay is indefinite or its maximum is below its minimum. Verify finite valid bounds.",id);
                }
                if(type=="flow.repeat"&&string.IsNullOrWhiteSpace(Text(props,"items"))&&props?["count"]!=null&&
                    int.TryParse(props["count"]!.ToString(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int count)&&
                    (count<0||count>100000||(count==0&&string.IsNullOrWhiteSpace(Text(props,"while")))))
                    Add("PLC.REPEAT_BOUND","review","Repeat count is outside the engine limit or zero without a termination condition.",id);
                if(WriteKind(type))writers[id]=WriteTargets(props,type);
            }
            bool Parallel(string a,string b)=>reach.Contains(a)&&reach.Contains(b)&&!descendants[a].Contains(b)&&!descendants[b].Contains(a)&&
                !(requiredPorts.TryGetValue(a,out var left)&&requiredPorts.TryGetValue(b,out var right)&&left.Any(p=>right.TryGetValue(p.Key,out var port)&&port!=p.Value));
            // Retain the local ordering proof for cross-call hazards at the first divergent call site.
            if(region.Length>0)parallelInRegions[Region(region[0])]=Parallel;
            var ids=region.Where(writers.ContainsKey).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            for(int i=0;i<ids.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                for(int j=i+1;j<ids.Length&&!truncated;j++)
                {
                    string a=ids[i],b=ids[j];if(!Parallel(a,b))continue;
                    string? signal=writers[a].FirstOrDefault(x=>writers[b].Any(y=>Overlap(x,y)));
                    if(signal!=null)Add("PLC.WRITE_RACE","review","Unordered writes to overlapping signal "+signal+". Confirm alias, branch exclusivity or serialize.",a,b);
                }
            }
            // Only the matched output can create a reciprocal normal-path dependency; a timeout-only producer breaks that assumption.
            var producerRegions=waits.Keys.ToDictionary(wait=>wait,wait=>
            {
                var matched=Follow(next[wait].Where(e=>e.Port=="matched").Select(e=>e.To));
                var timed=Follow(next[wait].Where(e=>e.Port=="timeout").Select(e=>e.To));
                return ids.Where(w=>matched.Contains(w)&&!timed.Contains(w)).ToArray();
            });
            string? Producer(string wait,string signal)=>producerRegions[wait].FirstOrDefault(w=>writers[w].Contains(signal));
            foreach(var (a,x) in waits)
            {
                token.ThrowIfCancellationRequested();
                foreach(var (b,y) in waits)
                {
                    if(truncated)break;
                    if(string.CompareOrdinal(a,b)>=0||!Parallel(a,b)||x.Equals(y,StringComparison.OrdinalIgnoreCase))continue;
                    if(Producer(a,y) is string wy&&Producer(b,x) is string wx&&wx!=wy)
                        Add("PLC.MUTUAL_WAIT","review",$"Each side may need the other's matched-path write ({x}, {y}). Check external producers.",a,wy,b,wx);
                }
            }
            if(requestTrigger)
            {
                var resets=ids.Where(id=>Text(known[id],"typeId")=="plc.write"&&
                    known[id]["properties"]?["value"]?.ToString()=="0"&&writers[id].Any(s=>Overlap(requestSignal,s))).ToArray();
                foreach(var id in region.Where(id=>Text(known[id],"typeId")=="plc.wait"))
                {
                    var matched=Follow(next[id].Where(e=>e.Port=="matched").Select(e=>e.To));
                    var timeout=Follow(next[id].Where(e=>e.Port=="timeout").Select(e=>e.To));
                    var expected=resets.Where(matched.Contains).ToArray();
                    if(expected.Length==0)continue;
                    // Reachability is only evidence of a possible reset, not proof of all-path recovery.
                    if(!expected.Any(timeout.Contains))
                        Add("PLC.RECOVERY_PATH","review","Timeout bypasses an explicit matched-path reset of request "+requestSignal+". Verify recovery or accepted retained request.",new[]{id}.Concat(expected).ToArray());
                }
            }
        }
        AnalyzeRegion(known.Keys.ToArray(),root);
        int subflowCount = 0;
        var entries = new HashSet<(string From,string To)>();
        if (subflows != null)
        {
            if (subflows.Length>1024*1024 || JsonNode.Parse(subflows) is not JsonArray library ||
                library.Count is 0 or >32 || known.Keys.Any(id=>id.Contains('/')))
                throw new ArgumentException("Use 1–32 subflows and slash-free node IDs.");
            subflowCount = library.Count;
            var definitions = library.Select(n=>n!.AsObject()).Append(root).ToArray();
            string Identity(JsonObject doc) => Text(doc["metadata"],"id");
            if (definitions.Any(d=>string.IsNullOrWhiteSpace(Identity(d))) ||
                definitions.Select(Identity).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=definitions.Length)
                throw new ArgumentException("Expected unique workflow metadata IDs.");
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase){Identity(root)};
            void Expand(string caller)
            {
                token.ThrowIfCancellationRequested();
                var call = known[caller];
                string kind = Text(call,"typeId");
                if (kind is not ("flow.call" or "flow.repeat")) return;
                string key = Text(call["properties"],"workflow").Trim();
                var matches = definitions.Where(d=>Identity(d).Equals(key,StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length==0 && key.Length!=0)
                    matches=definitions.Where(d=>Text(d["metadata"],"name").Equals(key,StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length!=1 || key.Contains('{'))
                {
                    Add("PLC.CALL_UNKNOWN","review","Missing, dynamic or ambiguous call target.",caller);
                    return;
                }
                var child=matches[0];
                if (active.Count>8 || !active.Add(Identity(child)))
                {
                    Add("PLC.CALL_DEPTH","review","Recursive call or call depth exceeds eight.",caller);
                    return;
                }
                var body = child["graph"] ?? child;
                var local = new HashSet<string>();
                var roots = new HashSet<string>();
                foreach (var node in body["nodes"]!.AsArray())
                {
                    string name = Text(node,"id"), id = caller+"/"+name;
                    if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || id.Length>256 ||
                        known.Count>=512 || known.ContainsKey(id)) throw new ArgumentException("Invalid subflow node or expanded graph exceeds 512 nodes.");
                    known.Add(id,node!);local.Add(id);
                    roots.Add(id);

                }
                foreach (var link in body["edges"]!.AsArray())
                {
                    string from=caller+"/"+Text(link!["from"],"nodeId"), to=caller+"/"+Text(link["to"],"nodeId");
                    if (!local.Contains(from) || !local.Contains(to) || edges.Count>=2048)
                        throw new ArgumentException("Invalid child connection or expanded graph exceeds 2048 edges.");
                    edges.Add((from,Text(link["from"],"portId"),to));
                    roots.Remove(to);
                }
                if (roots.Count==0) Add("PLC.CALL_ENTRY","warning","Subflow has no entry node.",caller);
                foreach (var start in roots)
                {
                    if (edges.Count>=2048) throw new ArgumentException("Expanded graph exceeds 2048 edges.");
                    edges.Add((caller,"@enter",start));
                    entries.Add((caller,start));
                }
                AnalyzeRegion(local.ToArray(),child);
                foreach (var id in local) Expand(id);
                active.Remove(Identity(child));
            }
            foreach (var id in known.Keys.ToArray()) Expand(id);
            outgoing = edges.ToLookup(e=>e.From);
            reachable = Reach(starts);
        }
        // Compare writes in separate expanded regions at their first divergent ancestor.
        // Sequential calls and mutually exclusive branches are not parallel. No alias/model execution is inferred.
        if(subflowCount>0)
        {
            var allWrites=writers.Keys.OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            for(int i=0;i<allWrites.Length&&!truncated;i++)
            {
                token.ThrowIfCancellationRequested();
                for(int j=i+1;j<allWrites.Length&&!truncated;j++)
                {
                    string a=allWrites[i],b=allWrites[j];if(Region(a)==Region(b))continue;
                    var left=a.Split('/');var right=b.Split('/');int n=0;
                    while(n<left.Length&&n<right.Length&&left[n]==right[n])n++;
                    if(n==left.Length||n==right.Length)continue;
                    string regionScope=n==0?"":string.Join("/",left.Take(n))+"/";
                    if(!parallelInRegions.TryGetValue(regionScope,out var parallel)||!parallel(regionScope+left[n],regionScope+right[n]))continue;
                    var signal=writers[a].FirstOrDefault(x=>writers[b].Any(y=>Overlap(x,y)));
                    if(signal!=null)Add("PLC.WRITE_RACE","review","Unordered call paths may write overlapping signal "+signal+". Confirm call scheduling, alias or serialize.",a,b);
                }
            }
        }
        int interlockCount = 0;
        string scope = "No interlock specification supplied.";
        if (interlocks != null)
        {
            if (interlocks.Length>32768) throw new ArgumentException("Interlock specification exceeds 32 KiB.");
            var spec = JsonNode.Parse(interlocks)!.AsObject();
            if (Text(spec,"schema")!="nexa-interlocks/1" || spec.Count!=3 ||
                Text(spec,"workflow").Length==0 || Text(spec,"workflow")!=Text(root["metadata"],"id") ||
                spec["rules"] is not JsonArray rules || rules.Count is <1 or >64)
                throw new ArgumentException("Expected nexa-interlocks/1, matching metadata.id and 1–64 rules.");
            var ruleIds = new HashSet<string>();
            var incoming = edges.ToLookup(e=>e.To);
            interlockCount = rules.Count;
            scope = $"{rules.Count} interlock requirements • explicit equality checks only. External state may change after a check.";
            foreach (var rule in rules)
            {
                token.ThrowIfCancellationRequested();
                string key = Text(rule,"id"), target = Text(rule,"target"), signal = Text(rule,"signal"),
                    value = Text(rule,"value"), source = Text(rule,"source");
                if (rule!.AsObject().Any(p=>p.Key is not ("id" or "target" or "signal" or "value" or "source")) ||
                    !Regex.IsMatch(key,@"\A[\w.-]{1,64}\z") || !ruleIds.Add(key) ||
                    !Regex.IsMatch(signal,@"\A[\w]{1,64}(?:\.[\w]{1,64})?\z") || value is not ("0" or "1") ||
                    string.IsNullOrWhiteSpace(target) || target.Length>256 || source.Length>180 || source.Any(char.IsControl))
                    throw new ArgumentException("Invalid or duplicate interlock rule. Expected id, target, signal, value and optional source.");
                string evidence = $"{key} • {signal} = {value} • {source}";
                if (string.IsNullOrWhiteSpace(source))
                    Add("PLC.INTERLOCK_SOURCE","review",$"{key} • confirm the requirement source before relying on it.",target);
                if (!reachable.Contains(target))
                {
                    Add("PLC.INTERLOCK_TARGET","warning",evidence+" • missing or unreachable target.",target);
                    continue;
                }
                // Track both states at a merge. A previously checked path cannot mask a bypass.
                var queue = new Queue<(string Node,bool Checked,string[] Path,string Reason)>();
                var seen = new HashSet<(string,bool)>();
                foreach (var start in starts) queue.Enqueue((start,false,new[]{start},"no preceding check"));
                while (queue.TryDequeue(out var state))
                {
                    string id = state.Node;
                    if (!seen.Add((id,state.Checked))) continue;
                    if (id==target && !state.Checked)
                    {
                        bool uncertain = state.Path.Any(n=>incoming[n].Count()>1 && Text(known[n],"joinPolicy")!="any");
                        Add("PLC.INTERLOCK_PATH","review",evidence+" • "+state.Reason+
                            (uncertain ? ". Confirm all-input join semantics." : ". Verify the guard before the target."),state.Path);
                        break;
                    }
                    var node = known[id];
                    string type = Text(node,"typeId");
                    var props = node["properties"];
                    string tag = Text(props,"tag"), item = Text(props,"item");
                    string address = tag+(item.Length==0 ? "" : "."+item);
                    bool same = string.Equals(signal,address,StringComparison.OrdinalIgnoreCase);
                    bool invalidates = type is "plc.copy" or "flow.call" or "flow.repeat" ||
                        (WriteKind(type) && (writers.TryGetValue(id,out var targetsForWrite) && targetsForWrite.Any(s=>Overlap(s,signal)) || tag.Contains('{')));
                    foreach (var edge in outgoing[id])
                    {
                        bool enter = entries.Contains((id,edge.To));
                        bool verified = state.Checked && (!invalidates || (enter && type=="flow.call"));
                        string reason = enter && type=="flow.repeat" ? $"recheck inside each iteration of {id}" : invalidates && !enter ? $"possible change at {id} since last check" : state.Reason;
                        if (same && type is "plc.check" or "plc.wait")
                        {
                            verified = Text(props,"op")=="eq" && props?["value"]?.ToString()==value &&
                                (string.IsNullOrWhiteSpace(Text(props,"also")) || Text(props,"match")=="all") &&
                                Text(props,"accept")!="written" && edge.Port==(type=="plc.check" ? "true" : "matched");
                            reason = $"verify {id}.{edge.Port} and its condition";
                        }
                        if (!seen.Contains((edge.To,verified)))
                            queue.Enqueue((edge.To,verified,state.Path.Concat(new[]{edge.To}).ToArray(),reason));
                    }
                }
            }
        }
        return new Report("plc",subflowCount,interlockCount,findings.ToArray(),truncated,
            scope+" Static graph only. Review external inputs and dynamic/aliased tags. Nested call regions and possible cross-call writes are checked; cross-region runtime scheduling is not proved. Calls invalidate checks on return. Repeats require a fresh check inside the body.",false,false);
    }
}
}