using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace NexaTestBench.Core.Tests
{
    /// <summary>확정된 화면 시안과 같은 규칙을 쓰는지 본다.</summary>
    /// <remarks>
    /// tests/oracle이 시안의 코드로 만든 결과와 비교한다. 저장소에는 문구마다 한 건씩만 추린 결과를 두고,
    /// NEXA_SCENARIO_ORACLE에 파일을 적으면 그 파일의 모든 사례를 비교한다.
    /// </remarks>
    public sealed class MockupAgreementTests
    {
        private readonly ITestOutputHelper _output;

        public MockupAgreementTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static readonly string[] Bases =
            new[] { "indexer", "sample-conveyor", "sample-minimal" }.Select(name => File.ReadAllText(Path.Combine("profiles", name + ".json"))).ToArray();

        private static readonly string OraclePath = Environment.GetEnvironmentVariable("NEXA_SCENARIO_ORACLE") ?? Path.Combine("oracle", "mockup.json");

        [Fact]
        public void Every_changed_profile_gets_the_same_problems_as_in_the_mockup()
        {
            using JsonDocument oracle = JsonDocument.Parse(File.ReadAllText(OraclePath));
            string[] texts = oracle.RootElement.GetProperty("texts").EnumerateArray().Select(text => text.GetString()!).ToArray();
            JsonElement[] values = oracle.RootElement.GetProperty("values").EnumerateArray().ToArray();
            JsonElement[] cases = oracle.RootElement.GetProperty("cases").EnumerateArray().ToArray();
            var different = new System.Collections.Concurrent.ConcurrentBag<string>();

            Parallel.ForEach(cases, item =>
            {
                JsonNode profile = JsonNode.Parse(Bases[item[0].GetInt32()])!;
                int value = item[3].GetInt32();
                Change(profile, item[1].GetString()!, item[2], value < 0 ? null : values[value]);
                string[] expected = item[4].EnumerateArray().Select(index => texts[index.GetInt32()]).ToArray();
                ProfileReadResult actual = ProfileFile.Read(profile.ToJsonString());
                if (!expected.SequenceEqual(actual.Problems) || (expected.Length == 0) != (actual.Profile is not null))
                    different.Add($"{item[1]} {item[2]} {(value < 0 ? "" : values[value])}\n  시안: {string.Join(" / ", expected)}\n  여기: {string.Join(" / ", actual.Problems)}");
            });

            _output.WriteLine($"{cases.Length}건 비교, 다름 {different.Count}건");
            Assert.True(different.IsEmpty, $"{cases.Length}건 중 {different.Count}건이 다르다.\n{string.Join("\n", different.Order().Take(40))}");
        }

        [Fact]
        public void Judging_limits_links_and_message_contents_match_the_mockup()
        {
            using JsonDocument oracle = JsonDocument.Parse(File.ReadAllText(OraclePath));
            JsonElement plans = oracle.RootElement.GetProperty("plans");
            for (int index = 0; index < Bases.Length; index++)
            {
                Profile profile = Assert.IsType<Profile>(ProfileFile.Read(Bases[index]).Profile);
                string actual = JsonSerializer.Serialize(profile.Modes.Select(mode => new
                {
                    mode = mode.Id,
                    scenarios = profile.ScenariosOf(mode).Select(scenario => new ScenarioPlan(profile, mode, scenario)).Select(plan => new
                    {
                        id = plan.Scenario.Id,
                        lanes = plan.Participants.Select(item => item.Id),
                        steps = plan.Visible.Select(step => Describe(plan, step)),
                    }),
                }), new JsonSerializerOptions { Converters = { new ShortNumbers() } });
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(plans[index].GetRawText()), JsonNode.Parse(actual)), $"시안: {plans[index]}\n여기: {actual}");
            }
        }

        private static object Describe(ScenarioPlan plan, int index)
        {
            (Profile profile, TestMode mode, Step step) = (plan.Profile, plan.Mode, plan.Scenario.Steps[index]);
            MessageContent? content = MessageContent.Of(step, profile);
            StepLimit? limit = plan.LimitOf(index);
            return new
            {
                j = index,
                kind = plan.KindOf(index).ToString().ToLowerInvariant(),
                sends = ScenarioPlan.Sends(step, mode),
                links = ScenarioPlan.LinksOf(profile, mode, step).Select(link => link.Id),
                limit = limit is null ? null : new object?[] { limit.Name, limit.Seconds, limit.Used, limit.Over },
                name = StepText.NameOf(step, profile),
                kindText = StepText.KindOf(step, plan.KindOf(index), mode),
                topic = StepText.TopicOf(step, profile, mode),
                src = StepText.SourceOf(step),
                rows = content?.Rows.Select(row => new[] { row.Key, row.Value }),
                raw = (content?.Raw ?? Array.Empty<KeyValuePair<string, string>>()).Select(row => new[] { row.Key, row.Value }),
            };
        }

        private static void Change(JsonNode profile, string operation, JsonElement path, JsonElement? value)
        {
            JsonElement[] keys = path.EnumerateArray().ToArray();
            if (operation == "add")
            {
                Find(keys).AsObject()[value!.Value.GetString()!] = 1;
                return;
            }

            JsonNode parent = Find(keys.Take(keys.Length - 1).ToArray());
            JsonElement key = keys[^1];
            if (parent is JsonArray list)
            {
                int index = key.GetInt32();
                if (operation == "set") list[index] = Node(value!.Value);
                else if (operation == "del") list.RemoveAt(index);
                else if (operation == "dup") list.Insert(index, list[index]?.DeepClone());
                else
                {
                    JsonNode? moved = list[index];
                    list.RemoveAt(index);
                    list.Insert(index + 1, moved);
                }

                return;
            }

            JsonObject item = parent.AsObject();
            string name = key.GetString()!;
            if (operation == "set") item[name] = Node(value!.Value);
            else if (operation == "del") item.Remove(name);
            else
            {
                KeyValuePair<string, JsonNode?>[] all = item.ToArray();
                item.Clear();
                foreach ((string each, JsonNode? node) in all) item[each == name ? value!.Value.GetString()! : each] = node;
            }

            JsonNode Find(IEnumerable<JsonElement> steps) => steps.Aggregate(profile, (node, step) =>
                step.ValueKind == JsonValueKind.Number ? node[step.GetInt32()]! : node[step.GetString()!]!);

            static JsonNode? Node(JsonElement element) => JsonNode.Parse(element.GetRawText());
        }
    }
}
