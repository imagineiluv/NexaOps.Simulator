using System.ComponentModel;
using System.Globalization;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>결과 화면. 왼쪽에 시험 기록, 가운데에 결과 표, 오른쪽에 고른 줄의 설명을 보인다.</summary>
/// <remarks>표를 다시 그려도 보던 기록, 거르기, 고른 줄, 스크롤 위치를 지킨다.</remarks>
internal sealed class ResultView : ScaledSplitter
{
    private static readonly Font TitleFont = new("맑은 고딕", WidgetTypography.PointsForPixels(20), FontStyle.Bold);

    private readonly RunBook _book;
    private readonly ButtonWidget _newSession, _import, _delete, _toScenario;
    private readonly StatusTextWidget _listTitle = new() { Text = "시험 기록", Tone = VisualTone.Neutral, Font = MainWindow.CaptionFont, Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Margin = new Padding(12, 0, 0, 8) };
    private readonly TextFieldWidget _find = new() { AccessibleName = "시험 기록에서 찾기", PlaceholderText = "설비 번호, 시험자, 메모", Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(16, 0, 12, 8), Visible = false };
    private readonly ScaledSplitter _inner = new() { Size = new Size(1180, 730), Dock = DockStyle.Fill, SplitterWidth = 3, LeastPanel2 = 288, SplitRatio = 0.7 };
    private readonly SessionList _sessions = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly StatusTextWidget _name = new() { Font = TitleFont, Margin = new Padding(MainWindow.TextEdge, 12, 16, 0) };
    private readonly StatusTextWidget _verdict = new() { Font = TitleFont, Anchor = AnchorStyles.Right, Margin = new Padding(0, 12, 16, 0) };
    private readonly StatusTextWidget _last = new() { Tone = VisualTone.Neutral, Margin = new Padding(MainWindow.TextEdge, 4, 16, 12) };
    private readonly TextFieldWidget _equipment = new(), _tester = new(), _memo = new();
    private readonly List<CaptionedInput> _inputs = [];
    private readonly TableLayoutPanel _fields = new() { AutoSize = true, ColumnCount = 3, RowCount = 1, Dock = DockStyle.Top, Margin = new Padding(16, 0, 16, 12) };
    private readonly SegmentedControlWidget _filters = new() { AccessibleName = "결과로 거르기", Margin = new Padding(16, 0, 8, 8) };
    private readonly ButtonWidget _fold;
    private readonly ResultGrid _grid = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TableLayoutPanel _main = new() { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 5 };
    private readonly TableLayoutPanel _empty = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Visible = false };
    private readonly StatusTextWidget _emptyNote = new() { Text = "아직 시험 기록이 없습니다.\n시나리오 화면에서 시험을 시작하면 여기에 쌓입니다.", TextAlign = ContentAlignment.MiddleCenter, Anchor = AnchorStyles.Bottom, Margin = Padding.Empty };
    private readonly ResultPanel _panel = new();
    private readonly ScrollViewportWidget _panelScroll = new() { Dock = DockStyle.Fill, AllowedScrollBars = ScrollBars.Vertical };

    private readonly Dictionary<string, bool> _open = [];
    private Profile? _profile;
    private TestMode? _mode;
    private RunSession? _session, _drawn;
    private ResultFilter _filter, _drawnFilter;
    private string? _pick;
    private int? _round;
    private bool _filling, _compact;

    public ResultView(RunBook book)
    {
        _book = book;
        Size = new Size(1440, 730);
        Dock = DockStyle.Fill;
        SplitterWidth = 3;
        LeastPanel1 = 264;
        SplitRatio = 0.18;

        _newSession = MainWindow.Command("새 기록 만들기", () => NewAsked?.Invoke());
        _import = MainWindow.Command("가져오기", () => ImportAsked?.Invoke());
        _import.AccessibleName = "다른 곳에서 시험한 기록 가져오기";
        _delete = MainWindow.Command("기록 삭제", () => DeleteAsked?.Invoke(), weight: ButtonWeight.Soft);
        _toScenario = MainWindow.Command("시나리오 열기", () => ScenarioAsked?.Invoke(null), weight: ButtonWeight.Large);
        _toScenario.Variant = ButtonVariant.Primary;
        _fold = MainWindow.Command("모두 펼치기", FoldAll, longest: "모두 펼치기", ButtonWeight.Soft);
        _fold.Margin = new Padding(0, 0, 16, 8);
        _fold.Anchor = AnchorStyles.Right;
        Panel1.Controls.Add(BuildSide());

        _inner.Panel1.Controls.Add(BuildMain());
        _inner.Panel1.Controls.Add(BuildEmpty());
        _panelScroll.Content = _panel;
        _inner.Panel2.Controls.Add(_panelScroll);
        Panel2.Controls.Add(_inner);
        _sessions.KeyDown += (_, e) => { if (e.KeyData == Keys.Delete && _delete.Enabled) DeleteAsked?.Invoke(); };

        _sessions.SessionSelected += (_, _) => Open(_sessions.Selected!, keepFilter: true);
        _find.TextChanged += (_, _) => { if (!_filling) ShowSessions(); };
        _find.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Escape) _find.Text = string.Empty;
            else if (e.KeyData == Keys.Enter && Found().FirstOrDefault() is RunSession first) Open(first, keepFilter: true);
            else if (e.KeyData == Keys.Down && _sessions.RowCount > 0) _sessions.Select();
            else return;
            // 글자 칸이 알림 소리를 내지 않게 한다.
            (e.Handled, e.SuppressKeyPress) = (true, true);
        };
        _filters.SelectedValueChanged += (_, _) =>
        {
            if (_filling || !Enum.TryParse(_filters.SelectedValue, out ResultFilter filter) || filter == _filter) return;
            (_filter, _pick, _round) = (filter, null, null);
            _open.Clear();
            Draw();
            Changed?.Invoke();
        };
        _grid.LineSelected += (_, _) =>
        {
            (_pick, _round) = (_grid.Selected!.Id, null);
            ShowPanel();
            Picked?.Invoke();
        };
        _grid.FoldAsked += (id, open) =>
        {
            _open[id] = open;
            DrawGrid();
        };
        _panel.RoundChosen += round =>
        {
            _round = round;
            ShowPanel();
        };
        Field(_equipment, value =>
        {
            _session!.Equipment = value;
            ShowSessions();
        });
        Field(_tester, value => _session!.Tester = value);
        Field(_memo, value => _session!.Memo = value);
        _main.SizeChanged += (_, _) => PlaceFold();
    }

    /// <summary>설비 번호, 시험자, 메모를 고쳤을 때 알린다.</summary>
    public event Action<RunSession>? Edited;

    /// <summary>새 기록을 만들라고 했을 때 알린다.</summary>
    public event Action? NewAsked;

    /// <summary>다른 곳에서 시험한 기록을 가져오라고 했을 때 알린다.</summary>
    public event Action? ImportAsked;

    /// <summary>보는 기록을 지우라고 했을 때 알린다.</summary>
    public event Action? DeleteAsked;

    /// <summary>시험한 기록을 차트로 보라고 했을 때 알린다. 기록과 단계의 위치를 준다.</summary>
    public event Action<RunRecord, int>? ChartAsked;

    /// <summary>시나리오 화면을 열라고 했을 때 알린다. 아직 시험하지 않은 시나리오를 골랐으면 그 시나리오를 준다.</summary>
    public event Action<Scenario?>? ScenarioAsked;

    /// <summary>보는 기록이나 거르기가 바뀌었을 때 알린다.</summary>
    public event Action? Changed;

    /// <summary>표에서 줄을 골랐을 때 알린다.</summary>
    public event Action? Picked;

    /// <summary>기록의 차트를 열 수 없는 까닭. 열 수 있으면 null.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<RunSession, string?> BlockOf { get; set; } = _ => null;

    public RunSession? Session => _session;
    public ResultFilter Filter => _filter;
    public string? Pick => _pick;

    /// <summary>오른쪽에 설명하는 바로 그 시험. 아직 시험하지 않은 시나리오를 골랐으면 null.</summary>
    public RunRecord? ShownRun => _session is null || _grid.Selected is not { Row: ResultRow row } line ? null
        : line.Item is ResultItem item ? item.Run : row.Runs.Count == 0 ? null : row.Runs[RoundOf(row)];

    /// <summary>보는 기록과 비교할 수 있는 다른 기록. 최근 것부터이며, 시험한 것이 없는 기록은 뺀다.</summary>
    public IReadOnlyList<RunSession> Others => _session is not { Runs.Count: > 0 } ? [] : [.. ListOf().Where(session => session != _session && session.Runs.Count > 0)];

    /// <summary>화면을 열 때 초점을 둘 곳.</summary>
    internal Control Main => _session is null ? _toScenario : _grid;

    internal ResultGrid Grid => _grid;
    internal ResultPanel Panel => _panel;
    internal SegmentedControlWidget Filters => _filters;
    internal SessionList Sessions => _sessions;
    internal TextFieldWidget Find => _find;
    internal string ListTitle => _listTitle.Text;

    /// <summary>시험하는 동안에는 새 기록을 만들거나 가져오지 못하게 한다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Locked
    {
        get => !_newSession.Enabled;
        set
        {
            _newSession.Enabled = _import.Enabled = !value;
            _delete.Enabled = !value && _session is not null;
        }
    }

    /// <summary>보던 기록이 지워졌을 때 부른다. 남은 기록 가운데 가장 최근 것을 연다.</summary>
    public void Forget() => Open(ListOf().FirstOrDefault());

    /// <summary>프로그램이나 시험 방식이 바뀌었을 때 부른다. 보던 기록이 이 방식의 것이 아니면 가장 최근 기록을 연다.</summary>
    public void Show(Profile profile, TestMode mode)
    {
        // 다른 프로그램의 기록에서 앞에 찾던 글자로 가려진 것을 없는 것으로 알지 않게 한다.
        if (_profile?.Id != profile.Id || _mode?.Id != mode.Id) StopFinding();
        (_profile, _mode) = (profile, mode);
        RunSession[] list = ListOf();
        if (!list.Contains(_session)) Open(list.FirstOrDefault());
        else Draw();
    }

    /// <summary>기록을 연다. 거르기와 고른 줄을 처음으로 돌린다.</summary>
    /// <param name="scenario">고를 시나리오. null이면 OK가 아닌 첫 시나리오를 고른다.</param>
    /// <param name="round">시나리오의 몇 번째 시험을 보일지. null이면 마지막.</param>
    public void Open(RunSession? session, string? scenario = null, int? round = null, bool keepFilter = false)
    {
        (_session, _pick, _round) = (session, scenario, round);
        if (!keepFilter) _filter = ResultFilter.All;
        if (session is not null && !session.Matches(_find.Text)) StopFinding();
        _open.Clear();
        Draw();
        Changed?.Invoke();
    }

    private void StopFinding()
    {
        bool filling = _filling;
        _filling = true;
        _find.Text = string.Empty;
        _filling = filling;
    }

    /// <summary>목록에 찾는 기록만 보인다. 보던 기록은 목록에 없어도 그대로 둔다.</summary>
    private void ShowSessions()
    {
        RunSession[] found = Found();
        bool finding = _find.Text.Trim().Length > 0;
        _sessions.Show(found, _session);
        _find.Visible = finding || ListOf().Length > 1;
        _listTitle.Text = !finding ? "시험 기록" : found.Length > 0 ? $"찾은 기록 {found.Length}개" : "찾는 기록 없음";
    }

    /// <summary>기록이 늘거나 바뀌었을 때 부른다. 보던 것은 그대로 둔다.</summary>
    public void Draw()
    {
        RunSession[] list = ListOf();
        ShowSessions();
        _main.Visible = _panelScroll.Visible = _session is not null;
        _empty.Visible = _session is null;
        _delete.Visible = _listTitle.Visible = list.Length > 0;
        _delete.Enabled = _newSession.Enabled && _session is not null;
        if (_inner.Panel2Collapsed != _session is null) _inner.Panel2Collapsed = _session is null;
        if (_session is null)
        {
            _drawn = null;
            return;
        }

        RunSession session = _session;
        ResultTally tally = ResultTable.TallyOf(session);
        _name.Text = $"{session.Name} 시험";
        _last.Text = session.Runs.Count == 0 ? "아직 시험한 시나리오가 없습니다."
            : $"마지막 시험 {session.WhenOf(session.Runs[^1].StartedAt)}" + (session.Profile.Version is { Length: > 0 } version ? $" · 프로필 {version}" : string.Empty);
        if (session.Imported) _last.Text += " · 다른 곳에서 가져온 기록";
        VisualTone tone = tally.Overall is RunVerdict overall ? RunText.ToneOf(overall) : VisualTone.Neutral;
        _verdict.Text = tally.OverallText;
        _verdict.Tone = tally.Overall == RunVerdict.Pass ? null : tone;
        if (_drawn != session)
        {
            // 적는 중에 시험이 끝나도 글자를 놓치지 않게, 기록이 바뀔 때만 칸을 채운다.
            _filling = true;
            (_equipment.Text, _tester.Text, _memo.Text) = (session.Equipment, session.Tester, session.Memo);
            _filling = false;
        }

        if (!ResultTable.Offers(session, _filter)) (_filter, _pick, _round) = (ResultFilter.All, null, null);
        _filling = true;
        // 창이 좁으면 고를 수 없는 거르기는 감춘다.
        _filters.Items = [.. ResultTable.Filters.Where(filter => (filter != ResultFilter.Stopped || tally.Stopped > 0) && (!_compact || filter == _filter || ResultTable.Offers(session, filter)))
            .Select(filter => new SegmentItem(filter.ToString(), $"{ResultTable.NameOf(filter)} {tally.CountOf(filter)}", disabled: !ResultTable.Offers(session, filter)))];
        _filters.SelectedValue = _filter.ToString();
        _filling = false;
        PlaceFold();
        DrawGrid();
    }

    /// <summary>창이 좁으면 표의 걸린 시간을 감추고, 거르기를 줄이고, 적는 칸의 이름을 옆에 둔다. 시안의 1180px 기준을 따른다.</summary>
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        bool compact = Width < LogicalToDeviceUnits(1180);
        if (compact == _compact) return;
        _compact = _grid.Compact = compact;
        PlaceInputs();
        if (_session is not null) Draw();
    }

    /// <summary>거르기와 "모두 펼치기"가 한 줄에 들어가지 않으면 단추를 제목 두 줄의 오른쪽 끝으로 올리고 결과를 그 왼쪽에 둔다. 표가 보일 자리를 줄이지 않기 위해서다.</summary>
    private void PlaceFold()
    {
        // 이미 줄어든 너비로 재면 늘 들어가는 것으로 보이므로 거르기에 필요한 너비로 잰다.
        bool wrap = _filters.GetPreferredSize(Size.Empty).Width + _filters.Margin.Horizontal + _fold.Width + _fold.Margin.Horizontal > _main.ClientSize.Width;
        if (_main.GetRow(_fold) == (wrap ? 0 : 3)) return;
        _main.SuspendLayout();
        _main.SetColumnSpan(_verdict, wrap ? 1 : 2);
        _main.SetColumnSpan(_last, wrap ? 2 : 3);
        _main.SetColumnSpan(_filters, wrap ? 3 : 2);
        _main.SetCellPosition(_fold, new TableLayoutPanelCellPosition(2, wrap ? 0 : 3));
        _main.SetRowSpan(_fold, wrap ? 2 : 1);
        _main.ResumeLayout();
    }

    private void PlaceInputs()
    {
        // 창을 만드는 도중에는 아직 칸이 없다.
        float[] widths = _compact ? [40, 28, 32] : [25, 25, 50];
        for (int column = 0; column < _inputs.Count; column++) (_inputs[column].Beside, _fields.ColumnStyles[column].Width) = (_compact, widths[column]);
    }

    private RunSession[] ListOf() => _profile is null || _mode is null ? [] :
        [.. _book.Sessions.Where(session => session.Profile.Id == _profile.Id && session.Mode.Id == _mode.Id).OrderByDescending(session => session.CreatedAt).ThenByDescending(session => session.Twin)];

    private RunSession[] Found() => [.. ListOf().Where(session => session.Matches(_find.Text))];

    private bool IsOpen(ResultRow row) => _open.TryGetValue(row.Scenario.Id, out bool open) ? open : ResultTable.OpensFirst(_filter);

    private void DrawGrid()
    {
        RunSession session = _session!;
        IReadOnlyList<ResultRow> rows = ResultTable.RowsOf(session, _filter);
        // 고른 줄이 없거나 접혀 감춰졌으면, 그 시나리오나 OK가 아닌 첫 시나리오를 고른다.
        string? scenario = _pick?.Split('/')[0];
        ResultRow? current = rows.FirstOrDefault(row => row.Scenario.Id == scenario);
        if (current is null)
        {
            ResultRow? first = rows.FirstOrDefault(row => row.Verdict is RunVerdict.Fail or RunVerdict.Unchecked or RunVerdict.Stopped) ?? rows.FirstOrDefault();
            (_pick, _round) = (first?.Scenario.Id, null);
        }
        else if (_pick != scenario && !(IsOpen(current) && current.Items.Any(item => ResultLine.IdOf(item) == _pick))) (_pick, _round) = (scenario, null);

        bool keep = _drawn == session && _drawnFilter == _filter;
        (_drawn, _drawnFilter) = (session, _filter);
        _grid.Show(rows, IsOpen, _pick, rounds: _filter == ResultFilter.Fail, keepScroll: keep);
        ResultRow[] groups = [.. rows.Where(row => row.Items.Count > 0)];
        bool every = groups.Length > 0 && groups.All(IsOpen);
        _fold.Text = every ? "모두 접기" : "모두 펼치기";
        _fold.Enabled = groups.Length > 0;
        ShowPanel();
    }

    private void FoldAll()
    {
        if (_session is null) return;
        ResultRow[] groups = [.. ResultTable.RowsOf(_session, _filter).Where(row => row.Items.Count > 0)];
        bool every = groups.All(IsOpen);
        foreach (ResultRow row in groups) _open[row.Scenario.Id] = !every;
        DrawGrid();
    }

    private void ShowPanel()
    {
        if (_grid.Selected is not { Row: ResultRow row } line || _session is null) return;
        string? block = BlockOf(_session);
        if (line.Item is ResultItem item) _panel.ShowItem(row, item, block, () => ChartAsked?.Invoke(item.Run, item.Position - 1));
        else if (row.Runs.Count == 0) _panel.ShowNotRun(row.Scenario, block, () => ScenarioAsked?.Invoke(row.Scenario));
        else
        {
            int round = RoundOf(row);
            RunRecord run = row.Runs[round];
            int position = Math.Max(0, run.Plan.Visible.ToList().FindIndex(index => run.Of(index)?.Result is StepResult.Fail or StepResult.Stopped or StepResult.Unchecked));
            _panel.ShowRun(row, round, block, () => ChartAsked?.Invoke(run, position));
        }

        _panelScroll.PerformLayout();
        _panelScroll.ScrollOffset = Point.Empty;
    }

    private int RoundOf(ResultRow row) => Math.Clamp(_round ?? row.Runs.Count - 1, 0, row.Runs.Count - 1);

    private void Field(TextFieldWidget input, Action<string> set) => input.TextChanged += (_, _) =>
    {
        if (_filling || _session is null) return;
        set(input.Text);
        Edited?.Invoke(_session);
    };

    private TableLayoutPanel BuildSide()
    {
        var side = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        side.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        side.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        side.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var makers = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(16, 12, 12, 0) };
        makers.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        makers.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _newSession.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _import.Margin = Padding.Empty;
        makers.Controls.Add(_newSession, 0, 0);
        makers.Controls.Add(_import, 1, 0);
        side.Controls.Add(makers, 0, 0);
        var title = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 12, 0, 4) };
        title.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        title.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _delete.Margin = new Padding(0, 0, 12, 0);
        title.Controls.Add(_listTitle, 0, 0);
        title.Controls.Add(_delete, 1, 0);
        side.Controls.Add(title, 0, 1);
        side.Controls.Add(_find, 0, 2);
        side.Controls.Add(_sessions, 0, 3);
        return side;
    }

    private TableLayoutPanel BuildMain()
    {
        _main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _main.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _main.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < 4; row++) _main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _main.Controls.Add(_name, 0, 0);
        _main.Controls.Add(_verdict, 1, 0);
        _main.SetColumnSpan(_verdict, 2);
        _main.Controls.Add(_last, 0, 1);
        _main.SetColumnSpan(_last, 3);

        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        foreach ((string caption, TextFieldWidget input, int column) in new[] { ("설비 번호", _equipment, 0), ("시험자", _tester, 1), ("메모", _memo, 2) })
        {
            var field = new CaptionedInput(caption, input) { Margin = new Padding(0, 0, column < 2 ? 12 : 0, 0) };
            _inputs.Add(field);
            _fields.Controls.Add(field, column, 0);
        }

        PlaceInputs();
        _main.Controls.Add(_fields, 0, 2);
        _main.SetColumnSpan(_fields, 3);
        _filters.Anchor = AnchorStyles.Left;
        _main.Controls.Add(_filters, 0, 3);
        _main.SetColumnSpan(_filters, 2);
        _main.Controls.Add(_fold, 2, 3);
        _main.Controls.Add(_grid, 0, 4);
        _main.SetColumnSpan(_grid, 3);
        return _main;
    }

    private TableLayoutPanel BuildEmpty()
    {
        _empty.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _empty.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        _empty.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _empty.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        _toScenario.Anchor = AnchorStyles.Top;
        _empty.Controls.Add(_emptyNote, 0, 0);
        _empty.Controls.Add(_toScenario, 0, 1);
        _toScenario.Margin = new Padding(0, 16, 0, 0);
        return _empty;
    }
}
