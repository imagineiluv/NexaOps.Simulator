using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>메시지, 시나리오와 그 단계의 입력 칸.</summary>
internal sealed partial class ProfileEditor
{
    /// <summary>단계에서 하는 일. 고른 것에 따라 놓는 칸이 다르다.</summary>
    private enum Act { Message, Signal, Task, Wait, Off, Span }

    private static readonly (string Value, string Text)[] Acts =
    [
        (nameof(Act.Message), "메시지를 주고받기"), (nameof(Act.Signal), "신호를 켜거나 끄기"), (nameof(Act.Task), "한쪽에서 하는 일이나 확인"),
        (nameof(Act.Wait), "다음 단계까지 기다리기"), (nameof(Act.Off), "켠 신호를 모두 끄기"), (nameof(Act.Span), "두 참여자 사이의 일 표시"),
    ];

    private static readonly (string Value, string Text)[] Judges =
        [(string.Empty, "저절로 정함"), ("auto", "테스터가 판정"), ("manual", "사람이 확인"), ("none", "판정하지 않음")];

    /// <summary>맞는 값 여럿을 한 칸에 적을 때 사이에 두는 것.</summary>
    private const string Either = " | ";

    private static readonly (string Value, string Text)[] Kinds = [("frame", "TCP 전문"), ("secs", "SECS"), ("json", "JSON")];

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\r\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly string[] CommonOfSteps = ["t", "text", "expect", "ask", "do", "limit", "since", "note", "modes", "early", "see"];

    private IReadOnlyList<JsonObject> Steps => _draft.StepsOf(Scenario);

    private static Act ActOf(JsonObject step) =>
        step["msg"] is not null ? Act.Message : step["sig"] is not null ? Act.Signal
        : ProfileDraft.FlagOf(step, "wait") ? Act.Wait : ProfileDraft.FlagOf(step, "off") ? Act.Off
        : step["at"] is not null ? Act.Task : Act.Span;

    private PickRow StepRow(JsonObject step, int index, int problems)
    {
        string what = ActOf(step) switch
        {
            Act.Message => ProfileDraft.TextOf(MessageOf(ProfileDraft.TextOf(step, "msg")), "title") is { Length: > 0 } title ? title : ProfileDraft.TextOf(step, "msg") ?? string.Empty,
            Act.Signal => $"{ProfileDraft.TextOf(step, "sig")} {(ProfileDraft.FlagOf(step, "on") ? "ON" : "OFF")}",
            _ => ProfileDraft.TextOf(step, "label") ?? string.Empty,
        };
        string who = step["at"] is not null ? NameOf(ProfileDraft.TextOf(step, "at"))
            : $"{NameOf(ProfileDraft.TextOf(step, "from"))} → {NameOf(ProfileDraft.TextOf(step, "to"))}";
        return new PickRow($"{index + 1}. {what}", who, problems);
    }

    private JsonNode? MessageOf(string? id) => _draft.ItemsOf(DraftList.Messages).FirstOrDefault(item => item.Id == id).Node;

    private string[] PlaceMessage()
    {
        string? kind = ProfileDraft.TextOf(Node, "kind");
        string id = _draft.ItemsOf(DraftList.Messages)[_item].Id;
        Plain("title", "제목", required: true, half: true);
        Named(kind switch { "frame" => "이름 (4자까지)", "secs" => "이름 (예: S6F13)", _ => "이름" });
        // 이름을 바꾼 뒤일 수 있어 순번으로 다시 찾는다.
        _fields.Choice("kind", "종류", Kinds, kind, value => Reshape("kind", _ => _draft.SetKind(_draft.ItemsOf(DraftList.Messages)[_item].Id, value)));
        if (kind == "json") Plain("topic", "토픽 (MQTT로 보낼 때)");
        if (kind == "secs")
        {
            string body = SecsOutline.Write(Node["body"]);
            _fields.Settled("body", "본문의 구조 (한 줄에 하나씩: 이름:형식)", body, SetBody, lines: Math.Clamp(EditorFields.Split(body).Count + 1, 6, 16));
            _fields.Note("목록은 L로 적고, 든 것은 그 아래에 두 칸 들여 씁니다. 본문이 없으면 비워 두세요.");
            _fields.Note("구조를 바꾸면 이 메시지를 쓰는 단계의 값도 이름대로 옮깁니다.");
        }

        if (kind is "secs" or "json")
        {
            string[] values = [.. kind == "secs" ? ProfileDraft.ValuesOf(Node).Select(value => value.Name) : NamesInJson(id)];
            PlacePicked("vary", "시험마다 값이 바뀌는 것", values);
            PlacePicked("renew", "테스터가 보낼 때마다 새 번호를 붙일 것", values);
            PlaceKey(values);
            if (kind == "secs") PlaceAnswer(id);
            if (kind == "json") _fields.Note("메시지의 내용은 이 메시지를 쓰는 시나리오의 단계에 적습니다.");
            return kind == "json" ? ["kind", "title", "topic", "vary", "renew", "key"] : ["kind", "title", "body", "vary", "renew", "key", "answer"];
        }

        PlaceColumns("fields", "본문 칸", 4);
        PlaceColumns("replyFields", "답의 본문 칸", 3);
        _fields.Note("메시지 이름은 영문과 숫자로 적습니다. 본문에는 칸의 이름을 한 줄에 하나씩 적습니다. 답의 본문 칸은 답의 모양이 정해져 있을 때만 적으세요.");
        string[] columns = [.. ProfileDraft.NamesOf(Node, "fields").Concat(ProfileDraft.NamesOf(Node, "replyFields")).Distinct()];
        PlacePicked("vary", "시험마다 값이 바뀌는 칸", columns);
        PlacePicked("renew", "테스터가 보낼 때마다 새 번호를 붙일 칸", columns);
        PlaceKey(columns);
        _fields.Note("칸의 수를 바꾸면 이 메시지를 쓰는 단계의 본문도 고쳐야 합니다. 고칠 곳으로 알려 줍니다.");
        return ["kind", "title", "fields", "replyFields", "vary", "renew", "key"];
    }

    private void PlaceKey(IReadOnlyList<string> names)
    {
        PlacePicked("key", "다른 메시지와 구별할 값", names);
        if (names.Count > 0) _fields.Note("고른 값이 단계에 적은 것과 다른 메시지는 기다리던 것으로 보지 않고 계속 기다립니다. 같은 이름의 메시지가 여러 뜻으로 올 때 고르세요.");
    }

    /// <summary>시나리오에 없는 요청에 보낼 답. 답인 메시지에만 놓는다.</summary>
    private void PlaceAnswer(string id)
    {
        bool on = Node["answer"] is not null;
        if (!on && !ProfileDraft.CanAnswer(id)) return;
        _fields.Check("answer", "시나리오에 없는 요청에 저절로 답하기", on, picked => Reshape("answer", _ => _draft.SetAnswer(_draft.ItemsOf(DraftList.Messages)[_item].Id, picked)));
        if (on && Node["answer"] is JsonArray answer)
        {
            IReadOnlyList<(string Name, string Type)> values = ProfileDraft.ValuesOf(Node);
            for (int index = 0; index < values.Count; index++)
            {
                int at = index;
                (string name, string type) = values[index];
                string text = at < answer.Count && answer[at] is JsonArray { Count: > 1 } cells ? cells[1]?.ToString() ?? string.Empty : string.Empty;
                _fields.Typed($"answer/{name}", $"답할 값 {name} ({type})", text, value => Edit($"answer/{at}", node =>
                {
                    var items = (JsonArray)node["answer"]!;
                    while (items.Count <= at) items.Add(new JsonArray(values[items.Count].Name, string.Empty));
                    items[at] = new JsonArray(name, value);
                }), half: true);
            }
        }

        _fields.Note("상대가 답을 요청했는데 시나리오에 없으면 이 메시지로 답합니다. 시험 중이 아닐 때도 답합니다. 시나리오에 있는 요청에는 단계에 적은 대로만 답합니다.");
    }

    private string? SetBody(string text)
    {
        (JsonNode? body, string? refused) = SecsOutline.Read(text);
        if (refused is null) Reshape("body", _ => _draft.SetBody(_draft.ItemsOf(DraftList.Messages)[_item].Id, body));
        return refused;
    }

    /// <summary>이 JSON 메시지를 쓰는 단계에 적힌 이름.</summary>
    private IEnumerable<string> NamesInJson(string message) => Enumerable.Range(0, _draft.ItemsOf(DraftList.Scenarios).Count).SelectMany(_draft.StepsOf)
        .Where(step => ProfileDraft.TextOf(step, "msg") == message).SelectMany(step => step["json"] as JsonObject ?? []).Select(item => item.Key).Distinct();

    private void PlaceColumns(string key, string label, int lines) =>
        _fields.Settled(key, label, string.Join("\r\n", ProfileDraft.NamesOf(Node, key)), value =>
        {
            Reshape(key, node => SetNames(node, key, EditorFields.Split(value)));
            return null;
        }, lines: lines);

    private void PlacePicked(string key, string label, IReadOnlyList<string> names)
    {
        IReadOnlyList<string> on = ProfileDraft.NamesOf(Node, key);
        if (names.Count + on.Count > 0) _fields.Checks(key, label, [.. names.Select(name => (name, name))], on, picked => Edit(key, node => SetNames(node, key, picked)));
    }

    private string[] PlaceScenario()
    {
        Plain("name", "이름", required: true);
        Named("번호");
        Plain("group", "묶음", half: true);
        PlaceDiffer(("goal", "목적"), ("prep", "시작하기 전에 할 일"));
        PlainOrByMode("goal", "목적", lines: 2);
        PlainOrByMode("prep", "시작하기 전에 할 일", lines: 2);
        PlaceModes("이 시나리오를 쓰는 시험 방식");
        _fields.Check("fresh", "시작할 때 연결을 끊고 새로 연결", ProfileDraft.FlagOf(Node, "fresh"), on => Edit("fresh", node => ProfileDraft.Set(node, "fresh", on)));
        if (Node["replay"] is not null) _fields.Check("replay", "로그 재생. 시작하기 전에 보낼 곳을 확인", ProfileDraft.FlagOf(Node, "replay"), on => Edit("replay", node => ProfileDraft.Set(node, "replay", on)));
        PlacePicked("wave", "신호 차트에 보일 신호", [.. _draft.ItemsOf(DraftList.Signals).Select(item => item.Id)]);
        _fields.Settled("timers", "신호 차트의 구간", TimersOf(Node), SetTimers, lines: 3);
        _fields.Note("신호를 고르지 않으면 신호 차트를 보이지 않습니다. 구간은 한 줄에 하나씩 이름, 시작 단계, 끝 단계를 띄어 적습니다. 예: T1 1 2");
        _fields.Note("단계는 왼쪽 목록에서 이 시나리오의 이름을 눌러 고칩니다.");
        return ["id", "name", "group", "goal", "prep", "modes", "fresh", "replay", "logSince", "logUntil", "wave", "timers", "steps"];
    }

    /// <summary>파일에는 0부터 세어 적지만 화면의 단계 번호는 1부터다.</summary>
    private static string TimersOf(JsonObject scenario) => string.Join("\r\n", (scenario["timers"] as JsonArray ?? []).OfType<JsonArray>()
        .Where(cells => cells.Count == 3).Select(cells => $"{cells[0]} {NumberOf(cells[1]) + 1} {NumberOf(cells[2]) + 1}"));

    private static int NumberOf(JsonNode? node) => node?.GetValueKind() == JsonValueKind.Number ? (int)double.Parse(node.ToJsonString(), CultureInfo.InvariantCulture) : 0;

    private string? SetTimers(string text)
    {
        int count = _draft.StepsOf(_item).Count;
        var timers = new JsonArray();
        foreach (string line in EditorFields.Split(text))
        {
            string[] words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 3 || !int.TryParse(words[^2], NumberStyles.None, CultureInfo.InvariantCulture, out int from) || !int.TryParse(words[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int to))
                return $"이름, 시작 단계, 끝 단계를 띄어 적으세요({line}). 예: T1 1 2";
            if (from < 1 || to <= from || to > count) return $"단계는 1부터 {count}까지이고 끝 단계가 더 뒤여야 합니다({line}).";
            timers.Add(new JsonArray(string.Join(' ', words[..^2]), from - 1, to - 1));
        }

        Edit("timers", node =>
        {
            if (timers.Count == 0) node.Remove("timers");
            else node["timers"] = timers;
        });
        return null;
    }

    /// <summary>적지 않으면 모든 방식에서 쓰므로 모두 켜 보인다.</summary>
    private void PlaceModes(string label)
    {
        IReadOnlyList<(string Value, string Text)> all = Modes();
        if (all.Count < 2 && Node["modes"] is null) return;
        IReadOnlyList<string> on = Node["modes"] is null ? [.. all.Select(mode => mode.Value)] : ProfileDraft.NamesOf(Node, "modes");
        _fields.Checks("modes", label, all, on, picked => Edit("modes", node =>
        {
            if (all.All(mode => picked.Contains(mode.Value)) && picked.Count == all.Count) node.Remove("modes");
            else node["modes"] = Names(picked);
        }));
    }

    private string[] PlaceStep()
    {
        JsonObject step = Node;
        Act act = ActOf(step);
        _fields.Choice("act", "하는 일", Acts, act.ToString(), value => Reshape("act", node => SetAct(node, Enum.Parse<Act>(value))));
        string[] own = [];
        switch (act)
        {
            case Act.Message:
                PlaceEnds();
                own = PlaceContent(step);
                break;
            case Act.Signal:
                PlaceEnds();
                _fields.Choice("sig", "신호", [.. _draft.ItemsOf(DraftList.Signals).Select(item => (item.Id, item.Id))], ProfileDraft.TextOf(step, "sig"),
                    value => Edit("sig", node => SetSignal(node, value)), half: true);
                _fields.Choice("on", "켜거나 끄기", [("true", "켜기 (ON)"), ("false", "끄기 (OFF)")], ProfileDraft.FlagOf(step, "on") ? "true" : "false",
                    value => Edit("on", node => node["on"] = value == "true"), half: true);
                own = ["from", "to", "sig", "on"];
                break;
            case Act.Span:
                PlaceEnds();
                Plain("label", "표시할 말", required: true);
                _fields.Check("both", "양쪽이 함께 하는 일", ProfileDraft.FlagOf(step, "both"), on => Edit("both", node => ProfileDraft.Set(node, "both", on)));
                _fields.Check("reply", "앞 단계에 답하는 일", ProfileDraft.FlagOf(step, "reply"), on => Edit("reply", node => ProfileDraft.Set(node, "reply", on)));
                own = ["from", "to", "label", "both", "reply"];
                break;
            default:
                _fields.Choice("at", "하는 쪽", People(), ProfileDraft.TextOf(step, "at"), value => Edit("at", node => node["at"] = value), half: true);
                Plain("label", "표시할 말", required: true, half: true);
                own = ["at", "label", act == Act.Wait ? "wait" : "off"];
                break;
        }

        Plain("text", "설명", required: true, lines: 2);
        Plain("expect", "판정 기준", lines: 2);
        if (act == Act.Wait) PlaceDiffer(("do", "사람이 할 일"), ("limit", "제한 시간"));
        else
        {
            PlaceDiffer(("check", "판정 방법"), ("do", "사람이 할 일"), ("limit", "제한 시간"));
            PlaceJudge(act);
        }

        if (act is Act.Task or Act.Span) PlaceSight(step);
        if (act is Act.Message or Act.Signal)
            _fields.Check("early", "앞 단계보다 먼저 와도 정상", ProfileDraft.FlagOf(step, "early"), on => Edit("early", node => ProfileDraft.Set(node, "early", on)));
        PlainOrByMode("do", "사람이 할 일");
        // 방식의 이름까지 붙이면 예시가 들어갈 자리가 없다.
        PlainOrByMode("limit", ProfileDraft.IsByMode(step, "limit") ? "제한 시간" : "제한 시간 (예: 3초)", half: true);
        PlaceSince(step);
        _fields.Settled("t", "예시 시각 (초)", step["t"]?.ToJsonString(), value =>
        {
            if (!decimal.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal time)) return "0 이상의 수로 적으세요. 예: 0.4";
            Edit("t", node => node["t"] = time);
            return null;
        }, half: true);
        Plain("note", "덧붙일 말", half: true);
        PlaceModes("이 단계를 쓰는 시험 방식");
        return act == Act.Wait ? [.. CommonOfSteps, .. own] : [.. CommonOfSteps, "check", .. own];
    }

    private void PlaceEnds()
    {
        _fields.Choice("from", "보내는 쪽", People(), ProfileDraft.TextOf(Node, "from"), value => Edit("from", node => node["from"] = value), half: true);
        _fields.Choice("to", "받는 쪽", People(), ProfileDraft.TextOf(Node, "to"), value => Edit("to", node => node["to"] = value), half: true);
    }

    private void PlaceJudge(Act act)
    {
        (string, string)[] options = act == Act.Task ? [.. Judges, ("self", "테스터가 대신 처리")] : Judges;
        EachMode("check", (key, mode) => _fields.Choice(key, "판정 방법" + Of(mode), options, Written("check", mode)?.ToString() ?? string.Empty,
            value => Edit(key, node => Write(node, "check", mode, value)), half: mode is not null));
        Plain("ask", "사람에게 물을 것 (사람이 확인할 때만)");
    }

    /// <summary>제한 시간을 재기 시작할 단계. 적지 않으면 바로 앞 단계다.</summary>
    private void PlaceSince(JsonObject step)
    {
        (string, string)[] before = [.. Steps.Take(_item).Select((each, index) => (index.ToString(CultureInfo.InvariantCulture), StepRow(each, index, 0).Name))];
        _fields.Choice("since", "재기 시작할 단계", [(string.Empty, "바로 앞 단계"), .. before], step["since"]?.ToJsonString() ?? string.Empty, value => Edit("since", node =>
        {
            if (value.Length == 0) node.Remove("since");
            else node["since"] = int.Parse(value, CultureInfo.InvariantCulture);
        }), half: true);
    }

    private string[] PlaceContent(JsonObject step)
    {
        string? id = ProfileDraft.TextOf(step, "msg");
        JsonNode? message = MessageOf(id);
        PlaceLinkOf(step);
        (string, string)[] messages = [.. _draft.ItemsOf(DraftList.Messages).Select(item => (item.Id, $"{ProfileDraft.TextOf(item.Node, "title")} ({item.Id})"))];
        _fields.Choice("msg", "메시지", messages, id, value => Reshape("msg", node => _draft.SetMessage(node, value)));
        string[] covered = ["from", "to", "link", "msg", "reply", "frame", "items", "json"];
        switch (ProfileDraft.TextOf(message, "kind"))
        {
            case "secs":
                PlaceValues(step, message!);
                return covered;
            case "json":
                _fields.Check("reply", "앞 단계에 답하는 메시지", ProfileDraft.FlagOf(step, "reply"), on => Edit("reply", node => ProfileDraft.Set(node, "reply", on)));
                _fields.Settled("json", "메시지의 내용 (JSON)", step["json"] is JsonObject { Count: > 0 } json ? json.ToJsonString(Indented) : null, SetJson, lines: 8);
                return covered;
        }

        if (step["frame"] is not JsonObject frame || message is null) return covered;
        string direction = ProfileDraft.TextOf(frame, "dir") ?? "REQ";
        _fields.Choice("frame/dir", "방향", [("REQ", "요청 (REQ)"), ("REP", "답 (REP)"), ("RSP", "답 (RSP)")], direction, value => Reshape("frame/dir", node => SetDirection(node, value)), half: true);
        if (direction != "REQ")
            _fields.Settled("frame/result", "결과 코드 (0과 48이 수락)", frame["result"]?.ToJsonString(), value =>
            {
                if (!byte.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out byte result)) return "0부터 255까지의 정수로 적으세요.";
                Edit("frame/result", node => node["frame"]!["result"] = (int)result);
                return null;
            }, half: true);
        PlaceBody(message, direction, ProfileDraft.TextOf(frame, "body") ?? string.Empty);
        foreach ((string name, string label) in ((string, string)[])[("type", "종류 (4자까지)"), ("reason", "사유 코드 (4자까지)")])
            _fields.Typed($"frame/{name}", label, ProfileDraft.TextOf(frame, name), value => Edit($"frame/{name}", node => ProfileDraft.Set((JsonObject)node["frame"]!, name, value)), half: true);
        return covered;
    }

    /// <summary>SECS 본문의 값마다 한 칸을 놓는다.</summary>
    private void PlaceValues(JsonObject step, JsonNode message)
    {
        JsonArray items = step["items"] as JsonArray ?? [];
        IReadOnlyList<(string Name, string Type)> values = ProfileDraft.ValuesOf(message);
        for (int index = 0; index < values.Count; index++)
        {
            int at = index;
            (string name, string type) = values[index];
            string text = at < items.Count && items[at] is JsonArray cells ? string.Join(Either, cells.Skip(1).Select(cell => cell?.ToString())) : string.Empty;
            _fields.Typed($"items/{name}", $"{name} ({type})", text, value => Edit($"items/{at}", node => SetValue(node, at, name, value)), half: true);
        }

        _fields.Note(values.Count == 0 ? "본문이 없는 메시지입니다. 본문의 구조는 메시지에서 적습니다."
            : $"받았을 때 맞는 값이 여럿이면 띄어 쓴 | 로 나누세요. 예: 0 (수락){Either}1 (이미 같은 모드). 테스터가 보낼 때는 첫 값을 씁니다.");
    }

    private static void SetValue(JsonObject step, int at, string name, string text)
    {
        if (step["items"] is not JsonArray items) step["items"] = items = [];
        while (items.Count <= at) items.Add(new JsonArray(name, string.Empty));
        string[] values = [.. text.Split(Either).Where(value => value.Trim().Length > 0)];
        // 값이 하나면 앞뒤의 빈칸도 적은 그대로 둔다.
        items[at] = new JsonArray([name, .. values.Length > 1 ? values : [text]]);
    }

    private string? SetJson(string text)
    {
        try
        {
            if (text.Trim().Length == 0) text = "{}";
            if (JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) is not JsonObject json) return "{ } 안에 이름과 값으로 적으세요. 예: {\"moveId\": \"MV-01\"}";
            Edit("json", node => node["json"] = json);
            return null;
        }
        catch (JsonException error)
        {
            return $"JSON으로 읽을 수 없습니다({(error.LineNumber ?? 0) + 1}번째 줄). 따옴표와 쉼표를 확인하세요. 같은 이름은 한 번만 적습니다.";
        }
    }

    /// <summary>두 참여자 사이에 연결이 여럿일 때만 어느 것을 쓸지 고른다.</summary>
    private void PlaceLinkOf(JsonObject step)
    {
        string?[] ends = [ProfileDraft.TextOf(step, "from"), ProfileDraft.TextOf(step, "to")];
        (string, string)[] links = [.. _draft.ItemsOf(DraftList.Links).Where(item => !ProfileDraft.FlagOf(item.Node, "signals") && ends.Contains(ProfileDraft.TextOf(item.Node, "client")) && ends.Contains(ProfileDraft.TextOf(item.Node, "server")))
            .Select(item => (item.Id, ProfileDraft.TextOf(item.Node, "name") ?? item.Id))];
        if (links.Length > 1 || step["link"] is not null)
            _fields.Choice("link", "쓸 연결", [(string.Empty, "정하지 않음"), .. links], ProfileDraft.TextOf(step, "link") ?? string.Empty, value => Edit("link", node => ProfileDraft.Set(node, "link", value)));
    }

    /// <summary>본문을 칸마다 나누어 놓는다. 칸의 이름을 정하지 않은 답은 한 줄로 둔다.</summary>
    private void PlaceBody(JsonNode message, string direction, string body)
    {
        IReadOnlyList<string> columns = ProfileDraft.NamesOf(message, direction == "REQ" ? "fields" : "replyFields");
        if (columns.Count == 0)
        {
            _fields.Typed("frame", "본문 (칸 사이에 | )", body, value => Edit("frame", node => node["frame"]!["body"] = value));
            return;
        }

        int count = Math.Max(columns.Count, body.Split('|').Length);
        string[] parts = body.Split('|');
        for (int column = 0; column < count; column++)
        {
            int at = column;
            // 본문의 칸 수가 틀렸다는 말은 첫 칸 아래에 보인다.
            _fields.Typed(at == 0 ? "frame" : $"frame/{at}", at < columns.Count ? columns[at] : "남는 칸 (비우면 없어짐)", at < parts.Length ? parts[at] : string.Empty,
                value => Edit($"frame/{at}", node => SetColumn(node, columns.Count, at, value)), half: true);
        }
    }

    private static void SetColumn(JsonObject step, int count, int at, string value)
    {
        List<string> parts = [.. (ProfileDraft.TextOf(step["frame"], "body") ?? string.Empty).Split('|')];
        while (parts.Count < Math.Max(count, at + 1)) parts.Add(string.Empty);
        parts[at] = value.Replace("|", string.Empty, StringComparison.Ordinal);
        while (parts.Count > count && parts[^1].Length == 0) parts.RemoveAt(parts.Count - 1);
        step["frame"]!["body"] = string.Join('|', parts);
    }

    /// <summary>하는 일을 바꾸고, 새로 고른 일에서 쓰지 않는 항목을 지운다.</summary>
    private void SetAct(JsonObject step, Act act)
    {
        string? from = ProfileDraft.TextOf(step, "from"), to = ProfileDraft.TextOf(step, "to"), at = ProfileDraft.TextOf(step, "at");
        foreach (string name in (string[])["msg", "frame", "items", "json", "reply", "link", "sig", "on", "wait", "off", "check", "both", "early", "from", "to", "at"]) step.Remove(name);
        if (act is not (Act.Task or Act.Span)) step.Remove("see");
        if (act is Act.Message or Act.Signal or Act.Span)
        {
            string[] people = [.. People().Select(item => item.Value)];
            string sender = from ?? people.FirstOrDefault(id => id != at) ?? string.Empty;
            (step["from"], step["to"]) = (sender, to ?? at ?? people.FirstOrDefault(id => id != sender) ?? string.Empty);
        }
        else step["at"] = at ?? to ?? string.Empty;

        if (act is Act.Message or Act.Signal) step.Remove("label");
        else step["label"] ??= act switch { Act.Wait => "기다림", Act.Off => "신호 끄기", _ => "확인할 일" };
        switch (act)
        {
            case Act.Message:
                _draft.SetMessage(step, _draft.ItemsOf(DraftList.Messages).FirstOrDefault().Id ?? string.Empty);
                break;
            case Act.Signal:
                step["on"] = true;
                SetSignal(step, _draft.ItemsOf(DraftList.Signals).FirstOrDefault().Id ?? string.Empty);
                break;
            case Act.Wait:
                step["wait"] = true;
                break;
            case Act.Off:
                step["off"] = true;
                step["check"] = "auto";
                break;
        }

        // 사람에게 물을 것을 비운 채로 두면 사람이 판정하지 않는 단계에서도 고칠 곳이 된다.
        if (act != Act.Task && string.IsNullOrWhiteSpace(ProfileDraft.TextOf(step, "ask"))) step.Remove("ask");
    }

    /// <summary>신호 차트를 쓰는 시나리오면 차트에도 넣는다. 빠지면 차트에 보이지 않는 신호가 된다.</summary>
    private void SetSignal(JsonObject step, string signal)
    {
        step["sig"] = signal;
        if (_draft.ItemsOf(DraftList.Scenarios)[Scenario].Node!["wave"] is JsonArray wave && signal.Length > 0 && wave.All(name => name?.ToString() != signal)) wave.Add(signal);
    }

    private void SetDirection(JsonObject step, string direction)
    {
        var frame = (JsonObject)step["frame"]!;
        bool same = direction == "REQ" == (ProfileDraft.TextOf(frame, "dir") == "REQ");
        frame["dir"] = direction;
        ProfileDraft.Set(step, "reply", direction != "REQ");
        if (same) return;
        frame["result"] = 0;
        frame["body"] = _draft.ExampleBody(step, ProfileDraft.TextOf(step, "msg")!, direction);
    }
}
