using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Workflow.Runtime;
using NexaSimulator.Configuration;
using NexaSimulator.Runtime;
using NexaSimulator.Scenarios;
using NexaSimulator.Secs;
using NexaSimulator.Testing;
using NexaGEM.Abstractions;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>시나리오 파일(*.scenario.yaml)과 그것을 연결에서 돌리는 일.</summary>
    public class ScenarioTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

        // ── 파일 ────────────────────────────────────────────────

        [Theory]
        [InlineData("name: 빈 것\n", "steps에 단계 없음")]
        [InlineData("start: later\nsteps:\n  - delay: 1s\n", "start 'later' 사용 불가. manual, connected, received, every 10s 가운데 하나 필요")]
        [InlineData("start: every\nsteps:\n  - delay: 1s\n", "start 'every' 사용 불가")]
        [InlineData("start: every 10ms\nsteps:\n  - delay: 1s\n", "100ms 이상 필요")]
        [InlineData("start: received\nsteps:\n  - send: A\n", "첫 단계는 delay 없는 receive 필요")]
        [InlineData("start: received\nsteps:\n  - receive: S1F1\n    delay: 1s\n", "첫 단계는 delay 없는 receive 필요")]
        [InlineData("steps:\n  - send: A\n    link: EQ01\n", "시나리오의 단계에는 link 사용 불가")]
        [InlineData("steps:\n  - send: A\n    answer: B\n", "1번째 단계: answer는 receive와 함께 사용")]
        [InlineData("steps:\n  - receive: A\n    set: { X: 1 }\n", "1번째 단계: set은 send나 answer와 함께 사용")]
        [InlineData("steps:\n  - repeat: 2\n", "1번째 단계: repeat에는 되풀이할 steps 필요")]
        [InlineData("steps:\n  - steps:\n      - delay: 1s\n", "1번째 단계: steps는 repeat(횟수)와 함께 사용")]
        [InlineData("steps:\n  - repeat: -1\n    steps:\n      - delay: 1s\n", "repeat는 0~1000000 사이의 수 필요")]
        [InlineData("steps:\n  - repeat: 0\n    steps:\n      - wait: connected\n", "send, receive, delay 중 하나 필요")]
        [InlineData("steps:\n  - delay: 1s\n  - repeat: 2\n    steps:\n      - delay: 1s\n      - wait: 1\n", "2-2번째 단계: wait에는 connected만 가능")]
        [InlineData("steps:\n  - sned: A\n", "시험.yaml 2행")]
        public void A_wrong_scenario_is_refused(string yaml, string expected)
        {
            var ex = Assert.Throws<InvalidDataException>(() => Scenario.Parse(yaml, "시험.yaml"));
            Assert.Contains(expected, ex.Message);
        }

        [Fact]
        public void A_saved_scenario_reads_back_the_same()
        {
            var folder = NewFolder();
            try
            {
                var scenario = Scenario.Parse(
                    "name: '010'\nstart: every 1.5s\nenabled: false\nsteps:\n" +
                    "  - receive: S2F41\n    answer: S2F42_HostCommandAck\n    set: { HCACK: '0x04' }\n    within: 0\n" +
                    "  - repeat: 0\n    steps:\n      - send: S6F11_LotEnded\n        set: { LOTID: 'LOT{n:000}', DATAID: '{n}' }\n        reply: S6F12_EventReportAck\n        values: true\n        delay: 200ms\n");
                var path = Path.Combine(folder, "이름 다른 파일.scenario.yaml");
                scenario.Save(path);
                var again = Scenario.Load(path);

                Assert.Equal(scenario.ToYaml(), again.ToYaml());
                Assert.Equal("010", again.DisplayName);
                Assert.False(again.Enabled);
                Assert.False(again.IsAutomatic);
                Assert.Equal(ScenarioStart.Every, again.StartKind);
                Assert.Equal(TimeSpan.FromSeconds(1.5), again.EveryValue);
                Assert.Equal("LOT{n:000}", again.Steps[1].Steps![0].Set!["LOTID"]);
                Assert.Equal(TimeSpan.Zero, again.Steps[0].WithinValue);
                Assert.Equal(0, again.Steps[1].Repeat);
                // 쓰지 않은 것은 적지 않는다.
                Assert.DoesNotContain("wait:", again.ToYaml());
                Assert.DoesNotContain("link:", again.ToYaml());

                // 이름을 적지 않으면 파일 이름이다.
                scenario.Name = null;
                scenario.Save(path);
                Assert.Equal("이름 다른 파일", Scenario.Load(path).DisplayName);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void A_scenario_is_checked_against_the_smd()
        {
            var smd = Example();
            IReadOnlyList<string> Problems(string steps) => Scenario.Parse("steps:\n" + steps).Problems(smd).Select(p => p.ToString()).ToList();

            Assert.Empty(Problems("  - receive: S2F41_Start\n    answer: S2F42_HostCommandAck\n    set: { hcack: 4 }\n  - receive: S1F1\n  - send: S6F11_LotStarted\n    reply: S6F12\n"));
            Assert.Contains("1번째 단계(send NOPE): SMD에 메시지 'NOPE' 없음.", Problems("  - send: NOPE\n"));
            Assert.Contains("1-1번째 단계(receive NOPE): SMD에 메시지 'NOPE' 없음.", Problems("  - repeat: 2\n    steps:\n      - receive: NOPE\n"));
            Assert.Contains("answer(S6F12 S6F12_EventReportAck)는 S2F41의 답이 아님.", Assert.Single(Problems("  - receive: S2F41_Stop\n    answer: S6F12_EventReportAck\n")));
            Assert.Contains("값이 있는 항목 'LOT' 없음. 있는 항목: DATAID, CEID, RPTID, LOTID, WAFERCOUNT, TEMP", Assert.Single(Problems("  - send: S6F11_LotStarted\n    set: { LOT: 1 }\n")));
            Assert.Contains("set: ", Assert.Single(Problems("  - send: S6F11_LotStarted\n    set: { CEID: abc }\n")));
        }

        [Fact]
        public void A_value_is_set_on_a_copy_and_an_ambiguous_name_needs_its_place()
        {
            var smd = Example();
            var started = smd.Messages.Single(m => m.Name == "S6F11_LotStarted");
            var changed = StepValues.Apply(started, new Dictionary<string, string> { ["lotid"] = "LOT{n:000}", ["DATAID"] = "{n}" }, 7);
            string ValueOf(SmdMessage message, string name) => StepValues.Leaves(message).Single(i => i.Name == name).Value;
            Assert.Equal("LOT007", ValueOf(changed, "LOTID"));
            Assert.Equal("7", ValueOf(changed, "DATAID"));
            Assert.Equal("LOT001", ValueOf(started, "LOTID"));
            Assert.Same(started, StepValues.Apply(started, null, 1));

            // 같은 이름이 둘이면 자리를 알려 주고, 알려 준 자리로는 찾는다.
            var command = smd.Messages.Single(m => m.Name == "S2F41_Start");
            Assert.Null(StepValues.Find(command, "CPVAL", out var problem));
            Assert.Contains("S2F41_Start에 항목 'CPVAL'가 2개 있음. 자리까지 입력 필요: ", problem);
            foreach (var path in problem.Substring(problem.IndexOf("입력 필요: ", StringComparison.Ordinal) + "입력 필요: ".Length).Split(new[] { ", " }, StringSplitOptions.None))
                Assert.Equal(path, StepValues.Find(command, path, out _)?.Path);

            // 이름과 값이 짝이면(CPNAME·CPVAL) 받은 값을 읽을 때처럼 짝의 이름으로도 찾는다.
            var forLot = StepValues.Apply(command, new Dictionary<string, string> { ["lotid"] = "LOT777" }, 1);
            Assert.Equal(new[] { "START", "LOTID", "LOT777", "RECIPE", "RCP-A" }, StepValues.Leaves(forLot).Select(i => i.Value));
            Assert.Null(StepValues.Find(command, "PORTID", out var none));
            Assert.EndsWith("있는 항목: RCMD, CPNAME, CPVAL 짝의 이름: LOTID, RECIPE", none);
        }

        [Fact]
        public void A_received_value_is_checked_before_the_run()
        {
            var smd = Example();
            IReadOnlyList<string> Problems(string steps) => Scenario.Parse("steps:\n" + steps).Problems(smd).Select(p => p.ToString()).ToList();
            const string Receive = "  - receive: S2F41_Start\n";
            string Send(string value, string item = "LOTID") => "  - send: S6F11_LotStarted\n    set: { " + item + ": '" + value + "' }\n";

            Assert.Empty(Problems(Receive + Send("{received:S2F41_Start/LOTID}")));
            Assert.Empty(Problems(Receive + Send("{received:s2f41_start/rcmd}-{n:00}")));
            Assert.Empty(Problems(Receive + Send("{received:S2F41_Start/LOTID}", "DATAID")));
            Assert.Empty(Problems("  - repeat: 2\n    steps:\n      - receive: S2F41_Start\n" + Send("{received:S2F41_Start/LOTID}")));
            // 그 단계가 받는 요청의 값은 답에 쓸 수 있고, 보내기의 답은 다음 단계부터 쓸 수 있다.
            Assert.Empty(Problems("  - receive: S2F41_Start\n    answer: S2F42_HostCommandAck\n    set: { HCACK: '{received:S2F41_Start/LOTID}' }\n"));
            Assert.Empty(Problems("  - send: S6F11_LotStarted\n    reply: S6F12_EventReportAck\n" + Send("{received:S6F12_EventReportAck/ACKC6}")));

            Assert.Contains("앞 단계에서 'S2F41_Start'을 이름으로 받지 않음", Assert.Single(Problems(Send("{received:S2F41_Start/LOTID}") + Receive)));
            Assert.Contains("앞 단계에서 'S2F41_Start'을 이름으로 받지 않음", Assert.Single(Problems("  - receive: S2F41\n" + Send("{received:S2F41_Start/LOTID}"))));
            Assert.Contains("항목 'LOT' 없음", Assert.Single(Problems(Receive + Send("{received:S2F41_Start/LOT}"))));
            Assert.Contains("{received:메시지/항목}으로 입력 필요", Assert.Single(Problems(Receive + Send("{received:LOTID}"))));
            Assert.Contains("형식이 아님", Assert.Single(Problems(Receive + Send("LOT{received:S2F41_Start/LOTID}", "DATAID"))));
        }

        [Fact]
        public void Every_choice_finds_its_own_value()
        {
            var smd = Example();
            foreach (var message in smd.Messages)
            {
                foreach (var (key, item) in ReceivedValues.Choices(message))
                    Assert.Equal(SmlText.ValueOf(item.ToItem()), ReceivedValues.Read(message, message.Body!.ToItem(), key, item.Format));
            }

            // 이름과 값이 짝이면 이름으로 찾는다. 차례가 바뀌어도 맞고, 빠졌으면 알린다.
            var start = smd.Messages.Single(m => m.Name == "S2F41_Start");
            Assert.Equal(new[] { "RCMD", "LOTID", "RECIPE" }, ReceivedValues.Choices(start).Select(c => c.Key));
            Item Command(params (string Name, string Value)[] pairs) => Item.L(Item.A("START"), Item.L(pairs.Select(p => Item.L(Item.A(p.Name), Item.A(p.Value))).ToArray()));
            Assert.Equal("L7", ReceivedValues.Read(start, Command(("RECIPE", "R1"), ("LOTID", "L7")), "LOTID", "A"));
            Assert.Contains("받은 S2F41_Start에 'LOTID'의 값 없음", Assert.Throws<SmdException>(() => ReceivedValues.Read(start, Command(("RECIPE", "R1"), ("PORT", "1")), "LOTID", "A")).Message);
            var ack = smd.Messages.Single(m => m.Name == "S6F12_EventReportAck");
            Assert.Equal("0x04", ReceivedValues.Read(ack, Item.B(4), "ACKC6", "A"));
            Assert.Equal("4", ReceivedValues.Read(ack, Item.B(4), "ACKC6", "U4"));
            Assert.Equal("1", ReceivedValues.Read(ack, Item.Boolean(true), "ACKC6", "I2"));
        }

        [Fact]
        public void A_received_text_that_looks_like_a_placeholder_is_sent_as_it_is()
        {
            var smd = Example();
            var body = Item.L(Item.A("START"), Item.L(Item.L(Item.A("LOTID"), Item.A("{now}{n}")), Item.L(Item.A("RECIPE"), Item.A("R"))));
            var target = smd.Messages.Single(m => m.Name == "S6F11_LotStarted");
            var set = new Dictionary<string, string> { ["LOTID"] = "{received:S2F41_Start/LOTID}/{n:00}" };
            var sent = StepValues.Apply(target, set, 3, ReceivedBodies.None.With(smd, "S2F41_Start", body), true).Body!.ToItem(sending: true);
            Assert.Equal("{now}{n}/03", sent.Items[2].Items[0].Items[1].Items[0].GetString());
        }

        [Theory]
        [InlineData("steps:\n  - if: '{received:S2F41_Start/RCMD} == START'\n", "1번째 단계: if에는 맞을 때 할 steps 필요")]
        [InlineData("steps:\n  - if: 'RCMD == START'\n    steps:\n      - delay: 1s\n", "1번째 단계: if는 \"{received:메시지/항목} == 값\"으로 입력 필요")]
        [InlineData("steps:\n  - if: '{received:S2F41_Start/RCMD} = START'\n    steps:\n      - delay: 1s\n", "if는 \"{received:메시지/항목} == 값\"으로 입력 필요")]
        [InlineData("steps:\n  - if: '{received:S2F41_Start/RCMD} === START'\n    steps:\n      - delay: 1s\n", "if의 비교 표시는")]
        [InlineData("steps:\n  - if: '{received:S2F41_Start/RCMD} > START'\n    steps:\n      - delay: 1s\n", "크기를 비교하려면 오른쪽에 수 필요")]
        [InlineData("steps:\n  - if: '{received:A/B} == {received:C/D}'\n    steps:\n      - delay: 1s\n", "오른쪽에는 정한 값만 가능")]
        [InlineData("steps:\n  - if: '{received:A/B} == 1'\n    repeat: 2\n    steps:\n      - delay: 1s\n", "repeat와 if도 마찬가지")]
        [InlineData("steps:\n  - repeat: 0\n    steps:\n      - if: '{received:A/B} == 1'\n        steps:\n          - delay: 1s\n", "send, receive, delay 중 하나 필요(if 안의 것은 제외)")]
        public void A_wrong_condition_is_refused(string yaml, string expected)
        {
            var ex = Assert.Throws<InvalidDataException>(() => Scenario.Parse(yaml, "시험.yaml"));
            Assert.Contains(expected, ex.Message);
        }

        [Fact]
        public void A_condition_is_saved_and_checked_against_the_smd()
        {
            var smd = Example();
            var scenario = Scenario.Parse("steps:\n  - receive: S2F41_Start\n  - if: \"{received:S2F41_Start/RCMD} == START\"\n    steps:\n      - send: S6F11_LotStarted\n");
            Assert.Equal(scenario.ToYaml(), Scenario.Parse(scenario.ToYaml()).ToYaml());
            Assert.True(scenario.Steps[1].IsIf);
            Assert.False(scenario.Steps[1].IsRepeat);
            Assert.Equal("{received:S2F41_Start/RCMD} == START", scenario.Steps[1].If);
            Assert.DoesNotContain("repeat:", scenario.ToYaml());
            Assert.Empty(scenario.Problems(smd));

            IReadOnlyList<string> Problems(string steps) => Scenario.Parse("steps:\n" + steps).Problems(smd).Select(p => p.ToString()).ToList();
            string If(string condition, string inside = "      - delay: 1s\n") => "  - if: '" + condition + "'\n    steps:\n" + inside;
            const string Receive = "  - receive: S2F41_Start\n";
            const string Report = "  - send: S6F11_LotStarted\n    reply: S6F12_EventReportAck\n";

            Assert.Contains("앞 단계에서 'S2F41_Start'을 이름으로 받지 않음", Assert.Single(Problems(If("{received:S2F41_Start/RCMD} == START"))));
            Assert.Contains("항목 'NOPE' 없음", Assert.Single(Problems(Receive + If("{received:S2F41_Start/NOPE} == START"))));
            // 숫자 항목은 수와 견준다. 십육진수도 수다.
            Assert.Empty(Problems(Report + If("{received:S6F12_EventReportAck/ACKC6} == 0x00")));
            Assert.Contains("'OK'과 비교 불가", Assert.Single(Problems(Report + If("{received:S6F12_EventReportAck/ACKC6} == OK"))));
            // 안의 단계도 확인한다. 안에서 받은 것은 안에서만 쓴다.
            Assert.Contains("2-1번째 단계(send NOPE)", Assert.Single(Problems(Receive + If("{received:S2F41_Start/RCMD} == START", "      - send: NOPE\n"))));
            const string Use = "send: S6F11_LotStarted\n";
            const string Set = "set: { LOTID: '{received:S2F41_Stop/RCMD}' }\n";
            Assert.Empty(Problems(Receive + If("{received:S2F41_Start/RCMD} == START", "      - receive: S2F41_Stop\n      - " + Use + "        " + Set)));
            Assert.Contains("앞 단계에서 'S2F41_Stop'을 이름으로 받지 않음",
                Assert.Single(Problems(Receive + If("{received:S2F41_Start/RCMD} == START", "      - receive: S2F41_Stop\n") + "  - " + Use + "    " + Set)));
        }

        [Fact]
        public void A_condition_compares_text_as_written_and_numbers_by_value()
        {
            var smd = Example();
            bool Holds(string message, string item, string comparison, string value, Item body) =>
                StepCondition.Parse(StepCondition.Format(message, item, comparison, value)).Holds(ReceivedBodies.None.With(smd, message, body), out _);
            bool Lot(string lot, string comparison, string value) => Holds("S2F41_Start", "LOTID", comparison, value, Start("R", lot));
            bool Code(byte code, string comparison, string value) => Holds("S6F12_EventReportAck", "ACKC6", comparison, value, Item.B(code));

            Assert.True(Lot("LOT001", "==", "LOT001"));
            Assert.False(Lot("LOT001", "==", "lot001"));
            Assert.True(Lot("LOT001  ", "==", "LOT001")); // 길이를 맞춘 빈칸
            Assert.False(Lot("007", "==", "7"));          // 글은 적힌 대로
            Assert.True(Lot("007", ">=", "7"));           // 크기는 수로
            Assert.True(Lot("", "==", ""));
            Assert.True(Lot("LOT001", "!=", ""));
            Assert.True(Code(4, "==", "4"));
            Assert.True(Code(4, "==", "0x04"));
            Assert.True(Code(4, "!=", "0"));
            Assert.True(Code(4, ">", "3.5"));
            Assert.False(Code(4, "<", "4"));
            Assert.True(Code(4, "<=", "4"));
            Assert.Contains("크기 비교 불가", Assert.Throws<SmdException>(() => Lot("LOT001", ">", "1")).Message);
            Assert.Contains("앞에서 받은 'S2F41_Start' 없음",
                Assert.Throws<SmdException>(() => StepCondition.Parse("{received:S2F41_Start/LOTID} == 1").Holds(ReceivedBodies.None, out _)).Message);
            // 참/거짓은 어느 쪽으로 적어도 되고, 큰 수는 뭉개지지 않는다.
            Assert.True(Holds("S6F12_EventReportAck", "ACKC6", "==", "1", Item.Boolean(true)));
            Assert.True(Holds("S6F12_EventReportAck", "ACKC6", "==", "true", Item.Boolean(true)));
            Assert.False(Holds("S6F12_EventReportAck", "ACKC6", "==", "18446744073709551614", Item.U8(ulong.MaxValue)));
        }

        // ── 돌리기 ──────────────────────────────────────────────

        [Fact]
        public async Task A_received_value_picks_the_steps_to_run()
        {
            await using var pair = new Pair("off", Scenario.Parse(
                "start: received\nsteps:\n  - receive: S2F41_Start\n" +
                "  - if: '{received:S2F41_Start/RECIPE} == A'\n    steps:\n      - send: S6F11_LotStarted\n        set: { LOTID: '{received:S2F41_Start/LOTID}' }\n" +
                "  - if: '{received:S2F41_Start/RECIPE} != A'\n    steps:\n      - send: S6F11_LotEnded\n        set: { LOTID: 'OTHER' }\n" +
                "  - send: S5F1_AlarmReport\n    reply: S5F2\n"));
            await pair.ConnectAsync();

            await Within(pair.Host.SendAsync(2, 41, false, Start("A", "LOT777")));
            var run = await pair.EndedAsync();
            Assert.True(run.State == ScenarioRunState.Done, run.Problem);
            Assert.Equal(new[] { "LOT777" }, pair.HostReceived(6, 11).Select(LotOf));
            Assert.Contains("2. 조건이 맞아 안의 단계 실행함: RECIPE = A", pair.Steps);
            Assert.Contains("3. 조건이 맞지 않아 건너뜀: RECIPE = A", pair.Steps);
            Assert.DoesNotContain(pair.Steps, s => s.StartsWith("3-1.", StringComparison.Ordinal));

            await Within(pair.Host.SendAsync(2, 41, false, Start("B", "LOT778")));
            run = await pair.EndedAsync();
            Assert.True(run.State == ScenarioRunState.Done, run.Problem);
            Assert.Equal(new[] { "LOT777", "OTHER" }, pair.HostReceived(6, 11).Select(LotOf));
            Assert.Equal(2, pair.HostReceived(5, 1).Count); // 갈라진 뒤에는 이어서 한다
        }

        [Fact]
        public async Task A_condition_in_a_repeat_keeps_the_round_and_a_failure_inside_it_ends_the_run()
        {
            await using var pair = new Pair("off", Scenario.Parse(
                "steps:\n  - receive: S2F41_Start\n  - repeat: 2\n    steps:\n" +
                "      - if: '{received:S2F41_Start/RECIPE} >= 5'\n        steps:\n          - send: S6F11_LotStarted\n            set: { LOTID: 'LOT{n:000}' }\n            reply: S6F12\n" +
                "  - if: '{received:S2F41_Start/LOTID} > 1'\n    steps:\n      - send: S5F1_AlarmReport\n"));
            await pair.ConnectAsync();
            var run = pair.Engine.Start(pair.Engine.Scenarios[0])!;
            await Within(pair.Host.SendAsync(2, 41, false, Start("7", "LOT001")));
            await Within(run.Completion);
            Assert.Equal(new[] { "LOT001", "LOT002" }, pair.HostReceived(6, 11).Select(LotOf));
            Assert.Equal(ScenarioRunState.Failed, run.State);
            Assert.Contains("3번째 단계(if {received:S2F41_Start/LOTID} > 1): 조건을 확인하지 못함.", run.Problem);
            Assert.Empty(pair.HostReceived(5, 1));
        }

        [Theory]
        [InlineData("A", 5)]
        [InlineData("B", 6)]
        public async Task A_request_that_comes_early_gets_the_answer_of_the_branch_it_will_take(string recipe, byte code)
        {
            // 두 번째 요청이 아직 쉬는 동안 온다. 이미 받은 값으로 갈 길을 알 수 있으므로 그 길의 답을 보낸다.
            await using var pair = new Pair("off", Scenario.Parse(
                "steps:\n  - receive: S2F41_Start\n  - delay: 700ms\n" +
                "  - if: '{received:S2F41_Start/RECIPE} == A'\n    steps:\n      - receive: S1F13\n        answer: S1F14_EstablishCommAck\n        set: { COMMACK: 5 }\n" +
                "  - if: '{received:S2F41_Start/RECIPE} != A'\n    steps:\n      - receive: S1F13\n        answer: S1F14_EstablishCommAck\n        set: { COMMACK: 6 }\n"));
            await pair.ConnectAsync();
            var run = pair.Engine.Start(pair.Engine.Scenarios[0])!;
            await Within(pair.Host.SendAsync(2, 41, false, Start(recipe, "L")));
            await TestSupport.EventuallyAsync(() => pair.Steps.Any(s => s.StartsWith("1.", StringComparison.Ordinal)), "첫 단계가 끝나야 한다.");
            var answer = await Within(pair.Host.SendAsync(1, 13, true, Item.L()));
            Assert.Equal(Ack(code), answer!.Root);
            await Within(run.Completion);
            Assert.True(run.State == ScenarioRunState.Done, run.Problem);
        }

        [Theory]
        [InlineData(0, 5)]
        [InlineData(1, 1)]
        public async Task A_request_right_behind_a_reply_is_answered_by_that_replys_branch(byte ack, byte code)
        {
            // 상대가 답(S6F12)에 바로 이어 요청을 보낸다. 보내기 단계가 답을 돌려받기 전에 요청이 먼저 처리된다.
            var link = new ReplyThenRequestLink(ack);
            var sequence = new StepSequence(Scenario.Parse(
                "steps:\n  - repeat: 2\n    steps:\n      - send: S6F11_LotStarted\n        reply: S6F12_EventReportAck\n" +
                "      - if: '{received:S6F12_EventReportAck/ACKC6} == 0'\n        steps:\n          - receive: S1F13\n            answer: S1F14_EstablishCommAck\n            set: { COMMACK: 5 }\n" +
                "      - if: '{received:S6F12_EventReportAck/ACKC6} != 0'\n        steps:\n          - receive: S1F13\n            answer: S1F14_EstablishCommAck\n            set: { COMMACK: '{received:S6F12_EventReportAck/ACKC6}' }\n").Steps, _ => link, _ => { });
            link.Pick = request => sequence.AnswerFor(link, request);
            Assert.True(await Within(sequence.RunAsync(CancellationToken.None)), sequence.Current?.Text);
            Assert.Equal(new Item?[] { Ack(code), Ack(code) }, link.Answers.Select(a => a?.Root));
        }

        [Fact]
        public async Task Received_values_go_into_the_answer_and_the_next_messages()
        {
            await using var pair = new Pair("off", Scenario.Parse(
                "start: received\nsteps:\n" +
                "  - receive: S2F41_Start\n    answer: S2F42_HostCommandAck\n    set: { HCACK: '{received:S2F41_Start/RECIPE}' }\n" +
                "  - send: S6F11_LotStarted\n    set: { LOTID: '{received:S2F41_Start/LOTID}' }\n    reply: S6F12_EventReportAck\n" +
                "  - send: S6F11_LotEnded\n    set: { LOTID: '{received:S2F41_Start/LOTID}-{n}', DATAID: '{received:S6F12_EventReportAck/ACKC6}' }\n"));
            await pair.ConnectAsync();

            var ack = await Within(pair.Host.SendAsync(2, 41, true, Start("7", "LOT777")));
            Assert.Equal(Ack(7), ack!.Root);
            var run = await pair.EndedAsync();
            Assert.True(run.State == ScenarioRunState.Done, run.Problem);
            Assert.Equal(new[] { "LOT777", "LOT777-0" }, pair.HostReceived(6, 11).Select(LotOf));

            // 다음 실행은 새로 받은 값을 쓴다.
            await Within(pair.Host.SendAsync(2, 41, true, Start("1", "LOT778")));
            await pair.EndedAsync();
            Assert.Equal("LOT778", LotOf(pair.HostReceived(6, 11)[2]));
        }

        [Fact]
        public async Task An_answer_uses_what_came_just_before_its_request()
        {
            // 두 요청이 모두 단계보다 먼저 온다. 뒤 요청의 답은 앞 요청의 값을 쓴다.
            await using var pair = new Pair("off", Scenario.Parse(
                "steps:\n  - delay: 1s\n  - receive: S2F41_Start\n  - receive: S1F13\n    answer: S1F14_EstablishCommAck\n    set: { COMMACK: '{received:S2F41_Start/LOTID}' }\n"));
            await pair.ConnectAsync();
            var run = pair.Engine.Start(pair.Engine.Scenarios[0])!;
            await Within(pair.Host.SendAsync(2, 41, false, Start("R", "9")));
            var answer = await Within(pair.Host.SendAsync(1, 13, true, Item.L()));
            Assert.Equal(Ack(9), answer!.Root);
            await Within(run.Completion);
            Assert.True(run.State == ScenarioRunState.Done, run.Problem);
        }

        [Fact]
        public async Task A_received_value_that_does_not_fit_fails_the_step()
        {
            await using var pair = new Pair("off", Scenario.Parse(
                "start: received\nsteps:\n  - receive: S2F41_Start\n  - send: S6F11_LotStarted\n    set: { DATAID: '{received:S2F41_Start/LOTID}' }\n"));
            await pair.ConnectAsync();
            await Within(pair.Host.SendAsync(2, 41, false, Start("R", "LOT001")));
            var run = await pair.EndedAsync();
            Assert.Equal(ScenarioRunState.Failed, run.State);
            Assert.Contains("2번째 단계(send S6F11_LotStarted): ", run.Problem);
            Assert.Contains("'LOT001'", run.Problem);
            Assert.Empty(pair.HostReceived(6, 11));
        }

        [Fact]
        public async Task A_received_message_starts_a_scenario_that_answers_and_reports()
        {
            await using var pair = new Pair("off", Scenario.Parse(
                "name: LOT\nstart: received\nsteps:\n" +
                "  - receive: S2F41_Start\n    answer: S2F42_HostCommandAck\n    set: { HCACK: 4 }\n" +
                "  - repeat: 2\n    steps:\n      - send: S6F11_LotEnded\n        set: { LOTID: 'LOT{n:000}' }\n        reply: S6F12\n"));
            await pair.ConnectAsync();

            // 자동 응답을 꺼도 시나리오가 답한다. 맞지 않는 메시지로는 시작하지 않는다.
            var ack = await Within(pair.Host.SendAsync(2, 41, true, Start()));
            Assert.Equal(42, ack!.Function);
            Assert.Equal(Ack(4), ack!.Root);
            var run = await pair.EndedAsync();
            Assert.True(run.State == ScenarioRunState.Done, run.Problem);
            Assert.True(run.IsAutomatic);
            Assert.Equal("S2F41 받음", run.Reason);
            Assert.Equal(new[] { "LOT001", "LOT002" }, pair.HostReceived(6, 11).Select(LotOf));
            Assert.Contains("1. 받음: S2F41 W S2F41_Start → 답 S2F42 S2F42_HostCommandAck", pair.Steps);
            Assert.Contains("2-1. 보냄: S6F11 W S6F11_LotEnded → 답 S6F12", pair.Steps);

            // 다음에 받으면 또 돈다.
            await Within(pair.Host.SendAsync(2, 41, true, Start()));
            await pair.EndedAsync();
            Assert.Equal(4, pair.HostReceived(6, 11).Count);
        }

        [Fact]
        public async Task A_request_that_comes_before_its_step_still_gets_the_steps_answer()
        {
            await using var pair = new Pair("all", Scenario.Parse(
                "steps:\n  - delay: 700ms\n  - receive: S2F41_Start\n    answer: S2F42_HostCommandAck\n    set: { HCACK: 5 }\n"));
            await pair.ConnectAsync();
            var run = pair.Engine.Start(pair.Engine.Scenarios[0])!;
            Assert.Null(pair.Engine.Start(run.Scenario));
            var first = await Within(pair.Host.SendAsync(2, 41, true, Start()));
            Assert.Equal(Ack(5), first!.Root);
            await Within(run.Completion);
            Assert.True(run.State == ScenarioRunState.Done, run.Problem);

            // 시나리오가 끝나면 다시 자동 응답이 답한다.
            var second = await Within(pair.Host.SendAsync(2, 41, true, Start()));
            Assert.Equal(Ack(0), second!.Root);
        }

        [Fact]
        public async Task Log_simulation_preserves_repeated_parameters_and_replies_over_hsms()
        {
            var entries = SecsLog.Read("SEND S2F41 W SB=1\n< L 2\n<A 5 RCMD 'START'>\n<L 2 CPCOUNT\n" +
                "<L 2 CP <A 5 CPNAME 'LOTID'> <A 6 CPVAL 'LOT001'>>\n" +
                "<L 2 CP <A 6 CPNAME 'RECIPE'> <A 5 CPVAL 'RCP-A'>>>>\nRECV S2F42 SB=1 <L 2 <B 0x00> <L 0>>");
            var host = LogSimulation.Build(entries, EquipmentRole.Host, EquipmentRole.Host);
            Assert.Empty(host.Excluded);
            var send = Assert.Single(Assert.Single(host.Scenarios).Steps);
            var definition = host.File.Messages.First();
            Assert.Equal(definition.Name, send.Send);
            Assert.NotNull(send.Reply);
            var parameters = StepValues.Leaves(definition).Where(i => i.Name == "CPVAL").ToArray();
            Assert.Equal(2, parameters.Length);
            var key = StepValues.KeyOf(definition, parameters[0]);
            Assert.NotEqual(key, StepValues.KeyOf(definition, parameters[1]));
            var copy = StepValues.Apply(definition, new Dictionary<string, string> { [key] = "LOT002" }, 0);
            Assert.Equal(new[] { "LOT002", "RCP-A" }, StepValues.Leaves(copy).Where(i => i.Name == "CPVAL").Select(i => i.Value));
            Assert.Equal("LOT001", parameters[0].Value);

            var equipment = LogSimulation.Build(entries, EquipmentRole.Host, EquipmentRole.Equipment);
            var scenario = Assert.Single(equipment.Scenarios);
            Assert.Equal(1, equipment.AnswerCount);
            await using var pair = new Pair(equipment.File, "off", scenario);
            await pair.ConnectAsync();
            Assert.NotNull(pair.Engine.Start(scenario));
            var response = await Within(pair.Host.SendAsync(2, 41, true, entries[0].Body!.Item));
            Assert.Equal(entries[1].Body!.Item, response!.Root);
            var run = await pair.EndedAsync();
            Assert.True(run.State == ScenarioRunState.Done, run.Problem);
        }

        [Fact]
        public void Log_simulation_separates_sessions_and_reports_what_it_leaves_out()
        {
            var entries = SecsLog.Read("SEND S1F1 W SB=7\nSEND S6F11 SB=2 <U4 1>\nDISCONNECTED\nCONNECTED\n" +
                "RECV S1F2 SB=7\nSEND S6F11 SB=3 <U4 2>\nSEND S6F11 SB=4 <U4 2>\n" +
                "SEND S6F11 W SB=5\nRECV S9F7 SB=8 <B 0x00 0x01 0x86 0x0B 0x00 0x00 0x00 0x00 0x00 0x05>");
            var plan = LogSimulation.Build(entries, EquipmentRole.Equipment, EquipmentRole.Equipment);
            // 연결이 끊겨 답을 받지 못한 S1F1도 요청이므로 넣는다. 그 뒤 연결의 답과는 짝짓지 않는다.
            Assert.Equal(new[] { "단독 응답 또는 오류", "S9 오류로 거부된 요청", "단독 응답 또는 오류" }, plan.Excluded.Select(e => e.Substring(e.IndexOf(" · ") + 3)));
            Assert.Equal(3, plan.File.Messages.Count);
            Assert.Equal(new[] { 2, 2 }, plan.Scenarios.Select(s => s.Steps.Count));
            Assert.Null(plan.Scenarios[0].Steps[0].Reply);
            Assert.Equal(4, plan.SendCount);
            Assert.Equal(1, plan.UnansweredCount);
            Assert.Equal(0, plan.GuessedCount);
            Assert.Equal(0, plan.AnswerCount);
        }

        /// <summary>방향, 거래 번호, 응답이 없는 로그로도 만든다. 추정한 응답은 이쪽이 보낼 답으로만 쓰고 받은 답은 번호만 본다.</summary>
        [Fact]
        public async Task Log_simulation_keeps_requests_without_a_direction_number_or_reply()
        {
            var entries = SecsLog.Read("S1F13 W <L [0]>\nS1F14 <L [2] <B 0x00> <L [2] <A 'M'> <A '1'>>>\n" +
                "S6F11 W <L [1] <U4 1>>\nS6F12 <B 0x00>\nS5F1 W <L [1] <U4 9>>\nS99F1 W <A 'X'>");
            string Steps(LogSimulation plan) => string.Join("|", Assert.Single(plan.Scenarios).Steps.Select(s =>
                s.Send != null ? "보내기 " + s.Send + " < " + (s.Reply ?? "-") : "받기 " + s.Receive + " > " + (s.Answer ?? "-")));

            var equipment = LogSimulation.Build(entries, EquipmentRole.Equipment, EquipmentRole.Equipment);
            Assert.Equal("받기 S1F13_Log1 > S1F14_Log2|보내기 S6F11_Log3 < S6F12|보내기 S5F1_Log5 < -", Steps(equipment));
            Assert.Contains("보낸 쪽 추정 불가", Assert.Single(equipment.Excluded)); // S99F1은 단서가 없다.
            Assert.Equal((2, 1, 1), (equipment.SendCount, equipment.ReceiveCount, equipment.AnswerCount));
            Assert.Equal((1, 5), (equipment.UnansweredCount, equipment.GuessedCount));
            Assert.False(equipment.Scenarios[0].Steps[1].Values);

            var host = LogSimulation.Build(entries, EquipmentRole.Equipment, EquipmentRole.Host);
            Assert.Equal("보내기 S1F13_Log1 < S1F14|받기 S6F11_Log3 > S6F12_Log4|받기 S5F1_Log5 > -", Steps(host));

            // 연 SMD에 정의가 있으면 그 방향을 따른다.
            var known = SmdFile.Create();
            known.Add("Custom", 99, 1, true, "H->E").SetBody(Item.A("X"));
            Assert.Empty(LogSimulation.Build(entries, EquipmentRole.Equipment, EquipmentRole.Equipment, known).Excluded);

            // 실제로 돌려 본다.
            var scenario = Assert.Single(LogSimulation.Build(entries.Take(4).ToList(), EquipmentRole.Equipment, EquipmentRole.Equipment).Scenarios);
            await using var pair = new Pair(equipment.File, "off", scenario);
            await pair.ConnectAsync();
            Assert.NotNull(pair.Engine.Start(scenario));
            var response = await Within(pair.Host.SendAsync(1, 13, true, Item.L()));
            Assert.Equal(entries[1].Body!.Item, response!.Root);
            var run = await pair.EndedAsync();
            Assert.True(run.State == ScenarioRunState.Done, run.Problem);
            Assert.Single(pair.HostReceived(6, 11));
        }

        [Fact]
        public async Task Workflow_runner_executes_individual_nodes_and_reuses_the_compiled_repeat_body()
        {
            var scenario = Scenario.Parse("steps:\n  - delay: 1ms\n  - repeat: 2\n    steps:\n      - delay: 1ms\n  - delay: 1ms\n");
            var done = new List<string>();
            var sequence = new StepSequence(scenario.Steps, _ => throw new InvalidOperationException(), progress =>
            {
                if (progress.State == StepState.Done) done.Add(progress.Number);
            });
            Assert.True(await sequence.RunAsync(CancellationToken.None));
            Assert.Equal(new[] { "1", "2-1", "2-1", "2", "3" }, done);
            var result = Assert.IsType<WorkflowRunResult>(sequence.LastRun);
            Assert.Equal(WorkflowRunStatus.Succeeded, result.Status);
            Assert.Equal(new[] { "1", "2", "3" }, result.NodeResults.Keys.OrderBy(k => k));
            Assert.All(result.NodeResults.Values, node => Assert.Equal(WorkflowNodeStatus.Succeeded, node.Status));
        }

        [Fact]
        public async Task A_failed_step_ends_the_run_and_says_where()
        {
            await using var pair = new Pair("all", Scenario.Parse(
                "steps:\n  - repeat: 3\n    steps:\n      - send: S6F11_LotStarted\n        reply: S5F2\n  - send: S5F1_AlarmReport\n"));
            await pair.ConnectAsync();
            var run = pair.Engine.Start(pair.Engine.Scenarios[0])!;
            await Within(run.Completion);
            Assert.Equal(ScenarioRunState.Failed, run.State);
            Assert.Equal("1-1번째 단계(send S6F11_LotStarted): 답 S6F12이 reply(S5F2)와 다름.", run.Problem);
            var result = Assert.IsType<WorkflowRunResult>(run.Sequence.LastRun);
            Assert.Equal(WorkflowRunStatus.Faulted, result.Status);
            Assert.Equal(WorkflowNodeStatus.Failed, result.NodeResults["1"].Status);
            Assert.Contains("1-1", result.NodeResults["1"].Error);
            Assert.Equal(WorkflowNodeStatus.Skipped, result.NodeResults["2"].Status);
            Assert.Empty(pair.HostReceived(5, 1));
            Assert.Empty(pair.Engine.Running);
        }

        [Fact]
        public async Task A_disconnect_stops_what_started_by_itself_and_a_new_connection_starts_it_again()
        {
            await using var pair = new Pair("all",
                Scenario.Parse("name: 저절로\nstart: connected\nsteps:\n  - receive: S10F3\n    within: 0\n"),
                Scenario.Parse("name: 꺼 둔 것\nstart: connected\nenabled: false\nsteps:\n  - delay: 1ms\n"),
                Scenario.Parse("name: 직접\nsteps:\n  - delay: 60s\n"));
            await pair.ConnectAsync();
            await TestSupport.EventuallyAsync(() => pair.Engine.Running.Count == 1, "붙으면 저절로 시작해야 한다.");
            var manual = pair.Engine.Start(pair.Engine.Scenarios[2])!;

            await pair.DisconnectAsync();
            var ended = await pair.EndedAsync();
            Assert.Equal("저절로", ended.Scenario.Name);
            Assert.Equal(ScenarioRunState.Stopped, ended.State);
            Assert.Equal("연결이 끊겨 중지됨", ended.Problem);
            Assert.Same(manual, Assert.Single(pair.Engine.Running));

            await pair.ConnectAsync();
            await TestSupport.EventuallyAsync(() => pair.Engine.Running.Count == 2, "다시 붙으면 다시 시작해야 한다.");
            manual.Stop();
            await Within(manual.Completion);
            Assert.Equal("중지됨", manual.Problem);
        }

        [Fact]
        public async Task A_scenario_stopped_by_hand_does_not_start_again_until_it_is_released()
        {
            await using var pair = new Pair("all",
                Scenario.Parse("name: 간격\nstart: every 100ms\nsteps:\n  - send: S1F1_AreYouThere\n"),
                Scenario.Parse("name: 연결\nstart: connected\nsteps:\n  - delay: 60s\n"),
                Scenario.Parse("name: 받음\nstart: received\nsteps:\n  - receive: S2F41_Start\n    answer: S2F42_HostCommandAck\n"));
            await pair.ConnectAsync();
            await TestSupport.EventuallyAsync(() => pair.HostReceived(1, 1).Count >= 2, "간격마다 돌아야 한다.");
            Assert.Equal(3, pair.Engine.AutomaticCount);

            pair.Engine.HoldAll("사람이 중지");
            await TestSupport.EventuallyAsync(() => pair.Engine.Running.Count == 0, "모두 멈춰야 한다.");
            Assert.Equal(0, pair.Engine.AutomaticCount);
            var before = pair.HostReceived(1, 1).Count;
            await Within(pair.Host.SendAsync(2, 41, true, Start()));
            // 다시 연결돼도, 목록을 다시 넣어도 시작하지 않는다.
            await pair.DisconnectAsync();
            await pair.ConnectAsync();
            pair.Engine.Use(pair.Engine.Scenarios);
            await Task.Delay(400);
            Assert.Empty(pair.Engine.Running);
            Assert.Equal(0, pair.HostReceived(1, 1).Count);
            Assert.True(before >= 2);

            // 직접 실행은 된다. 하나만 풀면 그것만 다시 저절로 돈다.
            var connected = pair.Engine.Scenarios[1];
            var run = pair.Engine.Start(connected)!;
            pair.Engine.Release(pair.Engine.Scenarios[0]);
            await TestSupport.EventuallyAsync(() => pair.HostReceived(1, 1).Count >= 2, "푼 것은 다시 돌아야 한다.");
            pair.Engine.Hold(connected, "사람이 중지");
            await Within(run.Completion);
            Assert.Equal("사람이 중지", run.Problem);
            Assert.Equal(1, pair.Engine.AutomaticCount);
        }

        /// <summary>호스트 노릇을 하는 시뮬레이터가 다시 연결될 때마다 START를 또 보내면 장비가 여러 번 시작한다.</summary>
        [Fact]
        public async Task A_command_sent_on_connect_goes_out_once_however_often_the_link_drops()
        {
            var port = FreePort();
            var starts = 0;
            await using var equipment = new SecsSession(new SecsSessionSettings { Role = EquipmentRole.Equipment, Mode = ConnectionMode.Passive, Port = port, T3 = 10 });
            equipment.ReplyPicker = request =>
            {
                if (request.Stream == 2 && request.Function == 41) Interlocked.Increment(ref starts);
                return Task.FromResult<SecsMessage?>(request.CreateReply(Item.L(Item.B(0), Item.L())));
            };
            equipment.Start();
            await using var link = new SecsLink(new SecsLinkSettings { Name = "HOST", Role = "host", Mode = "active", Port = port, T5 = 1 }, Example());
            var connected = Scenario.Parse("name: 연결되면\nstart: connected\nsteps:\n  - send: S2F41_Start\n");
            var timed = Scenario.Parse("name: 간격마다\nstart: every 300ms\nsteps:\n  - send: S1F1_AreYouThere\n");
            link.Scenarios.Use(new[] { connected, timed });
            link.Start();
            await TestSupport.EventuallyAsync(() => Volatile.Read(ref starts) == 1, "처음 연결되면 한 번 보내야 한다.");

            for (var i = 0; i < 3; i++)
            {
                await TestSupport.EventuallyAsync(() => link.IsConnected && equipment.IsConnected, "다시 붙어야 한다.");
                equipment.Drop();
                await TestSupport.EventuallyAsync(() => !link.IsConnected, "끊겨야 한다.");
            }

            await TestSupport.EventuallyAsync(() => link.IsConnected, "다시 붙어야 한다.");
            var timedRuns = 0;
            link.Scenarios.Started += _ => Interlocked.Increment(ref timedRuns);
            await Task.Delay(1000);
            Assert.Equal(1, Volatile.Read(ref starts));
            Assert.Equal(0, Volatile.Read(ref timedRuns));
        }

        [Fact]
        public async Task What_goes_out_by_itself_is_listed_before_connecting_and_a_person_can_allow_it_again()
        {
            await using var pair = new Pair("all",
                Scenario.Parse("name: 시작\nstart: connected\nsteps:\n  - repeat: 2\n    steps:\n      - send: S6F11_LotStarted\n  - send: S6F11_LotEnded\n"),
                Scenario.Parse("name: 알람\nstart: every 10s\nsteps:\n  - send: S5F1_AlarmReport\n"),
                Scenario.Parse("name: 받기만\nstart: connected\nsteps:\n  - receive: S10F3\n    within: 0\n"),
                Scenario.Parse("name: 답\nstart: received\nsteps:\n  - receive: S2F41\n  - send: S6F11_LotStarted\n"),
                Scenario.Parse("name: 직접\nsteps:\n  - send: S6F11_LotStarted\n"));
            Assert.Equal(new[] { "시작(연결되면): S6F11_LotStarted, S6F11_LotEnded", "알람(10s마다): S5F1_AlarmReport" }, pair.Engine.SelfSending());

            await pair.ConnectAsync();
            await TestSupport.EventuallyAsync(() => pair.HostReceived(6, 11).Count == 3, "연결되면 보내야 한다.");
            await pair.DisconnectAsync();
            await TestSupport.EventuallyAsync(() => pair.Engine.Held.Count == 2, "끊기면 스스로 보내는 것만 꺼져야 한다.");
            Assert.Empty(pair.Engine.SelfSending());

            // 끊긴 동안 사람이 다시 켜면 다음 연결에서 한 번 더 보낸다.
            pair.Engine.Release(pair.Engine.Held.ToArray());
            await pair.ConnectAsync();
            await TestSupport.EventuallyAsync(() => pair.HostReceived(6, 11).Count == 3, "다시 켠 뒤에는 보내야 한다.");
        }

        [Fact]
        public async Task A_timed_scenario_repeats_and_skips_while_it_still_runs()
        {
            await using var pair = new Pair("all",
                Scenario.Parse("name: 짧은 것\nstart: every 100ms\nsteps:\n  - send: S1F1_AreYouThere\n"),
                Scenario.Parse("name: 긴 것\nstart: every 100ms\nsteps:\n  - delay: 60s\n"));
            await pair.ConnectAsync();
            await TestSupport.EventuallyAsync(() => pair.HostReceived(1, 1).Count >= 3 && pair.Skipped.Count >= 2, "간격마다 돌고, 도는 중이면 건너뛰어야 한다.");
            Assert.All(pair.Skipped, text => Assert.Equal("긴 것: 100ms마다", text));

            // 목록에서 빼면 더 시작하지 않는다. 도는 것은 그대로다.
            pair.Engine.Use(new Scenario[0]);
            Assert.Equal("긴 것", Assert.Single(pair.Engine.Running, r => r.Scenario.Name == "긴 것").Scenario.Name);
            pair.Engine.StopAll();
            await TestSupport.EventuallyAsync(() => pair.Engine.Running.Count == 0, "모두 멈춰야 한다.");

            // 모두 멈춘 뒤에는 목록을 바꿔도 다시 연결될 때까지 저절로 시작하지 않는다.
            pair.Engine.Use(new[] { Scenario.Parse("start: every 100ms\nsteps:\n  - delay: 60s\n") });
            await Task.Delay(400);
            Assert.Empty(pair.Engine.Running);
        }

        [Fact]
        public async Task A_run_can_be_stopped_while_it_waits_for_a_reply()
        {
            await using var pair = new Pair("all", Scenario.Parse("steps:\n  - send: S6F11_LotStarted\n"));
            pair.Host.ReplyPicker = _ => Task.FromResult<SecsMessage?>(null); // 답하지 않는 상대
            await pair.ConnectAsync();
            var run = pair.Engine.Start(pair.Engine.Scenarios[0])!;
            await TestSupport.EventuallyAsync(() => pair.HostReceived(6, 11).Count == 1, "요청을 보내야 한다.");
            var started = DateTime.UtcNow;
            run.Stop();
            await Within(run.Completion);
            Assert.Equal(ScenarioRunState.Stopped, run.State);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3), "답을 기다리지 않고 멈춰야 한다.");
        }

        [Fact]
        public void A_request_right_after_the_start_gets_the_first_steps_answer()
        {
            // 시작했지만 첫 단계에 들어가기 전(다른 스레드가 아직 돌리지 않은 때)이다.
            using var gone = new HostSide(FreePort());
            var link = new SecsLink(new SecsLinkSettings { Name = "EQ01", Port = FreePort() }, Example());
            var sequence = new StepSequence(Scenario.Parse("steps:\n  - receive: S2F41\n    answer: S2F42_HostCommandAck\n    set: { HCACK: 3 }\n").Steps, _ => link, _ => { });
            Assert.Equal(Ack(3), sequence.AnswerFor(link, new SecsMessage(2, 41, true, Start()))!.Root);
        }

        [Fact]
        public async Task Recovery_answer_without_wire_observation_is_not_completed()
        {
            await using var link = new SecsLink(new SecsLinkSettings { Name = "EQ01", Port = FreePort() }, Example());
            link.Received.Add(SecsLog.Read("RECV S2F41 W SB=101 CONN=old <L <A 'START'> <L>>").Single());
            var sequence = new StepSequence(Scenario.Parse("steps:\n  - receive: S2F41\n    answer: S2F42_HostCommandAck\n    within: 100ms\n").Steps, _ => link, _ => { });
            Assert.False(await sequence.RunAsync(CancellationToken.None));
        }

        [Fact]
        public async Task Recovery_same_reply_identity_with_wrong_body_is_not_completed()
        {
            var port = FreePort();
            await using var link = new SecsLink(new SecsLinkSettings { Name = "EQ01", Port = port, AutoReply = "all" }, Example());
            link.Start();
            using var host = new HostSide(port);
            await TestSupport.EventuallyAsync(() => link.IsConnected && host.Session.IsConnected, "Loopback connect");
            var reply = await Within(host.Session.SendAsync(2, 41, true, Start()));
            Assert.NotNull(reply);
            var code = reply!.Root!.Items[0].GetValue<byte>();
            var wanted = code == 0 ? 2 : 0;
            var sequence = new StepSequence(Scenario.Parse("steps:\n  - receive: S2F41\n    answer: S2F42_HostCommandAck\n    set: { HCACK: " + wanted + " }\n    within: 100ms\n").Steps, _ => link, _ => { });
            Assert.False(await sequence.RunAsync(CancellationToken.None));
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData(0, false)]
        [InlineData(1, true)]
        public async Task Recovery_transport_only_and_explicit_ack_expectations_differ(int? expected, bool pass)
        {
            var yaml = "steps:\n  - send: S6F11_LotEnded\n    reply: S6F12\n" + (expected.HasValue ? "    ackCode: " + expected.Value + "\n" : "");
            await using var pair = new Pair("off", Scenario.Parse(yaml));
            pair.Host.ReplyPicker = request => Task.FromResult<SecsMessage?>(request.CreateReply(Item.B(1)));
            await pair.ConnectAsync();
            var run = pair.Engine.Start(pair.Engine.Scenarios[0])!;
            await Within(run.Completion);
            Assert.Equal(pass ? ScenarioRunState.Done : ScenarioRunState.Failed, run.State);
            if (expected == 1) Assert.Contains("처리가 끝났는지는 확인하지 않음", pair.Steps.Single());
        }

        // ── 콘솔 ────────────────────────────────────────────────

        [Theory]
        [InlineData("LOT 진행", HeadlessExitCode.Ok, "[EQ01] 시나리오 LOT 진행 끝(")]
        [InlineData("lot", HeadlessExitCode.Ok, "[EQ01]   2-1. 보냄: S6F11 W S6F11_LotEnded → 답 S6F12")]
        [InlineData("틀림", HeadlessExitCode.ExpectationFailed, "[EQ01] 실패: 시나리오 틀림: 1번째 단계(send S6F11_LotEnded): 답 S6F12이 reply(S5F2)와 다름.")]
        [InlineData("없는 것", HeadlessExitCode.Settings, "시나리오 '없는 것'가 없다. 있는 시나리오: ")]
        [InlineData("lot", HeadlessExitCode.Link, "missing.smd", true)]
        [InlineData("틀림", HeadlessExitCode.ExpectationFailed, "missing.smd", true)]
        public async Task The_console_runs_one_scenario_and_ends(string name, int expected, string text, bool brokenLink = false)
        {
            var folder = NewFolder();
            try
            {
                var port = FreePort();
                File.Copy(TestSupport.Sample("secs", "example.smd"), Path.Combine(folder, "example.smd"));
                Directory.CreateDirectory(Path.Combine(folder, "scenarios"));
                File.WriteAllText(Path.Combine(folder, "scenarios", "lot.scenario.yaml"),
                    "name: LOT 진행\nsteps:\n  - send: S6F11_LotStarted\n  - repeat: 2\n    steps:\n      - send: S6F11_LotEnded\n        reply: S6F12\n");
                File.WriteAllText(Path.Combine(folder, "scenarios", "틀림.scenario.yaml"), "steps:\n  - send: S6F11_LotEnded\n    reply: S5F2\n");
                // --run은 저절로 시작하는 것을 돌리지 않는다.
                File.WriteAllText(Path.Combine(folder, "scenarios", "auto.scenario.yaml"), "name: 자동\nstart: connected\nsteps:\n  - send: S5F1_AlarmReport\n");
                var yaml = Path.Combine(folder, "simulator.yaml");
                var otherLink = brokenLink ? "  - { name: OTHER, smdFile: missing.smd }\n" : string.Empty;
                File.WriteAllText(yaml, "secs:\n  - name: EQ01\n    port: " + port + "\n    smdFile: example.smd\n    scenarioFolder: scenarios\n" + otherLink + "logs:\n  enabled: false\n");

                using var host = new HostSide(port);
                var output = new StringWriter();
                var code = await Within(HeadlessRunner.RunAsync(HeadlessOptions.Parse(new[] { yaml, "--run", name, "--seconds", "15" }), TextWriter.Synchronized(output), CancellationToken.None));
                Assert.True(code == expected, output.ToString());
                Assert.Contains(text, output.ToString());
                Assert.DoesNotContain("시나리오 자동 시작", output.ToString());
                if (expected != HeadlessExitCode.Settings) Assert.Contains("시나리오 3개(저절로 시작 1개)", output.ToString());
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public async Task A_run_that_nobody_connects_to_fails_when_the_time_is_up()
        {
            var folder = NewFolder();
            try
            {
                var yaml = WriteSettings(folder, "  - delay: 1ms\n");
                var output = new StringWriter();
                var code = await Within(HeadlessRunner.RunAsync(HeadlessOptions.Parse(new[] { yaml, "--run", "s", "--seconds", "0.5" }), TextWriter.Synchronized(output), CancellationToken.None));
                Assert.Equal(HeadlessExitCode.ExpectationFailed, code);
                Assert.Contains("실패: 0.5초 안에 끝나지 않았다.", output.ToString());
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public async Task The_check_and_the_start_refuse_a_wrong_scenario()
        {
            var folder = NewFolder();
            try
            {
                var yaml = WriteSettings(folder, "  - send: NOPE\n");
                var output = new StringWriter();
                Assert.Equal(HeadlessExitCode.Settings, await HeadlessRunner.RunAsync(HeadlessOptions.Parse(new[] { yaml, "--check" }), output, CancellationToken.None));
                Assert.Contains("시나리오 s.scenario.yaml: 1번째 단계(send NOPE): SMD에 메시지 'NOPE' 없음.", output.ToString());

                await using var host = SimulatorHost.Start(SimulatorSettings.Load(yaml), _ => { });
                var runtime = Assert.Single(host.Secs);
                Assert.Null(runtime.Link);
                Assert.Contains("SMD에 메시지 'NOPE' 없음.", runtime.Error);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void The_run_option_stands_alone()
        {
            Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "a.yaml", "--run", "x", "--check" }));
            Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "a.yaml", "--run", "x", "--expect", "b.yaml" }));
            Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "a.yaml", "--run" }));
        }

        [Fact]
        public void The_sample_scenarios_fit_the_sample_smd()
        {
            var scenarios = new List<Scenario>();
            Assert.Empty(ScenarioSet.Load(TestSupport.Sample("secs", "scenarios"), Example(), scenarios));
            Assert.Equal(new[] { "LOT 진행", "LOT 확인", "연결 확인" }, scenarios.Select(s => s.DisplayName).OrderBy(n => n, StringComparer.Ordinal));
        }

        [Fact]
        public void An_expectation_file_takes_the_same_words()
        {
            var file = ExpectationFile.Parse("secs:\n  - wait: connected\n  - repeat: 2\n    steps:\n      - receive: S2F41\n        answer: S2F42_HostCommandAck\n        set: { HCACK: 1 }\n");
            Assert.Equal("receive S2F41", file.Secs[1].Steps![0].DisplayName);
        }

        // ── 도우미 ──────────────────────────────────────────────

        private static SmdFile Example() => SmdFile.Load(TestSupport.Sample("secs", "example.smd"));

        private static Item Start() => Item.L(Item.A("START"), Item.L(Item.L(Item.A("LOTID"), Item.A("LOT001")), Item.L(Item.A("RECIPE"), Item.A("RCP-A"))));

        private static Item Start(string recipe, string lot) =>
            Item.L(Item.A("START"), Item.L(Item.L(Item.A("LOTID"), Item.A(lot)), Item.L(Item.A("RECIPE"), Item.A(recipe))));

        private static Item Ack(byte code) => Item.L(Item.B(code), Item.L());

        private static string LotOf(LogEntry entry) => entry.Body!.Item!.Items[2].Items[0].Items[1].Items[0].GetString();

        private static string WriteSettings(string folder, string steps)
        {
            File.Copy(TestSupport.Sample("secs", "example.smd"), Path.Combine(folder, "example.smd"));
            File.WriteAllText(Path.Combine(folder, "s.scenario.yaml"), "steps:\n" + steps);
            var yaml = Path.Combine(folder, "simulator.yaml");
            File.WriteAllText(yaml, "secs:\n  - name: EQ01\n    port: " + FreePort() + "\n    smdFile: example.smd\n    scenarioFolder: .\nlogs:\n  enabled: false\n");
            return yaml;
        }

        private static async Task Within(Task task)
        {
            if (await Task.WhenAny(task, Task.Delay(Limit)) != task) throw new TimeoutException("제한 시간 안에 끝나지 않았다.");
            await task;
        }

        private static async Task<T> Within<T>(Task<T> task)
        {
            await Within((Task)task);
            return await task;
        }

        private static string NewFolder()
        {
            var folder = Path.Combine(Path.GetTempPath(), "nexa-scenario-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        /// <summary>example.smd로 답하는 호스트.</summary>
        [Fact]
        public async Task Changing_the_list_does_not_restart_the_countdown_of_the_others()
        {
            var alive = Scenario.Parse("name: 확인\nstart: every 400ms\nsteps:\n  - send: S1F1_AreYouThere\n");
            await using var pair = new Pair("all", alive);
            var starts = 0;
            pair.Engine.Started += _ => Interlocked.Increment(ref starts);
            await pair.ConnectAsync();

            // 화면에서 다른 시나리오를 고치는 동안에는 목록을 거듭 바꾼다.
            for (var i = 0; i < 20; i++)
            {
                await Task.Delay(100);
                pair.Engine.Use(new[] { alive, Scenario.Parse("name: 고치는 중 " + i + "\nsteps:\n  - delay: 1s\n") });
            }

            Assert.InRange(Volatile.Read(ref starts), 2, 6);

            // 간격을 고치면 새 간격으로 다시 잰다.
            alive.Start = "every 1h";
            pair.Engine.Use(new[] { alive });
            var before = Volatile.Read(ref starts);
            await Task.Delay(900);
            Assert.Equal(before, Volatile.Read(ref starts));
        }

        [Fact]
        public async Task A_run_keeps_the_steps_it_started_with()
        {
            var scenario = Scenario.Parse("name: 고침\nsteps:\n  - delay: 300ms\n  - send: S6F11_LotStarted\n");
            await using var pair = new Pair("all", scenario);
            await pair.ConnectAsync();
            Assert.NotNull(pair.Engine.Start(scenario));
            scenario.Steps[1].Send = "없는 메시지";
            scenario.Steps.RemoveAt(0);
            var run = await pair.EndedAsync();
            Assert.Equal(ScenarioRunState.Done, run.State);
            Assert.Single(pair.HostReceived(6, 11));
        }

        /// <summary>보내면 답과 다음 요청이 붙어서 오는 연결. 답을 돌려주기 전에 그 요청의 답을 고른다.</summary>
        private sealed class ReplyThenRequestLink : IStepLink, IStepWireEvidence
        {
            private readonly byte _ack;
            private uint _bytes = 100;

            public ReplyThenRequestLink(byte ack) => _ack = ack;

            public Func<SecsMessage, SecsMessage?> Pick { get; set; } = _ => null;

            public List<SecsMessage?> Answers { get; } = new List<SecsMessage?>();

            public string Name => "EQ01";

            public bool IsConnected => true;

            public bool IsReady => true;

            public string StateText => string.Empty;

            public EquipmentRole Role => EquipmentRole.Equipment;

            public SmdFile Smd { get; } = Example();

            public ReceivedMessages Received { get; } = new ReceivedMessages();

            public Task<SecsMessage?> SendAsync(byte stream, byte function, bool wait, Item? body, string? name = null)
            {
                Received.Add(SecsLog.Read("RECV S6F12 SB=1 <B 0x0" + _ack + ">").Single());
                var asked = Received.Add(SecsLog.Read("RECV S1F13 W SB=" + ++_bytes + " <L>").Single());
                var request = new SecsMessage(1, 13, true, asked.Entry.SystemBytes!.Value, asked.Entry.Body!.Item);
                Answers.Add(Pick(request));
                return Task.FromResult<SecsMessage?>(new SecsMessage(6, 12, false, 1, Item.B(_ack)));
            }

            public bool HasSentReply(LogEntry request, byte function, Item? expectedBody) => Answers.LastOrDefault()?.Root?.Equals(expectedBody) == true;
        }

        private sealed class HostSide : IDisposable
        {
            public HostSide(int port)
            {
                var smd = Example();
                Session = new SecsSession(new SecsSessionSettings { Role = EquipmentRole.Host, Mode = ConnectionMode.Active, Port = port, T3 = 10, T5 = 1 })
                {
                    ReplyPicker = request => Task.FromResult(ReplyFinder.Find(smd, request, EquipmentRole.Host, AutoReplyMode.All)),
                };
                Session.Message += entry =>
                {
                    if (entry.Direction == LogDirection.Received) Received.Enqueue(entry);
                };
                Session.Start();
            }

            public SecsSession Session { get; }

            public ConcurrentQueue<LogEntry> Received { get; } = new ConcurrentQueue<LogEntry>();

            public void Dispose() => Within(Session.DisposeAsync().AsTask()).GetAwaiter().GetResult();
        }

        /// <summary>시나리오를 돌리는 장비 연결과, 거기 붙는 호스트.</summary>
        private sealed class Pair : IAsyncDisposable
        {
            private readonly int _port = FreePort();
            private readonly SecsLink _link;
            private readonly BlockingCollection<ScenarioRun> _ended = new BlockingCollection<ScenarioRun>();
            private HostSide? _host;
            private Func<SecsMessage, Task<SecsMessage?>>? _picker;

            public Pair(string autoReply, params Scenario[] scenarios) : this(Example(), autoReply, scenarios) { }

            public Pair(SmdFile file, string autoReply, params Scenario[] scenarios)
            {
                _link = new SecsLink(new SecsLinkSettings { Name = "EQ01", Port = _port, AutoReply = autoReply }, file);
                Engine.Use(scenarios);
                Engine.Ended += run => _ended.Add(run);
                Engine.Skipped += (scenario, reason) => Skipped.Enqueue(scenario.DisplayName + ": " + reason);
                Engine.Stepped += (run, step) =>
                {
                    if (step.State != StepState.Running) Steps.Enqueue(step.Number + ". " + step.Text);
                };
                _link.Start();
            }

            public ScenarioEngine Engine => _link.Scenarios;

            public ConcurrentQueue<string> Steps { get; } = new ConcurrentQueue<string>();

            public ConcurrentQueue<string> Skipped { get; } = new ConcurrentQueue<string>();

            public HostProxy Host => new HostProxy(this);

            public async Task ConnectAsync()
            {
                _host = new HostSide(_port);
                if (_picker != null) _host.Session.ReplyPicker = _picker;
                await TestSupport.EventuallyAsync(() => _link.IsConnected && _host.Session.IsConnected, "붙어야 한다.");
            }

            public async Task DisconnectAsync()
            {
                _host!.Dispose();
                _host = null;
                await TestSupport.EventuallyAsync(() => !_link.IsConnected, "끊겨야 한다.");
            }

            public IReadOnlyList<LogEntry> HostReceived(byte stream, byte function) => _host!.Received.Where(e => e.Stream == stream && e.Function == function).ToList();

            public Task<ScenarioRun> EndedAsync() => Task.Run(() => _ended.TryTake(out var run, Limit) ? run : throw new TimeoutException("시나리오가 끝나지 않았다."));

            public async ValueTask DisposeAsync()
            {
                _host?.Dispose();
                await Within(_link.DisposeAsync().AsTask());
            }

            public sealed class HostProxy
            {
                private readonly Pair _pair;

                public HostProxy(Pair pair) => _pair = pair;

                /// <summary>붙기 전에 정하면 붙을 때 쓴다.</summary>
                public Func<SecsMessage, Task<SecsMessage?>> ReplyPicker
                {
                    set => _pair._picker = value;
                }

                public Task<SecsMessage?> SendAsync(byte stream, byte function, bool wait, Item? body) => _pair._host!.Session.SendAsync(stream, function, wait, body);
            }
        }
    }
}
