using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>프로필에서 여러 개를 적는 곳.</summary>
    public enum DraftList
    {
        Participants,
        Modes,
        Links,
        Signals,
        Messages,
        Scenarios,
    }

    /// <summary>항목을 더하고, 옮기고, 지우고, 이름을 바꾼다. 다른 곳에서 가리키는 이름과 순번도 함께 맞춘다.</summary>
    public sealed partial class ProfileDraft
    {
        /// <summary>시험 방식마다 다르게 적을 수 있는 항목.</summary>
        private static readonly string[] ByModeFields = new[] { "address", "options", "match", "goal", "prep", "do", "check", "limit" };

        /// <summary>적은 순서대로 이름과 내용. 신호의 내용은 PLC 주소이고 나머지는 이름과 값이다.</summary>
        public IReadOnlyList<(string Id, JsonNode? Node)> ItemsOf(DraftList list) => IsMap(list)
            ? (Root[KeyOf(list)] as JsonObject ?? new JsonObject()).Select(item => (item.Key, item.Value)).Select(item => ((string Id, JsonNode? Node))item).ToArray()
            : (Root[KeyOf(list)] as JsonArray ?? new JsonArray()).Select(item => (TextOf(item, "id") ?? string.Empty, item)).Select(item => ((string Id, JsonNode? Node))item).ToArray();

        public IReadOnlyList<JsonObject> StepsOf(int scenario) =>
            (ItemsOf(DraftList.Scenarios)[scenario].Node!["steps"] as JsonArray ?? new JsonArray()).Select(step => (JsonObject)step!).ToArray();

        /// <summary>새 항목을 맨 뒤에 넣고 그 순번을 돌려준다.</summary>
        public int Add(DraftList list)
        {
            string stem = list switch
            {
                DraftList.Participants => "part", DraftList.Modes => "mode", DraftList.Links => "link",
                DraftList.Signals => "Signal", DraftList.Messages => "MSG", _ => "S",
            };
            HashSet<string> used = Used(list);
            string id = Enumerable.Range(1, used.Count + 1).Select(number => stem + number.ToString(CultureInfo.InvariantCulture)).First(name => !used.Contains(name));
            return Insert(list, ItemsOf(list).Count, id, NewItem(list, id));
        }

        /// <summary>항목을 하나 더 만들어 바로 뒤에 넣는다.</summary>
        public int Copy(DraftList list, int index)
        {
            (string stem, JsonNode? node) = ItemsOf(list)[index];
            // frame 메시지의 이름은 4자까지다.
            if (list == DraftList.Messages && stem.Length == 4) stem = stem[..3];
            string dash = IsMap(list) ? string.Empty : "-";
            HashSet<string> used = Used(list);
            string id = Enumerable.Range(2, used.Count + 1).Select(number => $"{stem}{dash}{number}").First(name => !used.Contains(name));
            JsonNode copy = node!.DeepClone();
            if (!IsMap(list)) copy["id"] = id;
            return Insert(list, index + 1, id, copy);
        }

        public void Remove(DraftList list, int index) => Change(() => Put(list, items => items.RemoveAt(index)));

        /// <summary>한 칸 위(-1)나 아래(1)로 옮기고 새 순번을 돌려준다.</summary>
        public int Move(DraftList list, int index, int by)
        {
            int to = index + by;
            if (to < 0 || to >= ItemsOf(list).Count) return index;
            Change(() => Put(list, items => (items[index], items[to]) = (items[to], items[index])));
            return to;
        }

        /// <summary>이름을 바꾸고, 그 이름을 적은 곳도 모두 바꾼다. 바꿀 수 없으면 까닭을 돌려준다.</summary>
        public string? Rename(DraftList list, int index, string id)
        {
            if (id is null) throw new ArgumentNullException(nameof(id));
            IReadOnlyList<(string Id, JsonNode? Node)> items = ItemsOf(list);
            string old = items[index].Id, fresh = id.Trim();
            if (fresh == old) return null;
            if (fresh.Length == 0) return "이름을 비울 수 없습니다.";
            if (items.Any(item => item.Id == fresh)) return $"이미 쓰는 이름입니다({fresh}).";
            Change(() =>
            {
                if (IsMap(list)) Put(list, all => all[index] = (fresh, all[index].Node));
                else items[index].Node!["id"] = fresh;
                if (old.Length > 0) Follow(list, old, fresh);
                // SECS는 이름으로 답인지 정해진다.
                if (list == DraftList.Messages && TextOf(items[index].Node, "kind") == "secs")
                    foreach (JsonObject step in UsesOf(fresh)) Set(step, "reply", IsAnswer(fresh));
            });
            return null;
        }

        /// <summary>단계를 <paramref name="index"/>번째에 넣는다.</summary>
        public void InsertStep(int scenario, int index, JsonObject step) => Change(() =>
            ArrangeSteps(scenario, steps => steps.Insert(index, (step, -1))));

        /// <summary>고른 단계 뒤에 넣을 새 단계. 시험 대상에서 사람이 확인하는 일이다.</summary>
        public JsonObject NewStep(int scenario, int after)
        {
            IReadOnlyList<JsonObject> steps = StepsOf(scenario);
            JsonNode? time = after >= 0 && after < steps.Count ? steps[after]["t"] : null;
            return FirstStep(time?.DeepClone() ?? 0);
        }

        /// <summary>단계를 지운다. 이 단계부터 재던 제한 시간이나 구간을 함께 지웠으면 알릴 말을 돌려준다.</summary>
        public string? RemoveStep(int scenario, int index)
        {
            string? told = null;
            Change(() => told = ArrangeSteps(scenario, steps => steps.RemoveAt(index)));
            return told;
        }

        public int MoveStep(int scenario, int index, int by)
        {
            int to = index + by;
            if (to < 0 || to >= StepsOf(scenario).Count) return index;
            Change(() => ArrangeSteps(scenario, steps => (steps[index], steps[to]) = (steps[to], steps[index])));
            return to;
        }

        /// <summary>글자를 적는다. 비우면 항목을 지우고, 꼭 적어야 하는 항목이면 빈 글자로 둔다.</summary>
        public static void Set(JsonObject item, string name, string value, bool required = false)
        {
            if (item is null) throw new ArgumentNullException(nameof(item));
            if (string.IsNullOrWhiteSpace(value) && !required && name != "plcValue") item.Remove(name);
            else item[name] = value;
        }

        /// <summary>true만 적는다. false는 적지 않은 것과 같다.</summary>
        public static void Set(JsonObject item, string name, bool value)
        {
            if (item is null) throw new ArgumentNullException(nameof(item));
            if (value) item[name] = true;
            else item.Remove(name);
        }

        public static string? TextOf(JsonNode? item, string name) =>
            (item as JsonObject)?[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

        public static bool FlagOf(JsonNode? item, string name) => (item as JsonObject)?[name]?.GetValueKind() == JsonValueKind.True;

        public static IReadOnlyList<string> NamesOf(JsonNode? item, string name) =>
            ((item as JsonObject)?[name] as JsonArray ?? new JsonArray()).Where(value => value?.GetValueKind() == JsonValueKind.String).Select(value => value!.GetValue<string>()).ToArray();

        /// <summary>목록의 항목 하나에 적을 수 있는 것. 프로필을 열 때의 검사와 같은 표에서 나온다.</summary>
        /// <param name="list">어느 목록인지. 프로필 전체의 것이면 null.</param>
        /// <param name="step">시나리오가 아니라 그 안의 단계인지.</param>
        public static IReadOnlyList<ProfileField> FieldsOf(DraftList? list, bool step = false) => ProfileShape.FieldsOf(list, step);

        /// <summary>시험 방식마다 다르게 적은 값인지 알려 준다.</summary>
        public static bool IsByMode(JsonNode? item, string name) => ByModeFields.Contains(name) && (item as JsonObject)?[name] is JsonObject;

        /// <summary>파일에서 이름이 곧 열쇠인 목록이다.</summary>
        private static bool IsMap(DraftList list) => list is DraftList.Signals or DraftList.Messages;

        private static string KeyOf(DraftList list) => list switch
        {
            DraftList.Participants => "participants", DraftList.Modes => "modes", DraftList.Links => "links",
            DraftList.Signals => "signals", DraftList.Messages => "messages", _ => "scenarios",
        };

        private HashSet<string> Used(DraftList list) => new HashSet<string>(ItemsOf(list).Select(item => item.Id));

        private int Insert(DraftList list, int index, string id, JsonNode node)
        {
            Change(() => Put(list, items => items.Insert(index, (id, node))));
            return index;
        }

        /// <summary>목록을 꺼내 고친 뒤 다시 적는다.</summary>
        private void Put(DraftList list, Action<List<(string Id, JsonNode? Node)>> edit)
        {
            List<(string Id, JsonNode? Node)> items = ItemsOf(list).ToList();
            edit(items);
            string key = KeyOf(list);
            if (IsMap(list))
            {
                if (Root[key] is not JsonObject target) Root[key] = target = new JsonObject();
                target.Clear();
                foreach ((string id, JsonNode? node) in items) target.Add(id, node);
            }
            else
            {
                if (Root[key] is not JsonArray target) Root[key] = target = new JsonArray();
                target.Clear();
                foreach ((_, JsonNode? node) in items) target.Add(node);
            }
        }

        private JsonNode NewItem(DraftList list, string id)
        {
            string target = Tested(), tester = ItemsOf(DraftList.Participants).Select(item => item.Id).FirstOrDefault(item => item != target) ?? string.Empty;
            return list switch
            {
                DraftList.Participants => new JsonObject { ["id"] = id, ["name"] = "새 참여자" },
                // 빠뜨리면 위험한 확인 창을 처음부터 켜 둔다.
                DraftList.Modes => new JsonObject
                {
                    ["id"] = id, ["name"] = "새 시험 방식", ["target"] = new JsonArray(target), ["hide"] = new JsonArray(), ["caution"] = "설비가 실제로 움직일 수 있습니다.",
                },
                DraftList.Links => new JsonObject
                {
                    ["id"] = id, ["name"] = "새 연결", ["client"] = tester, ["server"] = target, ["kind"] = "tcp", ["address"] = "127.0.0.1:7000",
                },
                DraftList.Signals => JsonValue.Create(FreshAddress())!,
                DraftList.Messages => new JsonObject { ["kind"] = "frame", ["title"] = "새 메시지", ["fields"] = new JsonArray("명령 번호") },
                _ => new JsonObject { ["id"] = id, ["name"] = "새 시나리오", ["steps"] = new JsonArray(FirstStep(0)) },
            };
        }

        /// <summary>설명과 확인할 것은 비워 둔다. 채우지 않으면 고칠 곳으로 나온다.</summary>
        private JsonObject FirstStep(JsonNode time) => new()
        {
            ["t"] = time, ["at"] = Tested(), ["label"] = "확인할 일", ["text"] = string.Empty, ["ask"] = string.Empty,
        };

        private string FreshAddress()
        {
            HashSet<string?> used = new HashSet<string?>(ItemsOf(DraftList.Signals).Select(item => item.Node?.GetValue<string>()));
            int number = 100;
            while (used.Contains($"M{number}")) number++;
            return $"M{number}";
        }

        /// <summary>첫 시험 방식의 시험 대상.</summary>
        private string Tested() =>
            ItemsOf(DraftList.Modes).SelectMany(mode => NamesOf(mode.Node, "target")).FirstOrDefault() ?? ItemsOf(DraftList.Participants).LastOrDefault().Id ?? string.Empty;

        /// <summary>바뀐 이름을 적은 곳을 모두 고친다.</summary>
        private void Follow(DraftList list, string old, string fresh)
        {
            JsonNode?[] scenarios = NodesOf(DraftList.Scenarios), links = NodesOf(DraftList.Links), modes = NodesOf(DraftList.Modes);
            JsonNode?[] steps = scenarios.SelectMany(item => item!["steps"] as JsonArray ?? new JsonArray()).ToArray();
            JsonNode?[] sights = steps.Select(step => step!["see"]).ToArray();
            switch (list)
            {
                case DraftList.Participants:
                    InNames(modes, "target", "hide");
                    InTexts(links, "client", "server");
                    InTexts(steps, "from", "to", "at");
                    break;
                case DraftList.Modes:
                    InNames(scenarios.Concat(steps).ToArray(), "modes");
                    InKeys(links.Concat(scenarios).Concat(steps).ToArray(), ByModeFields);
                    break;
                case DraftList.Links:
                    InTexts(steps, "link");
                    InTexts(sights, "open", "closed");
                    break;
                case DraftList.Signals:
                    InTexts(steps, "sig");
                    InNames(sights, "on", "off", "read");
                    InNames(scenarios, "wave");
                    InNames(new JsonNode?[] { Root }, "signalsOn", "safetyOn");
                    break;
                case DraftList.Messages:
                    InTexts(steps, "msg");
                    InKeys(sights, "count");
                    break;
            }

            JsonNode?[] NodesOf(DraftList each) => ItemsOf(each).Select(item => item.Node).ToArray();

            void InTexts(JsonNode?[] items, params string[] names)
            {
                foreach (JsonNode? item in items)
                    foreach (string name in names)
                        if (TextOf(item, name) == old) item![name] = fresh;
            }

            void InNames(JsonNode?[] items, params string[] names)
            {
                foreach (JsonArray? each in items.SelectMany(item => names.Select(name => (item as JsonObject)?[name] as JsonArray)))
                    for (int index = 0; index < each?.Count; index++)
                        if (each[index]?.GetValueKind() == JsonValueKind.String && each[index]!.GetValue<string>() == old) each[index] = fresh;
            }

            void InKeys(JsonNode?[] items, params string[] names)
            {
                foreach (JsonObject? map in items.SelectMany(item => names.Select(name => (item as JsonObject)?[name] as JsonObject)))
                {
                    if (map?.ContainsKey(old) != true) continue;
                    KeyValuePair<string, JsonNode?>[] each = map.ToArray();
                    map.Clear();
                    foreach ((string key, JsonNode? value) in each) map.Add(key == old ? fresh : key, value);
                }
            }
        }

        /// <summary>단계의 순서를 바꾸고, 순번으로 적은 since와 timers를 새 순번으로 고친다.</summary>
        /// <returns>가리키던 단계가 없어져 함께 지운 것. 없으면 null.</returns>
        private string? ArrangeSteps(int scenario, Action<List<(JsonObject Step, int Was)>> edit)
        {
            var owner = (JsonObject)ItemsOf(DraftList.Scenarios)[scenario].Node!;
            List<(JsonObject Step, int Was)> steps = StepsOf(scenario).Select((step, index) => (step, index)).Select(item => ((JsonObject Step, int Was))item).ToList();
            edit(steps);
            Dictionary<int, int> now = steps.Select((step, index) => (step.Was, Now: index)).Where(pair => pair.Was >= 0).ToDictionary(pair => pair.Was, pair => pair.Now);
            var told = new List<string>();
            for (int index = 0; index < steps.Count; index++)
            {
                // 새로 넣은 단계는 이미 넣은 뒤의 순번을 적는다.
                if (steps[index].Was < 0 || IndexIn(steps[index].Step["since"]) is not int since) continue;
                if (now.TryGetValue(since, out int moved))
                {
                    steps[index].Step["since"] = moved;
                    continue;
                }

                steps[index].Step.Remove("since");
                told.Add($"{index + 1}단계의 제한 시간은 이제 바로 앞 단계부터 잽니다.");
            }

            if (owner["timers"] is JsonArray timers)
                foreach (JsonNode? timer in timers.ToArray())
                {
                    if (timer is not JsonArray { Count: 3 } cells || IndexIn(cells[1]) is not int from || IndexIn(cells[2]) is not int to) continue;
                    if (now.TryGetValue(from, out int start) && now.TryGetValue(to, out int end))
                    {
                        (cells[1], cells[2]) = (start, end);
                        continue;
                    }

                    timers.Remove(timer);
                    told.Add($"신호 차트의 구간 {cells[0]}도 지웠습니다.");
                }

            if (owner["steps"] is not JsonArray target) owner["steps"] = target = new JsonArray();
            target.Clear();
            foreach ((JsonObject step, _) in steps) target.Add(step);
            return told.Count == 0 ? null : string.Join(" ", told);
        }

        private static int? IndexIn(JsonNode? node) =>
            node?.GetValueKind() == JsonValueKind.Number && int.TryParse(node.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? index : null;
    }
}
