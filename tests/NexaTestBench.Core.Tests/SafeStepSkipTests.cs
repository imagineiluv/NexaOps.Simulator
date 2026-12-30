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
    public sealed class SafeStepSkipTests
    {
        private const string Info = "{\"t\":0,\"at\":\"client\",\"check\":\"none\",\"label\":\"Info\",\"text\":\"Informational annotation\",\"skip\":true}";
        private static string Document(string step = Info, string mode = "", string scenario = "", string additional = "", string profile = "") =>
            $@"{{""schema"":""nexa-scenario/0.1"",""id"":""skip"",""name"":""Skip"",""participants"":[{{""id"":""client"",""name"":""client""}},{{""id"":""tc"",""name"":""TC""}}],""modes"":[{{""id"":""local"",""name"":""Local"",""target"":[""client""],""hide"":[]{(mode.Length == 0 ? ",\"caution\":false" : mode)}}}],""links"":[]{profile},""scenarios"":[{{""id"":""test"",""name"":""Test""{scenario},""steps"":[{step},{{""t"":0,""at"":""client"",""label"":""Observe"",""text"":""Observe result"",""ask"":""Did the result match?""}}{additional}]}}]}}";

        [Fact]
        public void Explicit_informational_skip_survives_draft_roundtrip()
        {
            var draft = Assert.IsType<ProfileDraft>(ProfileDraft.Read(Document()));
            var read = ProfileFile.Read(draft.Written);
            Assert.Empty(read.Problems);
            var profile = Assert.IsType<Profile>(read.Profile);
            var plan = new ScenarioPlan(profile, profile.Modes[0], profile.Scenarios[0]);
            Assert.Equal(new[] { 0, 1 }, plan.Visible);
            Assert.True(plan.Scenario.Steps[0].Skip);
            Assert.False(plan.Scenario.Steps[1].Skip);
            Assert.Null(plan.SkipProblem(0));
            Assert.Equal(1, plan.JudgedCount);
        }

        [Theory]
        [InlineData("do", "\"Act\"")]
        [InlineData("ask", "\"Confirm\"")]
        [InlineData("expect", "\"Required\"")]
        [InlineData("wait", "true")]
        [InlineData("off", "true")]
        [InlineData("reply", "true")]
        [InlineData("sig", "\"S\"")]
        [InlineData("msg", "\"M\"")]
        [InlineData("see", "{\"open\":\"L\"}")]
        [InlineData("limit", "\"1초\"")]
        [InlineData("since", "0")]
        public void Unsafe_fields_are_rejected(string field, string value)
        {
            string step = Info[..^1] + ",\"" + field + "\":" + value + "}";
            Assert.Null(ProfileFile.Read(Document(step)).Profile);
        }

        [Theory]
        [InlineData(",\"caution\":\"Real equipment\"", "")]
        [InlineData("", ",\"replay\":true")]
        [InlineData("", ",\"fresh\":true")]
        [InlineData("", ",\"timers\":[[\"T\",0,1]]")]
        public void Unsafe_context_is_rejected(string mode, string scenario) =>
            Assert.Null(ProfileFile.Read(Document(mode: mode, scenario: scenario)).Profile);

        [Fact]
        public void Skip_cannot_replace_required_manual_judgement() =>
            Assert.Null(ProfileFile.Read(Document(Info.Replace("\"none\"", "\"manual\"").Replace("\"skip\":true", "\"ask\":\"Observe\",\"skip\":true"))).Profile);

        [Fact]
        public void False_skip_is_plain_existing_step()
        {
            var read = ProfileFile.Read(Document(Info.Replace("true", "false")));
            Assert.Empty(read.Problems);
            Assert.False(read.Profile!.Scenarios[0].Steps[0].Skip);
        }

        [Theory]
        [InlineData("H01", "S6F12")]
        [InlineData("H03", "S6F11")]
        [InlineData("H03", "S2F42")]
        public void Actual_client_pack_rejects_skipping_ack_or_unanswered_primary(string scenarioId, string message)
        {
            var input = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine("profiles", "client-plc-tc-demo.json")))!;
            Assert.Empty(ProfileFile.Read(input.ToJsonString()).Problems);
            var scenario = input["scenarios"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == scenarioId)!;
            var step = scenario["steps"]!.AsArray().First(node => node!["msg"]?.GetValue<string>() == message)!;
            step["skip"] = true;
            var result = ProfileFile.Read(input.ToJsonString());
            Assert.Null(result.Profile);
            Assert.Contains(result.Problems, problem => problem.Contains("SKIP", StringComparison.Ordinal));
            // 편집기의 검증 목록에 그대로 나오므로 영어 문장이 남으면 안 된다.
            Assert.All(result.Problems.Where(problem => problem.Contains("SKIP", StringComparison.Ordinal)), problem => Assert.DoesNotMatch("[A-Za-z]{2,} [A-Za-z]{2,} [A-Za-z]{2,}", problem));
        }

        [Fact]
        public void An_all_skipped_scenario_has_no_valid_judgement()
        {
            var input = System.Text.Json.Nodes.JsonNode.Parse(Document())!;
            input["scenarios"]![0]!["steps"]!.AsArray().RemoveAt(1);
            Assert.Null(ProfileFile.Read(input.ToJsonString()).Profile);
        }

        [Fact]
        public void Timer_anchor_refusal_is_an_explicit_skip_diagnostic()
        {
            string source = Document(scenario: ",\"timers\":[[\"T\",0,1]]");
            var result = ProfileFile.Read(source);
            Assert.Null(result.Profile);
            Assert.Contains(result.Problems, problem => problem.Contains("SKIP은 타이머", StringComparison.Ordinal));
        }

        [Fact]
        public void Skip_cannot_hide_an_unvalidated_row_in_every_mode()
        {
            var source = Document(Info.Replace("\"at\":\"client\"", "\"at\":\"tc\"")).Replace("\"hide\":[]", "\"hide\":[\"tc\"]");
            var result = ProfileFile.Read(source);
            Assert.Null(result.Profile);
            Assert.Contains(result.Problems, problem => problem.Contains("SKIP은 시험 방식 하나 이상에서", StringComparison.Ordinal));
        }
    }
}
