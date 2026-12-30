using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class ScenarioFlowDraftTests
    {
        private const string Manual = "{\"t\":0,\"at\":\"client\",\"label\":\"Manual\",\"text\":\"Observe synthetic result\",\"ask\":\"Does it match?\"}";
        private const string InfoA = "{\"t\":0,\"at\":\"client\",\"label\":\"A\",\"text\":\"Branch A\",\"check\":\"none\"}";
        private const string InfoB = "{\"t\":0,\"at\":\"client\",\"label\":\"B\",\"text\":\"Branch B\",\"check\":\"none\"}";
        private static string Source => $@"{{""schema"":""nexa-scenario/0.1"",""id"":""flow-source"",""name"":""Flow"",""participants"":[{{""id"":""client"",""name"":""client""}}],""modes"":[{{""id"":""yes"",""name"":""Yes"",""target"":[""client""],""hide"":[],""caution"":false}},{{""id"":""no"",""name"":""No"",""target"":[""client""],""hide"":[],""caution"":false}}],""links"":[],""scenarios"":[{{""id"":""case"",""name"":""Case"",""steps"":[{Manual},{InfoA},{InfoB}]}}]}}";

        [Theory]
        [InlineData("yes", 1, 2)]
        [InlineData("no", 2, 1)]
        public void Branch_and_repeat_preserve_identity_and_make_a_valid_draft(string mode, int selected, int omitted)
        {
            var request = new ScenarioFlowDraftRequest(Source, mode, "case", new ScenarioRepeatBlock[] { new(0, 1, 3) }, new ScenarioModeBranchBlock[] { new(1, 1, 1, "yes") });
            var result = ScenarioFlowDraftCompiler.Compile(request);
            Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
            Assert.Equal(64, result.SourceRevision.Length);
            var loaded = ProfileFile.Read(result.DraftJson!);
            Assert.Empty(loaded.Problems);
            var profile = loaded.Profile!;
            Assert.True(profile.FlowLocalOnly);
            Assert.Equal(result.SourceRevision, profile.FlowSourceRevision);
            var scenario = Assert.Single(profile.Scenarios);
            Assert.Equal(result.ScenarioId, scenario.Id);
            Assert.Equal(4, scenario.Steps.Count);
            Assert.Equal(new[] { 1, 2, 3 }, result.Occurrences.Where(o => o.SourceIndex == 0).Select(o => o.Occurrence));
            Assert.Contains(result.Occurrences, o => o.SourceIndex == selected && o.OutputIndex == 3);
            Assert.Contains(result.Occurrences, o => o.SourceIndex == omitted && o.Disposition == ScenarioFlowDisposition.NotSelected && o.OutputIndex is null);
            Assert.Equal(result.Occurrences.Count, result.Occurrences.Select(o => o.OccurrenceId).Distinct().Count());
            Assert.Equal(result.DraftJson, ScenarioFlowDraftCompiler.Compile(request).DraftJson);
            Assert.Equal(Source, request.ProfileJson);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(9)]
        [InlineData(-1)]
        public void Repeat_count_bound_is_fail_closed(int count)
        {
            var result = ScenarioFlowDraftCompiler.Compile(new(Source, "yes", "case", new ScenarioRepeatBlock[] { new(0, 1, count) }, Array.Empty<ScenarioModeBranchBlock>()));
            Assert.False(result.IsSuccess);
            Assert.Null(result.DraftJson);
        }

        [Fact]
        public void Conditional_cannot_remove_required_manual_judgement()
        {
            var result = ScenarioFlowDraftCompiler.Compile(new(Source, "yes", "case", Array.Empty<ScenarioRepeatBlock>(), new ScenarioModeBranchBlock[] { new(0, 1, 1, "yes") }));
            Assert.False(result.IsSuccess);
            Assert.Null(result.DraftJson);
        }

        [Fact]
        public void Overlap_is_rejected()
        {
            var result = ScenarioFlowDraftCompiler.Compile(new(Source, "yes", "case", new ScenarioRepeatBlock[] { new(1, 1, 2) }, new ScenarioModeBranchBlock[] { new(1, 1, 1, "yes") }));
            Assert.False(result.IsSuccess);
        }

        [Fact]
        public void Native_client_protocol_pair_is_not_repeatable()
        {
            string source = File.ReadAllText(Path.Combine("profiles", "client-plc-tc-demo.json"));
            var result = ScenarioFlowDraftCompiler.Compile(new(source, "client", "H01", new ScenarioRepeatBlock[] { new(2, 2, 2) }, Array.Empty<ScenarioModeBranchBlock>()));
            Assert.False(result.IsSuccess);
            Assert.Null(result.DraftJson);
        }

        [Fact]
        public void Generated_draft_roundtrip_preserves_not_selected_manifest_and_detects_step_edits()
        {
            var result = ScenarioFlowDraftCompiler.Compile(new(Source, "yes", "case", new ScenarioRepeatBlock[] { new(0, 1, 3) }, new ScenarioModeBranchBlock[] { new(1, 1, 1, "yes") }));
            Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
            var draft = Assert.IsType<ProfileDraft>(ProfileDraft.Read(result.DraftJson!));
            var parsed = ProfileFile.Read(draft.Written);
            Assert.Empty(parsed.Problems);
            Assert.Equal(result.Occurrences, parsed.Profile!.FlowOccurrences);
            Assert.Equal(3, parsed.Profile.FlowSourceStepCount);
            string edited = draft.Written.Replace("Observe synthetic result", "Changed observation");
            Assert.Null(ProfileFile.Read(edited).Profile);
            var json = System.Text.Json.Nodes.JsonNode.Parse(result.DraftJson!)!;
            json["flowOccurrences"]!.AsArray().RemoveAt(json["flowOccurrences"]!.AsArray().Count - 1);
            Assert.Null(ProfileFile.Read(json.ToJsonString()).Profile);
        }

        [Fact]
        public void Timer_spanning_block_is_rejected_without_rebinding()
        {
            string source = Source.Replace("\"name\":\"Case\",\"steps\"", "\"name\":\"Case\",\"timers\":[[\"timer\",0,1]],\"steps\"");
            Assert.Empty(ProfileFile.Read(source).Problems);
            var result = ScenarioFlowDraftCompiler.Compile(new(source, "yes", "case", new ScenarioRepeatBlock[] { new(0, 1, 2) }, Array.Empty<ScenarioModeBranchBlock>()));
            Assert.False(result.IsSuccess);
            Assert.Contains(result.Diagnostics, problem => problem.Contains("타이머", StringComparison.Ordinal));
        }

        [Fact]
        public void Actual_h03_unanswered_primary_refuses_connected_suffix_branch()
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine("profiles", "client-plc-tc-demo.json")))!;
            var scenario = json["scenarios"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == "H03")!;
            Assert.False(ScenarioFlowDraftCompiler.Compile(new(json.ToJsonString(), "client", "H03", new ScenarioRepeatBlock[] { new(0, 1, 2) }, Array.Empty<ScenarioModeBranchBlock>())).IsSuccess);
            // A separate synthetic non-fresh fixture isolates the pending-primary validation from the fresh guard.
            scenario["fresh"] = false;
            var original = scenario["steps"]!.AsArray();
            int start = original.Count;
            double time = original[^1]!["t"]!.GetValue<double>();
            foreach (string value in new[] { InfoA, InfoB })
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(value)!;
                node["t"] = time;
                original.Add(node);
            }
            string source = json.ToJsonString();
            Assert.Empty(ProfileFile.Read(source).Problems);
            var result = ScenarioFlowDraftCompiler.Compile(new(source, "client", "H03", Array.Empty<ScenarioRepeatBlock>(), new ScenarioModeBranchBlock[] { new(start, 1, 1, "client") }));
            Assert.False(result.IsSuccess);
            Assert.Contains(result.Diagnostics, problem => problem.Contains("짝이 맞지 않는 통신", StringComparison.Ordinal));
        }

        [Fact]
        public void A_nonloopback_source_endpoint_is_never_materialized()
        {
            var fixture = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine("profiles", "client-plc-tc-demo.json")))!;
            fixture["scenarios"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == "H01")!["fresh"] = false;
            string source = fixture.ToJsonString().Replace("127.0.0.1", "192.0.2.20");
            var result = ScenarioFlowDraftCompiler.Compile(new(source, "client", "H01", new ScenarioRepeatBlock[] { new(2, 2, 2) }, Array.Empty<ScenarioModeBranchBlock>()));
            Assert.False(result.IsSuccess);
            Assert.Contains(result.Diagnostics, problem => problem.Contains("이 PC(127.0.0.1)", StringComparison.Ordinal));
        }
    }
}
