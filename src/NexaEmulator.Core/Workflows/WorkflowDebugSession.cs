using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaEmulator.Runtime;

namespace NexaEmulator.Workflows
{
    // An isolated manual engine. No listeners, startup workflows, timers or file watchers.
    internal sealed class WorkflowDebugSession : IAsyncDisposable
    {
        private readonly object gate = new object();
        private readonly CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        private readonly WorkflowEngine engine;
        private readonly PlcDevice device;
        private readonly string folder;
        private readonly string session = Guid.NewGuid().ToString("N");
        private Task<RunSummary?>? task;
        private TaskCompletionSource<bool>? resume;
        private string[] watches = Array.Empty<string>();
        private string action = "into";
        private string? destination;
        private bool noDebug;
        private string? verifyNode;
        private bool verifiedNode;
        internal sealed class Replay
        {
            internal string Session="", Root="", Device="", Fault="";
            internal readonly int Seed=Guid.NewGuid().GetHashCode();
            internal readonly List<(string Node,int Draws)> Path=new();
            internal readonly Dictionary<int,List<(string Target,string Value)>> Writes=new();
            internal bool Moved;
            internal JsonObject? Error;
            internal string[] Watches=Array.Empty<string>();
        }
        internal Replay Inputs { get; } = new Replay();
        private Replay? replay;
        private int draws, applied;
        private bool diverged, reproduced;
        private int traceVisit;

        private void ReplayInputs(RunContext context,string key)
        {
            if (firstError==null) Inputs.Path.Add((key,draws));
            if (replay==null || visits>replay.Path.Count || diverged) return;
            if (replay.Path[visits-1]!=(key,draws)) { diverged=true; return; }
            if (!replay.Writes.TryGetValue(visits,out var edits)) return;
            foreach (var edit in edits)
            {
                if (edit.Target.StartsWith("$",StringComparison.Ordinal))
                {
                    var name=RunVariables.RequireName(edit.Target,"Replay");
                    if (!context.Variables.ContainsKey(name)) { diverged=true; return; }
                    context.Variables[name]=edit.Value;
                }
                else
                {
                    var parts=edit.Target.Split('.');
                    device.WriteItem(parts[0],parts[1],edit.Value);
                }
                applied++;
            }
        }

        private void Move(JsonObject args)
        {
            if (paused?.SegmentStop==null || (bool?)args["confirm"]!=true)
                throw new ArgumentException("Confirm the current frame move.");
            var model=engine.Workflows.First(e=>e.Id==paused.WorkflowId).Model!;
            string key=Destination(args);
            var start=model.Nodes.SingleOrDefault(n=>model.Id+"/"+n.Id==key)
                ?? throw new ArgumentException("Select a node in the paused workflow.");
            if (model.Edges.GroupBy(e=>e.ToNode).Any(g=>g.Count()>1) ||
                model.Edges.GroupBy(e=>(e.FromNode,e.FromPort)).Any(g=>g.Count()>1) ||
                model.Nodes.Count(n=>!model.Edges.Any(e=>e.ToNode==n.Id))!=1)
                throw new ArgumentException("Cannot reposition across parallel paths or joins.");
            var reachable=new HashSet<string>{start.Id};
            var queue=new Queue<string>();
            queue.Enqueue(start.Id);
            var segment=new WorkflowModel(model.Id,model.Name);
            var outgoing=model.Edges.ToLookup(e=>e.FromNode);
            while (queue.Count!=0)
                foreach (var edge in outgoing[queue.Dequeue()])
                {
                    if (!reachable.Add(edge.ToNode)) throw new ArgumentException("Cannot reposition across a cycle.");
                    segment.Edges.Add(edge);
                }
            segment.Nodes.AddRange(model.Nodes.Where(n=>reachable.Contains(n.Id)));
            var compiled=segment.Compile();
            paused.NextSegment=compiled.Workflow ?? throw new ArgumentException(string.Join(" / ",compiled.Errors));
            Inputs.Moved=true;
        }

        private string Destination(JsonObject args)
        {
            var target=(string?)args["runTo"];
            if (string.IsNullOrEmpty(target) || !engine.Workflows.Any(e=>e.Compiled!=null && e.Model!=null &&
                    e.Model.Nodes.Any(n=>e.Id+"/"+n.Id==target)))
                throw new ArgumentException("Select a valid workflow/node destination.");
            return target!;
        }
        private int depth, pauseId;
        private readonly Queue<string> recent = new Queue<string>();
        private int visits;
        private readonly JsonObject rootVisits = new JsonObject();
        private readonly JsonObject rootPorts = new JsonObject();

        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<RunContext,JsonObject> children = new();
        private JsonObject? child;

        private JsonObject CreateChild(RunContext context)
        {
            var model = engine.Workflows.First(e=>e.Id==context.WorkflowId).Model!;
            var nodes = new JsonArray();
            var edges = new JsonArray();
            foreach (var n in model.Nodes)
                nodes.Add(new JsonObject { ["id"]=n.Id, ["type"]=n.TypeId });
            foreach (var e in model.Edges)
                edges.Add(new JsonObject { ["from"]=e.FromNode, ["port"]=e.FromPort, ["to"]=e.ToNode });
            return new JsonObject { ["workflow"]=context.WorkflowId, ["run"]=context.RunId,
                ["nodes"]=nodes, ["edges"]=edges, ["visits"]=new JsonObject(), ["ports"]=new JsonObject() };
        }

        public void RecordOutput(RunContext context, string node, string port)
        {

            lock (gate)
            {
                if (verifyNode==context.WorkflowId+"/"+node) verifiedNode=true;
                var outputs = context.Depth==0 ? rootPorts : children.GetValue(context,CreateChild)["ports"]!.AsObject();
                if (outputs[node] is not JsonObject ports)
                {
                    ports = new JsonObject();
                    outputs[node] = ports;
                }
                ports[port] = true;
            }
        }
        private JsonObject? location, firstError;

        public void RecordFailure(RunContext context,string node,string message)
        {
            lock (gate)
            {
                if (firstError!=null || stop.IsCancellationRequested) return;
                var variables=new JsonObject();
                foreach (var pair in context.Variables.Take(32))
                    variables[pair.Key]=pair.Value.Length>128 ? pair.Value.Substring(0,128) : pair.Value;
                var stack=new Stack<string>();
                for (RunContext? frame=context;frame!=null;frame=frame.Parent) stack.Push(frame.WorkflowId);
                Inputs.Fault=context.WorkflowId+"/"+node;
                firstError=new JsonObject {
                    ["workflow"]=context.WorkflowId, ["node"]=node, ["run"]=context.RunId,
                    ["message"]=message.Length>1024 ? message.Substring(0,1024) : message,
                    ["stack"]=new JsonArray(stack.Select(id=>(JsonNode)JsonValue.Create(id)!).ToArray()),
                    ["recent"]=new JsonArray(recent.Select(id=>(JsonNode)JsonValue.Create(id)!).ToArray()),
                    ["variables"]=variables
                };
                try { firstError["tags"]=ReadWatches(); }
                catch (Exception) { firstError["tagsUnavailable"]=true; }
                Inputs.Error=firstError.DeepClone().AsObject();
                Inputs.Error.Remove("run");
                reproduced=traceVisit>0 && replay!=null && !diverged && visits==replay.Path.Count &&
                    firstError["tagsUnavailable"]==null && JsonNode.DeepEquals(Inputs.Error,replay.Error);
            }
        }
        private HashSet<string> points = new HashSet<string>(StringComparer.Ordinal);
        public CancellationToken Token => stop.Token;

        public WorkflowDebugSession(PlcDevice device,string folder)
        {
            this.device = device;
            this.folder = folder;
            engine = new WorkflowEngine(device,folder) { DebugSession=this, MaxRunSteps=10000 };
        }

        public void Start(string workflow,JsonObject args,Replay? source=null)
        {
            Inputs.Session=session;
            Inputs.Root=workflow;
            Inputs.Device=device.Name;
            if (args["replaySession"]!=null)
            {
                if (source==null || source.Session!=(string?)args["replaySession"] || source.Root!=workflow ||
                    source.Device!=device.Name || source.Fault!=(string?)args["verifyNode"] || source.Fault.Length==0 ||
                    (args["candidate"]==null && args["traceIndex"]==null) || source.Moved)
                    throw new ArgumentException("Replay requires the original failing session without position changes.");
                replay=source;
            }
            string? name=(string?)args["filename"];
            if (name!=null && (!string.Equals(Path.GetFileName(name),name,StringComparison.Ordinal) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || !name.EndsWith(".workflow",StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Select a workflow file name.");
            using var file=name==null ? null : File.Open(Path.Combine(folder,name),FileMode.Open,FileAccess.Read,FileShare.Read);
            if (file!=null || args["revision"]!=null)
            {
                using var sha=System.Security.Cryptography.SHA256.Create();
                if (file==null || !string.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-",""),
                    (string?)args["revision"],StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Workflow revision mismatch. Reopen before debugging.");
            }
            engine.Reload();
            var entry = engine.Workflows.SingleOrDefault(e=>e.Id==workflow);
            if (entry?.Compiled==null) throw new ArgumentException("Unknown or invalid workflow.");
            if (name!=null && !string.Equals(Path.GetFileName(entry.FilePath),name,StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Unexpected workflow source.");
            watches=((string?)args["watches"] ?? "").Split(new[]{(char)10,(char)13,','},StringSplitOptions.RemoveEmptyEntries)
                .Select(w=>w.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (replay!=null) watches=replay.Watches;
            Inputs.Watches=watches;
            if (watches.Length>16 || watches.Any(w=>w.Length>128 || w.Split('.').Length!=2))
                throw new ArgumentException("Watch up to 16 Block.Item signals.");
            ReadWatches();
            noDebug=(bool?)args["noDebug"]==true;
            if (args["traceIndex"]!=null)
            {
                int index=args["traceIndex"]!.GetValue<int>();
                if (replay==null || file==null || noDebug || args["candidate"]!=null ||
                    index<0 || index>=Math.Min(64,replay.Path.Count))
                    throw new ArgumentException("Select an index in the original error history.");
                traceVisit=Math.Max(0,replay.Path.Count-64)+index+1;
                action="continue";
            }
            if (args["candidate"] is JsonValue proposed)
            {
                if (!noDebug || file==null || args["revision"]==null)
                    throw new ArgumentException("Candidate retest needs noDebug and a pinned source file.");
                var text=proposed.GetValue<string>();
                if (text.Length>1000000) throw new ArgumentException("Candidate too large.");
                var draft=WorkflowModel.ParseText(text,name!);
                if (draft.Id!=entry.Id) throw new ArgumentException("Candidate workflow ID changed.");
                var compiled=draft.Compile();
                if (compiled.Workflow==null) throw new ArgumentException(string.Join(" / ",compiled.Errors));
                verifyNode=(string?)args["verifyNode"];
                if (string.IsNullOrWhiteSpace(verifyNode)) throw new ArgumentException("Specify the prior failing node.");
                entry=new WorkflowEntry(entry.FilePath,draft,compiled.Workflow,compiled.Errors,Array.Empty<string>());
            }
            if (noDebug || traceVisit>0) action="continue";
            else
            {
                SetPoints(args);
                if (args["runTo"]!=null)
                {
                    destination=Destination(args);
                    action="continue";
                }
            }
            if ((bool?)args["stopOnEntry"]==false) action="continue";
            task=Task.Run(async ()=>{
                var random=new Random(replay?.Seed ?? Inputs.Seed);
                var previous=WorkflowRandom.Override;
                WorkflowRandom.Override=(min,max)=>{
                    lock (gate)
                    {
                        draws++;
                        return (int)(min+(long)Math.Floor(random.NextDouble()*((long)max-min+1)));
                    }
                };
                try { return await engine.RunAsync(entry,"MCP debug").ConfigureAwait(false); }
                finally { WorkflowRandom.Override=previous; }
            });
        }

        private JsonObject ReadWatches()
        {
            var tags=new JsonObject();
            foreach (string watch in watches)
            {
                var parts=watch.Split('.');
                string value=device.ReadItem(parts[0],parts[1]);
                tags[watch]=value.Length>256 ? value.Substring(0,256)+"…" : value;
            }
            return tags;
        }

        private RunContext? paused;
        private Dictionary<string,Func<RunContext,bool>> conditions = new();

        private Func<RunContext,bool> Condition(string expression)
        {
            var parts = expression.Split(new[]{' '},3,StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length!=3 || parts[1] is not ("==" or "!="))
                throw new ArgumentException("Use $name == value or Block.Item != value.");
            var key=parts[0];
            bool equal=parts[1]=="==";
            if (key.StartsWith("$",StringComparison.Ordinal))
            {
                var name=RunVariables.RequireName(key,"Breakpoint");
                return ctx=>ctx.Variables.TryGetValue(name,out var actual) && (actual==parts[2])==equal;
            }
            if (!watches.Contains(key,StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("Watch this signal first.");
            var tag=key.Split('.');
            return ctx=>(device.ReadItem(tag[0],tag[1])==parts[2])==equal;
        }

        private void SetValue(JsonObject args)
        {
            if (paused==null || resume==null || stop.IsCancellationRequested || (int?)args["pauseId"]!=pauseId ||
                (bool?)args["confirm"]!=true) throw new ArgumentException("Confirm the current pause before editing.");
            string key=((string?)args["target"] ?? "").Trim();
            string value=(string?)args["value"] ?? throw new ArgumentException("Missing value.");
            if (value.Length>256) throw new ArgumentException("Maximum 256 characters.");
            if (key.StartsWith("$",StringComparison.Ordinal))
            {
                var name=RunVariables.RequireName(key,"Debug");
                var variables=location!["variables"]!.AsObject();
                string actual=variables.Select(v=>v.Key).FirstOrDefault(k=>string.Equals(k,name,StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException("Select an existing displayed variable.");
                paused.Variables[actual]=value;
                variables[actual]=value;
            }
            else
            {
                if (!watches.Contains(key,StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("Select a watched signal.");
                var tag=key.Split('.');
                device.WriteItem(tag[0],tag[1],value);
                location!["tags"]=ReadWatches();
            }
            if (firstError==null)
            {
                if (!Inputs.Writes.TryGetValue(visits,out var edits))
                    Inputs.Writes[visits]=edits=new List<(string,string)>();
                edits.Add((key,value));
            }
            pauseId++;
        }

        private void SetPoints(JsonObject args)
        {
            if (args["breakpoints"]==null) return;
            var values=args["breakpoints"]!.GetValue<string>().Split(new[]{(char)10,(char)13},StringSplitOptions.RemoveEmptyEntries);
            if (values.Length>128) throw new ArgumentException("At most 128 breakpoints.");
            var next = new HashSet<string>(StringComparer.Ordinal);
            var filters=new Dictionary<string,Func<RunContext,bool>>(StringComparer.Ordinal);
            foreach (var item in values)
            {
                var fields=item.Trim().Split(new[]{" if "},2,StringSplitOptions.None);
                var target=fields[0].Trim();
                if (fields.Length==2) filters.Add(target,Condition(fields[1].Trim()));
                if (target==null || !engine.Workflows.Any(e=>e.Model!=null && e.Model.Nodes.Any(n=>e.Id+"/"+n.Id==target)))
                    throw new ArgumentException("Unknown workflow/node breakpoint.");
                if (!next.Add(target)) throw new ArgumentException("Duplicate breakpoint.");
            }
            conditions=filters;
            points=next;
        }

        public async Task BeforeAsync(RunContext context,string node,CancellationToken token)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                TaskCompletionSource<bool> signal;
                bool owner;
                lock (gate)
                {
                    owner=resume==null;
                    if (owner)
                    {
                        var key=context.WorkflowId+"/"+node;
                        bool hit=visits+1==traceVisit || points.Contains(key) && (!conditions.TryGetValue(key,out var test) || test(context));
                        var stack=new List<RunContext>();
                        for (RunContext? frame=context;frame!=null;frame=frame.Parent) stack.Add(frame);
                        stack.Reverse();
                        bool halt=action=="move" || key==destination || hit || action=="into" || action=="pause" ||
                            (action=="over" && context.Depth<=depth) || (action=="out" && context.Depth<depth);
                        location=new JsonObject { ["workflow"]=context.WorkflowId,["node"]=node,
                            ["depth"]=context.Depth,["run"]=context.RunId,["reason"]=hit?"breakpoint":key==destination?"runTo":action,
                            ["stack"]=new JsonArray(stack.Select(f=>(JsonNode)JsonValue.Create(f.WorkflowId)!).ToArray()) };
                        visits++;
                        ReplayInputs(context,key);
                        child = context.Depth==0 ? null : children.GetValue(context,CreateChild);
                        if (child==null) rootVisits[node] = visits;
                        else child["visits"]![node] = visits;
                        if (recent.Count == 64) recent.Dequeue();
                        recent.Enqueue(context.WorkflowId + "/" + node);
                        if (!halt) return;
                        destination=null;
                        var variables=new JsonObject();
                        foreach (var pair in context.Variables.Take(64))
                            variables[pair.Key]=pair.Value.Length>256 ? pair.Value.Substring(0,256) : pair.Value;
                        location["variables"]=variables;
                        location["tags"]=ReadWatches();
                        paused=context;
                        depth=context.Depth;
                        pauseId++;
                        resume=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    }
                    signal=resume!;
                }
                using (token.Register(()=>signal.TrySetCanceled()))
                    await signal.Task.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (owner)
                {
                    if (context.NextSegment!=null)
                    {
                        context.SegmentStop!.Cancel();
                        throw new OperationCanceledException(context.SegmentStop.Token);
                    }
                    return;
                }
            }
        }

        public string Command(string command,JsonObject args)
        {
            if (command!="start" && (string?)args["session"]!=session)
                throw new ArgumentException("Stale debug session.");
            if (command=="stop") stop.Cancel();
            lock (gate)
            {
                if (traceVisit>0 && command is not ("start" or "status" or "stop" or "into" or "continue"))
                    throw new ArgumentException("Trace replay is read-only.");
                if (noDebug && command is not ("start" or "status" or "stop"))
                    throw new ArgumentException("Debugging is disabled for this run.");
                if (command=="pause") { if (resume==null) action="pause"; }
                else if (command=="set") SetValue(args);
                else if (command=="breakpoints") SetPoints(args);
                else if (command is "continue" or "move" or "runTo" or "into" or "over" or "out")
                {
                    if (resume==null || (int?)args["pauseId"]!=pauseId || stop.IsCancellationRequested)
                        throw new ArgumentException("Stale or missing pause.");
                    if (command=="out" && depth==0) throw new ArgumentException("Already at root.");
                    if (command=="move") Move(args);
                    destination=command=="runTo" ? Destination(args) : null;
                    action=command=="runTo" ? "continue" : command;
                    var signal=resume;
                    paused=null;
                    resume=null;
                    signal.TrySetResult(true);
                }
                else if (command is not ("start" or "status" or "stop")) throw new ArgumentException("Unknown debug command.");
                var run=task!;
                var result=run.Status==TaskStatus.RanToCompletion ? run.Result : null;
                string state=run.IsCompleted ? (result?.Status.ToString() ?? (run.IsCanceled?"Canceled":"Faulted")) :
                    stop.IsCancellationRequested ? "stopping" : resume!=null ? "paused" : "running";
                return new JsonObject { ["session"]=session,["state"]=state,["pauseId"]=pauseId,
                    ["reproduced"]=reproduced, ["replaySession"]=replay?.Session, ["appliedEdits"]=applied,
                    ["matchedInputs"]=replay!=null && !diverged && visits>=replay.Path.Count,
                    ["verifyNode"]=verifyNode, ["verifiedNode"]=verifiedNode, ["noDebug"]=noDebug, ["runTo"]=destination, ["visits"]=visits, ["child"]=child?.DeepClone(), ["rootVisits"]=rootVisits.DeepClone(), ["rootPorts"]=rootPorts.DeepClone(),
                    ["recent"]=new JsonArray(recent.Select(id=>(JsonNode)JsonValue.Create(id)!).ToArray()),
                    ["firstError"]=firstError?.DeepClone(), ["location"]=location?.DeepClone(),["fault"]=result?.Fault ?? run.Exception?.GetBaseException().Message }.ToJsonString();
            }
        }

        public bool Finished => task?.IsCompleted==true;
        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            try { if (task!=null) await task.ConfigureAwait(false); }
            finally
            {
                engine.Dispose();
                await device.DisposeAsync().ConfigureAwait(false);
                stop.Dispose();
            }
        }
    }
}
