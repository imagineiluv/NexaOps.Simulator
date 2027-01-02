using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NexaTestBench.Core;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace NexaTestBench.ConsoleHost {

internal static class MapImpact
{
    private static YamlMappingNode ReadYaml(string text)
    {
        var parser = new Parser(new StringReader(text));
        int depth = 0, events = 0;
        while (parser.MoveNext())
        {
            if (++events > 50000 || parser.Current is AnchorAlias ||
                parser.Current is NodeEvent n && (!n.Anchor.IsEmpty || !n.Tag.IsEmpty))
                throw new ArgumentException("Unsupported YAML structure.");
            if (parser.Current is MappingStart or SequenceStart && ++depth > 32)
                throw new ArgumentException("YAML nesting limit exceeded.");
            if (parser.Current is MappingEnd or SequenceEnd) depth--;
        }
        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        return stream.Documents.Single().RootNode as YamlMappingNode ?? throw new ArgumentException("Expected YAML mapping.");
    }

    private static string Field(YamlMappingNode node,string name) =>
        node.Children.TryGetValue(name,out var value) && value is YamlScalarNode scalar ? scalar.Value ?? "" : "";

    public static object Preview(McpWorkspace workspace,JsonObject args,CancellationToken stop,bool rename = false)
    {
        string Need(string name) => args[name]?.GetValue<string>() is string value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException("Missing " + name);
        string map = Need("map"), block = Need("block"), config = Need("settings");
        string mapText = workspace.ReadNativeArtifact(map,".xml").Content.Replace("\r\n","\n");
        var move = rename ? null : MapMove.Analyze(mapText,block,Need("address"));
        var patches = rename ? new RenamePatches(block,Need("replacement")) : null;
        if (rename) patches!.Map(map,mapText,MapMove.RenameOffset(mapText,block,Need("replacement")));
        var settings = ReadYaml(workspace.ReadNativeArtifact(config,".yaml",".yml").Content);
        var devices = ((YamlSequenceNode)settings["devices"]).Children.Cast<YamlMappingNode>().ToArray();
        string Relative(string path)
        {
            if (Path.IsPathRooted(path) || path.Contains(':')) throw new ArgumentException("Expected relative paths.");
            return Path.GetFullPath(Path.Combine(workspace.Root,path));
        }
        string Resolve(string child) => Relative(Path.Combine(Path.GetDirectoryName(config) ?? "",child));
        bool Same(string a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
        var matches = devices.Where(d => Same(Resolve(Field(d,"mapFile")),Relative(map))).ToArray();
        if (matches.Length != 1) throw new ArgumentException("Select a MAP owned by exactly one configured device.");
        var device = Field(matches[0],"name");
        if (device.Length == 0 || devices.Count(d => Same(Field(d,"name"),device)) != 1)
            throw new ArgumentException("Expected one unique device name.");
        string folder = Resolve(Field(matches[0],"workflowFolder")).TrimEnd(Path.DirectorySeparatorChar);
        if (rename && devices.Count(d => Same(Resolve(Field(d,"workflowFolder")).TrimEnd(Path.DirectorySeparatorChar),folder)) != 1)
            throw new ArgumentException("Shared workflow folder. Separate device workflows before renaming.");
        var hits = new List<object>();
        var uncertain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var callers = new List<(string File,string Flow,string Node,string Target)>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var token = new Regex(@"(?<![\w])" + Regex.Escape(block) + @"(?![\w])",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        var paths = args["workflows"]?.AsArray() ?? new JsonArray();
        if (paths.Count > 128) throw new ArgumentException("Select at most 128 workflows.");
        int total = 0;
        foreach (var item in paths)
        {
            stop.ThrowIfCancellationRequested();
            var file = item!.GetValue<string>();
            if (!Same(Path.GetDirectoryName(Relative(file))!,folder))
                throw new ArgumentException("Workflow is outside the device workflow folder.");
            string text = workspace.ReadNativeArtifact(file,".workflow").Content.Replace("\r\n","\n");
            patches?.Workflow(file,text);
            if ((total += text.Length) > 8 * 1024 * 1024) throw new ArgumentException("Workflow inspection limit exceeded.");
            var doc = JsonNode.Parse(text)!.AsObject();
            string flow = doc["metadata"]?["id"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(file);
            if (!ids.Add(flow)) throw new ArgumentException("Duplicate workflow ID.");
            void Record(string node,string kind,bool exact)
            {
                hits.Add(new { file,flow,node,kind,exact });
                if (exact) affected.Add(flow);
            }
            void Inspect(JsonObject? props,string node)
            {
                if (props == null) return;
                foreach (var pair in props)
                {
                    if (pair.Value is not JsonValue v || !v.TryGetValue<string>(out var s)) continue;
                    if (pair.Key is "tag" or "writes" or "condition" or "also" or "while" or "args" or "value" && s.Contains('{'))
                    {
                        uncertain.Add(flow);
                        Record(node,"dynamic "+pair.Key,false);
                    }
                    else if (pair.Key == "tag" && Same(s,block)) Record(node,"tag",true);
                    else if (token.IsMatch(s))
                        Record(node,pair.Key,pair.Key is "writes" or "condition" or "also" && !s.Contains('{'));

                }
            }
            Inspect(doc["metadata"]?["extensions"]?["nexa.plcemu"]?["trigger"] as JsonObject,"trigger");
            foreach (var n in (doc["graph"] ?? doc)["nodes"]!.AsArray())
            {
                string id = n!["id"]!.GetValue<string>();
                var props = n["properties"] as JsonObject;
                Inspect(props,id);
                if (n["typeId"]?.GetValue<string>() is "flow.call" or "flow.repeat" &&
                    props?["workflow"]?.GetValue<string>() is string target)
                    callers.Add((file,flow,id,target));
            }
        }
        foreach (var call in callers.Where(c=>!ids.Contains(c.Target)))
        {
            hits.Add(new {file=call.File,flow=call.Flow,node=call.Node,kind="unresolved call",exact=false});
            uncertain.Add(call.Flow);
        }
        // Keep speculative paths distinct from verified references, even through call cycles.
        var pending = new Queue<string>(uncertain);
        while(pending.TryDequeue(out string? candidate))
        {
            stop.ThrowIfCancellationRequested();
            foreach(var call in callers.Where(c=>Same(c.Target,candidate)))
            {
                hits.Add(new {file=call.File,flow=call.Flow,node=call.Node,kind="possible call "+candidate,exact=false});
                if(uncertain.Add(call.Flow))pending.Enqueue(call.Flow);
            }
        }
        var queue = new Queue<string>(affected);
        while (queue.TryDequeue(out string? target))
            foreach (var call in callers.Where(c => Same(c.Target,target)))
            {
                hits.Add(new { file = call.File,flow = call.Flow,node = call.Node,kind = "calls " + target,exact = true });
                if (affected.Add(call.Flow)) queue.Enqueue(call.Flow);
            }
        string[]? inventory = null;
        try { inventory = workspace.WorkflowInventory(folder,stop); }
        catch (Exception e) when (e is ArgumentException || e is IOException || e is UnauthorizedAccessException || e is McpPolicyException) { }
        var selectedPaths = new HashSet<string>(paths.Select(p => Relative(p!.GetValue<string>())),StringComparer.OrdinalIgnoreCase);
        var missing = (inventory ?? Array.Empty<string>()).Where(p => !selectedPaths.Contains(Relative(p))).ToArray();
        bool complete = inventory != null && missing.Length == 0 && inventory.Length == selectedPaths.Count;
        var workflowScope = new
        {
            complete, missing, total = inventory?.Length,
            directory = inventory == null ? null : folder.Substring(workspace.Root.Length).TrimStart(Path.DirectorySeparatorChar).Replace('\\','/')
        };
        object? regression = null;
        if (args["expect"] is JsonValue expectation)
        {
            string file = expectation.GetValue<string>();
            string yaml = workspace.ReadNativeArtifact(file,".yaml",".yml").Content.Replace("\r\n","\n");
            var suite = ReadYaml(yaml);
            var fields = new List<(string,YamlScalarNode)>();
            var selected = new List<int>();
            var guards = new List<int>();
            var reasons = new List<string>();
            if(!complete) reasons.Add("incomplete device workflow inventory");
            if(uncertain.Count>0)reasons.Add("dynamic or unresolved workflow dependencies");
            var defaultDevice = Field(suite,"device");
            int count = 0;
            foreach (string section in new[]{"expectations","client","run"})
            {
                if (!suite.Children.TryGetValue(section,out var entries)) continue;
                int index = 0;
                foreach (var test in ((YamlSequenceNode)entries).Children.Cast<YamlMappingNode>())
                {
                    stop.ThrowIfCancellationRequested();
                    index++;
                    if (section == "expectations")
                    {
                        count++;
                        if (!string.IsNullOrWhiteSpace(Field(test,"never"))) guards.Add(index);
                    }
                    string owner = Field(test,"device");
                    if (string.IsNullOrWhiteSpace(owner)) owner = defaultDevice;
                    if (owner.Length != 0 && !Same(owner,device)) continue;
                    bool ambiguous = owner.Length == 0 && devices.Length > 1;
                    if(section=="run" && (uncertain.Contains(Field(test,"workflow")) || !ids.Contains(Field(test,"workflow"))))
                    {
                        hits.Add(new { file,flow=Field(test,"workflow"),node="run",kind="possible test",exact=false,section,index });
                        reasons.Add($"run[{index}] unresolved dependency");
                    }
                    if (section == "run" && affected.Contains(Field(test,"workflow")))
                        reasons.Add($"run[{index}] {Field(test,"workflow")}");
                    foreach (var key in new[]{"when","then","never","write","wait"})
                    {
                        if (!test.Children.TryGetValue(key,out var node)) continue;
                        if (node is not YamlScalarNode scalar)
                        {
                            if (rename) throw new ArgumentException("Review structured expectation operands before renaming.");
                            reasons.Add($"{section}[{index}] structured {key}");
                            continue;
                        }
                        if(Field(test,key).Contains('{'))
                        {
                            hits.Add(new {file,flow=Field(test,"name"),node=key,kind="dynamic expectation",exact=false,section,index});
                            reasons.Add($"{section}[{index}] dynamic {key}");
                        }
                        if (!token.IsMatch(Field(test,key))) continue;
                        if (ambiguous && rename) throw new ArgumentException("Specify the device for a matching expectation.");
                        fields.Add((key,scalar));
                        hits.Add(new { file,flow = Field(test,"name"),node = key,kind = "expectation",exact = !ambiguous,section,index });
                        if (ambiguous || section == "client") reasons.Add($"{section}[{index}] {key}");
                        else if (!selected.Contains(index)) selected.Add(index);
                    }
                }
            }
            string revision = RenamePatches.Digest(yaml);
            bool fullSuite = reasons.Count > 0;
            regression = new { file, revision, count, selected, guards, fullSuite, reasons,
                selection = fullSuite || selected.Count == 0 ? null : revision + ":" + string.Join(",",selected),
                preserveRunAndClient = true };
            patches?.Suite(file,yaml,fields,s => ReadYaml(s));
        }
        return new { device,move,hits,workflowScope,regression,patches = patches?.Files,completeProject = false, saved = false, executed = false };
    }
}
}
