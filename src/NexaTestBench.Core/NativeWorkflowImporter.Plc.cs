using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace NexaTestBench.Core
{
    public static partial class NativeWorkflowImporter
    {
        private const string PlcKind = "plc-workflow";
        private static readonly Regex Assignment = new(@"^\s*([A-Za-z0-9_-]{1,128})\.([A-Za-z0-9_-]{1,128})\s*=\s*([01])\s*$", RegexOptions.CultureInvariant);

        private static void ReadPlc(DraftState state)
        {
            string source = state.Request.PlcWorkflow!.Name;
            try
            {
                using var json = JsonDocument.Parse(state.Request.PlcWorkflow.Content, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
                XDocument map = SafeXml(state.Request.PlcMap!.Content);
                if (map.Root?.Name.LocalName != "PLCDriver") { state.Error("PLC.MAP_FORMAT", state.Request.PlcMap.Name, "root", "Expected native PLCDriver MAP XML."); return; }
                JsonElement root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object || Text(root, "version") != "2.0")
                { state.Error("PLC.FORMAT", source, "root", "Only canonical native PLC workflow v2 is supported; expand compact workflows in the native editor first."); return; }
                CheckKeys(state, source, "root", root, new[] { "version", "metadata", "graph", "editor", "extensions" });
                if (HasNonEmptyObject(root, "extensions")) state.Error("PLC.EXTENSION", source, "extensions", "Unknown execution extensions cannot be translated.");
                if (root.TryGetProperty("editor", out _)) state.Warn("PLC.LAYOUT", source, "editor", "Native layout is not a TestBench execution property; the source hash is retained.");
                if (!root.TryGetProperty("graph", out JsonElement graph) || graph.ValueKind != JsonValueKind.Object ||
                    !graph.TryGetProperty("nodes", out JsonElement nodes) || nodes.ValueKind != JsonValueKind.Array ||
                    !graph.TryGetProperty("edges", out JsonElement edges) || edges.ValueKind != JsonValueKind.Array || nodes.GetArrayLength() is < 1 or > MaxSteps)
                { state.Error("PLC.GRAPH", source, "graph", "Expected a bounded graph of 1–128 nodes and explicit edges."); return; }
                CheckKeys(state, source, "graph", graph, new[] { "nodes", "edges" });
                // Inspect every node so unsupported branches and native nodes are diagnosed rather than dropped.
                var byId = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                var outputs = new Dictionary<string, string>(StringComparer.Ordinal);
                var incoming = new HashSet<string>(StringComparer.Ordinal);
                int i = 0;
                foreach (JsonElement node in nodes.EnumerateArray())
                {
                    string loc = $"graph.nodes[{i++}]";
                    string? id = Text(node, "id");
                    if (id is null || !Ref.IsMatch(id) || !byId.TryAdd(id, node)) { state.Error("PLC.NODE_ID", source, loc, "Missing, unsupported or duplicate node identifier."); continue; }
                    CheckKeys(state, source, loc, node, new[] { "id", "typeId", "joinPolicy", "properties", "ports", "extensions" });
                    if (Text(node, "typeId") != "plc.write") state.Error("PLC.NODE_UNSUPPORTED", source, loc, "Only a single literal PLC bit write maps to a TestBench step. Native waits, branches, delays, variables, calls and repeats are not flattened.");
                    if (node.TryGetProperty("joinPolicy", out _) && Text(node, "joinPolicy") != "all") state.Error("PLC.BRANCH", source, loc, "Non-all join semantics are not imported.");
                    if (HasNonEmptyObject(node, "extensions")) state.Error("PLC.EXTENSION", source, loc, "Node execution extensions cannot be translated.");
                    if (!SimplePorts(node)) state.Error("PLC.PORTS", source, loc, "Only a single in/out port is representable.");
                }
                int edgeIndex = 0;
                if (edges.GetArrayLength() > MaxSteps) state.Error("PLC.GRAPH", source, "graph.edges", "Too many edges.");
                foreach (JsonElement edge in edges.EnumerateArray())
                {
                    string loc = $"graph.edges[{edgeIndex++}]";
                    CheckKeys(state, source, loc, edge, new[] { "id", "from", "to" });
                    if (!edge.TryGetProperty("from", out var from) || !edge.TryGetProperty("to", out var to) || from.ValueKind != JsonValueKind.Object || to.ValueKind != JsonValueKind.Object)
                    { state.Error("PLC.EDGE", source, loc, "Invalid edge endpoint."); continue; }
                    CheckKeys(state, source, loc + ".from", from, new[] { "nodeId", "portId" }); CheckKeys(state, source, loc + ".to", to, new[] { "nodeId", "portId" });
                    if (Text(from, "nodeId") is not string a || Text(to, "nodeId") is not string b || !byId.ContainsKey(a) || !byId.ContainsKey(b) || Text(from, "portId") != "out" || Text(to, "portId") != "in" || !outputs.TryAdd(a, b) || !incoming.Add(b))
                        state.Error("PLC.BRANCH", source, loc, "Only an unambiguous sequential path with out→in edges is supported.");
                }
                string[] roots = byId.Keys.Where(id => !incoming.Contains(id)).ToArray();
                var order = new List<string>();
                if (roots.Length == 1)
                {
                    string? current = roots[0];
                    while (current is not null && !order.Contains(current, StringComparer.Ordinal)) { order.Add(current); current = outputs.GetValueOrDefault(current); }
                    if (current is not null || order.Count != byId.Count || edgeIndex != byId.Count - 1) state.Error("PLC.BRANCH", source, "graph", "Graph is cyclic, disconnected or not a single path.");
                }
                else state.Error("PLC.BRANCH", source, "graph", "Graph must have exactly one start node.");

                ReadPlcTrigger(state, root, map);
                // Validate MAP references of representable writes even when an unrelated native node is unsupported.
                foreach (string id in (order.Count == byId.Count ? order : byId.Keys.ToList()))
                {
                    JsonElement node = byId[id];
                    if (Text(node, "typeId") != "plc.write") continue;
                    string loc = $"node:{id}";
                    if (!node.TryGetProperty("properties", out JsonElement prop) || prop.ValueKind != JsonValueKind.Object)
                    { state.Error("PLC.WRITE", source, loc, "Missing literal write properties."); continue; }
                    string? tag = null, item = null, value = null;
                    if (Text(prop, "writes") is string writes)
                    {
                        CheckKeys(state, source, loc, prop, new[] { "writes" });
                        Match match = Assignment.Match(writes);
                        if (match.Success) (tag, item, value) = (match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value);
                        else state.Error("PLC.WRITE_ATOMIC_OR_VALUE", source, loc, "Multiple/atomic writes, expressions and non-bit values are not representable.");
                    }
                    else
                    {
                        CheckKeys(state, source, loc, prop, new[] { "tag", "item", "value" });
                        (tag, item, value) = (Text(prop, "tag"), Text(prop, "item"), Scalar(prop, "value"));
                    }
                    if (tag is null || item is null || value is not ("0" or "1") || !Ref.IsMatch(tag) || !Ref.IsMatch(item))
                    { state.Error("PLC.WRITE", source, loc, "Only one explicit TAG.ITEM = 0/1 write is supported."); continue; }
                    AddPlcSignal(state, map, tag, item, value == "1", "plc", loc);
                }
            }
            catch (JsonException) { state.Error("PLC.JSON", source, "root", "Invalid or duplicate-key native workflow JSON."); }
            catch (XmlException) { state.Error("PLC.MAP_XML", state.Request.PlcMap!.Name, "root", "Invalid or forbidden MAP XML (DTD/external entities are not accepted)."); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or OverflowException)
            { state.Error("PLC.FORMAT", source, "root", "The native PLC workflow or MAP contains unsupported structure."); }
        }

        private static void ReadPlcTrigger(DraftState state, JsonElement root, XDocument map)
        {
            string source = state.Request.PlcWorkflow!.Name;
            const string loc = "metadata.extensions.nexa.plcemu.trigger";
            if (!root.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object ||
                !metadata.TryGetProperty("extensions", out var extension) || extension.ValueKind != JsonValueKind.Object ||
                !extension.TryGetProperty("nexa.plcemu", out var native) || native.ValueKind != JsonValueKind.Object ||
                !native.TryGetProperty("trigger", out var trigger) || trigger.ValueKind != JsonValueKind.Object)
            { state.Error("PLC.TRIGGER", source, loc, "Explicit native PLC trigger required; autonomous startup/interval behavior is not inferred."); return; }
            CheckKeys(state, source, "metadata.extensions", extension, new[] { "nexa.plcemu" });
            CheckKeys(state, source, "metadata.extensions.nexa.plcemu", native, new[] { "trigger" });
            if (trigger.EnumerateObject().Any(p => p.Name != "value" && p.Value.ValueKind != JsonValueKind.String))
            { state.Error("PLC.TRIGGER_UNSUPPORTED", source, loc, "Native trigger properties must be explicit scalar values."); return; }
            string? on = Text(trigger, "on");
            if (on == "manual")
            {
                CheckKeys(state, source, loc, trigger, new[] { "on" });
                state.Warn("PLC.MANUAL_REVIEW", source, loc, "The manually started draft's PLC writes are stimuli; add client observations if needed.");
                return;
            }
            if (on != "write") { state.Error("PLC.TRIGGER_UNSUPPORTED", source, loc, "Startup, interval and other autonomous triggers are not translated into a one-run TestBench draft."); return; }
            CheckKeys(state, source, loc, trigger, new[] { "on", "tag", "item", "op", "value", "source", "whileRunning" });
            if (Text(trigger, "source") is string owner && owner != "client" || Text(trigger, "op") is string op && op != "eq" || Text(trigger, "whileRunning") is string concurrency && concurrency != "skip")
            { state.Error("PLC.TRIGGER_UNSUPPORTED", source, loc, "Only client equality-triggered single occurrence is supported; any-source or queued triggers are not translated."); return; }
            if (Text(trigger, "tag") is not string tag || Text(trigger, "item") is not string item || !Ref.IsMatch(tag) || !Ref.IsMatch(item) || Scalar(trigger, "value") != "1")
            { state.Error("PLC.TRIGGER_UNSUPPORTED", source, loc, "Only explicit client bit-ON triggers are supported; a bit-OFF initial state has no observable transition without an explicit baseline."); return; }
            state.Warn("PLC.TRIGGER_EDGE_REVIEW", source, loc, "This single-occurrence draft observes the client bit transition to ON; native repeated same-value writes/autonomous re-triggering are not represented. Review the observation semantics before running.");
            AddPlcSignal(state, map, tag, item, true, "client", loc);
        }

        private static void AddPlcSignal(DraftState state, XDocument map, string tag, string item, bool on, string owner, string loc)
        {
            string source = state.Request.PlcMap!.Name;
            var matches = map.Descendants().Where(e => e.Name.LocalName == "Block" && (string?)e.Attribute("Name") == tag).ToArray();
            if (matches.Length != 1) { state.Error("PLC.MAP_REF", source, loc, "Referenced MAP block is missing or ambiguous."); return; }
            XElement block = matches[0];
            var items = block.Elements().Where(e => e.Name.LocalName == "Item" && (string?)e.Attribute("Name") == item).ToList();
            foreach (XElement group in block.Elements().Where(e => e.Name.LocalName == "ItemGroup"))
            {
                string? groupName = (string?)group.Attribute("Name");
                XElement[] definitions = map.Descendants().Where(e => e.Name.LocalName == "ItemGroup" && (string?)e.Attribute("Name") == groupName && e.Elements().Any(c => c.Name.LocalName == "Item")).ToArray();
                if (definitions.Length != 1) { state.Error("PLC.MAP_REF", source, loc, "Referenced MAP item group is missing or ambiguous."); return; }
                items.AddRange(definitions[0].Elements().Where(e => e.Name.LocalName == "Item" && (string?)e.Attribute("Name") == item));
            }
            if (items.Count != 1) { state.Error("PLC.MAP_REF", source, loc, "Referenced MAP item is missing or ambiguous; IO aliases are not inferred."); return; }
            XElement member = items[0];
            if (block.Attributes().Any(a => a.Name.LocalName is not ("Name" or "DeviceCode" or "HeadDevice" or "Points" or "Description" or "Comment" or "Note")) ||
                member.Attributes().Any(a => a.Name.LocalName is not ("Name" or "Offset" or "Points" or "Representation" or "Multiplier" or "Description" or "Comment" or "Note")))
            { state.Error("PLC.MAP_PROPERTY", source, loc, "Referenced MAP item/block has unsupported attributes."); return; }
            string? device = (string?)block.Attribute("DeviceCode");
            bool hex = device is "X" or "Y" or "B";
            if (!(hex || device is "SM" or "M" or "L") || (string?)member.Attribute("Representation") is string rep && rep != "BIT" ||
                (string?)member.Attribute("Multiplier") is string mult && mult != "1" || (string?)member.Attribute("Points") != "1" ||
                !int.TryParse((string?)block.Attribute("HeadDevice"), hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out int head) ||
                !int.TryParse((string?)member.Attribute("Offset") ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out int offset) ||
                head < 0 || offset < 0 || (long)head + offset > (hex ? 0xFFFFFF : 9_999_999))
            { state.Error("PLC.MAP_BIT_UNSUPPORTED", source, loc, "Only a single unscaled bit-device item (SM/M/L decimal or X/Y/B hexadecimal) is compatible with TestBench's PLC signal map."); return; }
            if (block.Attribute("Points") is XAttribute points && (!int.TryParse(points.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int blockCount) || offset >= blockCount))
            { state.Error("PLC.MAP_RANGE", source, loc, "Item offset is outside the declared MAP block."); return; }
            string signal = $"{tag}.{item}", address = device + (head + offset).ToString(hex ? "X" : "D", CultureInfo.InvariantCulture);
            if (state.Signals.Any(p => p.Key != signal && p.Value?.GetValue<string>() == address))
            { state.Error("PLC.MAP_ALIAS", source, loc, "Two referenced MAP items alias the same PLC bit; ownership is ambiguous."); return; }
            state.Signals[signal] = address;
            state.Step(PlcKind, loc, owner, new JsonObject { ["from"] = owner, ["to"] = owner == "client" ? "plc" : "client", ["sig"] = signal, ["on"] = on,
                ["text"] = $"Imported {owner} {signal} = {(on ? 1 : 0)}", ["expect"] = $"{signal} {(on ? "ON" : "OFF")}" });
        }

        private static bool SimplePorts(JsonElement node)
        {
            if (!node.TryGetProperty("ports", out var ports) || ports.ValueKind != JsonValueKind.Array || ports.GetArrayLength() != 2) return false;
            return ports.EnumerateArray().All(p => p.ValueKind == JsonValueKind.Object && p.EnumerateObject().All(a => a.Name is "id" or "direction")) &&
                ports.EnumerateArray().Count(p => Text(p, "id") == "in" && Text(p, "direction") == "input") == 1 &&
                ports.EnumerateArray().Count(p => Text(p, "id") == "out" && Text(p, "direction") == "output") == 1;
        }
        private static string? Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
        private static string? Scalar(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) ? item.ValueKind switch { JsonValueKind.String => item.GetString(), JsonValueKind.Number => item.GetRawText(), _ => null } : null;
        private static bool HasNonEmptyObject(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) && (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Any());
        private static void CheckKeys(DraftState state, string source, string loc, JsonElement value, string[] allowed)
        {
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Any(p => !allowed.Contains(p.Name, StringComparer.Ordinal)))
                state.Error("PLC.UNKNOWN_PROPERTY", source, loc, "Unsupported native property would lose semantics; no draft returned.");
        }
    }
}
