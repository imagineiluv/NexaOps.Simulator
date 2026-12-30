using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexaTestBench.Core;

public sealed record ScenarioRepeatBlock(int StartIndex, int Count, int RepeatCount);
public sealed record ScenarioModeBranchBlock(int StartIndex, int ThenCount, int ElseCount, string ModeEquals);
public sealed record ScenarioFlowDraftRequest(string ProfileJson, string ModeId, string ScenarioId,
    IReadOnlyList<ScenarioRepeatBlock> Repeats, IReadOnlyList<ScenarioModeBranchBlock> Branches);
public enum ScenarioFlowDisposition { Selected, NotSelected, NotVisible }
public sealed record ScenarioFlowOccurrence(int SourceIndex, int Occurrence, int? OutputIndex,
    string OccurrenceId, ScenarioFlowDisposition Disposition)
{
    /// <summary>Hash of the exact canonical generated step; null for an omitted alternative.</summary>
    public string? OutputRevision { get; init; }
}
public sealed record ScenarioFlowDraftResult(string? DraftJson, string SourceRevision, string ScenarioId,
    IReadOnlyList<ScenarioFlowOccurrence> Occurrences, IReadOnlyList<string> Diagnostics)
{
    public bool IsSuccess => DraftJson is not null;
    public bool RequiresReview => IsSuccess;
}

/// <summary>A deliberately bounded, deterministic source-to-profile compiler. It cannot evaluate live conditions,
/// retry transactions, duplicate wire effects, or run native PLC/SECS graph nodes.</summary>
public static class ScenarioFlowDraftCompiler
{
    public const int MaximumRepeat = 8, MaximumSteps = 256, MaximumProfileBytes = 1024 * 1024;
    private static readonly string[] ByModeFields = ["address", "options", "match", "goal", "prep", "do", "check", "limit"];
    private sealed record Operation(int Start, int Count, int Repeat, ScenarioModeBranchBlock? Branch);
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static ScenarioFlowDraftResult Compile(ScenarioFlowDraftRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string revision = request.ProfileJson is { Length: <= MaximumProfileBytes } sourceText && Encoding.UTF8.GetByteCount(sourceText) <= MaximumProfileBytes ? Hash(sourceText) : string.Empty;
        ScenarioFlowDraftResult Refuse(string reason) => new(null, revision, request.ScenarioId, [], [reason]);
        if (revision.Length == 0)
            return Refuse("FLOW profile exceeds the bounded input size.");
        if (request.Repeats is null || request.Branches is null ||
            request.Repeats.Count + request.Branches.Count is 0 or > MaximumSteps)
            return Refuse("FLOW requires a bounded nonempty list of repeat/branch declarations.");
        ProfileReadResult read = ProfileFile.Read(request.ProfileJson);
        if (read.Profile is not Profile profile)
            return new(null, revision, request.ScenarioId, [], read.Problems);
        if (profile.FlowLocalOnly) return Refuse("FLOW requires the original source profile, not an already expanded draft.");
        TestMode? mode = profile.Modes.SingleOrDefault(item => item.Id == request.ModeId);
        Scenario? scenario = mode is null ? null : profile.ScenariosOf(mode).SingleOrDefault(item => item.Id == request.ScenarioId);
        if (mode is null || scenario is null) return Refuse("FLOW mode/scenario must match the exact source profile.");
        if (mode.RawCaution?.ValueKind != JsonValueKind.False || scenario.Fresh || scenario.Replay || profile.SafetyOn.Count != 0)
            return Refuse("FLOW forbids caution, fresh, replay and safety-interlocked scenarios.");
        var plan = new ScenarioPlan(profile, mode, scenario);
        if (scenario.Steps.Count > MaximumSteps) return Refuse("FLOW source scenario exceeds the step bound.");
        if (LinkSetup.For(profile, mode).Any(link => link.Role != LinkRole.None && link.Host != LinkSetup.ThisComputer))
            return Refuse("FLOW accepts only literal 127.0.0.1 endpoints in the selected source mode.");
        if (plan.Visible.Any(i => scenario.Steps[i].Skip)) return Refuse("FLOW cannot transform an already skipped scenario.");

        var operations = new List<Operation>();
        foreach (ScenarioRepeatBlock block in request.Repeats)
        {
            if (block is null || block.RepeatCount is < 2 or > MaximumRepeat)
                return Refuse("FLOW repeatCount must be between 2 and 8 (not automatic retries).");
            operations.Add(new(block.StartIndex, block.Count, block.RepeatCount, null));
        }
        foreach (ScenarioModeBranchBlock branch in request.Branches)
        {
            if (branch is null || branch.ThenCount < 1 || branch.ElseCount < 1 ||
                (long)branch.ThenCount + branch.ElseCount > MaximumSteps ||
                !profile.Modes.Any(item => item.Id == branch.ModeEquals))
                return Refuse("FLOW requires two explicit nonempty alternatives and an exact existing mode ID.");
            operations.Add(new(branch.StartIndex, branch.ThenCount + branch.ElseCount, 1, branch));
        }
        operations.Sort((a, b) => a.Start.CompareTo(b.Start));
        int priorEnd = 0;
        foreach (Operation op in operations)
        {
            if (op.Start < priorEnd || op.Count < 1 || (long)op.Start + op.Count > scenario.Steps.Count)
                return Refuse("FLOW block indexes are invalid or overlap.");
            priorEnd = op.Start + op.Count;
            if (Enumerable.Range(op.Start, op.Count).Any(i => !plan.Visible.Contains(i)))
                return Refuse("FLOW blocks cannot contain mode-hidden source rows.");
            string? problem = ValidateBlock(plan, op);
            if (problem is not null) return Refuse(problem);
        }

        var emitted = new List<(int Source, int Occurrence)>();
        var omitted = new List<ScenarioFlowOccurrence>();
        var byStart = operations.ToDictionary(op => op.Start);
        for (int i = 0; i < scenario.Steps.Count;)
        {
            if (!plan.Visible.Contains(i))
            {
                omitted.Add(new(i, 0, null, Id(i, 0), ScenarioFlowDisposition.NotVisible));
                i++;
                continue;
            }
            if (!byStart.TryGetValue(i, out Operation? op))
            {
                emitted.Add((i++, 1));
                continue;
            }
            if (op.Branch is { } branch)
            {
                bool then = mode.Id == branch.ModeEquals;
                for (int j = 0; j < op.Count; j++)
                {
                    int source = i + j;
                    if ((j < branch.ThenCount) == then) emitted.Add((source, 1));
                    else omitted.Add(new(source, 0, null, Id(source, 0), ScenarioFlowDisposition.NotSelected));
                }
            }
            else
                for (int repeat = 1; repeat <= op.Repeat; repeat++)
                    for (int j = 0; j < op.Count; j++) emitted.Add((i + j, repeat));
            if (emitted.Count > MaximumSteps) return Refuse("FLOW expansion exceeds 256 steps.");
            i += op.Count;
        }
        if (emitted.Count > MaximumSteps) return Refuse("FLOW expansion exceeds 256 steps.");
        var unique = emitted.Select((item, index) => (item.Source, index))
            .GroupBy(item => item.Source).ToDictionary(group => group.Key, group => group.Select(item => item.index).ToArray());

        JsonObject root = JsonNode.Parse(request.ProfileJson)!.AsObject();
        JsonObject sourceScenario = root["scenarios"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == scenario.Id)!.AsObject();
        JsonArray sourceSteps = sourceScenario["steps"]!.AsArray();
        JsonObject selectedScenario = (JsonObject)sourceScenario.DeepClone();
        selectedScenario.Remove("modes");
        selectedScenario["name"] = scenario.Name + " [FLOW selected path: " + mode.Id + "]";
        Normalize(selectedScenario, mode.Id);
        var expanded = new JsonArray();
        var occurrences = new List<ScenarioFlowOccurrence>();
        for (int output = 0; output < emitted.Count; output++)
        {
            (int source, int occurrence) = emitted[output];
            JsonObject step = (JsonObject)sourceSteps[source]!.DeepClone();
            step.Remove("modes");
            Normalize(step, mode.Id);
            if (scenario.Steps[source].Since is double since)
            {
                if (!unique.TryGetValue((int)since, out int[]? anchors) || anchors.Length != 1)
                    return Refuse("FLOW cannot rebind a missing or repeated since anchor.");
                step["since"] = anchors[0];
            }
            string origin = $"flow:{revision}:{Id(source, occurrence)}";
            string? existing = step["srcNote"]?.GetValue<string>();
            step["srcNote"] = string.IsNullOrEmpty(existing) ? origin : existing + "\n" + origin;
            expanded.Add(step);
            occurrences.Add(new(source, occurrence, output, Id(source, occurrence), ScenarioFlowDisposition.Selected) { OutputRevision = Hash(step.ToJsonString()) });
        }
        selectedScenario["steps"] = expanded;
        if (selectedScenario["timers"] is JsonArray timers)
            foreach (JsonNode? node in timers)
            {
                JsonArray timer = node!.AsArray();
                int from = timer[1]!.GetValue<int>(), to = timer[2]!.GetValue<int>();
                if (!unique.TryGetValue(from, out int[]? starts) || starts.Length != 1 ||
                    !unique.TryGetValue(to, out int[]? ends) || ends.Length != 1)
                    return Refuse("FLOW cannot rebind hidden, omitted or repeated timer anchors.");
                timer[1] = starts[0]; timer[2] = ends[0];
            }

        // A new profile has exactly one mode/scenario and a distinct identity, so source overrides/history cannot carry over.
        string identity = Hash(JsonSerializer.Serialize(new { revision, mode = mode.Id, scenario = scenario.Id, operations }));
        root["id"] = "flow-" + identity[..24];
        root["name"] = profile.Name + " [FLOW selected path]";
        root["flowSourceRevision"] = revision;
        root["flowSourceStepCount"] = scenario.Steps.Count;
        ScenarioFlowOccurrence[] manifest = [.. occurrences, .. omitted.OrderBy(item => item.SourceIndex)];
        root["flowOccurrences"] = new JsonArray(manifest.Select(item =>
        {
            var row = new JsonObject
            {
                ["sourceIndex"] = item.SourceIndex, ["occurrence"] = item.Occurrence,
                ["occurrenceId"] = item.OccurrenceId, ["disposition"] = item.Disposition.ToString(),
            };
            if (item.OutputIndex is int index) row["outputIndex"] = index;
            if (item.OutputRevision is string outputRevision) row["outputRevision"] = outputRevision;
            return (JsonNode?)row;
        }).ToArray());
        root["modes"] = new JsonArray(root["modes"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == mode.Id)!.DeepClone());
        root["scenarios"] = new JsonArray(selectedScenario);
        if (root["links"] is JsonArray links)
            foreach (JsonNode? node in links) Normalize(node!.AsObject(), mode.Id);

        string draft = root.ToJsonString();
        if (Encoding.UTF8.GetByteCount(draft) > MaximumProfileBytes) return Refuse("FLOW expanded profile exceeds the output size bound.");
        ProfileReadResult validated = ProfileFile.Read(draft);
        if (validated.Profile is not Profile generated)
            return new(null, revision, scenario.Id, [], validated.Problems.Select(problem => "FLOW generated profile: " + problem).ToArray());
        var generatedPlan = new ScenarioPlan(generated, generated.Modes[0], generated.Scenarios[0]);
        if (!plan.Links.Select(link => link.Id).SequenceEqual(generatedPlan.Links.Select(link => link.Id)))
            return Refuse("FLOW cannot change the required link set.");
        return new(draft, revision, scenario.Id, manifest, []);

        string Id(int source, int occurrence) => $"step-{source}-occ-{occurrence}";
    }

    private static string? ValidateBlock(ScenarioPlan plan, Operation op)
    {
        Scenario scenario = plan.Scenario;
        int end = op.Start + op.Count - 1;
        double time = scenario.Steps[op.Start].Time;
        int previous = plan.Visible.Where(i => i < op.Start).DefaultIfEmpty(-1).Last();
        if (previous < 0 ? time != 0 : scenario.Steps[previous].Time != time || scenario.Steps[previous].Wait || scenario.Steps[previous].Do is not null)
            return "FLOW blocks cannot change pacing or inherit a pending manual action.";
        if (scenario.Timers.Any(timer => timer.From <= end && timer.To >= op.Start) ||
            scenario.Steps.Any(step => step.Since is double since && since >= op.Start && since <= end) ||
            plan.Visible.Where(i => i > end).Take(1).Any(i => scenario.Steps[i].Limit is not null))
            return "FLOW blocks cannot lie within a timer or alter since/implicit limit anchors.";
        bool connected = plan.Links.Count != 0;
        for (int i = op.Start; i <= end; i++)
        {
            Step step = scenario.Steps[i];
            bool info = plan.KindOf(i) == StepKind.None && step.Check?.For(plan.Mode) == "none" &&
                step.Ask is null && step.Expect is null;
            bool observation = !connected && op.Branch is null && plan.KindOf(i) == StepKind.Manual &&
                (step.Ask is not null || step.Expect is not null);
            if ((!info && !observation) || !NoEffects(step) || step.Time != time)
                return "FLOW only supports zero-gap informational blocks, or repeated manual observation blocks in linkless scenarios; no protocol/action/PLC cached-read repetition or conditional criteria.";
        }
        if (connected)
        {
            // No insertion before remaining protocol actions or criteria. A connected flow can only transform a terminal informational suffix.
            if (plan.Visible.Where(i => i > end).Any(i => plan.KindOf(i) != StepKind.None || !NoEffects(scenario.Steps[i])))
                return "FLOW connected transformations must be a terminal informational suffix.";
            if (!ClosedProtocolPairs(plan, op.Start))
                return "FLOW cannot transform a connected scenario containing an unmatched protocol primary/reply.";
        }
        return null;
    }

    private static bool NoEffects(Step step) =>
        step.At is not null && step.From is null && step.To is null && !step.Both && !step.Reply &&
        step.Message is null && step.Signal is null && step.Link is null && step.On is null &&
        !step.Off && !step.Wait && !step.Skip && !step.Early && step.Do is null && step.See is null &&
        step.Frame is null && step.Json is null && step.Items is null && step.Limit is null &&
        step.Since is null && step.Tone is not ("warn" or "fail");

    private static bool ClosedProtocolPairs(ScenarioPlan plan, int before)
    {
        var pending = new List<Step>();
        foreach (int index in plan.Visible.Where(i => i < before))
        {
            Step step = plan.Scenario.Steps[index];
            if (step.Message is null) continue;
            MessageDefinition definition = plan.Profile.Messages[step.Message];
            if (definition.Kind is not ("secs" or "frame")) return false;
            if (!step.Reply) { pending.Add(step); continue; }
            int matches = pending.Count(primary => Matches(primary, step, definition.Kind));
            if (matches != 1) return false;
            pending.RemoveAt(pending.FindIndex(primary => Matches(primary, step, definition.Kind)));
        }
        return pending.Count == 0;

        static bool Matches(Step primary, Step secondary, string kind)
        {
            if (primary.From != secondary.To || primary.To != secondary.From || primary.Link != secondary.Link) return false;
            if (kind == "frame") return primary.Message == secondary.Message;
            string[] first = primary.Message!.Split('F'), second = secondary.Message!.Split('F');
            return first.Length == 2 && second.Length == 2 && first[0] == second[0] &&
                int.TryParse(first[1], out int function) && int.TryParse(second[1], out int answer) && function + 1 == answer;
        }
    }

    private static void Normalize(JsonObject node, string mode)
    {
        foreach (string field in ByModeFields)
            if (node[field] is JsonObject each)
            {
                JsonNode? value = each[mode]?.DeepClone();
                if (value is null) node.Remove(field);
                else node[field] = value;
            }
    }
}
