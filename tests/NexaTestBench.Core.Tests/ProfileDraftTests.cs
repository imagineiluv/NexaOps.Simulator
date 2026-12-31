using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    /// <summary>고치는 중인 프로필.</summary>
    public sealed class ProfileDraftTests
    {
        [Theory]
        [InlineData("indexer")]
        [InlineData("sample-conveyor")]
        [InlineData("sample-minimal")]
        public void Opening_and_writing_changes_nothing(string name)
        {
            ProfileDraft draft = Open(name);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Included(name)), JsonNode.Parse(draft.Written)));
            Assert.False(draft.IsChanged);
            Assert.Empty(draft.Check());
            Assert.Equal(draft.Written, ProfileDraft.Read(draft.Written)!.Written);
        }

        [Theory]
        [InlineData("indexer")]
        [InlineData("sample-conveyor")]
        [InlineData("sample-minimal")]
        public void Renaming_everything_leaves_no_problem(string name)
        {
            ProfileDraft draft = Open(name);
            foreach (DraftList list in ((DraftList[])Enum.GetValues(typeof(DraftList))))
                for (int index = 0; index < draft.ItemsOf(list).Count; index++)
                {
                    // SECS 메시지의 이름은 뜻이 정해져 있다.
                    if (list == DraftList.Messages && ProfileDraft.TextOf(draft.ItemsOf(list)[index].Node, "kind") == "secs") continue;
                    Assert.Null(draft.Rename(list, index, list == DraftList.Messages ? $"Q{index}" : $"다른이름{index}"));
                }

            Assert.Empty(draft.Check());
            while (draft.Undo()) { }
            Assert.False(draft.IsChanged);
        }

        [Fact]
        public void A_name_in_use_is_refused()
        {
            ProfileDraft draft = Open("sample-minimal");
            Assert.Contains("이미 쓰는", draft.Rename(DraftList.Signals, 0, "LoadReady"), StringComparison.Ordinal);
            Assert.Contains("비울 수 없습니다", draft.Rename(DraftList.Links, 0, " "), StringComparison.Ordinal);
            Assert.False(draft.IsChanged);
        }

        [Fact]
        public void Typing_in_one_field_is_undone_at_once()
        {
            ProfileDraft draft = Open("sample-minimal");
            foreach (string text in (string[])new[] { "새", "새 이", "새 이름" }) draft.Change(() => ProfileDraft.Set(draft.Root, "name", text), "name");
            draft.Change(() => ProfileDraft.Set(draft.Root, "equipment", string.Empty), "equipment");
            Assert.False(draft.Root.ContainsKey("equipment"));
            Assert.True(draft.Undo());
            Assert.Equal("새 이름", ProfileDraft.TextOf(draft.Root, "name"));
            Assert.True(draft.Undo());
            Assert.False(draft.IsChanged);
            Assert.False(draft.Undo());
            Assert.True(draft.Redo());
            Assert.Equal("새 이름", ProfileDraft.TextOf(draft.Root, "name"));
        }

        [Fact]
        public void Step_numbers_follow_when_steps_move()
        {
            ProfileDraft draft = Open("sample-minimal");
            draft.Change(() => draft.StepsOf(1)[3]["since"] = 1);
            draft.InsertStep(1, 0, draft.NewStep(1, -1));
            Assert.Equal((2, "[\"T1\",1,2]"), Numbers(4));

            Assert.Equal(1, draft.MoveStep(1, 2, -1));
            Assert.Equal((1, "[\"T1\",2,1]"), Numbers(4));
            Assert.Equal(0, draft.MoveStep(1, 0, -1));

            string? told = draft.RemoveStep(1, 1);
            Assert.Contains("4단계의 제한 시간", told, StringComparison.Ordinal);
            Assert.Contains("T1", told, StringComparison.Ordinal);
            Assert.False(draft.StepsOf(1)[3].ContainsKey("since"));

            (int, string) Numbers(int step) => (draft.StepsOf(1)[step]["since"]!.GetValue<int>(), draft.ItemsOf(DraftList.Scenarios)[1].Node!["timers"]![0]!.ToJsonString());
        }

        [Fact]
        public void Items_are_added_copied_moved_and_removed()
        {
            ProfileDraft draft = Open("sample-minimal");
            foreach (DraftList list in ((DraftList[])Enum.GetValues(typeof(DraftList))))
            {
                int count = draft.ItemsOf(list).Count, added = draft.Add(list);
                Assert.Equal(count, added);
                string id = draft.ItemsOf(list)[added].Id;
                Assert.Equal(added - 1, draft.Move(list, added, -1));
                Assert.Equal(id, draft.ItemsOf(list)[added - 1].Id);
                Assert.Equal(added, draft.Copy(list, added - 1));
                Assert.Equal(count + 2, draft.ItemsOf(list).Select(item => item.Id).Distinct().Count());
                draft.Remove(list, added);
                draft.Remove(list, added - 1);
                Assert.Equal(count, draft.ItemsOf(list).Count);
            }

            Assert.False(draft.IsChanged);
        }

        [Fact]
        public void A_new_scenario_says_what_is_still_missing()
        {
            ProfileDraft draft = Open("sample-minimal");
            int scenario = draft.Add(DraftList.Scenarios);
            Assert.Equal(new (int, int, string?)[] { (scenario, 0, "text"), (scenario, 0, "ask") }, draft.Check().Select(problem => (problem.Item, problem.Step, problem.Field)));
            draft.Change(() =>
            {
                ProfileDraft.Set(draft.StepsOf(scenario)[0], "text", "문을 엽니다.");
                ProfileDraft.Set(draft.StepsOf(scenario)[0], "ask", "문이 열렸음");
            });
            Assert.Empty(draft.Check());
        }

        [Fact]
        public void Problems_point_to_the_place_and_the_field()
        {
            Point(draft => draft.Root.Remove("name"), null, -1, -1, "name");
            Point(draft => draft.ItemsOf(DraftList.Links)[1].Node!["address"] = "어딘가", DraftList.Links, 1, -1, "address");
            Point(draft => draft.ItemsOf(DraftList.Links)[0].Node!["kind"] = "usb", DraftList.Links, 0, -1, "kind");
            Point(draft => draft.ItemsOf(DraftList.Modes)[0].Node!["caution"] = null, DraftList.Modes, 0, -1, "caution");
            Point(draft => draft.Root["signals"]!["LoadReady"] = "여기", DraftList.Signals, 1, -1, "address");
            Point(draft => ((JsonObject)draft.ItemsOf(DraftList.Messages)[0].Node!).Remove("fields"), DraftList.Messages, 0, -1, "fields");
            Point(draft => draft.StepsOf(1)[1].Remove("expect"), DraftList.Scenarios, 1, 1, "expect");
            Point(draft => draft.StepsOf(1)[1]["limit"] = 3, DraftList.Scenarios, 1, 1, "limit");
            Point(draft => draft.StepsOf(0)[1]["frame"]!["body"] = 3, DraftList.Scenarios, 0, 1, null);
            Point(draft => draft.StepsOf(1)[0]["sig"] = "Nothing", DraftList.Scenarios, 1, 0, "sig");
            Point(draft => draft.StepsOf(1)[1]["limit"] = "3", DraftList.Scenarios, 1, 1, "limit");
        }

        [Fact]
        public void Values_of_steps_follow_the_body_of_their_message()
        {
            ProfileDraft draft = Open("indexer");
            JsonNode ItemsOfReply() => draft.StepsOf(0)[3]["items"]!;
            string last = ItemsOfReply()[2]!.ToJsonString();

            // 순서를 바꾸고, 하나는 이름을 바꾸고, 하나를 더한다.
            draft.Change(() => draft.SetBody("S1F18", new JsonArray("MODULEID:A28", "ONLACK:U1", "NOTE:A3")));
            Assert.Equal(new[] { "MODULEID", "ONLACK", "NOTE" }, ((JsonArray)ItemsOfReply()).Select(item => item![0]!.ToString()));
            Assert.Equal(last, ItemsOfReply()[1]!.ToJsonString());
            Assert.Equal("[\"NOTE\",\"VAL\"]", ItemsOfReply()[2]!.ToJsonString());
            Assert.Empty(draft.Check());

            draft.Change(() => draft.SetBody("S1F18", new JsonArray("MODULEID:A28", "ANSWER:U1", "NOTE:A3")));
            Assert.Equal(last.Replace("ONLACK", "ANSWER", StringComparison.Ordinal), ItemsOfReply()[1]!.ToJsonString());
            draft.Change(() => ItemsOfReply()[1]![1] = "many");
            Assert.Equal("items/ANSWER", Assert.Single(draft.Check()).Field);
        }

        [Fact]
        public void A_message_that_answers_by_itself_is_checked_and_follows_its_body()
        {
            ProfileDraft draft = Open("indexer");
            JsonNode Of(string id) => draft.ItemsOf(DraftList.Messages).Single(item => item.Id == id).Node!;
            draft.Change(() => draft.SetAnswer("S6F14", on: true));
            // 값은 이 답을 보내는 단계에서 가져온다.
            Assert.Equal("0 (수락)", Of("S6F14")["answer"]![0]![1]!.ToString());
            Assert.Empty(draft.Check());
            draft.Change(() => Of("S6F14")["answer"]![0]![1] = "300");
            Assert.Equal("answer/ACKC6", Assert.Single(draft.Check()).Field);
            draft.Change(() => Of("S6F14")["answer"]![0]![1] = "1");
            draft.Change(() => draft.SetBody("S6F14", new JsonArray("CODE:U1", "NOTE:A3")));
            Assert.Equal("[[\"CODE\",\"1\"],[\"NOTE\",\"VAL\"]]", Of("S6F14")["answer"]!.ToJsonString());
            Assert.Empty(draft.Check());
            draft.Change(() => draft.SetAnswer("S6F14", on: false));
            Assert.Null(Of("S6F14")["answer"]);

            Wrong("RGET", new JsonArray());
            Wrong("S6F13", new JsonArray());
            Wrong("S6F14", new JsonArray());
            Wrong("S6F14", new JsonArray(new JsonArray("CODE", "0", "1"), new JsonArray("NOTE", "A")));
            Assert.Equal(new[] { true, false, false, false, false }, ((string[])new[] { "S5F2", "S5F1", "S1F14", "S9F0", "RGET" }).Select(ProfileDraft.CanAnswer));

            void Wrong(string id, JsonArray answer)
            {
                draft.Change(() => Of(id)["answer"] = answer);
                DraftProblem problem = Assert.Single(draft.Check());
                Assert.Equal(("answer", id), (problem.Field, draft.ItemsOf(DraftList.Messages)[problem.Item].Id));
                draft.Change(() => ((JsonObject)Of(id)).Remove("answer"));
            }
        }

        [Fact]
        public void Steps_are_filled_again_when_the_kind_of_a_message_changes()
        {
            ProfileDraft draft = Open("indexer");
            int cancel = draft.ItemsOf(DraftList.Messages).ToList().FindIndex(item => item.Id == "RCAN");
            draft.Change(() => draft.SetKind("RCAN", "secs"));
            Assert.Contains(draft.Check(), problem => (problem.List, problem.Item, problem.Field) == (DraftList.Messages, cancel, "id"));

            // 답인지는 이름으로 정해진다.
            Assert.Null(draft.Rename(DraftList.Messages, cancel, "S2F42"));
            JsonObject[] uses = Enumerable.Range(0, 10).SelectMany(draft.StepsOf).Where(step => ProfileDraft.TextOf(step, "msg") == "S2F42").ToArray();
            Assert.Equal(2, uses.Length);
            Assert.All(uses, step => Assert.True(ProfileDraft.FlagOf(step, "reply") && step["frame"] is null && step["items"] is JsonArray));
            Assert.True(draft.Undo() && draft.Undo());
            Assert.False(draft.IsChanged);
        }

        [Fact]
        public void A_value_is_split_by_mode_and_joined()
        {
            ProfileDraft draft = Open("indexer");
            var item = new JsonObject { ["limit"] = "3초" };
            ProfileDraft.Split(item, "limit", new[] { "all", "vendor" });
            Assert.Equal(@"{""all"":""3\uCD08"",""vendor"":""3\uCD08""}", item["limit"]!.ToJsonString());
            Assert.Null(ProfileDraft.Join((JsonObject)item.DeepClone(), "limit", new[] { "all", "vendor" }));

            // 비웠다가 다시 적어도 시험 방식의 순서대로 적는다.
            draft.SetFor(item, "limit", "all", null);
            Assert.Equal("vendor", ProfileDraft.Join((JsonObject)item.DeepClone(), "limit", new[] { "all", "vendor" }));
            draft.SetFor(item, "limit", "all", "5");
            Assert.Equal(new[] { "all", "vendor" }, ((JsonObject)item["limit"]!).Select(each => each.Key));

            // 적은 것이 없던 항목은 빈 채로 나뉘고, 합치면 다시 없어진다.
            ProfileDraft.Split(item, "do", new[] { "all" });
            Assert.True(ProfileDraft.IsByMode(item, "do"));
            Assert.Null(ProfileDraft.Join(item, "do", new[] { "all" }));
            Assert.False(item.ContainsKey("do"));
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("{ \"scenarios\": [1] }")]
        [InlineData("{ \"signals\": {\"A\": 1} }")]
        [InlineData("{ \"scenarios\": [{\"steps\": {}}] }")]
        [InlineData("{")]
        public void What_cannot_be_edited_is_not_opened(string json) => Assert.Null(ProfileDraft.Read(json));

        [Fact]
        public void Saving_keeps_the_file_that_was_there()
        {
            string path = Path.Combine(TestBcl.TempFolder("nexatestbench-").FullName, "p.json");
            Assert.Null(ProfileFile.Save(path, "하나"));
            Assert.Null(ProfileFile.Save(path, "둘"));
            Assert.Equal(("둘", "하나"), (File.ReadAllText(path), File.ReadAllText(path + ".bak")));
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.NotNull(ProfileFile.Save(path, "셋"));
            Assert.Equal("둘", File.ReadAllText(path));
            Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(path)!).Length);
        }

        private static void Point(Action<ProfileDraft> spoil, DraftList? list, int item, int step, string? field)
        {
            ProfileDraft draft = Open("sample-minimal");
            draft.Change(() => spoil(draft));
            DraftProblem problem = draft.Check()[0];
            Assert.Equal((list, item, step, field), (problem.List, problem.Item, problem.Step, problem.Field));
        }

        private static ProfileDraft Open(string name) => ProfileDraft.Read(Included(name))!;

        private static string Included(string name) => File.ReadAllText(Path.Combine("profiles", name + ".json"));
    }
}
