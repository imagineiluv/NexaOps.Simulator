using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>시험 방식마다 다르게 적는 값.</summary>
    public sealed partial class ProfileDraft
    {
        /// <summary>값 하나를 시험 방식마다 따로 적게 나눈다. 처음에는 모두 같은 값이다.</summary>
        public static void Split(JsonObject item, string name, IEnumerable<string> modes)
        {
            if (item is null) throw new ArgumentNullException(nameof(item));
            if (modes is null) throw new ArgumentNullException(nameof(modes));
            if (IsByMode(item, name)) return;
            JsonNode? value = item[name];
            var each = new JsonObject();
            if (value is not null)
                foreach (string mode in modes) each[mode] = value.DeepClone();
            item[name] = each;
        }

        /// <summary>시험 방식마다 적은 값을 하나로 합친다. 가장 앞의 방식에 적은 값을 쓴다.</summary>
        /// <returns>다른 값이나 비워 둔 방식이 있어 뜻이 달라졌으면, 값을 가져온 방식. 아니면 null.</returns>
        public static string? Join(JsonObject item, string name, IReadOnlyList<string> modes)
        {
            if (item is null) throw new ArgumentNullException(nameof(item));
            if (modes is null) throw new ArgumentNullException(nameof(modes));
            if (!IsByMode(item, name)) return null;
            KeyValuePair<string, JsonNode?>[] each = ((JsonObject)item[name]!).ToArray();
            if (each.Length == 0)
            {
                item.Remove(name);
                return null;
            }

            (string from, JsonNode? value) = each[0];
            item[name] = value?.DeepClone();
            return each.All(other => JsonNode.DeepEquals(other.Value, value)) && modes.All(mode => each.Any(other => other.Key == mode)) ? null : from;
        }

        /// <summary>한 시험 방식의 값을 적는다. null이면 그 방식에는 적지 않은 것으로 한다.</summary>
        public void SetFor(JsonObject item, string name, string mode, JsonNode? value)
        {
            if (item is null) throw new ArgumentNullException(nameof(item));
            var each = (JsonObject)item[name]!;
            if (value is null) each.Remove(mode);
            else if (each.ContainsKey(mode)) each[mode] = value;
            else
            {
                // 시험 방식의 순서대로 적는다.
                List<string> order = ItemsOf(DraftList.Modes).Select(known => known.Id).ToList();
                int at = each.TakeWhile(other => order.IndexOf(other.Key) is >= 0 and int index && index < order.IndexOf(mode)).Count();
                each.Insert(at, mode, value);
            }
        }

        /// <summary>볼 신호나 횟수를 고르지 않은 채 남은 곳. 파일의 규칙으로는 틀리지 않지만 적은 뜻대로 보지 않는다.</summary>
        private IEnumerable<DraftProblem> EmptySights()
        {
            IReadOnlyList<(string Id, JsonNode? Node)> scenarios = ItemsOf(DraftList.Scenarios);
            for (int scenario = 0; scenario < scenarios.Count; scenario++)
            {
                IReadOnlyList<JsonObject> steps = StepsOf(scenario);
                for (int step = 0; step < steps.Count; step++)
                    if (steps[step]["see"] is JsonObject see && see.Any(item => item.Value is JsonArray { Count: 0 } or JsonObject { Count: 0 }))
                        yield return new DraftProblem("테스터가 볼 것에서 켠 항목마다 볼 신호나 메시지를 하나 이상 적으세요.",
                            ProfileShape.StepName(scenarios[scenario].Id, step), DraftList.Scenarios, scenario, step, "see");
            }
        }
    }
}
