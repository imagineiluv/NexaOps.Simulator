using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>시험 방식마다 다르게 적는 값과, 테스터가 볼 것.</summary>
internal sealed partial class ProfileEditor
{
    private static readonly (string Value, string Text)[] Sights =
    [
        ("open", "연결됨"), ("closed", "끊김"), ("on", "신호가 켜짐"), ("off", "신호가 꺼짐"), ("read", "신호를 읽음"), ("count", "받은 메시지의 수"),
    ];

    /// <summary>어느 항목을 시험 방식마다 다르게 적을지 고른다. 시험 방식이 하나면 보이지 않는다.</summary>
    private void PlaceDiffer(params (string Value, string Text)[] names)
    {
        string[] on = [.. names.Select(name => name.Value).Where(name => ProfileDraft.IsByMode(Node, name))];
        if (Modes().Count < 2 && on.Length == 0) return;
        _fields.Checks("differ", "시험 방식마다 다르게 적을 것", names, on, picked =>
        {
            var told = new List<string>();
            Reshape("differ", node =>
            {
                string[] modes = ModesHere(node);
                foreach ((string name, string text) in names)
                    if (picked.Contains(name)) ProfileDraft.Split(node, name, modes);
                    else if (ProfileDraft.Join(node, name, modes) is string from) told.Add($"{Korean.Josa(text, "을", "를")} {ModeName(from)}에 적은 값으로 맞췄습니다.");
            });
            if (told.Count > 0) Tell($"{string.Join(' ', told)} 되돌리기를 누르면 살릴 수 있습니다.", VisualTone.Info);
        });
    }

    /// <summary>글 한 칸. 시험 방식마다 다르게 적으면 방식마다 한 칸이다.</summary>
    private void PlainOrByMode(string name, string label, bool half = false, int lines = 1) => EachMode(name, (key, mode) =>
        _fields.Typed(key, label + Of(mode), Written(name, mode) is JsonValue value ? value.ToString() : null, text => Edit(key, node => Write(node, name, mode, text)), half, lines));

    /// <summary>시험 방식마다 다르게 적었으면 방식마다, 아니면 한 번 놓는다. 하나로 적은 값의 방식은 null이다.</summary>
    private void EachMode(string name, Action<string, string?> place)
    {
        if (!ProfileDraft.IsByMode(Node, name)) place(name, null);
        else
            foreach (string mode in ModesOf(name)) place($"{name}/{mode}", mode);
    }

    /// <summary>칸을 놓을 시험 방식. 지운 방식이 남아 있으면 비울 수 있게 함께 보인다.</summary>
    private IEnumerable<string> ModesOf(string name) => ModesHere(Node).Union(((JsonObject)Node[name]!).Select(item => item.Key));

    /// <summary>이 항목을 쓰는 시험 방식. 단계는 시나리오가 쓰이는 방식 안에서만 쓰인다.</summary>
    private string[] ModesHere(JsonObject node)
    {
        JsonNode? scenario = IsSteps ? _draft.ItemsOf(DraftList.Scenarios)[Scenario].Node : null;
        return [.. Modes().Select(mode => mode.Value).Where(mode => IsUsed(node, mode) && IsUsed(scenario, mode))];

        static bool IsUsed(JsonNode? item, string mode) => (item as JsonObject)?["modes"] is null || ProfileDraft.NamesOf(item, "modes").Contains(mode);
    }

    private string ModeName(string id) => Modes().FirstOrDefault(mode => mode.Value == id).Text ?? $"{id} (없는 이름)";

    private string Of(string? mode) => mode is null ? string.Empty : $" · {ModeName(mode)}";

    private JsonNode? Written(string name, string? mode) => mode is null ? Node[name] : (Node[name] as JsonObject)?[mode];

    private void Write(JsonObject node, string name, string? mode, string text)
    {
        if (mode is null) ProfileDraft.Set(node, name, text);
        else _draft.SetFor(node, name, mode, string.IsNullOrWhiteSpace(text) ? null : text);
    }

    /// <summary>목록으로 적는 값을 고친다. 비면 적지 않은 것으로 한다.</summary>
    private void Rewrite(JsonObject node, string name, string? mode, Action<JsonArray> change)
    {
        JsonArray list = (mode is null ? node[name] : node[name]![mode])?.DeepClone() as JsonArray ?? [];
        change(list);
        if (mode is not null) _draft.SetFor(node, name, mode, list.Count == 0 ? null : list);
        else if (list.Count == 0) node.Remove(name);
        else node[name] = list;
    }

    /// <summary>고칠 곳을 보일 칸. 시험 방식마다 칸이 다르면 틀린 방식의 칸을 찾는다.</summary>
    private string? KeyOf(DraftProblem problem)
    {
        if (problem.Field is not string field || _item < 0 || !ProfileDraft.IsByMode(Node, field)) return problem.Field;
        string[] modes = [.. ModesOf(field)];
        string? wrong = modes.FirstOrDefault(mode => problem.Where.Contains($"({ModeName(mode)})", StringComparison.Ordinal) ||
            problem.Text.StartsWith($"{ModeName(mode)}에서 ", StringComparison.Ordinal) || problem.Text.Contains($"({mode})", StringComparison.Ordinal) ||
            (Written(field, mode) is JsonValue value && problem.Text.Contains($"({value})", StringComparison.Ordinal)));
        return (wrong ?? modes.FirstOrDefault()) is string found ? $"{field}/{found}" : field;
    }

    /// <summary>테스터가 볼 것을 고르고, 고른 것마다 칸을 놓는다.</summary>
    private void PlaceSight(JsonObject step)
    {
        var see = step["see"] as JsonObject;
        string[] on = [.. Sights.Select(sight => sight.Value).Where(name => see?.ContainsKey(name) == true)];
        _fields.Checks("see", "테스터가 볼 것", Sights, on, picked => Reshape("see", node => PickSights(node, picked)));
        if (see is null) return;

        (string, string)[] links = [.. _draft.ItemsOf(DraftList.Links).Select(item => (item.Id, ProfileDraft.TextOf(item.Node, "name") ?? item.Id))];
        string[] signals = [.. _draft.ItemsOf(DraftList.Signals).Select(item => item.Id)];
        foreach ((string name, string label) in ((string, string)[])[("open", "이어져 있을 연결"), ("closed", "끊겨 있을 연결")])
            if (on.Contains(name)) _fields.Choice($"see/{name}", label, links, ProfileDraft.TextOf(see, name), value => Edit($"see/{name}", node => node["see"]![name] = value), half: true);
        foreach ((string name, string label) in ((string, string)[])[("on", "켜져 있어야 하는 신호"), ("off", "꺼져 있어야 하는 신호"), ("read", "시험 대상이 읽어야 하는 신호")])
            if (on.Contains(name))
                _fields.Checks($"see/{name}", label, [.. signals.Select(signal => (signal, signal))], ProfileDraft.NamesOf(see, name), picked => Edit($"see/{name}", node => node["see"]![name] = Names(picked)));
        if (!on.Contains("count")) return;
        _fields.Settled("see/count", "시험 대상이 보낸 횟수", string.Join("\r\n", (see["count"] as JsonObject ?? []).Select(item => $"{item.Key} {item.Value?.ToJsonString()}")), SetCounts, lines: 2);
        _fields.Settled("see/for", "지켜볼 시간 (초)", see["for"]?.ToJsonString(), value =>
        {
            if (!decimal.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal time) || time <= 0) return "0보다 큰 수로 적으세요. 예: 5";
            Edit("see/for", node => node["see"]!["for"] = time);
            return null;
        }, half: true);
        _fields.Note("횟수는 한 줄에 하나씩 메시지와 횟수를 띄어 적습니다. 예: RGET 1. JSON은 토픽과, 메시지에서 고른 ‘다른 메시지와 구별할 값’으로 셉니다. 오면 안 되는 메시지는 0을 적습니다.");
    }

    private void PickSights(JsonObject step, IReadOnlyList<string> picked)
    {
        if (picked.Count == 0)
        {
            step.Remove("see");
            return;
        }

        if (step["see"] is not JsonObject see) step["see"] = see = [];
        foreach ((string name, _) in Sights)
            if (!picked.Contains(name)) see.Remove(name);
            else if (!see.ContainsKey(name))
                see[name] = name switch
                {
                    "open" or "closed" => _draft.ItemsOf(DraftList.Links).FirstOrDefault().Id ?? string.Empty,
                    "count" => new JsonObject(),
                    _ => new JsonArray(),
                };
        if (!picked.Contains("count")) see.Remove("for");
        else see["for"] ??= 5;
    }

    private string? SetCounts(string text)
    {
        string[] known = [.. _draft.ItemsOf(DraftList.Messages).Select(item => item.Id)];
        if (known.Length == 0) return "셀 수 있는 메시지가 없습니다. 메시지를 먼저 만드세요.";
        var counts = new JsonObject();
        foreach (string line in EditorFields.Split(text))
        {
            string[] words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 2 || !int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out int times)) return $"메시지와 횟수를 띄어 적으세요({line}). 예: {known[0]} 1";
            if (!known.Contains(words[0])) return $"셀 수 있는 메시지가 아닙니다({words[0]}). 쓸 수 있는 이름: {string.Join(", ", known)}";
            if (!counts.TryAdd(words[0], times)) return $"같은 메시지를 두 번 적었습니다({words[0]}).";
        }

        Edit("see/count", node => node["see"]!["count"] = counts);
        return null;
    }
}
