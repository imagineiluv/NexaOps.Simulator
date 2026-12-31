using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class ProfileFileTests
    {
        private static readonly string Minimal = File.ReadAllText(Path.Combine("profiles", "sample-minimal.json")).ReplaceLineEndings("\n");


        [Fact]
        public void Explicit_secs_identity_is_independent_of_transport_and_legacy_defaults_remain()
        {
            string json=File.ReadAllText(Path.Combine("profiles","client-plc-tc-demo.json"));
            var draft=ProfileDraft.Read(json)!;
            var hsms=draft.Root["links"]!.AsArray().Single(x=>(string?)x!["kind"]=="hsms")!;
            hsms["options"]!.AsArray().Add(new System.Text.Json.Nodes.JsonArray("SECS role","equipment"));
            var read=ProfileFile.Read(draft.Written);
            Assert.Empty(read.Problems);
            var setup=LinkSetup.For(read.Profile!,read.Profile!.Modes.Single()).Single(x=>x.Link.Kind=="hsms");
            Assert.Equal(LinkRole.Dial,setup.Role);
            Assert.Equal("equipment",setup.ValueOf("SECS role"));
            hsms["options"]!.AsArray().Last()![1]="invalid";
            Assert.Null(ProfileFile.Read(draft.Written).Profile);
        }

        [Theory]
        [InlineData("indexer")]
        [InlineData("sample-conveyor")]
        [InlineData("sample-minimal")]
        [InlineData("client-plc-tc-demo")]
        [InlineData("client-plc-tc-extended-demo")]
        public void Included_profiles_have_no_problems(string name)
        {
            ProfileReadResult result = ProfileFile.Read(File.ReadAllText(Path.Combine("profiles", name + ".json")));

            Assert.Empty(result.Problems);
            Assert.NotNull(result.Profile);
        }

        [Theory]
        [InlineData("")]
        [InlineData("{ \"id\": ")]
        [InlineData("프로필")]
        public void Broken_json_is_reported_instead_of_thrown(string json)
        {
            ProfileReadResult result = ProfileFile.Read(json);

            Assert.Null(result.Profile);
            Assert.StartsWith("파일: ", Assert.Single(result.Problems));
        }

        [Theory]
        [InlineData("null")]
        [InlineData("[]")]
        [InlineData("\"id\"")]
        public void A_file_that_is_not_an_object_is_reported(string json)
        {
            ProfileReadResult result = ProfileFile.Read(json);

            Assert.Null(result.Profile);
            Assert.Contains("JSON 객체가 아닙니다.", Assert.Single(result.Problems));
        }

        [Fact]
        public void A_file_that_cannot_be_read_is_reported()
        {
            string path = Path.Combine(TestBcl.TempFolder("nexatestbench-").FullName, "profile.json");
            Assert.StartsWith("파일: 읽을 수 없습니다.", Assert.Single(ProfileFile.Open(path).Problems));

            // 0xB0은 UTF-8의 첫 글자가 될 수 없다. 한글 Windows의 옛 방식으로 저장하면 이런 값이 들어간다.
            File.WriteAllBytes(path, new byte[] { (byte)'"', 0xB0, 0xA1, (byte)'"' });
            Assert.Contains("UTF-8이 아닙니다", Assert.Single(ProfileFile.Open(path).Problems));
        }

        [Theory]
        [InlineData("없는것", "key에 적은 이름이 메시지 내용에 없습니다(없는것).")]
        [InlineData("speed", "key에 적은 이름은 이 메시지를 쓰는 모든 단계의 내용에 있어야 합니다(speed).")]
        [InlineData("moveId", null)]
        public void A_key_must_be_in_every_step_that_uses_the_message(string key, string? problem)
        {
            string text = File.ReadAllText(Path.Combine("profiles", "sample-conveyor.json"))
                .Replace("\"title\":\"지시 확인\"", $"\"title\":\"지시 확인\",\"key\":[\"{key}\"]", StringComparison.Ordinal)
                .Replace("\"title\":\"반송 지시\"", $"\"title\":\"반송 지시\",\"key\":[\"{(key == "speed" ? key : "moveId")}\"]", StringComparison.Ordinal);
            if (key == "speed")
                text = text.Replace("\"title\":\"지시 확인\",\"key\":[\"speed\"]", "\"title\":\"지시 확인\"", StringComparison.Ordinal)
                    .Replace("{\"moveId\":\"MV-02\",", "{\"moveId\":\"MV-02\",\"speed\":3,", StringComparison.Ordinal);
            IReadOnlyList<string> problems = ProfileFile.Read(text).Problems;
            if (problem is null) Assert.Empty(problems);
            else Assert.EndsWith(problem, Assert.Single(problems), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("\"topic\":\"move/done\"", "\"topic\":\"move/ack\"", "구별할 수 없습니다(MOVE_ACK)", "구별할 수 없습니다(MOVE_DONE)")]
        [InlineData("\"topic\":\"move/done\"", "\"topic\":\"move/ack\",\"key\":[\"at\"]", "구별할 수 없습니다(MOVE_ACK)")]
        [InlineData("\"MOVE_ACK\":1,", "\"MOVE\":1,", "시나리오에 없습니다(MOVE)")]
        [InlineData("\"MOVE_ACK\":1,", "\"MOVED\":1,", "받은 횟수를 적으세요(MOVED)")]
        [InlineData("\"MOVE_ACK\":1,", "\"MOVE_ACK\":0,")]
        public void Json_can_be_counted_only_when_it_is_known_which_message_it_is(string from, string to, params string[] problems)
        {
            string text = File.ReadAllText(Path.Combine("profiles", "sample-conveyor.json"));
            Assert.Contains(from, text, StringComparison.Ordinal);
            IReadOnlyList<string> found = ProfileFile.Read(text.Replace(from, to, StringComparison.Ordinal)).Problems;
            Assert.Equal(problems.Length, found.Count);
            foreach ((string problem, string actual) in problems.Zip(found)) Assert.Contains(problem, actual, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("\"MOVE_ACK\":0", "")]
        [InlineData("\"MOVE_ACK\":1", "", "시나리오에 없습니다(MOVE_ACK)")]
        [InlineData("\"MOVE\":0", "", "어느 시나리오에도 없어 어떻게 오는지 알 수 없습니다(MOVE)")]
        [InlineData("\"MOVE_ACK\":0", ",\"key\":[\"accepted\"]")]
        [InlineData("\"MOVE_ACK\":0", ",\"key\":[\"moveId\"]", "바뀌는 값(moveId)으로 구별할 수 없습니다(MOVE_ACK)")]
        public void Json_that_must_never_come_is_known_from_another_scenario(string count, string key, params string[] problems)
        {
            string text = NeverComes(count).Replace("\"title\":\"지시 확인\"", $"\"title\":\"지시 확인\"{key}", StringComparison.Ordinal)
                .Replace("\"title\":\"반송 지시\"", "\"title\":\"반송 지시\",\"vary\":[\"moveId\"],\"renew\":[\"moveId\"]", StringComparison.Ordinal);
            IReadOnlyList<string> found = ProfileFile.Read(text).Problems;
            Assert.Equal(problems.Length, found.Count);
            foreach ((string problem, string actual) in problems.Zip(found)) Assert.Contains(problem, actual, StringComparison.Ordinal);
        }

        /// <summary>반송 예시에, 메시지를 기다리지 않고 지켜보기만 하는 시나리오 E03을 더한다.</summary>
        private static string NeverComes(string count)
        {
            string text = File.ReadAllText(Path.Combine("profiles", "sample-conveyor.json"));
            return text.Insert(text.IndexOf("  {\"id\":\"E02\"", StringComparison.Ordinal),
                $@"{{""id"":""E03"",""name"":""지시 없음"",""goal"":""지시하지 않으면 답하지 않는지 봅니다."",""modes"":[""vendor""],""steps"":[{{""t"":0,""at"":""conv"",""label"":""지켜보기"",""see"":{{""count"":{{{count}}},""for"":2}},""check"":""auto"",""text"":""지켜봅니다."",""expect"":""오지 않음""}}]}},");
        }

        [Theory]
        // 적은 신호가 없거나, 읽을 연결이 없거나, 안전 신호를 테스터가 바꾸면 보내기 직전의 확인이 뜻이 없다.
        [InlineData("\"Emergency\"", "\"signals\": {", "\"signals\": {", "safetyOn에 적은 신호가 signals에 없습니다(Emergency).")]
        [InlineData("\"LoadReady\"", "\"signals\": true,", "", "PLC와 주고받는 연결 하나에만 \"signals\": true를 적으세요.", "쓸 연결의 id를 link에 적으세요.", "쓸 연결의 id를 link에 적으세요.", "신호를 주고받는 연결 하나에 \"signals\": true를 적으세요.")]
        [InlineData("\"LoadRequest\"", "\"signals\": {", "\"signals\": {", "실제 설비의 안전 신호는 테스터가 바꿀 수 없습니다(LoadRequest).")]
        [InlineData("\"LoadReady\"", "\"signals\": {", "\"signals\": {")]
        public void Safety_signals_must_be_readable_and_never_written(string safety, string from, string to, params string[] problems)
        {
            Assert.Contains(from, Minimal, StringComparison.Ordinal);
            string text = Minimal.Replace(from, to, StringComparison.Ordinal).Replace("\"equipment\":", $"\"safetyOn\": [{safety}], \"equipment\":", StringComparison.Ordinal);
            IReadOnlyList<string> found = ProfileFile.Read(text).Problems;
            Assert.True(problems.Length == found.Count, string.Join("\n", found));
            foreach ((string problem, string actual) in problems.Zip(found)) Assert.EndsWith(problem, actual, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("\"sig\": \"LoadRequest\", \"on\": true,", null)]
        [InlineData("\"msg\": \"STAT\",\n    \"frame\": {\"dir\": \"REQ\"", "테스터가 바로 보내는 단계라 do를 적을 수 없습니다. 먼저 할 일은 시나리오의 prep에 적으세요.")]
        public void Only_a_signal_may_wait_for_a_person(string step, string? problem)
        {
            Assert.Contains(step, Minimal, StringComparison.Ordinal);
            IReadOnlyList<string> found = ProfileFile.Read(Minimal.Replace(step, "\"do\": \"설비 안이 비었는지 보세요.\", " + step, StringComparison.Ordinal)).Problems;
            if (problem is null) Assert.Empty(found);
            else Assert.EndsWith(problem, Assert.Single(found), StringComparison.Ordinal);
        }

        [Fact]
        public void The_same_name_written_twice_is_refused()
        {
            // JSON은 나중 값만 남기므로, 앞에 적은 제한 시간이 소리 없이 사라질 수 있다.
            string twice = Minimal.Insert(Minimal.IndexOf('{') + 1, "\"id\": \"other\",");

            ProfileReadResult result = ProfileFile.Read(twice);

            Assert.Null(result.Profile);
            Assert.Contains("같은 이름을 두 번", Assert.Single(result.Problems));
        }

        [Theory]
        [InlineData("2026-12-24T09:12:00.123+09:00", true)]
        [InlineData("2026-12-24 09:12", false)]
        public void The_range_of_a_replayed_log_is_kept_with_its_offset(string written, bool right)
        {
            string text = File.ReadAllText(Path.Combine("profiles", "indexer.json"));
            var root = System.Text.Json.Nodes.JsonNode.Parse(text, null, new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip })!;
            root["scenarios"]!.AsArray()[0]!["logSince"] = written;
            ProfileReadResult read = ProfileFile.Read(root.ToJsonString());
            if (right) Assert.Equal(DateTimeOffset.Parse(written, System.Globalization.CultureInfo.InvariantCulture), read.Profile!.Scenarios[0].LogSince);
            else Assert.Contains(read.Problems, problem => problem.Contains("logSince", StringComparison.Ordinal));
        }
    }
}
