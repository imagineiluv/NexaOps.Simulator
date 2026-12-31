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
using NexaSimulator.Secs;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace NexaTestBench.Core
{
    public static partial class NativeWorkflowImporter
    {
        private const string SecsKind = "secs-scenario";
        private static readonly Regex SxFy = new(@"^S([0-9]{1,3})F([0-9]{1,3})$", RegexOptions.CultureInvariant);
        private static readonly Regex Duration = new(@"^([0-9]+(?:\.[0-9]{1,3})?)(ms|s)$", RegexOptions.CultureInvariant);

        private sealed record SecsField(string Name, string Type, string Value, int Count);
        private sealed record SmdMessage(string Name, string Code, byte Stream, byte Function, string Direction, bool Wait, JsonNode? Shape, IReadOnlyList<SecsField> Fields, IReadOnlyList<Example>? RepeatRows = null, NativeSecsShapeContract? Dynamic = null);

        private static void ReadSecs(DraftState state)
        {
            string source = state.Request.SecsScenario!.Name;
            try
            {
                var yaml = new YamlStream();
                using (var reader = new StringReader(state.Request.SecsScenario.Content)) yaml.Load(reader);
                if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root || !BoundedYaml(root))
                { state.Error("SECS.YAML_FORMAT", source, "root", "Expected one bounded YAML mapping with scalar keys and no aliases/shared nodes."); return; }
                XDocument smd = SafeXml(state.Request.SecsSmd!.Content);
                if (smd.Root?.Name.LocalName != "SECSMessage") { state.Error("SECS.SMD_FORMAT", state.Request.SecsSmd.Name, "root", "Expected native SECSMessage SMD XML."); return; }
                YKeys(state, source, "root", root, new[] { "name", "group", "enabled", "start", "steps" });
                if (YGet(root, "enabled") is not null && (!bool.TryParse(YText(root, "enabled"), out bool enabled) || !enabled)) state.Error("SECS.DISABLED", source, "enabled", "Disabled native scenarios are not made executable by import.");
                if (new[] { "name", "group", "enabled", "start" }.Any(k => YGet(root, k) is YamlNode raw && raw is not YamlScalarNode))
                { state.Error("SECS.YAML_FORMAT", source, "root", "Native scenario metadata must be scalar."); return; }
                string? start = YText(root, "start") ?? "manual";
                if (start is not ("manual" or "connected" or "received")) state.Error("SECS.TRIGGER_UNSUPPORTED", source, "start", "Only native manual, connected or first-received single-run stimuli are supported; periodic and other autonomous triggers are not flattened.");
                else if (start != "manual") state.Warn("SECS.TRIGGER_REVIEW", source, "start", "The native autonomous trigger is represented as a single operator-started draft; repeated native launches are not imported.");
                if (YGet(root, "steps") is not YamlSequenceNode steps || steps.Children.Count is < 1 or > MaxSteps)
                { state.Error("SECS.STEPS", source, "steps", "Provide 1–128 explicit native steps."); return; }
                if (start == "received" && (steps.Children[0] is not YamlMappingNode first || YText(first, "receive") is null))
                    state.Error("SECS.TRIGGER_UNSUPPORTED", source, "steps[0]", "Received trigger requires an explicit first receive step.");
                string owner = state.Request.SecsOwner == NativeSecsOwner.TcHost ? "tc" : "client";
                string counterpart = owner == "tc" ? "client" : "tc";
                if (start == "connected") AddConnected(state, "start", 30);
                state.Warn("SECS.HSMS_READY_REVIEW", source, "link", "TestBench HSMS establishes its own communication-ready session; native transport-only handshake/automatic reply settings are not inferred from a scenario file.");
                foreach (var (node, loc, repeated) in ExpandNativeSecsSteps(state, source, steps))
                {
                    if (node is not YamlMappingNode step) { state.Error("SECS.STEP", source, loc, "Expected a native step mapping."); continue; }
                    if (new[] { "repeat", "if", "else", "steps", "delay", "while", "link", "ackCode" }.Any(k => YGet(step, k) is not null))
                    { state.Error("SECS.ADVANCED_STEP", source, loc, "Nested repeat/branch/delay/multiple-link or explicit ACK-code semantics are not flattened; edit in the native tool or author an explicit TestBench scenario."); continue; }
                    YKeys(state, source, loc, step, new[] { "send", "reply", "receive", "answer", "set", "values", "within", "wait" });
                    if (new[] { "send", "receive", "reply", "answer", "values", "within", "wait" }.Any(k => YGet(step, k) is YamlNode raw && raw is not YamlScalarNode))
                    { state.Error("SECS.STEP", source, loc, "Native operation fields must be explicit scalars."); continue; }
                    bool values = false;
                    if (YGet(step, "values") is YamlNode valueNode && (valueNode is not YamlScalarNode valueScalar || !bool.TryParse(valueScalar.Value, out values)))
                    { state.Error("SECS.VALUES", source, loc, "values must be an explicit boolean."); continue; }
                    string? send = YText(step, "send"), receive = YText(step, "receive"), wait = YText(step, "wait");
                    if (new[] { send, receive, wait }.Count(v => v is not null) != 1)
                    { state.Error("SECS.STEP", source, loc, "Exactly one of send, receive or wait is required."); continue; }
                    if (wait is not null)
                    {
                        YKeys(state, source, loc, step, new[] { "wait", "within" });
                        if (wait != "connected") state.Error("SECS.WAIT_UNSUPPORTED", source, loc, "Only the explicit connected wait is supported.");
                        else if (TryWithin(state, source, loc, YText(step, "within"), 30, out double? within)) AddConnected(state, loc, within);
                        continue;
                    }
                    bool sends = send is not null;
                    if (repeated && (!values || YText(step, sends ? "reply" : "answer") is null))
                    { state.Error("SECS.ADVANCED_STEP", source, loc, "Finite repeat children require explicit values:true and a paired reply or answer."); continue; }
                    if (sends && YGet(step, "within") is not null) { state.Error("SECS.WITHIN", source, loc, "A native send uses link T3, not a receive within deadline."); continue; }
                    if (sends && YGet(step, "answer") is not null || !sends && YGet(step, "reply") is not null)
                    { state.Error("SECS.STEP", source, loc, "Reply and answer must belong to their respective send/receive action."); continue; }
                    string reference = send ?? receive!;
                    SmdMessage? primary = Smd(state, smd, reference, loc, nativeEmits: sends, values);
                    if (primary is null) continue;
                    string sender = sends ? owner : counterpart;
                    if (!DirectionAllows(primary.Direction, sender)) { state.Error("SECS.DIRECTION", source, loc, "SMD message direction conflicts with the explicitly selected source owner."); continue; }
                    string? responseRef = YText(step, sends ? "reply" : "answer");
                    SmdMessage? secondary = responseRef is null ? null : Smd(state, smd, responseRef, loc + ".response", nativeEmits: !sends, values);
                    if (responseRef is not null && secondary is null) continue;
                    if (primary.Function % 2 == 0) { state.Error("SECS.PRIMARY", source, loc, "A native primary must use an odd function; an unpaired secondary cannot be imported."); continue; }
                    if (repeated && (!primary.Wait || secondary is null || primary.Dynamic is not null || secondary.Dynamic is not null))
                    { state.Error("SECS.ADVANCED_STEP", source, loc, "Finite repeat requires a closed, literal W transaction; dynamic receive contracts remain supported only outside this static subset."); continue; }
                    if (primary.Wait != (secondary is not null))
                    { state.Error("SECS.REPLY_REQUIRED", source, loc, "An explicit matching reply/answer is required for W primaries; automatic or unspecified reply semantics are not inferred."); continue; }
                    if (secondary is not null && (secondary.Stream != primary.Stream || secondary.Function != primary.Function + 1 || secondary.Wait || !DirectionAllows(secondary.Direction, sender == "tc" ? "client" : "tc")))
                    { state.Error("SECS.REPLY_PAIR", source, loc, "SMD reply must be the opposite-direction matching secondary with W=false."); continue; }
                    if (primary.Wait && state.Request.SecsT3Seconds is null)
                    { state.Error("SECS.T3_REQUIRED", source, loc, "Supply the actual native T3 setting; the scenario file alone does not define it."); continue; }
                    Dictionary<string, string>? overrides = ReadOverrides(state, source, loc, YGet(step, "set"), sends ? primary : secondary);
                    if (overrides is null) continue;
                    double? deadline = null;
                    if (!sends && !TryWithin(state, source, loc, YText(step, "within"), 3, out deadline)) continue;
                    if (repeated && !sends && deadline is null)
                    { state.Error("SECS.ADVANCED_STEP", source, loc, "Finite repeated receive requires a positive observation deadline."); continue; }
                    // Native receive and reply can match the provided SMD exemplar exactly (values:true),
                    // or just its shape. TestBench captures/renews incoming fields for shape-only matching.
                    if (!sends && sender == "tc" && YGet(step, "within") is not null)
                        state.Warn("SECS.TIMING_REVIEW", source, loc, "The native equipment-owned receive deadline cannot be proven from a surrogate TC send; review client timing externally.");
                    bool primaryLoose = !sends && !values;
                    bool secondaryLoose = sends && !values;
                    AddSecsStep(state, primary, sender, sends ? overrides : new(), primaryLoose,
                        !sends && sender == "client" ? deadline : null, loc + ".primary", false, nativeEmits: sends);
                    if (secondary is not null)
                    {
                        string responseSender = sender == "tc" ? "client" : "tc";
                        AddSecsStep(state, secondary, responseSender, !sends ? overrides : new(), secondaryLoose,
                            sends && responseSender == "client" ? state.Request.SecsT3Seconds : null, loc + ".secondary", true, nativeEmits: !sends);
                    }
                }
            }
            catch (YamlException) { state.Error("SECS.YAML", source, "root", "Invalid native scenario YAML or duplicate key."); }
            catch (XmlException) { state.Error("SECS.SMD_XML", state.Request.SecsSmd!.Name, "root", "Invalid or forbidden SMD XML (no DTD/external entities)."); }
            catch (SmdException) { state.Error("SECS.SMD_FORMAT", state.Request.SecsSmd!.Name, "root", "Selected SMD definition is rejected by the native SMD schema."); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or OverflowException)
            { state.Error("SECS.FORMAT", source, "root", "Native scenario or SMD contains unsupported structure."); }
        }

        // The native repeat loop executes its body in order. Only statically bounded, literal
        // transaction pairs can be translated without inventing round state or retry semantics.
        private static IEnumerable<(YamlNode Node, string Location, bool Repeated)> ExpandNativeSecsSteps(
            DraftState state, string source, YamlSequenceNode steps)
        {
            const int maxRepeat = 8;
            for (int i = 0; i < steps.Children.Count; i++)
            {
                YamlNode node = steps.Children[i];
                string loc = $"steps[{i}]";
                if (node is not YamlMappingNode group || YGet(group, "repeat") is null)
                { yield return (node, loc, false); continue; }

                if (group.Children.Count != 2 || YGet(group, "steps") is not YamlSequenceNode body ||
                    !int.TryParse(YText(group, "repeat"), NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
                    count < 1 || count > maxRepeat || body.Children.Count == 0 ||
                    body.Children.Any(child => child is not YamlMappingNode step ||
                        new[] { "repeat", "if", "else", "steps", "delay", "while", "link", "ackCode", "wait" }.Any(k => YGet(step, k) is not null)))
                {
                    state.Error("SECS.ADVANCED_STEP", source, loc, "Only an explicit finite repeat count of 1-8 with nonempty flat send/reply or receive/answer children is supported.");
                    continue;
                }

                if ((long)count * body.Children.Count * 2 + state.Steps.Count > MaxSteps)
                {
                    state.Error("IMPORT.STEP_LIMIT", source, loc, "Expanded draft exceeds 128 steps.");
                    continue;
                }

                state.Warn("SECS.FINITE_REPEAT_REVIEW", source, loc, $"Expanded {count} explicitly declared iterations into uniquely located literal transaction pairs; this is not an automatic retry.");
                for (int round = 0; round < count; round++)
                    for (int child = 0; child < body.Children.Count; child++)
                        yield return (body.Children[child], $"{loc}.repeat[{round}].steps[{child}]", true);
            }
        }

        private static void AddConnected(DraftState state, string loc, double? within)
        {
            var step = new JsonObject { ["from"] = "tc", ["to"] = "client", ["link"] = "tc", ["both"] = true, ["label"] = "Imported connected wait",
                ["see"] = new JsonObject { ["open"] = "tc" }, ["text"] = "Wait for TestBench communication-ready HSMS", ["expect"] = "Communication ready" };
            if (within is double seconds) step["limit"] = Limit(seconds);
            state.Step(SecsKind, loc, "tc", step);
        }

        private static Dictionary<string, string>? ReadOverrides(DraftState state, string source, string loc, YamlNode? set, SmdMessage? message)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (set is null) return result;
            if (message?.RepeatRows is not null)
            {
                state.Error("SECS.REPEAT_OVERRIDE_UNSUPPORTED", source, loc, "Native repeated item names do not uniquely identify an instance. Import the literal exemplar and edit its explicit indexed TestBench rows instead.");
                return null;
            }
            if (message is null || set is not YamlMappingNode mapping) { state.Error("SECS.SET", source, loc, "Literal overrides require an outgoing SMD message."); return null; }
            foreach (var item in mapping.Children)
            {
                if (item.Key is not YamlScalarNode key || key.Value is not string name || item.Value is not YamlScalarNode value || value.Value is not string text ||
                    text.Contains('{') || text.Contains('}') || !message.Fields.Any(f => f.Name == name))
                { state.Error("SECS.SMD_ITEM", source, loc, "Unknown/ambiguous SMD item, path override or dynamic value; no implicit substitution."); return null; }
                result.Add(name, text);
            }
            return result;
        }

        private static void AddSecsStep(DraftState state, SmdMessage message, string sender, Dictionary<string, string> overrides,
            bool loose, double? within, string loc, bool secondary, bool nativeEmits)
        {
            string source = state.Request.SecsScenario!.Name;
            if (message.Dynamic is not null)
            {
                if(sender!="client" || nativeEmits || (message.Code is "S1F1" or "S1F13"))
                {
                    state.Error("SECS.REPEAT_DYNAMIC_UNSUPPORTED",source,loc,"A native repeating receive requires TestBench to observe the actual incoming message, not a transport handshake or manufactured surrogate send.");
                    return;
                }
                state.Warn("SECS.REPEAT_DYNAMIC_REVIEW",source,loc,"Imported native repeating receive uses actual received count (0..64) and native template structure; values:true checks only explicit outside-repeat literals. Repeated values are observed, never automatically reused.");
            }
            if (message.RepeatRows is not null)
            {
                // Native SmdCheck matches repeating lists by shape and does not check repeated values,
                // even with values:true. A deterministic send is a concrete exemplar, but a native
                // receive is not an exact fixture and must not silently become one.
                if (!nativeEmits)
                {
                    state.Error("SECS.REPEAT_DYNAMIC_UNSUPPORTED", source, loc, "Native repeating receive/reply matching has dynamic counts and ignores repeated values. This exact-fixture importer cannot preserve that behavior, even with values:true.");
                    return;
                }
                state.Warn("SECS.REPEAT_FIXTURE_REVIEW", source, loc, "Imported native outgoing repeated List as the exact supplied count and literal indexed values; this is a concrete test fixture, not a native dynamic receive contract. TestBench bounds each repetition at 64.");
            }
            if (message.Dynamic is null && !message.Wait && !secondary && sender == "client") state.Warn("SECS.W_BIT_REVIEW", source, loc, "Incoming one-way W=false must be confirmed from wire evidence; the generated TestBench row does not assert W=false.");
            if (loose && message.Dynamic is null)
                state.Warn("SECS.MATCH_REVIEW", source, loc, sender == "client" ? "Native shape-only receive/reply is represented by SMD shape with fresh captured values (no exact exemplar comparison)." : "Native shape-only receive would accept other values; this imported surrogate stimulus uses only the supplied SMD exemplar. Review its value selection.");
            if (loose && sender == "client" && message.Fields.Any(f => f.Type == "A" && f.Count > 0))
            {
                state.Error("SECS.ASCII_MATCH_UNSUPPORTED", source, loc, "Native shape-only ASCII maximum-length matching is not equivalent to TestBench capture; specify an exact-value contract or edit the draft manually.");
                return;
            }
            if (sender == "client" && message.Fields.Any(f => f.Type == "A"))
                state.Warn("SECS.ASCII_REVIEW", source, loc, "TestBench ASCII comparison trims trailing padding; strict byte-for-byte trailing whitespace behavior is not asserted by this draft.");
            string[] varying = loose && sender == "client" && message.Dynamic is null ? message.Fields.Select(f => f.Name).ToArray() : Array.Empty<string>();
            var shapeText = message.Shape?.ToJsonString();
            var title = message.Name;
            if (state.Messages[message.Code] is JsonObject existing)
            {
                string? existingShape = existing["body"]?.ToJsonString();
                string[] existingVary = existing["vary"] is JsonArray array ? array.Select(v => v!.GetValue<string>()).ToArray() : Array.Empty<string>();
                if (existingShape != shapeText || !existingVary.SequenceEqual(varying))
                { state.Error("SECS.MESSAGE_CONFLICT", source, loc, "The same SxFy has different shape or match semantics; TestBench has one definition per SxFy."); return; }
            }
            else
            {
                var definition = new JsonObject { ["kind"] = "secs", ["title"] = title };
                if (message.Shape is not null) definition["body"] = message.Shape.DeepClone();
                if (varying.Length > 0) { definition["vary"] = new JsonArray(varying.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()); definition["renew"] = new JsonArray(varying.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()); }
                state.Messages[message.Code] = definition;
            }
            var items = new JsonArray();
            if (message.RepeatRows is not null)
                foreach (Example row in message.RepeatRows) items.Add(new JsonArray(row.Name, row.Value));
            foreach (SecsField field in message.Fields)
            {
                string value = Normalize(field.Type, overrides.GetValueOrDefault(field.Name, field.Value));
                using var valueShape = JsonDocument.Parse(JsonSerializer.Serialize($"{field.Name}:{field.Type}"));
                SecsShape? scalar = SecsShape.Read(valueShape.RootElement);
                if (SmdValues.HasPlaceholder(value) || scalar is null || scalar.ValueOf(value) is null || (field.Type == "A" && ((field.Count > 0 && value.Length > field.Count) || value.EndsWith(' ') || (sender == "client" && !loose && value.Length == 0))))
                { state.Error("SECS.SMD_VALUE", source, loc, "An SMD exemplar or override is not representable as its literal scalar type."); return; }
                // Reuse the native SML encoder after the stricter TestBench literal subset check.
                // Never evaluate SMD placeholders or broaden one scalar to a native array here.
                if (SmlText.Build(SmlText.FormatOf(field.Type), scalar.ValueOf(value)!).Count != (field.Type == "A" ? value.Length : 1))
                { state.Error("SECS.SMD_VALUE", source, loc, "Native SML encoder cannot represent the selected TestBench scalar unchanged."); return; }
                items.Add(new JsonArray(field.Name, value));
            }
            var step = new JsonObject { ["from"] = sender, ["to"] = sender == "tc" ? "client" : "tc", ["link"] = "tc", ["msg"] = message.Code,
                ["text"] = $"Imported {sender} {message.Name}", ["expect"] = $"{message.Code} matches imported SMD contract" };
            if(message.Dynamic is NativeSecsShapeContract nativeContract)
            {
                step["secsMatch"]="nativeShape";
                step["secsValues"]=nativeContract.Values;
                step["secsNative"]=nativeContract.ToJson();
                step["expect"]=$"{message.Code} matches native SMD receive shape and explicit literal assertions";
            }
            else if (message.Shape is not null) step["items"] = items;
            if (secondary) step["reply"] = true;
            if (within is double seconds) step["limit"] = Limit(seconds);
            state.Step(SecsKind, loc, sender, step);
        }

        private static SmdMessage? Smd(DraftState state, XDocument smd, string reference, string loc, bool nativeEmits, bool values)
        {
            string source = state.Request.SecsSmd!.Name;
            if (!PlainName(reference, 160)) { state.Error("SECS.SMD_REF", source, loc, "Invalid SMD reference."); return null; }
            bool generic = SxFy.IsMatch(reference);
            var matches = smd.Root!.Elements().Select(e => (Element: e, Header: e.Element("Header"))).Where(e => e.Header is not null).Where(e => generic
                ? $"S{e.Header!.Element("Stream")?.Value.Trim()}F{e.Header.Element("Function")?.Value.Trim()}" == reference
                : e.Header!.Element("MessageName")?.Value.Trim() == reference).ToArray();
            if (matches.Length != 1) { state.Error("SECS.SMD_REF", source, loc, "SMD reference is missing or ambiguous; name a unique definition."); return null; }
            var (element, header) = matches[0];
            string? name = header!.Element("MessageName")?.Value.Trim(), direction = header.Element("Direction")?.Value.Trim();
            if (!PlainName(name, 160) || direction is not ("H->E" or "H<-E" or "H<->E") ||
                !byte.TryParse(header.Element("Stream")?.Value.Trim(), out byte stream) || stream > 127 || !byte.TryParse(header.Element("Function")?.Value.Trim(), out byte function) ||
                !bool.TryParse(header.Element("Wait")?.Value.Trim(), out bool wait))
            { state.Error("SECS.SMD_FORMAT", source, loc, "SMD definition lacks representable stream/function, direction or W flag."); return null; }
            if (element.Element("DataItem") is not XElement data || data.Elements().Count() > 1)
            { state.Error("SECS.SMD_FORMAT", source, loc, "Expected a single SMD DataItem root (or empty body)."); return null; }
            // The enclosing XML has already been parsed using SafeXml (no DTD or external resolution).
            // Validate the explicitly selected message using the actual native SMD model; keep the
            // stricter TestBench subset checks below rather than flattening native dynamic semantics.
            string selected = new XElement("SECSMessage", new XElement(element)).ToString(SaveOptions.DisableFormatting);
            var native = SmdFile.Parse(selected).Messages.Single();
            var fields = new List<SecsField>();
            JsonNode? shape = null;
            if (native.Body is SmdItem repeated && ContainsRepeat(repeated))
            {
                if(!nativeEmits)
                {
                    // Receive/reply comparison semantics are native, not a literal outgoing exemplar.
                    string sourceHash=state.Sources.Single(s=>s.Kind=="secs-smd").Sha256;
                    if(!NativeSecsShapeContract.TryCreate(selected,sourceHash,native.Name,values,out var nativeContract,out _) || nativeContract is null)
                    {
                        state.Error("SECS.SMD_BODY_UNSUPPORTED",source,loc,"Native repeating receive requires one bounded unambiguous selected SMD shape and explicit fixed outside-repeat literals when values:true.");
                        return null;
                    }
                    return new(native.Name,native.SxFy,native.Stream,native.Function,native.Direction,native.Wait,nativeContract.Descriptor,fields,Dynamic:nativeContract);
                }
                // Keep the selected native SMD authoritative. No unrecognized item attributes,
                // ambiguous named templates, placeholders or inferred values are accepted.
                if (data.Elements().SingleOrDefault() is not XElement raw ||
                    raw.DescendantsAndSelf().Any(node => node.Attributes().Any(a => a.Name.LocalName is not ("ItemName" or "Count" or "Fixed" or "Repeat"))) ||
                    !NativeSecsRepeatShape.TryMap(repeated, SecsShape.RepeatLimit, out var mapped, out _) || mapped is null ||
                    mapped.Rows.Count > MaxFields)
                {
                    state.Error("SECS.SMD_BODY_UNSUPPORTED", source, loc, "A repeated SMD requires a bounded named homogeneous literal exemplar; unsupported attributes, scalar arrays, placeholders and ambiguous item names are rejected.");
                    return null;
                }
                return new(native.Name, native.SxFy, native.Stream, native.Function, native.Direction, native.Wait, mapped.Body, fields, mapped.Rows);
            }
            if (data.Elements().SingleOrDefault() is XElement body && (native.Body is null || !TryShape(body, native.Body, fields, 0, out shape)))
            { state.Error("SECS.SMD_BODY_UNSUPPORTED", source, loc, "Only fixed list structure and uniquely named literal scalar A/B/BOOLEAN/U/I/F items are representable; arrays, variable-length list structure and duplicate item names are rejected."); return null; }
            if (fields.Count > MaxFields || fields.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() != fields.Count)
            { state.Error("SECS.SMD_BODY_UNSUPPORTED", source, loc, "Too many or ambiguous duplicate SMD leaf names."); return null; }
            return new(native.Name, native.SxFy, native.Stream, native.Function, native.Direction, native.Wait, shape, fields);
        }

        private static bool ContainsRepeat(SmdItem item) => item.Repeats || item.Children.Any(ContainsRepeat);

        private static bool TryShape(XElement item, SmdItem native, List<SecsField> fields, int depth, out JsonNode? shape)
        {
            shape = null;
            if (depth > 12 || fields.Count >= MaxFields || item.Attributes().Any(a => a.Name.LocalName is not ("ItemName" or "Count" or "Fixed"))) return false;
            string type = item.Name.LocalName.ToUpperInvariant();
            if (native.Format != type) return false;
            if (!int.TryParse((string?)item.Attribute("Count"), NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count < 0 || count > MaxFields * 32 ||
                !bool.TryParse((string?)item.Attribute("Fixed"), out bool fixedCount)) return false;
            if (type == "L")
            {
                if (!fixedCount || item.Elements().Count() != count || native.Children.Count != count || count > MaxFields) return false;
                var list = new JsonArray();
                foreach (var pair in item.Elements().Zip(native.Children)) { if (!TryShape(pair.First, pair.Second, fields, depth + 1, out var nested)) return false; list.Add(nested); }
                shape = list; return true;
            }
            string? name = (string?)item.Attribute("ItemName");
            if (native.Name != name || native.Count != count || native.Fixed != fixedCount) return false;
            if (!PlainName(name, 128) || name!.Contains(':') || item.HasElements) return false;
            if (type == "A")
            {
                // Fixed exact ASCII length isn't faithfully represented by the TestBench maximum-length shorthand.
                // Only non-fixed exemplar strings are supported; preserve the provided literal, not arbitrary data.
                if (fixedCount || (count > 0 && item.Value.Length > count) || item.Value.Length > 4096) return false;
            }
            else if (!fixedCount || count != 1 || !(type is "B" or "BOOLEAN" or "U1" or "U2" or "U4" or "U8" or "I1" or "I2" or "I4" or "I8" or "F4" or "F8")) return false;
            fields.Add(new(name, type, item.Value, count));
            shape = JsonValue.Create($"{name}:{type}"); return true;
        }

        private static string Normalize(string type, string text)
        {
            if (type == "B" && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && byte.TryParse(text.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte b))
                return b.ToString(CultureInfo.InvariantCulture);
            if (type == "BOOLEAN" && bool.TryParse(text, out bool boolean)) return boolean ? "true" : "false";
            return text;
        }
        private static bool DirectionAllows(string direction, string sender) => direction == "H<->E" || direction == (sender == "tc" ? "H->E" : "H<-E");
        private static string Limit(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture) + "초";
        private static bool TryWithin(DraftState state, string source, string loc, string? raw, double fallback, out double? seconds)
        {
            seconds = fallback;
            if (raw is null) return true;
            if (Duration.Match(raw) is { Success: true } match && double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double parsed))
            {
                if (match.Groups[2].Value == "ms") parsed /= 1000;
                if (parsed == 0) { seconds = null; state.Warn("SECS.INFINITE_REVIEW", source, loc, "Native indefinite wait becomes an operator-bounded TestBench observation (no imported numeric deadline)."); return true; }
                if (parsed is >= .001 and <= 86400) { seconds = parsed; return true; }
            }
            state.Error("SECS.WITHIN", source, loc, "Only finite positive seconds/milliseconds or an explicitly indefinite 0s wait is supported."); return false;
        }
        private static YamlNode? YGet(YamlMappingNode node, string key) => node.Children.FirstOrDefault(p => p.Key is YamlScalarNode scalar && scalar.Value == key).Value;
        private static string? YText(YamlMappingNode node, string key) => YGet(node, key) is YamlScalarNode scalar ? scalar.Value : null;
        private static void YKeys(DraftState state, string source, string loc, YamlMappingNode node, string[] allowed)
        {
            if (node.Children.Keys.Any(k => k is not YamlScalarNode scalar || scalar.Value is null || !allowed.Contains(scalar.Value, StringComparer.Ordinal)))
                state.Error("SECS.UNKNOWN_PROPERTY", source, loc, "Unsupported native YAML property would lose semantics; no draft returned.");
        }
        private static bool BoundedYaml(YamlNode root)
        {
            var seen = new HashSet<YamlNode>(ReferenceEqualityComparer.Instance);
            int count = 0;
            return Visit(root, 0);
            bool Visit(YamlNode node, int depth)
            {
                if (++count > 4096 || depth > 12 || !seen.Add(node) || !node.Anchor.IsEmpty || !node.Tag.IsEmpty) return false;
                return node switch
                {
                    YamlScalarNode scalar => scalar.Value is null || scalar.Value.Length <= 8192,
                    YamlMappingNode mapping => mapping.Children.All(p => p.Key is YamlScalarNode && Visit(p.Key, depth + 1) && Visit(p.Value, depth + 1)),
                    YamlSequenceNode sequence => sequence.Children.All(child => Visit(child, depth + 1)),
                    _ => false
                };
            }
        }
    }
}
