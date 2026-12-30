using System.ComponentModel;
using System.Globalization;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Traces;

namespace NexaTestBench.WinForms;

/// <summary>통신 로그와 시작할 시점을 골라 재생 시나리오를 만드는 창. 파일만 읽고 쓰며 아무 데도 연결하지 않는다.</summary>
internal sealed class ReplayWindow : Form
{
    /// <summary>안내에 적을 최대 줄 수. 넘으면 몇 건을 뺐는지 적는다.</summary>
    private const int MaximumNotes = 6;

    private const string Make = "시나리오 만들기", Making = "만드는 중";

    private readonly Profile _profile;
    private readonly TestMode _mode;
    private readonly string _id;
    private readonly ThemeController _theme;
    private readonly TraceWindow.Side _log;
    private readonly ButtonWidget _make, _save;
    private readonly StatusTextWidget _summary = new() { AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 8, 0) };
    private readonly NoticeLabelWidget _notice = new() { Dock = DockStyle.Top, Visible = false, AccessibleName = "안내" };
    private readonly DataGridWidget _grid = new()
    {
        Dock = DockStyle.Fill, AccessibleName = "시작 시점", ReadOnly = true, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        StandardTab = true, ThemedScrollBars = true, ScrollBars = ScrollBars.Vertical, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
    };

    private IReadOnlyList<ReplayPoint> _points = [];
    private ReplayMaker? _maker;
    private string _told = string.Empty;
    private bool _busy, _filling;

    public ReplayWindow(Profile profile, TestMode mode, ThemeMode theme)
    {
        (_profile, _mode, _id, PickLogs, PickFile) = (profile, mode, ReplayMaker.FreeId(profile), ChooseLogs, ChooseFile);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        // 만든 시나리오는 이 시험 방식에서만 보인다.
        (Text, Icon) = ($"로그 재생 · {mode.Name}", MainWindow.AppIcon);
        Font = MainWindow.TextFont;
        ClientSize = new Size(1080, 640);
        MinimumSize = new Size(960, 460);
        StartPosition = FormStartPosition.CenterParent;
        (ShowInTaskbar, MinimizeBox) = (false, false);

        _grid.AddTextColumn("시작 시점", "시작 시점", 216).AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        _grid.AddFillColumn("바로 뒤", "바로 뒤에 오간 것");
        _grid.AddTextColumn("건수", "남은 건수", 112).AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            (column.SortMode, column.HeaderCell.Style.Font) = (DataGridViewColumnSortMode.NotSortable, MainWindow.CaptionFont);
            column.DefaultCellStyle.Padding = new Padding(10, 0, 10, 0);
        }

        _grid.Columns[2].DefaultCellStyle.Alignment = _grid.Columns[2].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.CellFormatting += (_, e) => Format(e);
        _grid.CurrentCellChanged += (_, _) => { if (!_filling) Clear(); };

        _log = new TraceWindow.Side("재생할 로그");
        _log.PickAsked += () => { if (PickLogs() is { Length: > 0 } paths) _ = TakeAsync(paths); };
        _log.Changed += Clear;
        _make = MainWindow.Command(Make, () => _ = MakeAsync(), longest: Make, ButtonWeight.Large);
        _save = MainWindow.Command("저장하고 열기", () => _ = SaveAsync(), weight: ButtonWeight.Large);
        ButtonWidget close = MainWindow.Command("닫기", Close, weight: ButtonWeight.Large);
        CancelButton = close;
        Controls.Add(_grid);
        Controls.Add(_notice);
        Controls.Add(MainWindow.Band(DockStyle.Top, 52, ChromeEdge.Bottom, stretched: 1, _log.Controls));
        Controls.Add(MainWindow.Band(DockStyle.Bottom, MainWindow.FootHeight, ChromeEdge.Top, stretched: 0, _summary, _make, _save, close));
        _summary.Anchor = _log.Shown.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        // 글자 칸은 바라는 높이를 줄여 말해 가운데에 두면 낮게 앉는다. 위에 붙이고 단추와 같은 여백을 준다.
        foreach (TextFieldWidget time in new[] { _log.Since, _log.Until }) (time.Anchor, time.Margin) = (AnchorStyles.Left | AnchorStyles.Top, new Padding(0, 7, 8, 0));
        ResumeLayout(performLayout: true);

        _theme = new ThemeController(this, theme) { Profile = WidgetThemeProfiles.IndustrialPrecision };
        Clear();
    }

    /// <summary>로그 파일을 고르는 방법. 그만두면 null을 돌려준다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<string[]?> PickLogs { get; set; }

    /// <summary>새 프로필을 저장할 파일을 고르는 방법. 처음 이름을 받아 고른 경로를, 그만두면 null을 돌려준다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<string, string?> PickFile { get; set; }

    /// <summary>저장한 프로필. 저장하지 않고 닫았으면 null.</summary>
    internal string? SavedPath { get; private set; }

    /// <summary>프로필 옆에 복사한 상태 파일. 상태 사본 없이 만들었으면 null.</summary>
    internal string? StatePath { get; private set; }

    /// <summary>만든 시나리오의 번호.</summary>
    internal string ScenarioId => _id;

    internal ReplayDraft? Draft { get; private set; }
    internal TraceWindow.Side Log => _log;
    internal DataGridWidget Grid => _grid;
    internal ButtonWidget MakeButton => _make;
    internal ButtonWidget SaveButton => _save;
    internal bool Busy => _busy;
    internal string SummaryText => _summary.Text;
    internal string NoticeText => _notice.Visible ? _told : string.Empty;

    private ReplayPoint? Point => _grid.CurrentCellAddress.Y is >= 0 and int row && row < _points.Count ? _points[row] : null;

    protected override void Dispose(bool disposing)
    {
        if (disposing) _theme.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _log.Pick.Select();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        // 저장하는 도중에 닫으면 파일이 생겼는지 알 수 없다.
        if (_busy && _maker is not null && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
    }

    /// <summary>고른 로그를 읽어 시작할 수 있는 시점을 보인다. 읽는 동안 창은 멈추지 않는다.</summary>
    internal async Task TakeAsync(string[] paths)
    {
        if (_busy) return;
        Fill([]);
        _log.Take(paths);
        Lock(true, "로그를 읽는 중");
        (IReadOnlyList<ReplayPoint> points, string? problem) = await Task.Run(() => ReplayPoint.Find(_profile, _mode, paths, TimeZoneInfo.Local));
        if (IsDisposed) return;
        Lock(false);
        Fill(points);
        Clear();
        if (problem is not null) Notice(problem, VisualTone.Warning);
        else if (points.Count == 1) Notice("상태 사본 없음. 글라스 위치와 남은 작업은 시험 전에 직접 맞춤.\nIndexer는 field-config.json의 WireTrace에서 StateCopies를 켜면 로그 옆에 남김.", VisualTone.Info);
        _grid.Select();
    }

    /// <summary>고른 시점부터의 로그를 시나리오로 바꿔 무엇이 달라지는지 보인다. 아직 저장하지 않는다.</summary>
    internal async Task MakeAsync()
    {
        if (!_make.Enabled || Point is not ReplayPoint point) return;
        Clear();
        _make.Text = Making;
        Lock(true, "로그를 시나리오로 바꾸는 중");
        TraceSide side = _log.Value;
        var options = new ReplayOptions { Id = _id, Name = point.Copy is StateCopy copy ? $"로그 재생 {TimeOf(copy.At, "MM-dd HH:mm:ss")}" : "로그 재생" };
        (ReplayMaker? maker, ReplayDraft? draft, string? problem) = await Task.Run(() => ReplayMaker.Try(_profile, _mode, side, point.Copy, options, DateTimeOffset.Now, TimeZoneInfo.Local));
        if (IsDisposed) return;
        Lock(false);
        Clear();
        if (draft is null) Notice(problem!, VisualTone.Danger);
        else Show(maker!, draft);
    }

    /// <summary>새 프로필로 저장하고 닫는다. 저장하지 못했으면 사유를 보이고 창을 그대로 둔다.</summary>
    internal async Task SaveAsync()
    {
        if (!_save.Enabled || _maker is not ReplayMaker maker) return;
        if (PickFile($"{_profile.Id}-재생-{DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.json") is not string path) return;
        string before = _summary.Text;
        Lock(true, "저장하는 중");
        string? problem = await Task.Run(() => maker.TrySave(path));
        if (IsDisposed) return;
        Lock(false, before);
        if (problem is not null)
        {
            Notice(problem, VisualTone.Danger);
            return;
        }

        (SavedPath, StatePath) = (path, maker.Copy is null ? null : ReplayMaker.StateOf(path));
        DialogResult = DialogResult.OK;
        Close();
    }

    private void Fill(IReadOnlyList<ReplayPoint> points)
    {
        _filling = true;
        _points = points;
        _grid.Rows.Clear();
        foreach (ReplayPoint point in points)
            _grid.Rows.Add(point.Copy is null ? "상태 사본 없이 시작" : TimeOf(point.Copy.At, "yyyy-MM-dd HH:mm:ss.fff"), point.Left == 0 ? "오간 것 없음" : point.NextText, point.Left?.ToString("N0", CultureInfo.InvariantCulture) ?? string.Empty);
        if (points.Count > 0) _grid.CurrentCell = _grid[0, 0];
        _filling = false;
    }

    /// <summary>고른 것이 바뀌면 앞에서 만든 것을 버린다. 다른 시점의 시나리오를 저장하지 않게 한다.</summary>
    private void Clear()
    {
        if (_busy) return;
        (_maker, Draft) = (null, null);
        _notice.Visible = false;
        _make.Text = Make;
        (_summary.Text, _summary.Tone) = (_log.Value.Places.Count == 0 ? "재생할 통신 로그 필요" : Point is null ? string.Empty : "시작할 시점을 고른 뒤 시나리오 만들기", VisualTone.Neutral);
        ShowButtons();
    }

    private void Lock(bool busy, string? told = null)
    {
        _busy = busy;
        _log.Locked = busy;
        _grid.Enabled = !busy;
        if (told is not null) (_summary.Text, _summary.Tone) = (told, VisualTone.Neutral);
        ShowButtons();
    }

    /// <summary>먼저 누를 단추만 진하게 보이고 Enter로 누르게 한다.</summary>
    private void ShowButtons()
    {
        bool made = Draft is not null;
        _make.Enabled = !_busy && Point is not null;
        _save.Enabled = !_busy && made;
        (_make.Variant, _save.Variant) = made ? (ButtonVariant.Secondary, ButtonVariant.Primary) : (ButtonVariant.Primary, ButtonVariant.Secondary);
        AcceptButton = made ? _save : _make;
        // 상태 사본에서 시작하면 로그도 사본을 만든 때부터 본다.
        _log.Since.Enabled = !_busy && Point?.Copy is null;
    }

    private void Show(ReplayMaker maker, ReplayDraft draft)
    {
        (_maker, Draft) = (maker, draft);
        _summary.Text = $"{_id} · {draft.Steps:N0}단계 · 작업자 조작 {draft.Works:N0}번. 저장 전";
        _summary.Tone = null;
        string[] notes =
        [
            .. draft.IsPartial ? [ReplayDraft.PartialMeans] : Array.Empty<string>(),
            .. maker.OnlineUnknown ? [ReplayDraft.OnlineUnknown] : Array.Empty<string>(),
            .. draft.Notes.OrderByDescending(note => note.Blocks).Select(note => note.Text),
        ];
        ShowButtons();
        if (notes.Length == 0) return;
        string rest = notes.Length > MaximumNotes ? $"\n외 {notes.Length - MaximumNotes:N0}건" : string.Empty;
        Notice(string.Join('\n', notes.Take(MaximumNotes)) + rest, draft.IsPartial || maker.OnlineUnknown ? VisualTone.Warning : VisualTone.Info);
    }

    private void Notice(string text, VisualTone tone)
    {
        _told = text;
        int room = ClientSize.Width - _notice.Padding.Horizontal - LogicalToDeviceUnits(16);
        string[] lines = [.. text.Split('\n').SelectMany(line => CompareGrid.Split(line, _notice.Font, room))];
        (_notice.Text, _notice.Tone) = (string.Join('\n', lines), tone);
        _notice.Height = (lines.Length * _notice.Font.Height) + LogicalToDeviceUnits(12);
        _notice.Visible = true;
    }

    private string[]? ChooseLogs()
    {
        using var dialog = new OpenFileDialog { Title = "재생할 로그 고르기", Filter = TraceWindow.LogFilter, Multiselect = true };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileNames : null;
    }

    private string? ChooseFile(string name)
    {
        // 있는 파일에는 쓰지 않으므로 덮어쓸지 묻지 않는다.
        // 상태 파일에는 LOT, 글라스, 작업자 ID가 들어 있다. 클라우드와 맞추는 문서 폴더가 아니라 로그가 있는 폴더에서 시작한다.
        using var dialog = new SaveFileDialog { Title = "재생 프로필 저장", Filter = MainWindow.FileFilter, FileName = name, OverwritePrompt = false, InitialDirectory = SaveFolder };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    /// <summary>저장할 곳을 고르기 시작하는 폴더.</summary>
    internal string SaveFolder => Path.GetDirectoryName(Path.GetFullPath(_log.Value.Places[0]))!;

    private void Format(DataGridViewCellFormattingEventArgs e)
    {
        if (e.CellStyle is not { } style || e.RowIndex < 0 || e.RowIndex >= _points.Count) return;
        style.Font = MainWindow.TextFont;
        WidgetPalette palette = _theme.Profile.Resolve(_theme.Mode);
        if (e.ColumnIndex == 0) return;
        style.ForeColor = palette.MutedText;
        // 고대비에서는 고른 줄의 바탕이 진해 색 글자가 읽히지 않는다.
        if (!palette.IsHighContrast) style.SelectionForeColor = style.ForeColor;
    }

    private static string TimeOf(DateTimeOffset at, string form) => at.ToLocalTime().ToString(form, CultureInfo.InvariantCulture);
}
