using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NexaEmulator.Workflows;

namespace NexaTestBench.ConsoleHost {

internal static class WorkflowQuality
{
    internal sealed record Finding(string Rule,string Severity,string[] Nodes,string Reason);
    public static object Check(string json,CancellationToken token,string? interlocks = null,string? subflows = null)
    {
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
        void Add(string rule,string severity,string reason,params string[] ids)
        {
            if (findings.Count<201) findings.Add(new(rule,severity,ids,reason));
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
        var after = known.Keys.ToDictionary(id=>id,id=>Reach(outgoing[id].Select(e=>e.To)));
        var branchNodes = known.Select(k=>new BranchJoins.Node(k.Key,
            outgoing[k.Key].Select(e=>e.Port).Distinct().Count()>1, Text(k.Value,"joinPolicy")=="any")).ToList();
        var requiredPorts = new Dictionary<string,Dictionary<string,string>>();
        foreach (var join in BranchJoins.Find(branchNodes,edges,requiredPorts))
            Add("PLC.JOIN","error",$"All-input join waits for exclusive outputs {join.Port} and {join.OtherPort}. Review joinPolicy.",join.Branch,join.Node);
        var writers = new Dictionary<string,HashSet<string>>();
        var waits = new Dictionary<string,string>();
        var reported = new HashSet<string>();
        foreach (var (id,node) in known)
        {
            token.ThrowIfCancellationRequested();
            if (!reachable.Contains(id)) Add("PLC.UNREACHABLE","error","No path from any root node.",id);
            else if (nodes.Count>1 && !targets.Contains(id) && !outgoing[id].Any())
                Add("PLC.ISOLATED","warning","Independent root runs without an ordering edge.",id);
            if (after[id].Contains(id) && !reported.Contains(id))
            {
                var cycle = after[id].Where(x=>after[x].Contains(id)).ToHashSet();
                reported.UnionWith(cycle);
                if (!cycle.Any(x=>outgoing[x].Any(e=>!cycle.Contains(e.To))))
                    Add("PLC.NO_EXIT","warning","Cycle has no outgoing edge. Verify termination.",cycle.Order().ToArray());
            }
            var props = node["properties"];
            string tag = Text(props,"tag"), item = Text(props,"item");
            var signal = tag+(item.Length>0 ? "."+item : "");
            if (Text(node,"typeId")=="plc.wait")
            {
                if (!outgoing[id].Any(e=>e.Port=="timeout"))
                    Add("PLC.TIMEOUT","review","No timeout branch. Verify safe termination or add recovery.",id);
                if (tag.Length>0 && !tag.Contains('{')) waits[id]=signal;
            }
            if (Text(node,"typeId")!="plc.write") continue;
            writers[id]=WriteTargets(props);
        }
        HashSet<string> WriteTargets(JsonNode? props)
        {
            string tag = Text(props,"tag"), item = Text(props,"item");
            string signal = tag+(item.Length>0 ? "."+item : "");
            var writes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (tag.Length>0 && !tag.Contains('{')) writes.Add(signal);
            foreach (Match m in Regex.Matches(Text(props,"writes"),@"(?:^|[;\n])\s*([\w]+(?:\.[\w]+)?)\s*=",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                writes.Add(m.Groups[1].Value);
            return writes;
        }
        bool Parallel(string a,string b) => reachable.Contains(a) && reachable.Contains(b) && !after[a].Contains(b) && !after[b].Contains(a) &&
            !(requiredPorts.TryGetValue(a,out var left) && requiredPorts.TryGetValue(b,out var right) &&
              left.Any(pair=>right.TryGetValue(pair.Key,out var port) && port!=pair.Value));
        var ids = writers.Keys.ToArray();
        for (int i=0;i<ids.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            for (int j=i+1;j<ids.Length && findings.Count<=200;j++)
            {
                string a=ids[i], b=ids[j];
                if (!Parallel(a,b)) continue;
                var signal = writers[a].FirstOrDefault(writers[b].Contains);
                if (signal!=null) Add("PLC.WRITE_RACE","review","Unordered writes to "+signal+". Check branch exclusivity or serialize.",a,b);
            }
        }
        string? Producer(string wait,string signal) => ids.FirstOrDefault(w=>after[wait].Contains(w) && writers[w].Contains(signal));
        foreach (var (a,x) in waits)
        {
            token.ThrowIfCancellationRequested();
            foreach (var (b,y) in waits)
            {
                if (findings.Count>200) break;
                if (string.CompareOrdinal(a,b)>=0 || !Parallel(a,b) || string.Equals(x,y,StringComparison.OrdinalIgnoreCase)) continue;
                if (Producer(a,y) is string wy && Producer(b,x) is string wx && wx!=wy)
                    Add("PLC.MUTUAL_WAIT","review",$"Each side may need the other's downstream write ({x}, {y}). Check external producers.",a,wy,b,wx);
            }
        }
        int subflowCount = 0;
        var entries = new HashSet<(string From,string To)>();
        if (subflows != null)
        {
            if (interlocks==null || subflows.Length>1024*1024 || JsonNode.Parse(subflows) is not JsonArray library ||
                library.Count is 0 or >32 || known.Keys.Any(id=>id.Contains('/')))
                throw new ArgumentException("Use 1–32 subflows, an interlock specification and slash-free node IDs.");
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
                    if (Text(node,"typeId")=="plc.write") writers[id]=WriteTargets(node!["properties"]);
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
                foreach (var id in local) Expand(id);
                active.Remove(Identity(child));
            }
            foreach (var id in known.Keys.ToArray()) Expand(id);
            outgoing = edges.ToLookup(e=>e.From);
            reachable = Reach(starts);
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
                        (type=="plc.write" && (writers[id].Contains(signal) || writers[id].Contains(signal.Split('.')[0]) ||
                         signal.StartsWith(tag+".",StringComparison.OrdinalIgnoreCase) || tag.Contains('{')));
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
        return new { runner="plc", subflowCount, interlockCount, findings=findings.Take(200).ToArray(), truncated=findings.Count>200,
            limits=scope+" Static graph only. Review external inputs and dynamic tags. Calls invalidate checks on return. Repeats require a fresh check inside the body.",
            executed=false,saved=false };
    }
}
}
