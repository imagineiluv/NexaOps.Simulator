using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NexaEmulator.Workflows;

namespace NexaTestBench.Cli;

internal static class WorkflowQuality
{
    internal sealed record Finding(string Rule,string Severity,string[] Nodes,string Reason);
    public static object Check(string json,CancellationToken token)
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
            if (string.IsNullOrWhiteSpace(id) || id.Length>128 || !known.TryAdd(id,n!))
                throw new ArgumentException("Use unique, nonempty workflow IDs.");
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
            var writes = writers[id] = new(StringComparer.OrdinalIgnoreCase);
            if (tag.Length>0 && !tag.Contains('{')) writes.Add(signal);
            foreach (Match m in Regex.Matches(Text(props,"writes"),@"(?:^|[;\n])\s*([\w]+(?:\.[\w]+)?)\s*=",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                writes.Add(m.Groups[1].Value);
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
        return new { runner="plc", findings=findings.Take(200).ToArray(), truncated=findings.Count>200,
            limits="Static canonical graph only. Dynamic tags, external producers, interlocks and subflows require review. Root nodes may execute independently.",
            executed=false,saved=false };
    }
}
