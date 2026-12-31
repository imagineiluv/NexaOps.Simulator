using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.ConsoleHost
{
    /// <summary>Read-only evidence from result.json and its explicitly named sibling record.
    /// No wire payload, free-form reason, actual/expected value, username or endpoint is returned.</summary>
    internal sealed class McpDiagnosis
    {
        private const int MaxScenarios = 200, MaxSteps = 4096, MaxObservations = 32;
        internal sealed record Summary(string Id, string Verdict);
        internal sealed record Observation(int Index, string Kind, string Classification, string? Message, string? Signal, string? PlcItem,
            double? Seconds, double? UsedSeconds, int DifferentChecks, bool Missed, bool Slow);
        internal sealed record ScenarioEvidence(string Id, string Verdict, bool? RecordCompleted, int VisibleSteps,
            int RecordedSteps, int NotRecordedSteps, int FailureCount, int ManualOrUncheckedCount, int StoppedCount,
            int ResidualSignalCount, int UnexpectedMessageCount, int ObservationCount, IReadOnlyList<Observation> Observations);

        private McpDiagnosis(string path, string profile, string mode, int exitCode, Summary[] results)
        {
            Path = path; Profile = profile; Mode = mode; ExitCode = exitCode; Results = results;
        }

        public string Path { get; }
        public string Profile { get; }
        public string Mode { get; }
        public int ExitCode { get; }
        public Summary[] Results { get; }
        public string RecordStatus { get; private set; } = "unavailable";
        public string? Fingerprint { get; private set; }
        public string? ProfileRevision { get; private set; }
        public string? EffectiveBindingRevision {get;private set;}
        public ScenarioEvidence[] Evidence { get; private set; } = Array.Empty<ScenarioEvidence>();

        // Only an unambiguous, completed single FAIL is a candidate. No unknown/unchecked/stopped/residual state.
        public bool DefinitiveSingleFailure => RecordStatus == "matched" && ExitCode == 1 && Results.Length == 1
            && Evidence is { Length: 1 } only && only[0] is { Verdict: "fail", RecordCompleted: true, FailureCount: > 0, ManualOrUncheckedCount: 0,
                StoppedCount: 0, ResidualSignalCount: 0 };

        public object View(string? wanted)
        {
            if (wanted is not null && Results.All(s => s.Id != wanted)) throw new ArgumentException("Unknown result scenario.");
            var selected = Results.Where(s => wanted is null || s.Id == wanted).ToArray();
            if (selected.Length > 4) throw new ArgumentException("Select one scenario ID for diagnosis of a multi-scenario result (more than 4).");
            var observations = Evidence.Where(e => selected.Any(s => s.Id == e.Id)).SelectMany(e => e.Observations).Select(o => o.Classification).ToHashSet(StringComparer.Ordinal);
            var nextChecks = new List<string>();
            if (RecordStatus != "matched") nextChecks.Add("Reconcile the result.json and original sibling record; do not retry.");
            if (observations.Contains("missing-response")) nextChecks.Add("Check expected protocol direction, counterpart readiness, message/signal definition and response timing.");
            if (observations.Contains("deadline-exceeded") || observations.Contains("slow")) nextChecks.Add("Check measured time against the configured scenario deadline; do not increase the timeout without evidence.");
            if (observations.Contains("value-mismatch")) nextChecks.Add("Inspect the failed value checks in the original report and verify SMD/MAP/IOConfig field definitions.");
            if (observations.Contains("assertion-failed")) nextChecks.Add("Inspect the failed step and the original report before changing the scenario.");
            if (observations.Overlaps(new[] { "manual-pending", "unchecked", "stopped", "not-recorded" }) || selected.Any(s => s.Verdict == "not-run")) nextChecks.Add("Resolve manual, incomplete or unexecuted steps; these do not establish a pass.");
            if (Evidence.Any(e => selected.Any(s => s.Id == e.Id) && e.ResidualSignalCount > 0)) nextChecks.Add("Reconcile residual PLC signals in the isolated simulator; do not resume or resend.");
            return new
            {
                profile = SafeId(Profile), mode = SafeId(Mode), exitCode = ExitCode, recordStatus = RecordStatus,
                scenarios = selected.Select(s => Evidence.FirstOrDefault(e => e.Id == s.Id)
                    ?? new ScenarioEvidence(s.Id, s.Verdict, null, 0, 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<Observation>())).Select(e => new
                    {
                        id = SafeId(e.Id), e.Verdict, e.RecordCompleted, e.VisibleSteps, e.RecordedSteps, e.NotRecordedSteps,
                        e.FailureCount, e.ManualOrUncheckedCount, e.StoppedCount, e.ResidualSignalCount, e.UnexpectedMessageCount,
                        e.ObservationCount, observationsTruncated = e.ObservationCount > e.Observations.Count, e.Observations
                    }).ToArray(),
                definitiveSingleFailure = DefinitiveSingleFailure,
                containsRawPayload = false, automaticRetry = false, nextChecks,
                recommendation = RecordStatus != "matched" ? "Missing or inconsistent record. Reconcile evidence; do not retry."
                    : DefinitiveSingleFailure ? "Review observed failures, correct the draft if needed, and explicitly verify an isolated simulator reset before a new test."
                    : "Review the recorded outcome. Do not treat incomplete/manual/stopped results as pass or automatically retry."
            };
        }

        public static McpDiagnosis Read(McpWorkspace workspace, string path, CancellationToken stop)
        {
            if (!System.IO.Path.GetFileName(path).Equals("result.json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Only result.json is supported.");
            string canonical = PathTools.Relative(workspace.Root, workspace.File(path));
            byte[] summaryBytes = workspace.ReadBytes(canonical);
            JsonObject result = Parse(summaryBytes);
            if (Text(result, "schema") != RunBook.ResultSchema) throw new ArgumentException("Invalid TestBench result.");
            string profileId = RequiredText(result, "profile"), mode = RequiredText(result, "mode");
            int exit = Int(result, "exitCode", 0, 4);
            JsonObject[] summaryRows = Objects(result, "scenarios", MaxScenarios);
            if (summaryRows.Length == 0) throw new ArgumentException("Empty TestBench result.");
            var summaries = summaryRows.Select(s => new Summary(RequiredText(s, "id"), Verdict(s, "result"))).ToArray();
            if (summaries.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != summaries.Length)
                throw new ArgumentException("Duplicate result scenario.");
            var diagnosis = new McpDiagnosis(canonical, profileId, mode, exit, summaries);
            stop.ThrowIfCancellationRequested();
            string? recordName = Text(result, "record");
            // Reject rather than normalize a traversal, alternate stream, or self-reference.
            if (recordName is null || string.IsNullOrWhiteSpace(recordName) || recordName.Contains('/') || recordName.Contains('\\')
                || recordName.Contains(':') || !recordName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                || recordName.Equals("result.json", StringComparison.OrdinalIgnoreCase))
            { diagnosis.RecordStatus = "invalid-reference"; return diagnosis; }

            try
            {
                string recordPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(canonical) ?? "", recordName);
                byte[] recordBytes = workspace.ReadBytes(recordPath);
                JsonObject record = Parse(recordBytes);
                if (Text(record, "schema") is not ("nexa-scenario-record/0.1" or "nexa-scenario-record/0.2") || Text(record, "mode") != mode
                    || !SameDate(Text(result, "startedAt"), Text(record, "createdAt")))
                { diagnosis.RecordStatus = "mismatch"; return diagnosis; }
                string written = RequiredText(record, "profile", McpWorkspace.MaximumFileBytes);
                bool bound=Text(record,"schema")=="nexa-scenario-record/0.2";
                NativeMapBindingEvidence? binding=null;
                if(bound)
                {
                    var jsonOptions=new JsonSerializerOptions{PropertyNameCaseInsensitive=true,Converters={new System.Text.Json.Serialization.JsonStringEnumConverter()}};
                    binding=record["nativeMapBinding"]?.Deserialize<NativeMapBindingEvidence>(jsonOptions);
                    if(binding is null){diagnosis.RecordStatus="mismatch";return diagnosis;}
                }
                else if(record["nativeMapBinding"] is not null){diagnosis.RecordStatus="mismatch";return diagnosis;}
                ProfileReadResult parsed = binding is null?ProfileFile.Read(written):ProfileFile.ReadHistoricalMap(written,binding);
                if (parsed.Profile is not Profile profile || profile.Id != profileId
                    || profile.Modes.SingleOrDefault(m => m.Id == mode) is not TestMode testMode)
                { diagnosis.RecordStatus = "mismatch"; return diagnosis; }

                JsonObject[] runs = Objects(record, "runs", MaxScenarios);
                if (runs.Select(r => Text(r, "scenario")).Distinct(StringComparer.Ordinal).Count() != runs.Length
                    || runs.Any(r => summaries.All(s => s.Id != Text(r, "scenario"))))
                { diagnosis.RecordStatus = "mismatch"; return diagnosis; }
                var evidence = new List<ScenarioEvidence>();
                foreach (Summary summary in summaries)
                {
                    stop.ThrowIfCancellationRequested();
                    Scenario? scenario = profile.ScenariosOf(testMode).SingleOrDefault(s => s.Id == summary.Id);
                    JsonObject? run = runs.SingleOrDefault(r => Text(r, "scenario") == summary.Id);
                    if (scenario is null || (summary.Verdict == "not-run") != (run is null))
                    { diagnosis.RecordStatus = "mismatch"; return diagnosis; }
                    if (run is null)
                    {
                        evidence.Add(new ScenarioEvidence(summary.Id, "not-run", null, 0, 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<Observation>()));
                        continue;
                    }
                    var plan = new ScenarioPlan(profile, testMode, scenario);
                    ScenarioEvidence inspected = Inspect(plan, run, stop);
                    if (inspected.Verdict != summary.Verdict)
                    { diagnosis.RecordStatus = "mismatch"; return diagnosis; }
                    evidence.Add(inspected);
                }
                // These consistency checks do not certify an external record as authentic.
                if ((exit == 0) != summaries.All(s => s.Verdict == "pass") || (exit == 1) != summaries.Any(s => s.Verdict == "fail"))
                { diagnosis.RecordStatus = "mismatch"; return diagnosis; }
                diagnosis.Evidence = evidence.ToArray();
                diagnosis.RecordStatus = "matched";
                diagnosis.Fingerprint = Digest(summaryBytes) + ":" + Digest(recordBytes);
                diagnosis.ProfileRevision = Digest(System.Text.Encoding.UTF8.GetBytes(written));
                diagnosis.EffectiveBindingRevision=profile.EffectiveBindingRevision;
                return diagnosis;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException)
            {
                // A result summary remains legible even if its sibling is missing, too large, corrupt or unsafe.
                diagnosis.RecordStatus = "unavailable";
                return diagnosis;
            }
        }

        private static ScenarioEvidence Inspect(ScenarioPlan plan, JsonObject run, CancellationToken stop)
        {
            if (plan.Visible.Count > MaxSteps) throw new ArgumentException("Record exceeds the diagnosis step limit.");
            bool over = Bool(run, "over");
            int left = ArrayCount(run, "leftOn"), others = ArrayCount(run, "others");
            JsonObject[] steps = Objects(run, "steps", MaxSteps);
            var records = new Dictionary<int, JsonObject>();
            foreach (JsonObject step in steps)
            {
                int index = Int(step, "index", 0, int.MaxValue);
                if (!plan.Visible.Contains(index) || !records.TryAdd(index, step)) throw new ArgumentException("Record step does not match the plan.");
            }
            var observations = new List<Observation>();
            int failures = 0, uncheckedCount = 0, stopped = 0, missedRecord = 0, count = 0;
            foreach (int index in plan.Visible)
            {
                stop.ThrowIfCancellationRequested();
                StepKind kind = plan.KindOf(index);
                var expected = plan.Scenario.Steps[index];
                if (!records.TryGetValue(index, out JsonObject? step))
                {
                    missedRecord++;
                    Add("not-recorded", null, null, 0, false, false);
                    continue;
                }

                string result = Text(step, "result") switch
                {
                    "Done" => "done", "Pass" => "pass", "Fail" => "fail", "Unchecked" => "unchecked", "Stopped" => "stopped",
                    _ => throw new ArgumentException("Unknown step outcome.")
                };
                if (result == "fail") failures++;
                if (result == "unchecked") uncheckedCount++;
                if (result == "stopped") stopped++;
                bool missed = OptionalBool(step, "missed"), slow = OptionalBool(step, "slow");
                int differences = step["checks"] is null ? 0 : Objects(step, "checks", MaxSteps).Count(c => Text(c, "state") == "Different");
                double seconds = RequiredNumber(step, "time");
                double? used = step["used"] is null ? null : RequiredNumber(step, "used");
                string? classification = result switch
                {
                    "fail" when missed => "missing-response",
                    "fail" when slow => "deadline-exceeded",
                    "fail" when differences > 0 => "value-mismatch",
                    "fail" => "assertion-failed",
                    "unchecked" when kind == StepKind.Manual => "manual-pending",
                    "unchecked" => "unchecked",
                    "stopped" => "stopped",
                    _ when slow => "slow",
                    _ => null
                };
                if (classification is not null) Add(classification, seconds, used, differences, missed, slow);

                void Add(string classification, double? seconds, double? used, int different, bool missed, bool slow)
                {
                    count++;
                    if (observations.Count < MaxObservations)
                        observations.Add(new Observation(index, kind.ToString(), classification, SafeId(expected.Message), SafeId(expected.Signal), SafeId(expected.PlcItem),
                            seconds, used, different, missed, slow));
                }
            }

            string verdict = failures > 0 ? "fail" : !over || steps.Length == 0 || stopped > 0 ? "stopped"
                : uncheckedCount > 0 ? "unchecked" : "pass";
            // A missing recorded step is never accepted as affirmative proof of a pass.
            if (verdict == "pass" && missedRecord != 0) throw new ArgumentException("Incomplete pass evidence.");
            return new ScenarioEvidence(plan.Scenario.Id, verdict, over, plan.Visible.Count, steps.Length, missedRecord,
                failures, uncheckedCount, stopped, left, others, count, observations);
        }

        private static JsonObject Parse(byte[] bytes)
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 64 });
            return JsonNode.Parse(document.RootElement.GetRawText()) as JsonObject ?? throw new ArgumentException("Expected an object.");
        }
        private static string? Text(JsonObject obj, string name) => obj[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        private static string RequiredText(JsonObject obj, string name, int maximum = 256) =>
            Text(obj, name) is { Length: > 0 } value && value.Length <= maximum ? value : throw new ArgumentException("Invalid evidence field.");
        private static bool SameDate(string? a, string? b) =>
            DateTimeOffset.TryParse(a, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var first)
            && DateTimeOffset.TryParse(b, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var second) && first == second;
        private static string Verdict(JsonObject obj, string name) => Text(obj, name) switch
        {
            "pass" => "pass", "fail" => "fail", "unchecked" => "unchecked", "stopped" => "stopped", "not-run" => "not-run",
            _ => throw new ArgumentException("Unknown result verdict.")
        };
        private static int Int(JsonObject obj, string name, int min, int max) =>
            obj[name] is JsonValue v && v.TryGetValue<int>(out int n) && n >= min && n <= max ? n : throw new ArgumentException("Invalid numeric evidence field.");
        private static bool Bool(JsonObject obj, string name) =>
            obj[name] is JsonValue v && v.TryGetValue<bool>(out bool b) ? b : throw new ArgumentException("Missing completion evidence.");
        private static bool OptionalBool(JsonObject obj, string name) => obj[name] is null ? false : Bool(obj, name);
        private static double RequiredNumber(JsonObject obj, string name) =>
            obj[name] is JsonValue v && v.TryGetValue<double>(out double n) && Bcl.IsFinite(n) && n >= 0 ? n : throw new ArgumentException("Invalid timing evidence.");
        private static JsonObject[] Objects(JsonObject obj, string name, int max) =>
            obj[name] is JsonArray a && a.Count <= max && a.All(n => n is JsonObject) ? a.OfType<JsonObject>().ToArray() : throw new ArgumentException("Invalid or oversized evidence list.");
        private static int ArrayCount(JsonObject obj, string name) =>
            obj[name] is JsonArray a && a.Count <= MaxSteps && a.All(n => n is JsonValue v && v.TryGetValue<string>(out _)) ? a.Count : throw new ArgumentException("Missing residual state evidence.");
        private static string Digest(byte[] bytes) => Bcl.ToHexString(Bcl.Sha256(bytes)).ToLowerInvariant();
        private static string? SafeId(string? value) => value is { Length: > 0 and <= 96 }
            && value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
            && !new[] { "password", "secret", "credential", "token", "authorization", "api_key" }.Any(w => value.Contains(w, StringComparison.OrdinalIgnoreCase))
            ? value : null;
    }
}
