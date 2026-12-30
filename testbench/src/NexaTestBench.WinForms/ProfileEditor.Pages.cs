using System.Text.Json;
using System.Text.Json.Nodes;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>왼쪽에서 고른 것의 목록과 입력 칸을 보인다.</summary>
internal sealed partial class ProfileEditor
{
    private const string UsualCaution = "설비가 실제로 움직일 수 있습니다.";

    private static readonly (DraftList List, string Name)[] Sections =
    [
        (DraftList.Participants, "참여자"), (DraftList.Modes, "시험 방식"), (DraftList.Links, "연결"), (DraftList.Signals, "신호"),
        (DraftList.Messages, "메시지"), (DraftList.Scenarios, "시나리오"),
    ];

    /// <summary>왼쪽에서 고른 줄. 0은 기본 정보이고, 목록 뒤에는 시나리오마다 그 단계가 이어진다.</summary>
    private int _page;

    /// <summary>가운데 목록에서 고른 줄. 없으면 -1.</summary>
    private int _item = -1;

    /// <summary>고른 목록. 기본 정보나 시나리오의 단계를 골랐으면 null.</summary>
    private DraftList? List => _page == 0 || IsSteps ? null : Sections[_page - 1].List;

    private bool IsSteps => _page > Sections.Length;

    /// <summary>단계를 고치고 있는 시나리오의 순번.</summary>
    private int Scenario => _page - Sections.Length - 1;

    private int Count => IsSteps ? Steps.Count : List is DraftList list ? _draft.ItemsOf(list).Count : 0;

    /// <summary>고른 것의 이름과 값. 신호는 프로필 전체를 돌려준다.</summary>
    private JsonObject Node => IsSteps ? Steps[_item] : List is null or DraftList.Signals ? _draft.Root : (JsonObject)_draft.ItemsOf(List.Value)[_item].Node!;

    /// <summary>고칠 것을 고른다. 적다 만 칸을 받을 수 없으면 옮기지 않는다.</summary>
    internal void Pick(int page, int item)
    {
        if (!_fields.CommitAll())
        {
            ShowRows();
            return;
        }

        (_page, _item) = (page, item);
        Reload();
        _scroll.ScrollOffset = Point.Empty;
    }

    /// <summary>프로필이 통째로 바뀌었을 때 모두 다시 그린다.</summary>
    private void Reload()
    {
        _page = Math.Clamp(_page, 0, Sections.Length + _draft.ItemsOf(DraftList.Scenarios).Count);
        _item = _page == 0 ? -1 : Math.Clamp(_item, Count > 0 ? 0 : -1, Count - 1);
        _right.Panel1Collapsed = _page == 0;
        ShowFields();
        ShowState();
    }

    /// <summary>칸은 그대로 두고 목록, 고칠 곳, 단추를 지금 내용에 맞춘다.</summary>
    private void ShowState()
    {
        string id = ProfileDraft.TextOf(_draft.Root, "id") ?? string.Empty;
        // 이어서 여는 초안의 id를 그 사이에 다른 프로필이 쓰기 시작했을 수 있다.
        DraftProblem[] taken = id != _originId && _isTaken(id) ? [new DraftProblem($"다른 프로필이 쓰는 id입니다({id}).", "프로필", null, -1, -1, "id")] : [];
        DraftProblem[] found = [.. taken, .. _draft.Check()];
        if (!found.SequenceEqual(_problems)) _problem = 0;
        _problems = found;
        ShowRows();
        _fields.ShowErrors([.. _problems.Where(IsHere).Select(problem => (KeyOf(problem), EditorText.Of(problem)))]);
        _scroll.PerformLayout();

        bool changed = _draft.IsChanged;
        _name.Text = $"{ProfileDraft.TextOf(_draft.Root, "name")}{(changed ? " · 저장 안 함" : string.Empty)}";
        (_undo.Enabled, _redo.Enabled, _discard.Enabled) = (_draft.CanUndo, _draft.CanRedo, changed);
        (_copy.Enabled, _remove.Enabled) = (_item >= 0, _item >= 0);
        (_up.Enabled, _down.Enabled) = (_item > 0, _item >= 0 && _item < Count - 1);
        _next.Visible = _problems.Count > 0;
        ShowProblem();
        if (changed) _keep.Start();
        else KeepDraft();
    }

    private void ShowProblem()
    {
        _wrong.Tone = _problems.Count > 0 ? VisualTone.Danger : VisualTone.Neutral;
        _wrong.Text = _problems.Count == 0 ? "고칠 곳이 없습니다." : $"고칠 곳 {_problems.Count}개 · {WhereOf(_problems[_problem])}{EditorText.Of(_problems[_problem])}";
    }

    private static string WhereOf(DraftProblem problem) => problem.Item < 0 ? string.Empty : problem.Where + ": ";

    /// <summary>고칠 곳을 차례로 돌며 그 칸으로 간다.</summary>
    private void GoToProblem()
    {
        if (_problems.Count == 0) return;
        DraftProblem problem = _problems[_problem];
        ShowProblem();
        Show(problem);
        if (IsHere(problem)) _fields.GoTo(KeyOf(problem));
        if (_problems.Count > 0) _problem = (_problem + 1) % _problems.Count;
    }

    private void Show(DraftProblem problem)
    {
        if (problem.Step >= 0)
        {
            Pick(Sections.Length + 1 + problem.Item, problem.Step);
            return;
        }

        int page = problem.List is DraftList list ? Array.FindIndex(Sections, section => section.List == list) + 1 : 0;
        Pick(page, problem.Item);
    }

    private bool IsHere(DraftProblem problem) => IsSteps
        ? problem.Step == _item && problem.Item == Scenario
        : problem.Step < 0 && problem.List == List && (problem.Item == _item || problem.Item < 0);

    private void ShowRows()
    {
        _nav.Show(
        [
            new PickRow("기본 정보", string.Empty, _problems.Count(problem => problem.List is null)),
            .. Sections.Select(section => new PickRow(section.Name, $"{_draft.ItemsOf(section.List).Count}", _problems.Count(problem => problem.List == section.List && problem.Step < 0))),
            .. _draft.ItemsOf(DraftList.Scenarios).Select((item, index) => new PickRow($"{item.Id} {ProfileDraft.TextOf(item.Node, "name")}", $"{_draft.StepsOf(index).Count}단계",
                _problems.Count(problem => problem.Step >= 0 && problem.Item == index), Inner: true)),
        ], _page);
        if (IsSteps) _items.Show([.. Steps.Select((step, index) => StepRow(step, index, _problems.Count(problem => problem.Item == Scenario && problem.Step == index)))], _item);
        if (List is DraftList list) _items.Show([.. _draft.ItemsOf(list).Select((item, index) => RowOf(list, item.Id, item.Node, _problems.Count(problem => problem.List == list && problem.Item == index && problem.Step < 0)))], _item);
    }

    private PickRow RowOf(DraftList list, string id, JsonNode? node, int problems)
    {
        string name = ProfileDraft.TextOf(node, "name") is { Length: > 0 } text ? text : id;
        return list switch
        {
            DraftList.Modes => new PickRow(name, string.Join(", ", ProfileDraft.NamesOf(node, "target").Select(NameOf)), problems),
            DraftList.Links => new PickRow(name, $"{NameOf(ProfileDraft.TextOf(node, "client"))} → {NameOf(ProfileDraft.TextOf(node, "server"))}", problems),
            DraftList.Messages => new PickRow(ProfileDraft.TextOf(node, "title") is { Length: > 0 } title ? title : id, id, problems),
            DraftList.Signals => new PickRow(id, node?.GetValue<string>() ?? string.Empty, problems),
            _ => new PickRow(name, id, problems),
        };
    }

    private string NameOf(string? participant) => People().FirstOrDefault(item => item.Value == participant).Text ?? participant ?? string.Empty;

    private IReadOnlyList<(string Value, string Text)> People() => [.. _draft.ItemsOf(DraftList.Participants).Select(item => (item.Id, ProfileDraft.TextOf(item.Node, "name") is { Length: > 0 } name ? name : item.Id))];

    private void AddItem()
    {
        if (!_fields.CommitAll()) return;
        if (IsSteps) PutStep(_draft.NewStep(Scenario, _item));
        else if (List is DraftList list) Pick(_page, _draft.Add(list));
    }

    /// <summary>고른 단계 바로 뒤에 넣는다.</summary>
    private void PutStep(JsonObject step)
    {
        _draft.InsertStep(Scenario, _item + 1, step);
        Pick(_page, _item + 1);
    }

    private void CopyItem()
    {
        if (_item < 0 || !_fields.CommitAll()) return;
        if (IsSteps) PutStep((JsonObject)Node.DeepClone());
        else if (List is DraftList list) Pick(_page, _draft.Copy(list, _item));
    }

    private void MoveItem(int by)
    {
        if (_item < 0 || !_fields.CommitAll()) return;
        if (IsSteps) Pick(_page, _draft.MoveStep(Scenario, _item, by));
        else if (List is DraftList list) Pick(_page, _draft.Move(list, _item, by));
    }

    private void RemoveItem()
    {
        if (_item < 0) return;
        string name = IsSteps ? $"{_item + 1}단계" : _items.Shown[_item].Name;
        string? told = null;
        if (IsSteps) told = _draft.RemoveStep(Scenario, _item);
        else if (List is DraftList list) _draft.Remove(list, _item);
        Reload();
        Tell($"{Korean.Josa(name, "을", "를")} 지웠습니다. {(told is null ? string.Empty : told + " ")}되돌리기를 누르면 살릴 수 있습니다.", VisualTone.Info);
    }

    /// <summary>칸 하나를 고친다. 되돌리면 객체가 바뀌므로 고칠 때마다 다시 찾는다.</summary>
    private void Edit(string key, Action<JsonObject> change)
    {
        _draft.Change(() => change(Node), $"{_page}/{_item}/{key}");
        ShowState();
    }

    /// <summary>고치면 놓을 칸이 달라지는 것. 지금 누른 칸이 일을 마친 뒤에 다시 놓는다.</summary>
    private void Reshape(string key, Action<JsonObject> change)
    {
        Edit(key, change);
        PlaceAgain();
    }

    private void PlaceAgain() => BeginInvoke(() =>
    {
        if (IsDisposed) return;
        // 칸을 떠나며 바뀌었으면 사람은 이미 다른 칸이나 단추에 있다.
        string? now = _fields.FocusedKey;
        ShowFields();
        ShowState();
        if (now is not null) _fields.GoTo(now);
    });

    private void ShowFields()
    {
        if (_page > 0 && _item < 0)
        {
            _fields.Begin(IsSteps ? "단계" : Sections[_page - 1].Name);
            _fields.Note("아직 없습니다. 추가를 눌러 만드세요.");
            _fields.End();
            return;
        }

        _fields.Begin(IsSteps ? $"{_draft.ItemsOf(DraftList.Scenarios)[Scenario].Id}의 {_item + 1}단계" : _page == 0 ? "기본 정보" : Sections[_page - 1].Name);
        string[]? covered = List switch
        {
            DraftList.Participants => PlaceParticipant(),
            DraftList.Modes => PlaceMode(),
            DraftList.Links => PlaceLink(),
            DraftList.Signals => PlaceSignal(),
            DraftList.Messages => PlaceMessage(),
            DraftList.Scenarios => PlaceScenario(),
            _ => IsSteps ? PlaceStep() : PlaceBasic(),
        };
        if (covered is not null) PlaceRest(covered);
        _fields.End();
    }

    /// <summary>칸이 없는 항목이 있으면 지우지 않고 둔다고 알린다.</summary>
    private void PlaceRest(string[] covered)
    {
        string[] rest = [.. Node.Select(item => item.Key).Where(key => !covered.Contains(key))];
        if (rest.Length > 0) _fields.Note($"이 창에서 고치지 못하는 항목이 있습니다({string.Join(", ", rest)}). 파일에 적힌 그대로 둡니다.");
    }

    /// <summary>글 한 칸.</summary>
    private void Plain(string key, string label, bool required = false, bool half = false, int lines = 1) =>
        _fields.Typed(key, label, ProfileDraft.TextOf(Node, key), value => Edit(key, node => ProfileDraft.Set(node, key, value, required)), half, lines);


    private IReadOnlyList<(string Value, string Text)> Modes() => [.. _draft.ItemsOf(DraftList.Modes).Select(item => (item.Id, ProfileDraft.TextOf(item.Node, "name") ?? item.Id))];

    /// <summary>다른 곳에서 가리키는 이름.</summary>
    private void Named(string label = "id", bool half = true)
    {
        DraftList list = List!.Value;
        _fields.Settled("id", label, _draft.ItemsOf(list)[_item].Id, value =>
        {
            string? refused = _draft.Rename(list, _item, value);
            ShowState();
            // SECS는 이름으로 답인지 정해지고, 답에만 놓는 칸이 있다.
            if (refused is null && list == DraftList.Messages) PlaceAgain();
            return refused;
        }, half);
    }

    private string[]? PlaceBasic()
    {
        Plain("name", "이름", required: true);
        _fields.Settled("id", "id", ProfileDraft.TextOf(_draft.Root, "id"), value =>
        {
            string id = value.Trim();
            if (id.Length == 0) return "id를 비울 수 없습니다.";
            if (id != _originId && _isTaken(id)) return $"다른 프로필이 쓰는 id입니다({id}).";
            Edit("id", root => root["id"] = id);
            return null;
        }, half: true);
        Plain("version", "버전", half: true);
        Plain("equipment", "설비 이름");
        Plain("signalNote", "신호 옆에 보일 안내", lines: 2);
        _fields.Note("id는 이 프로필의 시험 기록과 연결 설정을 찾는 이름입니다. 바꾸면 새 프로필이 되어 다른 파일로 저장합니다.");
        return null;
    }

    private string[] PlaceParticipant()
    {
        Plain("name", "이름", required: true, half: true);
        Named();
        Plain("sub", "이름 아래에 보일 말");
        return ["id", "name", "sub"];
    }

    private string[] PlaceMode()
    {
        Plain("name", "이름", required: true, half: true);
        Named();
        _fields.Checks("target", "시험 대상", People(), ProfileDraft.NamesOf(Node, "target"), names => Edit("target", node => node["target"] = Names(names)));
        _fields.Checks("hide", "이 방식에서 숨길 참여자", People(), ProfileDraft.NamesOf(Node, "hide"), names => Edit("hide", node => node["hide"] = Names(names)));
        Plain("note", "설명", lines: 2);

        bool real = Node["caution"]?.GetValueKind() != JsonValueKind.False;
        _fields.Check("real", "실제 설비에 보내므로 시작하기 전에 확인", real, on => Reshape("caution", node => node["caution"] = on ? UsualCaution : false));
        if (real) Plain("caution", "확인 창의 제목", required: true);
        else _fields.Note("시험을 시작할 때 확인하지 않습니다. 실제 설비를 시험하는 방식이면 켜세요.");
        return ["id", "name", "target", "hide", "note", "caution"];
    }

    private string[] PlaceLink()
    {
        string[] covered = ["id", "name", "client", "server", "kind", "kindName", "via", "topic", "address", "options", "match", "note", "signals"];
        string? kind = ProfileDraft.TextOf(Node, "kind");
        Plain("name", "이름", required: true, half: true);
        Named();
        _fields.Choice("client", "접속하는 쪽", People(), ProfileDraft.TextOf(Node, "client"), value => Edit("client", node => node["client"] = value), half: true);
        _fields.Choice("server", "접속을 받는 쪽", People(), ProfileDraft.TextOf(Node, "server"), value => Edit("server", node => node["server"] = value), half: true);
        _fields.Choice("kind", "통신 종류", [.. LinkOptionNames.Kinds.Select(item => (item.Key, item.Value)), (string.Empty, "연결하지 않음")], kind, value => Reshape("kind", node => SetKind(node, value)));
        if (kind is null)
        {
            Plain("note", "설명", lines: 2);
            return covered;
        }

        PlaceDiffer(("address", "주소와 포트"), ("options", "통신 설정"), ("match", "프로그램에 맞출 설정"));
        PlainOrByMode("address", "주소와 포트");
        if (kind == "mqtt")
        {
            Plain("via", "중계 서버의 이름", required: true);
            Plain("topic", "토픽 안내");
        }

        EachMode("options", (key, mode) =>
        {
            foreach (string option in LinkOptionNames.Of(kind))
                _fields.Typed($"{key}/{option}", (option == LinkOptionNames.Session ? option : $"{option} (초)") + Of(mode), OptionOf(Written("options", mode), option),
                    value => Edit($"{key}/{option}", node => Rewrite(node, "options", mode, options => SetOption(options, option, value))), half: true);
        });
        EachMode("match", (key, mode) => _fields.Settled(key, $"프로그램에 맞출 설정{Of(mode)}", MatchesOf(Written("match", mode)), value => SetMatches(key, mode, value), lines: 3));
        _fields.Note("프로그램에 맞출 설정은 한 줄에 하나씩 이름 = 값으로 적습니다. 연결 탭에 안내로 보이고, {host}와 {port}는 연결할 주소로 바뀝니다.");
        _fields.Check("signals", "신호를 주고받는 연결", ProfileDraft.FlagOf(Node, "signals"), on => Edit("signals", node => ProfileDraft.Set(node, "signals", on)));
        Plain("note", "설명", lines: 2);
        return covered;
    }

    private string[]? PlaceSignal()
    {
        string id = _draft.ItemsOf(DraftList.Signals)[_item].Id;
        Named("이름");
        _fields.Typed("address", "PLC 주소", ProfileDraft.TextOf(_draft.Root["signals"], id), value => Edit("address", root =>
        {
            // 이름을 바꾼 뒤일 수 있어 순번으로 다시 찾는다.
            root["signals"]![_draft.ItemsOf(DraftList.Signals)[_item].Id] = value;
        }), half: true);
        Listed("signalsOn", "테스터가 PLC를 대신할 때 처음부터 켜 둠");
        Listed("safetyOn", "실제 설비에 보내기 직전마다 다시 읽어 ON인지 확인");
        _fields.Note("비트로 읽는 주소만 쓸 수 있습니다. 예: M100, X1F");
        return null;

        // 프로필의 신호 목록에 이 신호를 넣고 뺀다. 이름을 바꾼 뒤일 수 있어 순번으로 다시 찾는다.
        void Listed(string list, string text) => _fields.Check(list, text, ProfileDraft.NamesOf(_draft.Root, list).Contains(id), on => Edit(list, root =>
        {
            string name = _draft.ItemsOf(DraftList.Signals)[_item].Id;
            HashSet<string> chosen = [.. ProfileDraft.NamesOf(root, list)];
            if (on) chosen.Add(name);
            else chosen.Remove(name);
            SetNames(root, list, [.. _draft.ItemsOf(DraftList.Signals).Select(item => item.Id).Where(chosen.Contains)]);
        }));
    }

    /// <summary>통신 종류를 바꾸고, 새 종류에서 쓰지 않는 항목을 지운다.</summary>
    private static void SetKind(JsonObject link, string kind)
    {
        link["kind"] = kind.Length == 0 ? null : kind;
        link.Remove("kindName");
        if (kind == "mqtt") link["via"] ??= "MQTT 중계 서버";
        else
        {
            link.Remove("via");
            link.Remove("topic");
        }

        if (kind.Length == 0) link.Remove("signals");
        else if (link["address"] is null) link["address"] = "127.0.0.1:7000";
        IReadOnlyList<string> known = LinkOptionNames.Of(kind);
        if (link["options"] is JsonObject each)
        {
            foreach ((string mode, JsonNode? options) in each.ToArray())
                if (Emptied(options)) each.Remove(mode);
            if (each.Count == 0) link.Remove("options");
        }
        else if (Emptied(link["options"])) link.Remove("options");

        bool Emptied(JsonNode? options)
        {
            foreach (JsonNode? option in (options as JsonArray ?? []).ToArray())
                if (option is not JsonArray { Count: > 0 } cells || !known.Contains(cells[0]?.ToString())) ((JsonArray)options!).Remove(option);
            return options is JsonArray { Count: 0 };
        }
    }

    private static string? OptionOf(JsonNode? options, string name) =>
        (options as JsonArray ?? []).OfType<JsonArray>().FirstOrDefault(cells => cells.Count > 1 && cells[0]?.ToString() == name)?[1]?.ToString();

    private static void SetOption(JsonArray options, string name, string value)
    {
        JsonArray? cells = options.OfType<JsonArray>().FirstOrDefault(each => each.Count > 1 && each[0]?.ToString() == name);
        if (string.IsNullOrWhiteSpace(value)) options.Remove(cells);
        else if (cells is not null) cells[1] = value.Trim();
        else options.Add(name == LinkOptionNames.Session ? new JsonArray(name, value.Trim()) : new JsonArray(name, value.Trim(), "초"));
    }

    private static string MatchesOf(JsonNode? matches) =>
        string.Join("\r\n", (matches as JsonArray ?? []).OfType<JsonArray>().Where(cells => cells.Count == 2).Select(cells => $"{cells[0]} = {cells[1]}"));

    private string? SetMatches(string key, string? mode, string text)
    {
        var pairs = new List<(string Name, string Value)>();
        foreach (string line in EditorFields.Split(text))
        {
            int cut = line.IndexOf('=', StringComparison.Ordinal);
            if (cut < 1 || line[..cut].Trim().Length == 0) return $"이름과 값을 =로 나눠 적으세요({line}). 예: eqp.port = {{port}}";
            pairs.Add((line[..cut].Trim(), line[(cut + 1)..].Trim()));
        }

        Edit(key, node => Rewrite(node, "match", mode, matches =>
        {
            matches.Clear();
            foreach ((string name, string value) in pairs) matches.Add(new JsonArray(name, value));
        }));
        return null;
    }

    private static JsonArray Names(IReadOnlyList<string> names) => new([.. names.Select(name => (JsonNode?)name)]);

    private static void SetNames(JsonObject item, string key, IReadOnlyList<string> names)
    {
        if (names.Count == 0) item.Remove(key);
        else item[key] = Names(names);
    }
}
