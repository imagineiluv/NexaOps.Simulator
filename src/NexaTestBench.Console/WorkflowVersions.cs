using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NexaTestBench.Core;

namespace NexaTestBench.ConsoleHost {

// Paths are JSON pointers except that @id selects a stable member of a keyed collection.
internal static class WorkflowVersions
{
    internal sealed record Change(int Index,string Path,string Kind,string Category,string? Element);
    internal static object Compare(string baseline,string current,JsonArray? restore,CancellationToken token,Action<string> validateProfile,string? expectedRevision=null)
    {
        JsonObject Read(string text)
        {
            if (text.Length>524288 || JsonNode.Parse(text) is not JsonObject doc)
                throw new ArgumentException("Use JSON workflow documents up to 512 KiB each.");
            return doc;
        }
        var old=Read(baseline);
        var draft=Read(current);
        // Hash framed exact inputs, not a mutable selection index or normalized JSON.
        var revision=Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]{baseline,current})))).ToLowerInvariant();
        if(expectedRevision!=null && !string.Equals(expectedRevision,revision,StringComparison.Ordinal))
            throw new ArgumentException("The workflow comparison changed; preview again before restoring.");
        bool sequence=(string?)draft["schema"]=="nexa-scenario/0.1";
        bool compatible=JsonNode.DeepEquals(old["schema"],draft["schema"]) &&
            JsonNode.DeepEquals(old["schemaVersion"],draft["schemaVersion"]) &&
            old.ContainsKey("graph")==draft.ContainsKey("graph");
        var changes=new List<Change>();
        var actions=new List<Action>();
        var affected=new HashSet<string>();
        bool all=false;
        static string Key(string name)=>name.Replace("~","~0").Replace("/","~1");
        void Add(string path,string kind,string category,string? id,Action apply)
        {
            if (path.Length>1024 || changes.Count>=1024) throw new ArgumentException("More than 1024 changes. Compare smaller documents.");
            if (sequence && path.StartsWith("/scenarios/@",StringComparison.Ordinal) && id!=null) affected.Add(id);
            else if (category!="layout") all=true;
            changes.Add(new(changes.Count,path,kind,category,id));
            actions.Add(apply);
        }
        // Time alone is not an identity: repeated requests may have swapped payloads.
        bool AlignedSteps(JsonArray a,JsonArray b)
        {
            if (a.Count!=b.Count || a.Count>2048) return false;
            var seen=new HashSet<string>(StringComparer.Ordinal);
            var fields=new[]{"id","label","from","to","at","msg","reply","link","sig","plcItem","modes"};
            for (int i=0;i<a.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                if (a[i] is not JsonObject l || b[i] is not JsonObject r ||
                    !JsonNode.DeepEquals(l["t"],r["t"]) ||
                    fields.Any(k=>!JsonNode.DeepEquals(l[k],r[k]))) return false;
                if (!seen.Add(JsonSerializer.Serialize(fields.Select(k=>l[k])))) return false;
            }
            return true;
        }
        void Walk(JsonObject a,JsonObject b,string path,string? element)
        {
            token.ThrowIfCancellationRequested();
            foreach (var key in a.Select(p=>p.Key).Union(b.Select(p=>p.Key),StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                string p=path+"/"+Key(key);
                bool before=a.TryGetPropertyValue(key,out var left), now=b.TryGetPropertyValue(key,out var right);
                if (before==now && JsonNode.DeepEquals(left,right)) continue;
                string? id=path=="/editor/nodes"?key:element;
                bool keyed=sequence ? p is "/scenarios" or "/links" or "/modes" or "/participants" :
                    p is "/graph/nodes" or "/graph/edges" or "/nodes" or "/edges";
                if (sequence && key=="steps" && path.StartsWith("/scenarios/@",StringComparison.Ordinal) &&
                    path.Split('/').Length==3 && left is JsonArray prior && right is JsonArray edited &&
                    AlignedSteps(prior,edited))
                {
                    for (int i=0;i<prior.Count;i++)
                    {
                        int index=i;
                        if (!JsonNode.DeepEquals(prior[i],edited[i]))
                            Add(p+"/"+i,"changed","step",id,()=>edited[index]=prior[index]!.DeepClone());
                    }
                    continue;
                }
                if (keyed && left is JsonArray x && right is JsonArray y &&
                    x.Concat(y).All(n=>n is JsonObject && n["id"] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s)))
                {
                    Collection(x,y,p);
                    continue;
                }
                if (left is JsonObject l && right is JsonObject r) { Walk(l,r,p,id); continue; }
                bool layout=p.StartsWith("/editor/nodes/",StringComparison.Ordinal) && p.Split('/').Length==6 &&
                    path.EndsWith("/position",StringComparison.Ordinal) && key is "x" or "y";
                if (p.StartsWith("/editor/nodes/",StringComparison.Ordinal) && key=="position" &&
                    p.Split('/').Length==5 && (left??right) is JsonObject point && (!before || !now))
                    layout=point.All(k=>k.Key is "x" or "y");
                string category=layout?"layout":keyed || p.EndsWith("/steps",StringComparison.Ordinal)?"ordered-array":
                    p.StartsWith("/editor/",StringComparison.Ordinal)?"editor":"content";
                Add(p,!before?"added":!now?"removed":"changed",category,id,()=>{
                    if (before) b[key]=left?.DeepClone(); else b.Remove(key);
                });
            }
        }
        void Collection(JsonArray x,JsonArray y,string path)
        {
            static string Id(JsonNode? n)=>(string)n!["id"]!;
            if (x.Count>2048 || y.Count>2048) throw new ArgumentException("Too many elements.");
            var left=x.ToDictionary(Id);
            var right=y.ToDictionary(Id);
            var order=x.Select(Id).ToArray();
            foreach (var id in order.Union(right.Keys))
            {
                string p=path+"/@"+Key(id);
                if (!left.ContainsKey(id)) Add(p,"added","element",id,()=>y.Remove(right[id]));
                else if (!right.ContainsKey(id)) Add(p,"removed","element",id,()=>{
                    int index=Array.IndexOf(order,id);
                    var next=y.FirstOrDefault(n=>Array.IndexOf(order,Id(n))>index);
                    y.Insert(next==null?y.Count:y.IndexOf(next),left[id]!.DeepClone());
                });
                else Walk(left[id]!.AsObject(),right[id]!.AsObject(),p,id);
            }
            if (!order.Where(right.ContainsKey).SequenceEqual(y.Select(Id).Where(left.ContainsKey)))
                Add(path,"reordered","order",null,()=>{
                    var sorted=new Queue<JsonNode?>(y.Where(n=>left.ContainsKey(Id(n))).OrderBy(n=>Array.IndexOf(order,Id(n))));
                    var list=y.Select(n=>left.ContainsKey(Id(n))?sorted.Dequeue():n).ToArray();
                    y.Clear();
                    foreach (var n in list) y.Add(n);
                });
        }
        foreach (var doc in new[]{old,draft})
        {
            var graph=doc["graph"]??doc;
            if (sequence ? doc["scenarios"] is not JsonArray : graph["nodes"] is not JsonArray || graph["edges"] is not JsonArray)
                throw new ArgumentException("Compare documents of the same workflow family.");
        }
        Walk(old,draft,"",null);
        string? candidate=null;
        if (restore!=null)
        {
            if (!compatible || restore.Count==0 || restore.Count>changes.Count)
                throw new ArgumentException("Check schema compatibility and restore selection.");
            var selected=restore.Select(n=>n?.GetValue<int>() ?? -1).ToHashSet();
            if (selected.Count!=restore.Count || selected.Any(i=>i<0 || i>=actions.Count))
                throw new ArgumentException("Invalid restore selection.");
            foreach (int i in selected.Order()) actions[i]();
            candidate=draft.ToJsonString();
            if (selected.Count==changes.Count && !JsonNode.DeepEquals(old,draft))
                throw new ArgumentException("Ambiguous ordering prevents an exact restore.");
            if (sequence) validateProfile(candidate);
            else ValidateGraph(draft,token);
        }
        return new {revision,changes,compatible,candidate,affected=affected.Order().ToArray(),all,executed=false,saved=false,
            limits="IDs are matched exactly. Add/remove pairs may be renames. Unique steps with unchanged timing, routing, signal/item identity and order restore individually. Use expectedRevision to bind restore selection to the exact compared inputs. Other unkeyed arrays restore as a unit. Review unknown fields and external dependencies."};
    }

    static void ValidateGraph(JsonObject document,CancellationToken token)
    {
        var graph=(document["graph"]??document).AsObject();
        if (graph["nodes"] is not JsonArray nodes || graph["edges"] is not JsonArray edges)
            throw new ArgumentException("Expected nodes and edges.");
        if (nodes.Any(n=>n is not JsonObject)) throw new ArgumentException("Invalid node.");
        var known=nodes.OfType<JsonObject>().ToDictionary(n=>(string?)n["id"]??"");
        foreach (var e in edges)
        foreach (string side in new[]{"from","to"})
        {
            if (e is not JsonObject edge || edge[side] is not JsonObject endpoint ||
                !known.TryGetValue((string?)endpoint["nodeId"]??"",out var node))
                throw new ArgumentException("Restore would leave a disconnected edge endpoint.");
            if (node["ports"] is JsonArray ports && ports.Count>0 && !ports.Any(p=>(string?)p?["id"]==(string?)endpoint["portId"]))
                throw new ArgumentException("Restore would leave an unknown port.");
        }
        var report=NexaTestBench.Core.WorkflowQuality.Check(document.ToJsonString(),token);
        if (report.Truncated || report.Findings.Any(f=>f.Severity=="error"))
            throw new ArgumentException("Resolve structural errors before restoring.");
    }
}
}
