using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.ConsoleHost
{
    /// <summary>Typed selector avoids a special-name collision with a user-defined group.</summary>
    internal sealed record ScenarioGroupSelector(string? Name, bool Ungrouped)
    {
        public string Kind => Ungrouped ? "ungrouped" : "named";
        public static ScenarioGroupSelector Named(string name)
        {
            string trimmed = name.Trim();
            if (trimmed.Length is 0 or > 128 || trimmed.Any(char.IsControl)) throw new ArgumentException("Invalid group name.");
            return new ScenarioGroupSelector(trimmed, false);
        }
        public static ScenarioGroupSelector WithoutGroup() => new(null, true);

        public bool Matches(Scenario scenario)
        {
            string? group = string.IsNullOrWhiteSpace(scenario.Group) ? null : scenario.Group!.Trim();
            return Ungrouped ? group is null : string.Equals(group, Name, StringComparison.Ordinal);
        }
    }

    /// <summary>Pure preview only. Selected cases retain source order and original ScenarioPlan indexes;
    /// skipped cases are Not Run, not fabricated passes. Each selected case needs its own reset and admission.</summary>
    internal sealed class ScenarioGroupPreview
    {
        private const int MaximumMembers = 128, MaximumIndexes = 4096;
        internal sealed record LinkView(string Id, string? Protocol, string Role, bool LocalOnly, string? Port);
        internal sealed record Member(string Id, string Status, bool Eligible, string[] Blockers,
            int[] OriginalStepIndexes, int[] StaticSkippedStepIndexes, LinkView[] Links);

        internal sealed record DevicePlan(string StartPolicy,string[] StartOrder,string ReadyWhen,string[] DisconnectOrder,string[] Conflicts);

    // Reflect the isolated MCP runner. Fresh scenarios open links inside individual steps.
    internal static DevicePlan DevicesFor(ScenarioPlan plan)
    {
        var all=LinkSetup.For(plan.Profile,plan.Mode).ToArray();
        var used=all.Where(s=>plan.Links.Contains(s.Link)).ToArray();
        var conflicts=new List<string>();
        if (plan.Scenario.Id=="label-test" && (ProcessLibrary.Matches(plan.Profile.Id, LabelTemplate.Combined) ||
            ProcessLibrary.Matches(plan.Profile.Id, LabelTemplate.Printer) ||
            ProcessLibrary.Matches(plan.Profile.Id, LabelTemplate.Cognex)))
            foreach (var device in all.Where(s=>s.Link.Id is "zpl" or "dmcc"))
                if (device.Link.Kind!="tcp" || device.Role!=LinkRole.Listen || device.Link.Server!=device.Link.Id ||
                    device.Link.Client!="client" || device.Host!="127.0.0.1")
                    conflicts.Add($"Label template requires TCP Listen on 127.0.0.1 for {device.Link.Id} (client → {device.Link.Id}).");
        foreach (var group in all.Where(s=>s.Role==LinkRole.Listen && s.PortNumber!=null).GroupBy(s=>s.PortNumber))
        {
            if (!group.Any(used.Contains)) continue;
            var listeners=string.Join(",",group.Select(s=>s.Link.Id));
            if (group.Count()>1) conflicts.Add($"duplicate-listener port={group.Key} links={listeners}");
            foreach (var dial in used.Where(s=>s.Role==LinkRole.Dial && s.PortNumber==group.Key && McpWorkspace.IsLocalHost(s.Host)))
                if (group.Any(s=>used.Contains(s) && McpWorkspace.IsLocalHost(s.Host)))
                    conflicts.Add($"self-connection port={group.Key} dial={dial.Link.Id} listen={listeners}");
        }
        string[] order=plan.Scenario.Fresh ? Array.Empty<string>() : used.OrderBy(s=>StartPriority(s)).Select(s=>s.Link.Id).ToArray();
        return new(plan.Scenario.Fresh?"step-driven":"listeners-first",order,
            plan.Scenario.Fresh?"step-condition":"all-connected",order.Reverse().ToArray(),conflicts.ToArray());
    }

    internal static int StartPriority(LinkSetup setup) => setup.Role==LinkRole.Listen ? 0 : 1;

    private ScenarioGroupPreview(Profile profile, TestMode mode, ScenarioGroupSelector selector, Member[] members,
            string[] selected, string[] skipped, string fingerprint, string revision)
        {
            ProfileId = profile.Id; ModeId = mode.Id; Selector = selector; Members = members;
            SelectedIds = selected; SkippedIds = skipped; Fingerprint = fingerprint; ProfileRevision = revision; EffectiveBindingRevision=profile.EffectiveBindingRevision;
        }

        public string ProfileId { get; }
        public string ModeId { get; }
        public ScenarioGroupSelector Selector { get; }
        public Member[] Members { get; }
        public string[] SelectedIds { get; }
        public string[] SkippedIds { get; }
        public string Fingerprint { get; }
        public string ProfileRevision { get; }
        public string? EffectiveBindingRevision {get;}
        public string[] EligibleIds => Members.Where(m => m.Eligible).Select(m => m.Id).ToArray();

        public static ScenarioGroupPreview Build(Profile profile, TestMode mode, ScenarioGroupSelector selector, IReadOnlyList<string> skip)
        {
            if (selector.Ungrouped == (selector.Name is not null)) throw new ArgumentException("Select one named or ungrouped group.");
            Scenario[] requested = profile.ScenariosOf(mode).Where(selector.Matches).ToArray();
            if (!selector.Ungrouped && requested.Length == 0) throw new ArgumentException("Unknown group in this mode.");
            if (requested.Length > MaximumMembers) throw new ArgumentException("Group preview exceeds 128 members.");
            if (skip.Count > MaximumMembers || skip.Any(string.IsNullOrWhiteSpace) || skip.Distinct(StringComparer.Ordinal).Count() != skip.Count
                || skip.Any(id => requested.All(s => s.Id != id)))
                throw new ArgumentException("Specify unique exact skipScenarioIds belonging to the requested group.");
            var skipSet = skip.ToHashSet(StringComparer.Ordinal);
            string[] selected = requested.Where(s => !skipSet.Contains(s.Id)).Select(s => s.Id).ToArray();
            string[] skipped = requested.Where(s => skipSet.Contains(s.Id)).Select(s => s.Id).ToArray();
            var members = new List<Member>();
            int indexes = 0;
            LinkSetup[] setups = LinkSetup.For(profile, mode).ToArray();
            foreach (Scenario scenario in requested)
            {
                var plan = new ScenarioPlan(profile, mode, scenario);
                if ((indexes += plan.Visible.Count) > MaximumIndexes) throw new ArgumentException("Group preview exceeds 4096 original step indexes.");
                bool excluded = skipSet.Contains(scenario.Id);
                string[] blockers = excluded ? new[] { "explicit-case-skip" } : LocalBlockers(plan);
                members.Add(new Member(scenario.Id, excluded ? "skipped-not-run" : blockers.Length == 0 ? "selected-not-run" : "blocked-not-run",
                    !excluded && blockers.Length == 0, blockers, plan.Visible.ToArray(),
                    plan.Visible.Where(i => scenario.Steps[i].Skip).ToArray(),
                    setups.Where(s => plan.Links.Contains(s.Link)).Select(s => new LinkView(s.Link.Id,
                        s.Link.Kind, s.Role.ToString(), McpWorkspace.IsLocalHost(s.Host), s.Port)).ToArray()));
            }
            string revision = Digest(Encoding.UTF8.GetBytes(profile.Written));
            string fingerprint = Digest(JsonSerializer.SerializeToUtf8Bytes(profile.EffectiveBindingRevision is string binding ? (object)new
            {
                version="testbench-group-preview/native-map/1",revision,effectiveBindingRevision=binding,mode=mode.Id,selector.Kind,selector.Name,
                members=requested.Select(s=>s.Id).ToArray(),selected,skipped
            } : new
            {
                version = "testbench-group-preview/1", revision, mode = mode.Id, selector.Kind, selector.Name,
                members = requested.Select(s => s.Id).ToArray(), selected, skipped
            }));
            return new ScenarioGroupPreview(profile, mode, selector, members.ToArray(), selected, skipped, fingerprint, revision);
        }

        public object View() => new
        {
            status = "not-run", profile = ProfileId, mode = ModeId, group = new { kind = Selector.Kind, name = Selector.Name },
            planFingerprint = Fingerprint, profileRevision = ProfileRevision, effectiveBindingRevision=EffectiveBindingRevision,
            memberIds = Members.Select(m => m.Id).ToArray(), selectedIds = SelectedIds, skippedIds = SkippedIds,
            notRunIds = Members.Select(m => m.Id).ToArray(), eligibleIds = EligibleIds,
            allSkipped = Members.Length > 0 && SelectedIds.Length == 0, noEligibleCase = EligibleIds.Length == 0,
            members = Members, requiresPerCaseReset = true, requiresOwnerApproval = true, automaticallyRunsGroup = false,
            endpointSource = "validated-profile (MCP ignores machine overrides)"
        };

        // Same admission conditions as the existing MCP local run, never silently excludes a used remote link.
        public static string[] LocalBlockers(ScenarioPlan plan)
        {
            var blockers = new List<string>();
            if (plan.Mode.Caution is not null) blockers.Add("caution-mode");
            if (plan.Scenario.Replay) blockers.Add("replay-scenario");
            if (plan.Visible.Count == 0) blockers.Add("no-visible-steps");
            if (plan.Visible.Any(i => plan.Scenario.Steps[i].Skip && plan.SkipProblem(i) is not null)) blockers.Add("invalid-static-step-skip");
            foreach (LinkSetup setup in LinkSetup.For(plan.Profile, plan.Mode))
            {
                try { McpWorkspace.Guard(setup); }
                catch (McpPolicyException) { blockers.Add("non-loopback-or-unsupported-link"); break; }
            }
            blockers.AddRange(DevicesFor(plan).Conflicts);
            return blockers.ToArray();
        }

        private static string Digest(byte[] bytes) => Bcl.ToHexString(Bcl.Sha256(bytes)).ToLowerInvariant();
    }
}
