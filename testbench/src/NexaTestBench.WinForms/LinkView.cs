using System.Globalization;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.WinForms;

/// <summary>연결 화면. 연결 그림, 연결 기록, 지금 신호, 고른 연결의 설정을 보인다.</summary>
internal sealed class LinkView : ScaledSplitter
{
    private readonly LinkDesk _desk;
    private readonly Func<LinkItem, LinkHold> _holdOf;
    private readonly SequenceChartWidget _map = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "연결 그림", Columns = LinkChart.Columns };
    private readonly StatusTextWidget _empty = new() { Tone = VisualTone.Neutral, Margin = new Padding(16), Text = "이 프로필에는 연결이 없습니다. 프로필의 links에 적으세요." };
    private readonly DataGridWidget _log = new()
    {
        Dock = DockStyle.Fill, Margin = new Padding(6, 0, 8, 0), AccessibleName = "연결 기록", ColumnHeadersVisible = false, ReadOnly = true, MultiSelect = true, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells,
        ShowCellToolTips = true, StandardTab = true, ThemedScrollBars = true, ScrollBars = ScrollBars.Vertical, CellBorderStyle = DataGridViewCellBorderStyle.None,
    };
    private readonly ButtonWidget _saveLog;
    private readonly SelectWidget _who = new() { AccessibleName = "기록을 볼 연결", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0), MouseWheelBehavior = MouseWheelBehavior.Never };
    private readonly TextFieldWidget _find = new() { AccessibleName = "연결 기록에서 찾기", PlaceholderText = "찾을 글자", Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TableLayoutPanel _search = new() { Dock = DockStyle.Top, Height = 36, Margin = new Padding(16, 4, 16, 4), ColumnCount = 2, RowCount = 1, Visible = false };
    private readonly StatusTextWidget _signalNote = new() { Tone = VisualTone.Neutral, Margin = new Padding(MainWindow.TextEdge, 0, 16, 0) };
    // 안쪽에 여백이 있어 더 띄우지 않아야 제목과 왼쪽 끝이 맞는다.
    private readonly LampBoardWidget _lamps = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 4, 0), AccessibleName = "지금 신호", ShowCardFrame = false };
    private readonly TableLayoutPanel _left = new() { Size = new Size(1100, 730), Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
    private readonly ScaledSplitter _low = new() { Size = new Size(1100, 400), Dock = DockStyle.Fill, Margin = new Padding(0, 3, 3, 3), SplitterWidth = 3, LeastPanel2 = 300, SplitRatio = 0.56 };
    private readonly LinkPanel _panel = new();
    private readonly ScrollViewportWidget _panelScroll = new() { Dock = DockStyle.Fill, AllowedScrollBars = ScrollBars.Vertical };

    private Profile? _profile;
    private TestMode? _mode;
    private IReadOnlyList<LinkItem> _items = [];
    private LinkLogEntry? _newest;
    private readonly System.Windows.Forms.Timer _soon = new() { Interval = 100 };
    private bool _filling, _behind;

    /// <param name="holdOf">연결을 바꾸지 못하게 막을지 알려 준다.</param>
    /// <param name="mayConnect">연결하기 전에 묻는다. 연결하지 않기로 했으면 false.</param>
    public LinkView(LinkDesk desk, Func<LinkItem, LinkHold> holdOf, Func<LinkItem, bool> mayConnect)
    {
        _panel.MayConnect = mayConnect;
        _holdOf = holdOf;
        _desk = desk;
        Size = new Size(1440, 730);
        Dock = DockStyle.Fill;
        SplitterWidth = 3;
        LeastPanel2 = 320;
        SplitRatio = 0.75;

        // 내용에 맞추는 칸은 줄이 하나 늘 때마다 모든 줄을 다시 잰다. 기록이 쌓이면 화면이 멈추므로 폭을 한 번만 정한다.
        _log.AddTextColumn("시각", "시각", 96).AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        _log.AddTextColumn("연결", "연결", 96).AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        _log.CellFormatting += (_, e) =>
        {
            if (e.CellStyle is not { } style) return;
            style.Font = MainWindow.TextFont;
            // 기록이 없다는 안내는 고른 줄처럼 보이지 않게 한다.
            if (_newest is null) (style.SelectionBackColor, style.SelectionForeColor) = (style.BackColor, style.ForeColor);
        };
        // 실패한 까닭과 확인할 것은 문장 끝에 있어 잘리면 안 된다.
        _log.AddFillColumn("내용", "내용").DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _log.Columns[2].DefaultCellStyle.Padding = new Padding(0, 4, 0, 4);
        _saveLog = MainWindow.Command("CSV로 저장", () => LogAsked?.Invoke(), weight: ButtonWeight.Soft);
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _saveLog.Margin = Padding.Empty;
        actions.Controls.AddRange([MainWindow.Command("기록 폴더 열기", () => FolderAsked?.Invoke(), weight: ButtonWeight.Soft), _saveLog]);
        _search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        _search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        _search.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _search.Controls.Add(_who, 0, 0);
        _search.Controls.Add(_find, 1, 0);
        _who.SelectedIndexChanged += (_, _) => Search();
        _find.TextChanged += (_, _) => Search();
        _low.Panel1.Controls.Add(Section("연결 기록", actions, _search, _log));
        _low.Panel2.Controls.Add(Section("지금 신호", null, _signalNote, _lamps));
        _low.Panel2.ClientSizeChanged += (_, _) =>
        {
            ShowSignalNote();
            ShowLamps();
        };

        _left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _left.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        _left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _left.Controls.Add(_map, 0, 0);
        _left.Controls.Add(_empty, 0, 1);
        _left.Controls.Add(_low, 0, 2);
        Panel1.Controls.Add(_left);
        _panelScroll.Content = _panel;
        Panel2.Controls.Add(_panelScroll);

        _soon.Tick += (_, _) =>
        {
            _soon.Stop();
            if (_behind) ShowLogSoon();
        };
        _map.StepSelected += (_, e) => { _map.CurrentIndex = e.Index; ShowPanel(); };
        _panel.SaveFailed += text => SaveFailed?.Invoke(text);
    }

    /// <summary>바꾼 설정을 이 PC에 저장하지 못했다.</summary>
    public event Action<string>? SaveFailed;

    /// <summary>연결 기록을 파일로 저장하라고 했을 때 알린다.</summary>
    public event Action? LogAsked;

    /// <summary>날마다 저장한 연결 기록의 폴더를 열라고 했을 때 알린다.</summary>
    public event Action? FolderAsked;

    /// <summary>찾는 조건에 맞는 연결 기록. 최근 것부터다.</summary>
    public IReadOnlyList<LinkLogEntry> Entries => _profile is null ? [] : [.. _desk.LogOf(_profile).Where(Matches)];

    /// <summary>기록을 걸러 일부만 보이는 중인지 알려 준다.</summary>
    public bool IsSearching => _who.SelectedIndex > 0 || _find.Text.Trim().Length > 0;

    internal DataGridWidget Log => _log;
    internal SelectWidget Who => _who;
    internal TextFieldWidget Find => _find;
    internal LinkPanel Detail => _panel;
    internal SequenceChartWidget Map => _map;
    internal LampBoardWidget Lamps => _lamps;

    /// <summary>프로그램이나 시험 방식이 바뀌었을 때 부른다. 쓰는 연결 가운데 첫째를 고른다.</summary>
    public void Show(Profile profile, TestMode mode)
    {
        (_profile, _mode, _items) = (profile, mode, _desk.ItemsOf(profile, mode));
        bool any = _items.Count > 0;
        _map.Visible = any;
        _empty.Visible = !any;
        _map.SetChart(LinkChart.Participants(profile, mode, _items), _items.Select(Row));
        _map.CurrentIndex = any ? Math.Max(0, _items.ToList().FindIndex(item => item.Setup.Role != LinkRole.None)) : -1;
        _left.RowStyles[0].Height = any ? _map.GetPreferredSize(new Size(_left.Width, 0)).Height : 0;
        _low.Panel2Collapsed = profile.Signals.Count == 0 || SignalItem is null;
        ShowNames();
        _newest = null;
        ShowSignalNote();
        ShowPanel();
        ShowChanges();
    }

    /// <summary>상태, 신호, 기록이 바뀌었을 때 부른다.</summary>
    public void ShowChanges()
    {
        if (_profile is null) return;
        for (int index = 0; index < _items.Count; index++) _map.UpdateStep(index, Row(_items[index]));
        if (Selected is LinkItem item) _panel.Show(_desk, item, _holdOf(item));
        ShowLamps();
        ShowLog();
    }

    /// <summary>기록이 늘었을 때 부른다. 메시지가 몰려도 화면이 멈추지 않게, 0.1초 안에 온 것은 모아서 한 번에 그린다.</summary>
    public void ShowLogSoon()
    {
        _behind = true;
        if (_profile is null || _soon.Enabled || !Visible) return;
        ShowLog();
        _soon.Start();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && _behind) ShowLogSoon();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _soon.Dispose();
        base.Dispose(disposing);
    }

    private LinkItem? Selected => _map.CurrentIndex is >= 0 and int index && index < _items.Count ? _items[index] : null;

    private LinkItem? SignalItem => _items.FirstOrDefault(item => item.Setup.Link.Signals && item.Setup.Role != LinkRole.None);

    private SequenceStep Row(LinkItem item) => LinkChart.Row(item, _desk.ProblemsOf(item).Count > 0);

    private void ShowPanel()
    {
        _panel.Show(_desk, Selected, Selected is LinkItem item ? _holdOf(item) : LinkHold.None);
        _panelScroll.PerformLayout();
        _panelScroll.ScrollOffset = Point.Empty;
    }

    private void ShowSignalNote()
    {
        string note = _profile?.SignalNote ?? string.Empty;
        int width = _low.Panel2.ClientSize.Width - _signalNote.Margin.Horizontal;
        _signalNote.Visible = note.Length > 0;
        if (note.Length > 0 && width > 0) _signalNote.Text = KeepAllText.WrapForLabel(note, _signalNote, width);
    }

    /// <summary>제목 아래에 차례로 놓고, 마지막 것이 남는 높이를 쓴다.</summary>
    /// <param name="action">제목 오른쪽에 둘 단추. 없으면 null.</param>
    private static TableLayoutPanel Section(string title, Control? action, params Control[] content)
    {
        var section = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = content.Length + 1 };
        section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        section.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading = new StatusTextWidget { Text = title, Font = MainWindow.StrongFont, Margin = new Padding(MainWindow.TextEdge, 12, 16, 8) };
        if (action is null) section.Controls.Add(heading, 0, 0);
        else
        {
            var head = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            action.Margin = new Padding(0, 8, 16, 4);
            head.Controls.Add(heading, 0, 0);
            head.Controls.Add(action, 1, 0);
            section.Controls.Add(head, 0, 0);
        }

        for (int row = 0; row < content.Length; row++)
        {
            section.RowStyles.Add(row == content.Length - 1 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            section.Controls.Add(content[row], 0, row + 1);
        }

        return section;
    }

    private void ShowLamps()
    {
        if (_profile is null || SignalItem is not LinkItem item) return;
        IReadOnlyDictionary<string, bool>? levels = item.Signals;
        LampBoardItem[] lamps = [.. _profile!.Signals.Select(signal =>
        {
            bool? on = levels?.TryGetValue(signal.Key, out bool level) == true ? level : null;
            return new LampBoardItem(signal.Key, on switch { true => "ON", false => "OFF", _ => "–" }, on == true ? VisualTone.Info : VisualTone.Neutral, on == true, address: signal.Value);
        })];
        int half = (lamps.Length + 1) / 2;
        // 두 칸으로 나누어 이름이 잘리면 한 칸으로 길게 보인다. 이름 옆에 상태와 여백이 들어갈 폭을 더한다.
        Font mono = WidgetTypography.Get(WidgetTextRole.Caption, WidgetTextWeight.Regular, WidgetTextFamily.Monospace);
        int needed = lamps.Length == 0 ? 0 : _profile.Signals.Max(signal => TextRenderer.MeasureText(signal.Key, mono).Width) + LogicalToDeviceUnits(76);
        // 칸의 폭이 막 바뀌었을 때 신호판은 아직 옛 크기이므로 칸의 폭으로 잰다.
        bool single = _low.Panel2.ClientSize.Width - _lamps.Margin.Horizontal < needed * 2;
        _lamps.SingleColumn = single;
        _lamps.LeftItems = single ? lamps : lamps[..half];
        _lamps.RightItems = single ? [] : lamps[half..];
    }

    /// <summary>고를 연결을 바꾼다. 같은 이름의 연결이 있으면 고른 것을 지킨다.</summary>
    private void ShowNames()
    {
        string? before = _who.SelectedIndex > 0 ? _who.Text : null;
        string[] names = ["모든 연결", .. _items.Where(item => item.Setup.Role != LinkRole.None).Select(item => item.Setup.Link.Name).Distinct(), LinkDesk.TesterName];
        _filling = true;
        _who.Items.Clear();
        _who.Items.AddRange(names);
        _who.SelectedIndex = Math.Max(0, Array.IndexOf(names, before));
        _filling = false;
        FitColumns();
    }

    private void FitColumns()
    {
        _log.Columns[0].Width = WidthOf("00:00:00");
        _log.Columns[1].Width = _who.Items.Cast<object>().Skip(1).Max(name => WidthOf(name.ToString()!));

        int WidthOf(string text) => TextRenderer.MeasureText(text, MainWindow.TextFont).Width + LogicalToDeviceUnits(16);
    }

    private void Search()
    {
        if (_filling || _profile is null) return;
        _newest = null;
        ShowLog();
    }

    private bool Matches(LinkLogEntry entry)
    {
        string text = _find.Text.Trim();
        return (_who.SelectedIndex <= 0 || entry.Who == _who.Text)
            && (text.Length == 0 || entry.Text.Contains(text, StringComparison.CurrentCultureIgnoreCase) || TimeOf(entry).Contains(text, StringComparison.Ordinal));
    }

    private static string TimeOf(LinkLogEntry entry) => entry.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private void ShowLog()
    {
        _behind = false;
        LinkLogEntry[] entries = [.. Entries];
        _saveLog.Enabled = entries.Length > 0;
        _search.Visible = IsSearching || entries.Length > 0;
        LinkLogEntry? newest = entries.FirstOrDefault();
        if (newest is not null && ReferenceEquals(newest, _newest)) return;
        // 고른 줄과 스크롤을 지키게 새 줄만 넣는다.
        int added = _newest is null ? -1 : Array.FindIndex(entries, entry => ReferenceEquals(entry, _newest));
        _newest = newest;
        bool top = _log.FirstDisplayedScrollingRowIndex <= 0, picked = _log.SelectedRows.Count > 0;
        if (added < 0)
        {
            (added, picked) = (0, false);
            // 한 줄씩 넣으면 줄마다 배치를 다시 하므로 한 번에 넣는다.
            _log.Rows.Clear();
            _log.Rows.AddRange(RowsOf(entries));
        }

        if (added > 0) _log.Rows.InsertRange(0, RowsOf(entries[..added]));
        while (_log.Rows.Count > entries.Length) _log.Rows.RemoveAt(_log.Rows.Count - 1);
        // 시각과 연결 칸이 비어 있으면 안내가 제목보다 안쪽에서 시작한다.
        _log.Columns[0].Visible = _log.Columns[1].Visible = entries.Length > 0;
        _log.Columns[2].DefaultCellStyle.Padding = new Padding(entries.Length > 0 ? 0 : LogicalToDeviceUnits(8), 4, 0, 4);
        if (entries.Length == 0) _log.Rows.Add(string.Empty, string.Empty, IsSearching ? "찾는 기록이 없습니다." : "아직 연결한 적이 없습니다.");
        if (picked) return;
        _log.ClearSelection();
        if (top && _log.DisplayedRowCount(includePartialRow: true) > 0) _log.FirstDisplayedScrollingRowIndex = 0;
    }

    private DataGridViewRow[] RowsOf(LinkLogEntry[] entries) => [.. entries.Select(entry =>
    {
        var row = new DataGridViewRow();
        row.CreateCells(_log, TimeOf(entry), entry.Who, entry.Text);
        return row;
    })];

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        if (_who.Items.Count > 1) FitColumns();
        if (_items.Count > 0) _left.RowStyles[0].Height = _map.GetPreferredSize(new Size(_left.Width, 0)).Height;
    }
}
