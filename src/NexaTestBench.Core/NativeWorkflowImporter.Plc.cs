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
using NexaEmulator.Tags;
using NexaEmulator.Workflows;

namespace NexaTestBench.Core
{
    public static partial class NativeWorkflowImporter
    {
        private const string PlcKind = "plc-workflow";
        private static readonly Regex LegacyBitAddress = new(@"^(?:(?:SM|M|L)[0-9]{1,7}|[XYB][0-9A-F]{1,6})$", RegexOptions.CultureInvariant);

        private static void ReadPlc(DraftState state)
        {
            string source = state.Request.PlcWorkflow!.Name;
            try
            {
                using var json = JsonDocument.Parse(state.Request.PlcWorkflow.Content, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
                XDocument map = SafeXml(state.Request.PlcMap!.Content);
                if (map.Root?.Name.LocalName != "PLCDriver") { state.Error("PLC.MAP_FORMAT", state.Request.PlcMap.Name, "root", "Expected native PLCDriver MAP XML."); return; }
                MapReadResult nativeMap = PlcMapReader.Read(map);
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
                    if (Text(node, "typeId") != "plc.write") state.Error("PLC.NODE_UNSUPPORTED", source, loc, "Only a single literal PLC item write maps to a TestBench step. Native waits, branches, delays, variables, calls and repeats are not flattened.");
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

                ReadPlcTrigger(state, root, map, nativeMap);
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
                        var entries = WriteList.Parse(writes, null);
                        if (entries.Count == 1) (tag, item, value) = (entries[0].Tag, entries[0].Item, entries[0].Value);
                        else state.Error("PLC.WRITE_ATOMIC_OR_VALUE", source, loc, "Multiple/atomic writes and expressions are not representable.");
                    }
                    else
                    {
                        CheckKeys(state, source, loc, prop, new[] { "tag", "item", "value" });
                        (tag, item, value) = (Text(prop, "tag"), Text(prop, "item"), Scalar(prop, "value"));
                    }
                    if (tag is null || item is null || value is null || value.Contains('{') || value.Contains('}') || value.Length > 4096 || !Ref.IsMatch(tag) || !Ref.IsMatch(item))
                    { state.Error("PLC.WRITE", source, loc, "Only one explicit literal TAG.ITEM write is supported; dynamic templates are not evaluated."); continue; }
                    AddPlcSignal(state, map, nativeMap, tag, item, value, "plc", loc, false);
                }
            }
            catch (JsonException) { state.Error("PLC.JSON", source, "root", "Invalid or duplicate-key native workflow JSON."); }
            catch (XmlException) { state.Error("PLC.MAP_XML", state.Request.PlcMap!.Name, "root", "Invalid or forbidden MAP XML (DTD/external entities are not accepted)."); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or OverflowException)
            { state.Error("PLC.FORMAT", source, "root", "The native PLC workflow or MAP contains unsupported structure."); }
        }

        private static void ReadPlcTrigger(DraftState state, JsonElement root, XDocument map, MapReadResult nativeMap)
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
            if (Text(trigger, "tag") is not string tag || Text(trigger, "item") is not string item || !Ref.IsMatch(tag) || !Ref.IsMatch(item) || Scalar(trigger, "value") is not string triggerValue || triggerValue.Contains('{') || triggerValue.Contains('}') || triggerValue.Length > 4096)
            { state.Error("PLC.TRIGGER_UNSUPPORTED", source, loc, "Only explicit literal native client equality triggers are supported."); return; }
            state.Warn("PLC.TRIGGER_EDGE_REVIEW", source, loc, "This single-occurrence draft observes the exact client equality; native repeated same-value writes/autonomous re-triggering are not represented. Review the observation semantics before running.");
            AddPlcSignal(state, map, nativeMap, tag, item, triggerValue, "client", loc, true);
        }

        private static void AddPlcSignal(DraftState state, XDocument map, MapReadResult nativeMap, string tag, string item, string value, string owner, string loc, bool trigger)
        {
            string source = state.Request.PlcMap!.Name;
            var matches = map.Descendants().Where(e => e.Name.LocalName == "Block" && string.Equals((string?)e.Attribute("Name"), tag, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) { state.Error("PLC.MAP_REF", source, loc, "Referenced MAP block is missing or ambiguous."); return; }
            XElement block = matches[0];
            var items = block.Elements().Where(e => e.Name.LocalName == "Item" && string.Equals((string?)e.Attribute("Name"), item, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (XElement group in block.Elements().Where(e => e.Name.LocalName == "ItemGroup"))
            {
                if (group.Elements().Any(e => e.Name.LocalName == "Item"))
                {
                    items.AddRange(group.Elements().Where(e => e.Name.LocalName == "Item" && string.Equals((string?)e.Attribute("Name"), item, StringComparison.OrdinalIgnoreCase)));
                    continue;
                }
                string? groupName = (string?)group.Attribute("Name");
                XElement[] definitions = map.Descendants().Where(e => e.Name.LocalName == "ItemGroup" && string.Equals((string?)e.Attribute("Name"), groupName, StringComparison.OrdinalIgnoreCase) && e.Elements().Any(c => c.Name.LocalName == "Item")).ToArray();
                if (definitions.Length != 1) { state.Error("PLC.MAP_REF", source, loc, "Referenced MAP item group is missing or ambiguous."); return; }
                items.AddRange(definitions[0].Elements().Where(e => e.Name.LocalName == "Item" && string.Equals((string?)e.Attribute("Name"), item, StringComparison.OrdinalIgnoreCase)));
            }
            if (items.Count != 1) { state.Error("PLC.MAP_REF", source, loc, "Referenced MAP item is missing or ambiguous; IO aliases are not inferred."); return; }
            XElement member = items[0];
            if (block.Attributes().Any(a => a.Name.LocalName is not ("Name" or "DeviceCode" or "HeadDevice" or "Points" or "Description" or "Comment" or "Note")) ||
                member.Attributes().Any(a => a.Name.LocalName is not ("Name" or "Offset" or "Points" or "Representation" or "Multiplier" or "Description" or "Comment" or "Note")))
            { state.Error("PLC.MAP_PROPERTY", source, loc, "Referenced MAP item/block has unsupported attributes."); return; }
            // Native parser owns device radix, word/bit offsets and representation normalization.
            // Retain strict per-item ambiguity/attribute validation above: native warnings can otherwise
            // fall back to a different representation, which is unacceptable for an exact draft.
            var nativeBlock = nativeMap.Blocks.SingleOrDefault(b => b.Name == tag);
            var nativeItem = nativeBlock?.Items.SingleOrDefault(i => i.Name == item);
            if (nativeBlock is null || nativeItem is null)
            { state.Error("PLC.MAP_BIT_UNSUPPORTED", source, loc, "MAP address or field cannot be parsed by the native reader."); return; }
            long firstBit = (long)nativeItem.Offset * 16 + Math.Max(nativeItem.BitOffset, 0);
            long offset = nativeItem.IsWordBit ? firstBit / 16 : nativeItem.Offset;
            long end = nativeItem.IsWordBit ? (firstBit + nativeItem.Points + 15) / 16 : (long)nativeItem.Offset + nativeItem.Points;
            if ((long)nativeBlock.HeadDevice + offset > 0xFFFFFF || end > nativeBlock.Points ||
                (long)nativeBlock.HeadDevice + end - 1 > 0xFFFFFF || nativeItem.IsWordBit && firstBit > int.MaxValue)
            { state.Error("PLC.MAP_RANGE", source, loc, "Item offset/width exceeds the declared MAP block or native address range."); return; }
            string signal = $"{tag}.{item}", address = nativeBlock.ItemAddress(nativeItem);
            string? rawRepresentation = (string?)member.Attribute("Representation");
            // The native reader intentionally tolerates malformed multipliers by falling back to 1.
            // Exact conversion must reject that fallback, not silently change the wire value.
            if (member.Attribute("Multiplier") is XAttribute multiplier &&
                (!double.TryParse(multiplier.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) || !Bcl.IsFinite(scale) || scale != nativeItem.Multiplier))
            { state.Error("PLC.MAP_TYPED_UNSUPPORTED", source, loc, "Invalid native MAP multiplier; a guessed fallback changes the field value."); return; }
            var output = new JsonObject { ["from"] = owner, ["to"] = owner == "client" ? "plc" : "client",
                ["text"] = $"Imported {owner} {signal} = {value}", ["expect"] = $"{signal} = {value}" };
            if (nativeBlock.IsBitDevice)
            {
                if (nativeItem.IsWordBit || nativeItem.Representation != ItemRepresentation.BIT || nativeItem.Points != 1 || nativeItem.Multiplier != 1 ||
                    rawRepresentation is not (null or "BIT") || !LegacyBitAddress.IsMatch(address) || value is not ("0" or "1"))
                { state.Error("PLC.MAP_BIT_UNSUPPORTED", source, loc, "Only a single unscaled bit-device item with literal 0/1 is representable."); return; }
                if (trigger && value != "1")
                { state.Error("PLC.TRIGGER_UNSUPPORTED", source, loc, "A bit-OFF initial state has no observable transition without an explicit baseline."); return; }
                if (state.Signals.Any(p => p.Key != signal && p.Value?.GetValue<string>() == address))
                { state.Error("PLC.MAP_ALIAS", source, loc, "Two referenced MAP items alias the same PLC bit; ownership is ambiguous."); return; }
                state.Signals[signal] = address;
                output["sig"] = signal; output["on"] = value == "1";
            }
            else
            {
                // Do not infer a missing, unknown or fallback native representation.
                if (rawRepresentation != nativeItem.Representation.ToString() ||
                    nativeItem.IsWordBit != (nativeItem.Representation == ItemRepresentation.BIT))
                { state.Error("PLC.MAP_BIT_UNSUPPORTED", source, loc, "A native word field requires explicit supported representation, and a BIT on a word requires an explicit bit offset."); return; }
                var field = new PlcItemDefinition(address, nativeItem.Representation.ToString(), nativeItem.Points, nativeItem.Multiplier);
                if (field.ValidationError is not null)
                { state.Error("PLC.MAP_TYPED_UNSUPPORTED", source, loc, "The referenced native typed field is not supported: " + field.ValidationError); return; }
                try
                {
                    if (field.CanonicalValue(value) != value)
                    { state.Error("PLC.TYPED_VALUE", source, loc, "The literal changes when encoded/decoded by the native codec; supply an exact canonical value."); return; }
                }
                catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
                { state.Error("PLC.TYPED_VALUE", source, loc, "The literal does not fit the native field representation/width."); return; }
                var definition = new JsonObject { ["address"] = address, ["representation"] = field.RepresentationName, ["points"] = field.Points };
                if (field.Multiplier != 1) definition["multiplier"] = field.Multiplier;
                state.PlcItems[signal] = definition;
                output["plcItem"] = signal; output["plcValue"] = value;
                if (owner == "client")
                {
                    output["limit"] = Limit(5);
                    state.Warn("PLC.TYPED_DEADLINE_REVIEW", source, loc, "A five-second bounded receive deadline is proposed for the one-run TestBench draft; review the actual timing.");
                }
            }
            state.Step(PlcKind, loc, owner, output);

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
