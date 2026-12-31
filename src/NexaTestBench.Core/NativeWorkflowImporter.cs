using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace NexaTestBench.Core
{
    public sealed record NativeImportArtifact(string Name, string Content);
    public enum NativeImportOrder { Unspecified, PlcThenSecs, SecsThenPlc }
    public enum NativeSecsOwner { TcHost, ClientEquipment }
    public enum NativeImportSeverity { Warning, Error }

    /// <summary>All source material is explicitly supplied in memory. No path is resolved or opened by the importer.</summary>
    public sealed class NativeWorkflowImportRequest
    {
        public NativeImportArtifact? PlcWorkflow { get; init; }
        public NativeImportArtifact? PlcMap { get; init; }
        public NativeImportArtifact? SecsScenario { get; init; }
        public NativeImportArtifact? SecsSmd { get; init; }
        public NativeImportOrder Order { get; init; } = NativeImportOrder.Unspecified;
        public IReadOnlyList<string>? ExplicitStepOrder { get; init; }
        public NativeSecsOwner? SecsOwner { get; init; }
        public string PlcProtocol { get; init; } = "mc3e";
        public string SecsProtocol { get; init; } = "hsms";
        public string PlcAddress { get; init; } = "127.0.0.1:57930";
        public string SecsAddress { get; init; } = "127.0.0.1:57931";
        public double? SecsT3Seconds { get; init; }
        public string ProfileId { get; init; } = "native-import";
        public string ProfileName { get; init; } = "Native workflow import draft";
    }

    public sealed record NativeImportDiagnostic(NativeImportSeverity Severity, string Code, string Source, string Location, string Message);
    public sealed record NativeImportSource(string Kind, string Name, string Sha256);
    public sealed record NativeImportStepOrigin(int StepIndex, string Source, string Location, string Owner, string SourceSha256);
    public sealed record NativeWorkflowImportResult(string? DraftJson, IReadOnlyList<NativeImportDiagnostic> Diagnostics,
        IReadOnlyList<NativeImportSource> Sources, IReadOnlyList<NativeImportStepOrigin> Steps)
    {
        public bool IsSuccess => DraftJson is not null && Diagnostics.All(d => d.Severity != NativeImportSeverity.Error);
        // Import is never execution authorization. Even an exact straight-line mapping needs operator review.
        public bool RequiresReview => DraftJson is not null;
        public IReadOnlyList<string> RequiredStepOrder { get; init; }=Array.Empty<string>();
    }

    /// <summary>Conservative native-to-TestBench draft translator. Supports only explicitly representable semantics.
    /// It never executes native code, opens sockets, loads files or starts a workflow.</summary>
    public static partial class NativeWorkflowImporter
    {
        private const int MaxArtifactBytes = 1024 * 1024;
        private const int MaxSteps = 128;
        private const int MaxFields = 128;
        private static readonly Regex Id = new(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);
        private static readonly Regex Ref = new(@"^[A-Za-z0-9_-]{1,128}$", RegexOptions.CultureInvariant);

        public static NativeWorkflowImportResult Import(NativeWorkflowImportRequest request)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            var state = new DraftState(request);
            bool plc = request.PlcWorkflow is not null || request.PlcMap is not null;
            bool secs = request.SecsScenario is not null || request.SecsSmd is not null;
            if (!plc && !secs) state.Error("IMPORT.EMPTY", "request", "sources", "Supply at least one explicit native source pair.");
            if (plc && (request.PlcWorkflow is null || request.PlcMap is null)) state.Error("IMPORT.PLC_PAIR", "request", "PLC", "Supply both PLC workflow and MAP.");
            if (secs && (request.SecsScenario is null || request.SecsSmd is null)) state.Error("IMPORT.SECS_PAIR", "request", "SECS", "Supply both SECS scenario and SMD.");
            if (request.ExplicitStepOrder is not null && (!plc || !secs || request.Order != NativeImportOrder.Unspecified))
                state.Error("IMPORT.ORDER", "request", "ExplicitStepOrder", "Explicit cross-protocol ordering requires both source pairs and no concatenation order.");
            if (plc && secs && request.ExplicitStepOrder is null && request.Order is not (NativeImportOrder.PlcThenSecs or NativeImportOrder.SecsThenPlc))
                state.Error("IMPORT.ORDER", "request", "Order", "Choose an explicit segment order; native files do not define the cross-protocol order.");
            if (!Enum.IsDefined(request.Order.GetType(), request.Order)) state.Error("IMPORT.ORDER", "request", "Order", "Invalid segment order.");
            if (secs && request.SecsOwner is not (NativeSecsOwner.TcHost or NativeSecsOwner.ClientEquipment))
                state.Error("IMPORT.SECS_ROLE", "request", "SecsOwner", "Explicitly select whether the native SECS scenario belongs to the TC host or client equipment.");
            if (plc && request.PlcProtocol != "mc3e") state.Error("IMPORT.PLC_PROTOCOL", "request", "PlcProtocol", "Only native MC3E PLC fields can be imported.");
            if (secs && request.SecsProtocol != "hsms") state.Error("IMPORT.SECS_PROTOCOL", "request", "SecsProtocol", "Only HSMS is supported.");
            if (plc && !LocalAddress(request.PlcAddress)) state.Error("IMPORT.ADDRESS", "request", "PlcAddress", "Use literal 127.0.0.1 and a port in 1–65535.");
            if (secs && !LocalAddress(request.SecsAddress)) state.Error("IMPORT.ADDRESS", "request", "SecsAddress", "Use literal 127.0.0.1 and a port in 1–65535.");
            if (plc && secs && request.PlcAddress == request.SecsAddress) state.Error("IMPORT.ADDRESS_COLLISION", "request", "addresses", "PLC and HSMS need distinct local ports.");
            if (request.SecsT3Seconds is double t3 && (!Bcl.IsFinite(t3) || t3 < .001 || t3 > 86400))
                state.Error("IMPORT.T3", "request", "SecsT3Seconds", "Specify a finite positive T3 in seconds (at most 86400).");
            if (request.ProfileId is null || !Id.IsMatch(request.ProfileId) || !PlainName(request.ProfileName, 128))
                state.Error("IMPORT.PROFILE", "request", "profile", "Invalid draft profile identifier or display name.");
            state.Artifact("plc-workflow", request.PlcWorkflow); state.Artifact("plc-map", request.PlcMap);
            state.Artifact("secs-scenario", request.SecsScenario); state.Artifact("secs-smd", request.SecsSmd);
            if (!state.HasErrors)
            {
                if (plc && secs && request.ExplicitStepOrder is null) state.Warn("IMPORT.ORDER_REVIEW", "request", "Order", "The selected order concatenates two independent native segments; review any needed cross-protocol interleaving before use.");
                if (request.Order == NativeImportOrder.SecsThenPlc) { if (secs) ReadSecs(state); if (plc) ReadPlc(state); }
                else { if (plc) ReadPlc(state); if (secs) ReadSecs(state); }
            }
            if (!state.HasErrors && request.ExplicitStepOrder is not null) state.ApplyExplicitOrder(request.ExplicitStepOrder);
            if (state.HasErrors) return state.Result(null);
            if (state.Steps.Count == 0) { state.Error("IMPORT.NO_STEPS", "request", "sources", "No representable steps remain."); return state.Result(null); }
            if (!state.Steps.Any(step => (string?)step?["from"] == "client" || (bool?)step?["both"] == true))
            { state.Error("IMPORT.NO_OBSERVATIONS", "draft", "steps", "TestBench requires at least one client observation; a write-only native stimulus needs an explicit expected client response before it can become a profile."); return state.Result(null); }
            string json = state.Profile(plc, secs).ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            // The product's existing validation is the final authority. Never return a malformed or partial profile.
            ProfileReadResult validated = ProfileFile.Read(json);
            if (validated.Profile is null)
            {
                state.Error("IMPORT.PROFILE_INVALID", "draft", "profile", $"The generated draft fails existing TestBench validation ({validated.Problems.Count} findings). No partial draft returned.");
                return state.Result(null);
            }
            state.Warn("IMPORT.REVIEW", "draft", "profile", "Editable offline validation draft only; review ownership, expected values, deadlines and synthetic addresses before any execution.");
            return state.Result(json);
        }

        private static bool PlainName(string? value, int max) => value is not null && !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);
        private static bool LocalAddress(string? address) => address is not null && address.StartsWith("127.0.0.1:", StringComparison.Ordinal) &&
            int.TryParse(address.Substring("127.0.0.1:".Length), NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535 && address == $"127.0.0.1:{port}";
        private static string Sha(string content) => Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
        private static XDocument SafeXml(string text)
        {
            using var input = new StringReader(text);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxArtifactBytes });
            return XDocument.Load(reader, LoadOptions.None);
        }

        private sealed class DraftState
        {
            public DraftState(NativeWorkflowImportRequest request)
            {
                Request = request;
            }

            public NativeWorkflowImportRequest Request { get; }
            public List<NativeImportDiagnostic> Diagnostics { get; } = new();
            public List<NativeImportSource> Sources { get; } = new();
            public List<NativeImportStepOrigin> Origins { get; } = new();
            public JsonArray Steps { get; } = new();
            public JsonObject Signals { get; } = new();
            public JsonObject PlcItems { get; } = new();
            private List<string> Kinds { get; } = new();
            public JsonObject Messages { get; } = new();
            public bool HasErrors => Diagnostics.Any(d => d.Severity == NativeImportSeverity.Error);
            public void Error(string code, string source, string location, string message) => Diagnostics.Add(new(NativeImportSeverity.Error, code, source, location, message));
            public void Warn(string code, string source, string location, string message) => Diagnostics.Add(new(NativeImportSeverity.Warning, code, source, location, message));
            public void Artifact(string kind, NativeImportArtifact? artifact)
            {
                if (artifact is null) return;
                if (!PlainName(artifact.Name, 160) || artifact.Name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || artifact.Name is "." or ".." || artifact.Content is null ||
                    artifact.Content.Length > MaxArtifactBytes || Encoding.UTF8.GetByteCount(artifact.Content) > MaxArtifactBytes)
                { Error("IMPORT.ARTIFACT", "request", kind, "Supply a basename and at most 1 MiB of source text, not a file path."); return; }
                Sources.Add(new(kind, artifact.Name, Sha(artifact.Content)));
            }
            public void Step(string kind, string location, string owner, JsonObject step)
            {
                if (Steps.Count >= MaxSteps) { Error("IMPORT.STEP_LIMIT", kind, location, "Draft exceeds 128 steps."); return; }
                NativeImportSource source = Sources.Single(s => s.Kind == kind);
                step["t"] = 0; // No invented pacing; original deterministic order is preserved.
                NativeImportSource reference = Sources.Single(s => s.Kind == (kind == "plc-workflow" ? "plc-map" : "secs-smd"));
                step["src"] = $"{source.Name} sha256:{source.Sha256} #{location}; reference {reference.Name} sha256:{reference.Sha256}";
                Steps.Add(step); Kinds.Add(kind);
                Origins.Add(new(Steps.Count - 1, source.Name, location, owner, source.Sha256));
            }
            public void ApplyExplicitOrder(IReadOnlyList<string> ordered)
            {
                const string diagnostic = "IMPORT.EXPLICIT_ORDER";
                var names = Origins.Select((origin, i) => Kinds[i] + ":" + origin.Location).ToArray();
                if (ordered.Count != Steps.Count || ordered.Count > MaxSteps ||
                    ordered.Any(name => name is null || name.Length > 256) ||
                    ordered.Distinct(StringComparer.Ordinal).Count() != ordered.Count ||
                    !new HashSet<string>(names, StringComparer.Ordinal).SetEquals(ordered))
                {
                    Error(diagnostic, "request", "ExplicitStepOrder", "Specify every generated source locator exactly once:\n" + string.Join("\n", names));
                    return;
                }
                // The current runtime accepts incoming primaries by SxFy without an occurrence key.
                // A later same-code primary can otherwise be mistaken for the one being answered.
                // Legacy concatenation stays unchanged; never expand that ambiguity to the new mode.
                var pairs = Enumerable.Range(0, Math.Max(0,Steps.Count - 1))
                    .Where(i => Kinds[i] == "secs-scenario" && Origins[i].Location.EndsWith(".primary", StringComparison.Ordinal) &&
                        Kinds[i+1] == "secs-scenario" && Origins[i+1].Location == Origins[i].Location.Substring(0,Origins[i].Location.Length-8)+".secondary")
                    .GroupBy(i => ((string?)Steps[i]!["msg"], (string?)Steps[i]!["from"], (string?)Steps[i]!["to"], (string?)Steps[i]!["link"]));
                if (pairs.Any(group => group.Count() > 1))
                {
                    Error("IMPORT.REPEATED_PAIR_UNSUPPORTED", "request", "ExplicitStepOrder",
                        "Repeated same-direction SECS primary/reply pairs require verified occurrence correlation. This new interleaving mode does not convert them yet.");
                    return;
                }
                var indices = ordered.Select(name => Array.IndexOf(names, name)).ToArray();
                foreach (string kind in Kinds.Distinct(StringComparer.Ordinal))
                {
                    var actual = indices.Where(i => Kinds[i] == kind).ToArray();
                    if (!actual.SequenceEqual(actual.OrderBy(i => i)))
                    {
                        Error(diagnostic, "request", "ExplicitStepOrder", "The explicit sequence must preserve the native order within each source.");
                        return;
                    }
                }
                for (int i = 0; i < indices.Length; i++)
                {
                    int index = indices[i];
                    if (Kinds[index] == "secs-scenario" && Origins[index].Location.EndsWith(".secondary", StringComparison.Ordinal) &&
                        (i == 0 || indices[i - 1] != index - 1))
                    {
                        Error(diagnostic, "request", "ExplicitStepOrder", "A native SECS primary and its matching secondary must stay adjacent; transaction semantics cannot be split.");
                        return;
                    }
                }
                var newSteps = indices.Select(i => Steps[i]!.DeepClone()).ToArray();
                var newOrigins = indices.Select((index, i) => Origins[index] with { StepIndex = i }).ToArray();
                Steps.Clear(); Origins.Clear();
                foreach (var step in newSteps) Steps.Add(step);
                Origins.AddRange(newOrigins);
                Warn("IMPORT.EXPLICIT_ORDER_REVIEW", "request", "ExplicitStepOrder", "Every source step is present in explicit order; cross-protocol timing and physical meaning still require review.");
            }

            public NativeWorkflowImportResult Result(string? json) => new(json, Diagnostics.ToArray(), Sources.ToArray(), json is null ? Array.Empty<NativeImportStepOrigin>() : Origins.ToArray())
            {
                RequiredStepOrder = Request.ExplicitStepOrder is not null && Diagnostics.Any(d=>d.Code=="IMPORT.EXPLICIT_ORDER") && Diagnostics.All(d=>d.Severity!=NativeImportSeverity.Error||d.Code=="IMPORT.EXPLICIT_ORDER")
                    ? Origins.Select((origin,i)=>Kinds[i]+":"+origin.Location).ToArray() : Array.Empty<string>()
            };
            public JsonObject Profile(bool plc, bool secs)
            {
                var participants = new JsonArray(new JsonObject { ["id"] = "client", ["name"] = "Client (test target)" });
                var links = new JsonArray();
                if (plc)
                {
                    participants.Add(new JsonObject { ["id"] = "plc", ["name"] = "PLC (TestBench surrogate)" });
                    links.Add(new JsonObject { ["id"] = "plc", ["name"] = "PLC", ["client"] = "client", ["server"] = "plc", ["kind"] = "mc3e", ["signals"] = true, ["address"] = Request.PlcAddress });
                }
                if (secs)
                {
                    participants.Add(new JsonObject { ["id"] = "tc", ["name"] = "TC (TestBench surrogate)" });
                    var link = new JsonObject { ["id"] = "tc", ["name"] = "TC", ["client"] = "tc", ["server"] = "client", ["kind"] = "hsms", ["address"] = Request.SecsAddress };
                    if (Request.SecsT3Seconds is double t3) link["options"] = new JsonArray(new JsonArray("T3", t3.ToString("0.###", CultureInfo.InvariantCulture), "초"));
                    if(Steps.Any(step=>step?["secsMatch"]?.GetValue<string>()=="nativeShape"))
                    {
                        if(link["options"] is not JsonArray options) { options=new JsonArray(); link["options"]=options; }
                        options.Add(new JsonArray(LinkOptionNames.SecsRole,"host"));
                    }
                    links.Add(link);
                }
                return new JsonObject
                {
                    ["schema"] = ProfileFile.Schema, ["id"] = Request.ProfileId, ["name"] = Request.ProfileName,
                    ["participants"] = participants, ["modes"] = new JsonArray(new JsonObject { ["id"] = "client", ["name"] = "Imported offline review", ["target"] = new JsonArray("client"), ["hide"] = new JsonArray(), ["caution"] = false, ["note"] = "Offline import draft; review before local validation." }),
                    ["links"] = links, ["signals"] = Signals, ["plcItems"] = PlcItems, ["messages"] = Messages,
                    ["scenarios"] = new JsonArray(new JsonObject { ["id"] = "IMPORT-01", ["name"] = "Native import draft", ["goal"] = "Review imported source ownership and expected behavior; not an approved production test.", ["steps"] = Steps, ["fresh"] = true }),
                };
            }
        }
    }
}
