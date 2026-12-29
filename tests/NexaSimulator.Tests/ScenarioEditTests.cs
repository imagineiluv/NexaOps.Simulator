using System;
using System.Collections.Generic;
using System.Linq;
using NexaGEM.Abstractions;
using NexaSimulator.Scenarios;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>화면에서 단계를 고치는 일과, 주고받은 메시지로 시나리오를 만드는 일.</summary>
    public class ScenarioEditTests
    {
        // ── 단계 고치기 ─────────────────────────────────────────

        [Fact]
        public void Steps_are_wrapped_in_a_condition_and_taken_out_again()
        {
            var steps = new List<SecsStep> { new SecsStep { Receive = "A" }, new SecsStep { Send = "B" }, new SecsStep { Send = "C" } };
            const string Condition = "{received:A/X} == 1";
            Assert.Null(ScenarioEdit.GroupIf(steps, new[] { steps[0], steps[2] }, Condition));
            var group = ScenarioEdit.GroupIf(steps, new[] { steps[1], steps[2] }, Condition)!;
            Assert.Equal(Condition, group.If);
            Assert.Null(group.Repeat);
            Assert.Equal(new[] { "1", "2", "2-1", "2-2" }, ScenarioEdit.Flatten(steps).Select(s => s.Number));
            // 되풀이 안팎으로 겹칠 수 있고, 묶음 안으로 옮겨 넣을 수 있다.
            var repeat = ScenarioEdit.Group(steps, new[] { group }, 2)!;
            Assert.Equal("2-1-1", ScenarioEdit.Flatten(steps).Single(s => ReferenceEquals(s.Step, group.Steps![0])).Number);
            Assert.True(ScenarioEdit.Ungroup(steps, repeat));
            Assert.True(ScenarioEdit.Ungroup(steps, group));
            Assert.Equal(new[] { "A", "B", "C" }, steps.Select(s => s.Receive ?? s.Send));
        }

        [Fact]
        public void A_new_step_goes_after_the_picked_one_or_into_the_picked_repeat()
        {
            var steps = List(Delay("1s"), Repeat(Delay("2s")), Delay("3s"));
            ScenarioEdit.Insert(steps, null, Delay("9s"));
            Assert.Equal("1s [2s] 3s 9s", Text(steps));
            ScenarioEdit.Insert(steps, steps[0], Delay("8s"));
            Assert.Equal("1s 8s [2s] 3s 9s", Text(steps));
            ScenarioEdit.Insert(steps, steps[2], Delay("7s"));
            Assert.Equal("1s 8s [2s 7s] 3s 9s", Text(steps));
            ScenarioEdit.Insert(steps, steps[2].Steps![0], Delay("6s"));
            Assert.Equal("1s 8s [2s 6s 7s] 3s 9s", Text(steps));

            Assert.Equal(new[] { "1", "2", "3", "3-1", "3-2", "3-3", "4", "5" }, ScenarioEdit.Flatten(steps).Select(r => r.Number));
            Assert.Equal(new[] { 0, 0, 0, 1, 1, 1, 0, 0 }, ScenarioEdit.Flatten(steps).Select(r => r.Depth));
        }

        [Fact]
        public void Moving_follows_the_lines_into_and_out_of_a_repeat()
        {
            var steps = List(Delay("1s"), Repeat(Delay("2s")), Delay("3s"));
            var moved = steps[0];
            var seen = new List<string>();
            while (ScenarioEdit.Move(steps, moved, down: true)) seen.Add(Text(steps));
            Assert.Equal(new[] { "[1s 2s] 3s", "[2s 1s] 3s", "[2s] 1s 3s", "[2s] 3s 1s" }, seen);

            seen.Clear();
            while (ScenarioEdit.Move(steps, moved, down: false)) seen.Add(Text(steps));
            Assert.Equal(new[] { "[2s] 1s 3s", "[2s 1s] 3s", "[1s 2s] 3s", "1s [2s] 3s" }, seen);
        }

        [Fact]
        public void A_repeat_does_not_move_deeper_than_the_limit()
        {
            var deep = Repeat(Delay("1s"));
            for (var i = 1; i < SecsStep.MaxDepth; i++) deep = Repeat(deep);
            var steps = List(deep, Repeat(Delay("2s")));
            // 들어갈 자리가 없으면 되풀이를 건너뛴다.
            Assert.True(ScenarioEdit.Move(steps, deep, down: true));
            Assert.Same(deep, steps[1]);
            Assert.Null(ScenarioEdit.Group(steps, new[] { deep }, 2));
            new Scenario { Steps = steps }.Validate();
        }

        [Fact]
        public void Steps_in_a_row_are_grouped_and_ungrouped()
        {
            var steps = List(Delay("1s"), Delay("2s"), Delay("3s"));
            Assert.Null(ScenarioEdit.Group(steps, new[] { steps[0], steps[2] }, 2)); // 이어져 있지 않다
            var group = ScenarioEdit.Group(steps, new[] { steps[2], steps[1] }, 5);
            Assert.NotNull(group);
            Assert.Equal(5, group!.Repeat);
            Assert.Equal("1s [2s 3s]", Text(steps));

            // 되풀이와 그 안의 단계를 같이 골랐으면 되풀이만 센다.
            Assert.NotNull(ScenarioEdit.Group(steps, new[] { group, group.Steps![0], steps[0] }, 2));
            Assert.Equal("[1s [2s 3s]]", Text(steps));

            Assert.True(ScenarioEdit.Ungroup(steps, steps[0]));
            Assert.Equal("1s [2s 3s]", Text(steps));
            Assert.False(ScenarioEdit.Ungroup(steps, steps[0]));
        }

        [Fact]
        public void Copies_are_separate_and_a_repeat_is_removed_with_its_steps()
        {
            var steps = List(Repeat(Delay("1s")), Delay("2s"));
            var copy = ScenarioEdit.Duplicate(steps, steps[0])!;
            copy.Steps![0].Delay = "9s";
            Assert.Equal("[1s] [9s] 2s", Text(steps));
            ScenarioEdit.Remove(steps, new[] { steps[0], steps[0].Steps![0], steps[2] });
            Assert.Equal("[9s]", Text(steps));
        }

        // ── 주고받은 메시지로 만들기 ────────────────────────────

        [Fact]
        public void Messages_become_steps_with_their_replies_values_and_gaps()
        {
            var smd = SmdFile.Load(TestSupport.Sample("secs", "example.smd"));
            var all = new[]
            {
                Entry(smd, "S2F41_Start", LogDirection.Received, "10:00:00.000", 1),
                Entry(smd, "S2F42_HostCommandAck", LogDirection.Sent, "10:00:00.010", 1, ("HCACK", "0x04")),
                Entry(smd, "S6F11_LotStarted", LogDirection.Sent, "10:00:00.532", 2, ("LOTID", "LOT777")),
                Entry(smd, "S6F12_EventReportAck", LogDirection.Received, "10:00:00.560", 2),
                Entry(smd, "S6F11_LotEnded", LogDirection.Sent, "10:00:00.570", 3),
            };
            var steps = ScenarioFromMessages.Build(all, all, EquipmentRole.Equipment, smd, _ => throw new InvalidOperationException("정의가 모두 있다"));

            Assert.Equal(3, steps.Count);
            Assert.Equal("S2F41_Start", steps[0].Receive);
            Assert.Equal("S2F42_HostCommandAck", steps[0].Answer);
            Assert.Equal("0x04", steps[0].Set!["HCACK"]);
            Assert.Equal(TimeSpan.FromSeconds(30), steps[0].WithinValue);

            Assert.Equal("S6F11_LotStarted", steps[1].Send);
            Assert.Equal("S6F12", steps[1].Reply);
            Assert.Equal(new[] { "LOTID" }, steps[1].Set!.Keys);
            Assert.Equal("LOT777", steps[1].Set!["LOTID"]);
            Assert.Equal(TimeSpan.FromMilliseconds(500), steps[1].DelayValue);

            // 답을 받지 못한 요청과 짧은 사이는 적지 않는다.
            Assert.Null(steps[2].Reply);
            Assert.Null(steps[2].Set);
            Assert.Null(steps[2].Delay);

            var scenario = new Scenario { Steps = steps };
            scenario.Validate();
            Assert.Empty(scenario.Problems(smd));
        }

        [Fact]
        public void A_message_missing_from_the_smd_is_defined_first()
        {
            var known = SmdFile.Load(TestSupport.Sample("secs", "example.smd"));
            var smd = SmdFile.Create();
            var all = new[]
            {
                Entry(known, "S6F12_EventReportAck", LogDirection.Received, "10:00:00.000", 7),
                Entry(known, "S6F11_LotStarted", LogDirection.Sent, "10:00:01.000", 8),
                Entry(known, "S2F41_Start", LogDirection.Received, "10:00:02.000", 9),
            };
            var asked = new List<string>();
            SmdMessage? Define(LogEntry entry)
            {
                asked.Add(entry.SxFy);
                return smd.AddCopy(known.Messages.First(m => m.Stream == entry.Stream && m.Function == entry.Function), "NEW");
            }

            var steps = ScenarioFromMessages.Build(all, all, EquipmentRole.Equipment, smd, Define);
            Assert.Equal(new[] { "S6F11 W" }, asked); // 받는 것은 번호만으로 기다릴 수 있다
            Assert.Equal(new[] { "NEW", null }, steps.Select(s => s.Send));
            Assert.Equal("S2F41", steps[1].Receive);

            // 답만 골랐으면 만들 것이 없다.
            Assert.Empty(ScenarioFromMessages.Build(all.Take(1).ToList(), all, EquipmentRole.Equipment, smd, Define));
        }

        /// <summary>
        /// SMD에 같은 이름이 여럿이면 단계는 맨 앞 정의를 쓴다. 본문이 뒤의 정의에만 맞으면 그 이름을 적지 않고 새 정의를 넣어, 다른 본문이 나가지 않게 한다.
        /// </summary>
        [Fact]
        public void A_repeated_name_never_sends_another_definitions_body()
        {
            var smd = SmdFile.Create();
            smd.Add("Report", 6, 11, true, "H<-E").SetBody(Item.U4(1));
            smd.Add("Report", 6, 11, true, "H<-E").SetBody(Item.A("LOT"));
            smd.Add("Ask", 6, 11, true, "H->E").SetBody(Item.B(1)); // 방향만 다른 짝. 어느 쪽을 써도 같은 메시지가 나간다.
            smd.Add("Ask", 6, 11, true, "H<-E").SetBody(Item.B(1));
            var all = SecsLog.Read("SEND S6F11 W SB=1 <U4 7>\nSEND S6F11 W SB=2 <A 'LOT'>\nSEND S6F11 W SB=3 <A 'LOT'>\nSEND S6F11 W SB=4 <B 0x01>\nRECV S6F11 W SB=5 <B 0x01>");
            var defined = 0;
            var steps = ScenarioFromMessages.Build(all, all, EquipmentRole.Equipment, smd, entry =>
            {
                defined++;
                var made = smd.Add(smd.UniqueName("Report"), entry.Stream, entry.Function, entry.Wait, "H<-E");
                made.SetBody(entry.Body!.Item);
                return made;
            });

            Assert.Equal(new[] { "Report", "Report_2", "Report_2", "Ask", null }, steps.Select(s => s.Send));
            Assert.Equal("Ask", steps[4].Receive);
            Assert.Equal(1, defined); // 두 번째부터는 앞에서 넣은 정의를 쓴다.
            foreach (var (step, entry) in steps.Take(4).Zip(all, (s, e) => (s, e)))
            {
                var used = smd.Messages.First(m => string.Equals(m.Name, step.Send, StringComparison.OrdinalIgnoreCase)); // 실행할 때 쓰는 정의
                Assert.Equal(entry.Body!.Item, StepValues.Apply(used, step.Set, 1).Body!.ToItem());
            }
        }

        /// <summary>본문을 읽지 못한 메시지도 상대가 보낸 것이면 번호로 기다린다. 거래 번호가 없으면 유일한 응답을 이쪽 답으로만 쓴다.</summary>
        [Fact]
        public void A_received_message_waits_by_number_when_its_body_is_unreadable()
        {
            var all = SecsLog.Read(
                "RECV S2F41 W <L [2] <A 'STA\n" +
                "SEND S2F42 <L [2] <B 0x00> <L [0]>>\n" +
                "SEND S5F1 W <L [3] <B 0x81>\n" +
                "SEND S6F11 W <U4 1>\n" +
                "RECV S6F12 <B 0x00>");
            var smd = SmdFile.Load(TestSupport.Sample("secs", "example.smd"));
            var steps = ScenarioFromMessages.Build(all, all, EquipmentRole.Equipment, smd,
                entry => smd.AddCopy(SmdFromLog.Build(new[] { entry }, EquipmentRole.Equipment).File.Messages[0], "NEW"));
            Assert.Equal(new[] { "S2F41", null }, steps.Select(s => s.Receive));
            Assert.Equal("S2F42_HostCommandAck", steps[0].Answer);
            Assert.Equal("NEW", steps[1].Send);
            Assert.Null(steps[1].Reply);
        }

        /// <summary>한 메시지에 같은 이름이 둘이면 자리로 적는다. 적은 이름은 그 항목 하나만 바꾼다.</summary>
        [Fact]
        public void Every_value_has_a_key_that_changes_only_that_value()
        {
            var smd = SmdFile.Load(TestSupport.Sample("secs", "example.smd"));
            var start = smd.Messages.First(m => m.Name == "S2F41_Start");
            var items = StepValues.Leaves(start).ToList();
            var keys = items.Select(i => StepValues.KeyOf(start, i)).ToList();
            Assert.Equal("RCMD", keys[0]);
            Assert.Equal(items.Count, keys.Distinct().Count());
            for (var i = 0; i < keys.Count; i++)
            {
                var changed = StepValues.Leaves(StepValues.Apply(start, new Dictionary<string, string> { [keys[i]] = "ZZ" }, 1)).Select(x => x.Value).ToList();
                Assert.Equal(items.Select((x, at) => at == i ? "ZZ" : x.Value), changed);
            }
        }

        private static LogEntry Entry(SmdFile smd, string name, LogDirection direction, string time, uint systemBytes, params (string Key, string Value)[] values)
        {
            var definition = smd.Messages.First(m => m.Name == name);
            var body = StepValues.Apply(definition, values.ToDictionary(v => v.Key, v => v.Value), 1).Body?.ToItem();
            return new LogEntry(time, direction, definition.Stream, definition.Function, definition.Wait, systemBytes, body is null ? null : new NamedItem(body, ""));
        }

        private static List<SecsStep> List(params SecsStep[] steps) => steps.ToList();

        private static SecsStep Delay(string time) => new SecsStep { Delay = time };

        private static SecsStep Repeat(params SecsStep[] steps) => new SecsStep { Repeat = 2, Steps = steps.ToList() };

        private static string Text(IEnumerable<SecsStep> steps) => string.Join(" ", steps.Select(s => s.Steps is null ? s.Delay : "[" + Text(s.Steps) + "]"));
    }
}
