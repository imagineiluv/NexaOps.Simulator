using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Traces.Tests
{
    public sealed class ReplayTests
    {
        private static ReplayDraft Draft(Lab lab, Tape tape, ReplayOptions? options = null, TestMode? mode = null) => ReplayDraft.Of(lab.Read("log", tape), Lab.Profile, mode ?? Lab.Mode, options ?? new());

        private static ScenarioPlan Plan(ReplayDraft draft)
        {
            Assert.True(draft.Json is not null, draft.Problem);
            Profile profile = ProfileFile.Read(draft.Json!).Profile!;
            return new ScenarioPlan(profile, profile.Modes.First(mode => mode.Id == "all"), profile.Scenarios[^1]);
        }

        [Fact]
        public void 시험_대상이_보낸_것은_기다리고_상대가_보낸_것은_보낸다()
        {
            using var lab = new Lab();
            ScenarioPlan plan = Plan(Draft(lab, new Tape()
                .Command(0, "RGET", "FLD-0007|L|P01:03|ARM:L|LOT-7|GLS-0103").Answer(0.4, "RGET", "FLD-0007|ACK").Signal(3, "SendAble", true, "Indexer").Signal(3.5, "ReceiveAble", true)
                .Report(5, 1, "FLD-0007", "GLS-0103", "LOT-7", data: 9).Message(5.1, false, "S6F14", 1, "<U1[1] 0>")));
            // 연결 셋을 확인하고(상위 보고는 테스터가 접속한다) 신호를 맞춘 다음부터 로그의 일이다.
            Assert.Equal(new[] { StepKind.Auto, StepKind.Auto, StepKind.Send, StepKind.Self, StepKind.None, StepKind.Auto, StepKind.Send, StepKind.Send, StepKind.Send, StepKind.None, StepKind.Auto, StepKind.Send },
                plan.Visible.Select(plan.KindOf));
            Step[] steps = plan.Scenario.Steps.ToArray();
            Assert.Equal(new string?[] { "eqp", "plc", "tc" }, steps.Take(3).Select(step => step.See!.Open));
            Assert.Equal(new[] { "SendAble", "ReceiveAble" }, steps[3].See!.Off);
            Assert.Equal(new[] { "idx>plc", "plc>idx" }, steps.Where(step => step.Signal is not null).Select(step => $"{step.From}>{step.To}"));
            Assert.Contains("P01:03", steps[4].Do!.For(plan.Mode)!, StringComparison.Ordinal);
            Assert.Contains("완료 관측 확정", steps[9].Do!.For(plan.Mode)!, StringComparison.Ordinal);
            // 답과 신호는 로그의 간격을 지킨다.
            Assert.Equal(0.4, steps[6].Time - steps[5].Time);
            Assert.True(plan.Profile.Messages["S6F13"].Vary!.Contains("DATAID"), "일련번호는 로그와 달라도 된다");
        }

        [Fact]
        public void 실제_설비에_보내는_시험_방식으로는_바꾸지_않는다()
        {
            using var lab = new Lab();
            ReplayDraft draft = Draft(lab, new Tape().Command(0, "RCAN", "C1|CANCEL"), mode: Lab.Profile.Modes.First(mode => mode.Caution is not null));
            Assert.Null(draft.Json);
            Assert.Contains("실제 설비", draft.Problem!, StringComparison.Ordinal);
        }

        [Fact]
        public void 만든_시나리오는_실제_설비에_보내는_방식에서_열리지_않는다()
        {
            using var lab = new Lab();
            ScenarioPlan plan = Plan(Draft(lab, new Tape().Command(0, "RCAN", "C1|CANCEL")));
            foreach (TestMode mode in plan.Profile.Modes.Where(mode => mode.Caution is not null)) Assert.DoesNotContain("R01", string.Join(' ', plan.Profile.ScenariosOf(mode).Select(scenario => scenario.Id)), StringComparison.Ordinal);
        }

        [Fact]
        public void 긴_쉼은_줄이고_작업_중의_간격은_둔다()
        {
            using var lab = new Lab();
            Tape tape = new Tape().Signal(0, "SendAble", true).Signal(20, "SendAble", false).Signal(620, "SendAble", true);
            Assert.Equal(new double[] { 0, 20, 25 }, Times(Draft(lab, tape)));
            Assert.Equal(new double[] { 0, 20, 620 }, Times(Draft(lab, tape, new ReplayOptions { LongestIdle = null })));

            static double[] Times(ReplayDraft draft)
            {
                JsonArray steps = JsonNode.Parse(draft.Json ?? "{}")?["scenarios"]?.AsArray()[^1]?["steps"]?.AsArray() ?? new JsonArray();
                return steps.Where(step => step!["sig"] is not null).Select(step => step!["t"]!.GetValue<double>()).ToArray();
            }
        }

        [Fact]
        public void 프로필에_없는_SECS는_로그의_본문으로_구조를_만든다()
        {
            using var lab = new Lab();
            ReplayDraft draft = Draft(lab, new Tape().Message(0, false, "S2F41 W", 1, "<L[2] <A \"STOP\"> <L[1] <L[2] <A \"PORT\"> <U1[1] 3>>>>").Message(0.2, true, "S2F42", 1, "<L[2] <B[1] 0x00> <L[0]>>"));
            ScenarioPlan plan = Plan(draft);
            Assert.Equal(new string?[] { "값 1", "값 2.1.1", "값 2.1.2" }, plan.Profile.Messages["S2F41"].Body!.Values.Select(value => value.Name));
            Assert.Contains("S2F41", string.Join(' ', draft.Notes.Select(note => note.Text)), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("<S7F3 본문 마스킹됨>")]
        [InlineData("<L[2] <A \"RCP\"> <A \"ABC…(+900자 절단)")]
        [InlineData("<U1[3] 1 2 3>")]
        public void 상대가_보낸_것을_재생하지_못하면_막는_것으로_알린다(string body)
        {
            using var lab = new Lab();
            ReplayDraft draft = Draft(lab, new Tape().Message(0, false, "S7F3 W", 1, body).Message(0.1, true, "S7F4", 1, "<B[1] 0x00>").Command(1, "RCAN", "C1|CANCEL"));
            Assert.True(draft.Notes.Any(note => note.Blocks && note.Text.Contains("S7F3", StringComparison.Ordinal)), string.Join(" / ", draft.Notes));
        }

        [Fact]
        public void 만든_작업_로그를_모두_시나리오로_바꾼다()
        {
            using var lab = new Lab();
            for (int seed = 1; seed < 20; seed++)
            {
                ReplayDraft draft = Draft(lab, new Job(seed).Make());
                ScenarioPlan plan = Plan(draft);
                Assert.Equal(30, draft.Works);
                Assert.False(draft.Notes.Any(note => note.Blocks), string.Join(" / ", draft.Notes));
                Assert.Equal(20 + 20 + 20 + 10 + 10, plan.Scenario.Steps.Count(step => step.Source == "로그"));
            }
        }

        [Fact]
        public void 읽지_못한_줄이_있으면_바꾸지_않는다()
        {
            using var lab = new Lab();
            string path = Path.Combine(lab.Write("a", new Tape().Command(0, "RCAN", "C1|CANCEL")), "wire-trace.jsonl");
            File.AppendAllText(path, "{");
            Assert.Null(ReplayDraft.Of(Lab.Reader().Read(new[] { path }), Lab.Profile, Lab.Mode, new()).Json);
        }

        [Fact]
        public void 이_PC가_아닌_제품에_접속하는_연결만_따로_확인받는다()
        {
            using var lab = new Lab();
            ScenarioPlan plan = Plan(Draft(lab, new Tape().Message(0, false, "S2F41 W", 1, "<L[1] <A \"STOP\">>").Signal(1, "SendAble", true)));
            IReadOnlyList<LinkSetup> links = LinkSetup.For(plan.Profile, plan.Mode);
            Assert.True(plan.Scenario.Replay);
            Assert.Equal(2, ReplayGuard.SentCount(plan));
            Assert.Empty(ReplayGuard.Away(plan, links));
            foreach (LinkSetup link in links.Where(link => link.Role != LinkRole.None)) link.Set(LinkSetup.HostField, "198.51.100.7");
            Assert.Equal("tc", Assert.Single(ReplayGuard.Away(plan, links)).Link.Id);
            // 연결은 시나리오를 고르기 전에 하므로, 재생이 하나라도 있는 시험 방식이면 접속하기 전에 묻는다.
            Assert.Equal("tc", Assert.Single(ReplayGuard.AwayToConnect(plan.Profile, plan.Mode, links)).Link.Id);
            Assert.Empty(ReplayGuard.AwayToConnect(Lab.Profile, Lab.Mode, links));
            // 사람이 만든 시나리오는 지금처럼 묻지 않는다.
            Assert.Empty(ReplayGuard.Away(new ScenarioPlan(plan.Profile, plan.Mode, plan.Profile.ScenariosOf(plan.Mode).First()), links));
        }
    }
}
