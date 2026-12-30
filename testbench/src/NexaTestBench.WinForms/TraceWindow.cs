using System.ComponentModel;
using System.Globalization;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Traces;

namespace NexaTestBench.WinForms;

/// <summary>정상이던 때의 통신 로그와 시험한 로그를 고르고, 다른 점을 보이는 창. 파일만 읽고 아무 데도 연결하지 않는다.</summary>
internal sealed class TraceWindow : Form
{
    /// <summary>표에 담을 최대 줄 수. 넘으면 앞의 것부터 담고 몇 건을 뺐는지 적는다.</summary>
    internal const int MaximumLines = 1000;

    internal const string LogFilter = "로그 파일 (*.jsonl;*.log;*.txt)|*.jsonl;*.log;*.txt|모든 파일 (*.*)|*.*";

    private const string NoLog = "고른 파일 없음";

    private readonly Profile _profile;
    private readonly TestMode _mode;
    private readonly ThemeController _theme;
    private readonly Side _base, _test;
    private readonly ButtonWidget _compare, _report;
    private readonly StatusTextWidget _summary = new() { AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 8, 0) };
    private readonly NoticeLabelWidget _notice = new() { Dock = DockStyle.Top, Visible = false, AccessibleName = "안내" };
    private readonly DataGridWidget _grid = new()
    {
        Dock = DockStyle.Fill, AccessibleName = "다른 점", ReadOnly = true, MultiSelect = false, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells,
        StandardTab = true, ThemedScrollBars = true, ScrollBars = ScrollBars.Vertical, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
    };

    private TraceLine[] _lines = [];

    /// <param name="test">시험 로그에 먼저 넣어 둘 파일과 그 이름. 결과 화면에서 고른 시험에 남긴 기록이 없으면 null.</param>
    public TraceWindow(Profile profile, TestMode mode, (string Path, string Name)? test, ThemeMode theme)
    {
        (_profile, _mode, PickLogs) = (profile, mode, ChooseLogs);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        (Text, Icon) = ("로그 비교", MainWindow.AppIcon);
        Font = MainWindow.TextFont;
        ClientSize = new Size(1080, 640);
        MinimumSize = new Size(960, 460);
        StartPosition = FormStartPosition.CenterParent;
        (ShowInTaskbar, MinimizeBox) = (false, false);

        foreach ((string name, int width) in new[] { ("결과", 96), ("시각", 128) }) _grid.AddTextColumn(name, name, width).AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        _grid.AddFillColumn("다른 점", "다른 점");
        _grid.AddTextColumn("로그 위치", "로그 위치", 288).AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            (column.DefaultCellStyle.WrapMode, column.DefaultCellStyle.Padding) = (DataGridViewTriState.True, new Padding(10, 7, 0, 7));
            (column.HeaderCell.Style.Font, column.HeaderCell.Style.WrapMode) = (MainWindow.CaptionFont, DataGridViewTriState.False);
            // 칸에 맞춰 줄을 나눈 글이 아니라 원래 글을 복사한다. 경로에 줄 바꿈이 들어가면 붙여 넣어 쓸 수 없다.
            _grid.SetColumnCopyValue(column.Name, GridCopyValueKind.Raw);
        }

        _grid.CellFormatting += (_, e) => Format(e);
        (_base, _test) = (new Side("기준 로그"), new Side("시험 로그"));
        foreach (Side side in new[] { _base, _test })
        {
            side.PickAsked += () => { if (PickLogs(side.Name) is { Length: > 0 } paths) side.Take(paths); };
            side.Changed += Clear;
        }

        _compare = MainWindow.Command("비교", () => _ = CompareAsync(), longest: "비교 중", ButtonWeight.Large);
        _compare.Variant = ButtonVariant.Primary;
        _report = MainWindow.Command("보고서 보기", OpenReport, weight: ButtonWeight.Large);
        ButtonWidget close = MainWindow.Command("닫기", Close, weight: ButtonWeight.Large);
        (AcceptButton, CancelButton) = (_compare, close);
        Controls.Add(_grid);
        Controls.Add(_notice);
        Controls.Add(MainWindow.Band(DockStyle.Top, 52, ChromeEdge.Bottom, stretched: 1, _test.Controls));
        Controls.Add(MainWindow.Band(DockStyle.Top, 52, ChromeEdge.Bottom, stretched: 1, _base.Controls));
        Controls.Add(MainWindow.Band(DockStyle.Bottom, MainWindow.FootHeight, ChromeEdge.Top, stretched: 0, _summary, _report, _compare, close));
        _summary.Anchor = _base.Shown.Anchor = _test.Shown.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        // 글자 칸은 바라는 높이를 줄여 말해 가운데에 두면 낮게 앉는다. 위에 붙이고 단추와 같은 여백을 준다.
        foreach (TextFieldWidget time in new[] { _base.Since, _base.Until, _test.Since, _test.Until }) (time.Anchor, time.Margin) = (AnchorStyles.Left | AnchorStyles.Top, new Padding(0, 7, 8, 0));
        ResumeLayout(performLayout: true);

        _theme = new ThemeController(this, theme) { Profile = WidgetThemeProfiles.IndustrialPrecision };
        if (test is { } known) _test.Take([known.Path], known.Name);
        Clear();
    }

    /// <summary>로그 파일을 고르는 방법. 어느 쪽 로그인지 받아 고른 경로를, 그만두면 null을 돌려준다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<string, string[]?> PickLogs { get; set; }

    /// <summary>보고서를 저장하고 여는 방법. HTML을 받아 아래에 보일 글을, 그만두면 null을 돌려준다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<string, string?> SaveReport { get; set; } = _ => null;

    internal TraceComparison? Comparison { get; private set; }
    internal Side Base => _base;
    internal Side Test => _test;
    internal DataGridWidget Grid => _grid;
    internal ButtonWidget CompareButton => _compare;
    internal ButtonWidget ReportButton => _report;
    internal string SummaryText => _summary.Text;
    internal string NoticeText => _notice.Visible ? _notice.Text : string.Empty;

    protected override void Dispose(bool disposing)
    {
        if (disposing) _theme.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _base.Pick.Select();
    }

    /// <summary>두 로그를 읽어 비교하고 결과를 보인다. 읽는 동안 창은 멈추지 않는다.</summary>
    internal async Task CompareAsync()
    {
        if (!_compare.Enabled) return;
        Clear();
        (_compare.Enabled, _compare.Text, _summary.Text) = (false, "비교 중", "두 로그를 읽는 중");
        _base.Locked = _test.Locked = true;
        (TraceSide before, TraceSide after) = (_base.Value, _test.Value);
        (TraceComparison? result, string? problem) = await Task.Run(() => TraceSide.Compare(_profile, _mode, before, after, DateTimeOffset.Now, TimeZoneInfo.Local));
        if (IsDisposed) return;
        _base.Locked = _test.Locked = false;
        Clear();
        if (result is null) Notice(problem!, VisualTone.Danger);
        else Show(result);
    }

    /// <summary>고른 것이 바뀌면 앞의 결과를 지운다. 다른 로그의 결과로 알지 않게 한다.</summary>
    private void Clear()
    {
        (Comparison, _lines) = (null, []);
        _grid.Rows.Clear();
        _notice.Visible = _report.Enabled = false;
        (_compare.Text, _compare.Enabled) = ("비교", _base.Value.Places.Count > 0 && _test.Value.Places.Count > 0);
        (_summary.Text, _summary.Tone) = (_compare.Enabled ? "비교 준비됨" : "정상이던 때의 로그와 시험한 로그 필요", VisualTone.Neutral);
    }

    private void Show(TraceComparison result)
    {
        TraceLine[] all = [.. TraceReport.Table(result, TimeZoneInfo.Local)];
        (Comparison, _lines) = (result, [.. all.Take(MaximumLines)]);
        foreach (TraceLine line in _lines) _grid.Rows.Add(TraceText.NameOf(line.Verdict), line.At, line.Text, line.Place);
        _grid.ClearSelection();
        _report.Enabled = true;
        _summary.Text = TraceReport.Summary(result);
        _summary.Tone = result.Verdict switch { TraceVerdict.Different => VisualTone.Danger, TraceVerdict.Unknown => VisualTone.Warning, _ => null };
        string[] told =
        [
            .. TraceReport.NotCompared(result) is string silent ? [$"비교하지 않음: {silent}"] : Array.Empty<string>(),
            .. all.Length > _lines.Length ? [$"표에는 앞의 {MaximumLines:N0}건만 담음. 뒤에 {all.Length - _lines.Length:N0}건 더 있음."] : Array.Empty<string>(),
        ];
        if (told.Length > 0) Notice(string.Join('\n', told), VisualTone.Warning);
    }

    private void Notice(string text, VisualTone tone)
    {
        (_notice.Text, _notice.Tone) = (text, tone);
        _notice.Height = (text.Split('\n').Length * _notice.Font.Height) + LogicalToDeviceUnits(12);
        _notice.Visible = true;
    }

    private void OpenReport()
    {
        if (Comparison is null) return;
        if (SaveReport(TraceReport.Html(Comparison, _profile.Name, TimeZoneInfo.Local, DateTimeOffset.Now)) is string told) (_summary.Text, _summary.Tone) = (told, VisualTone.Neutral);
    }

    private string[]? ChooseLogs(string name)
    {
        using var dialog = new OpenFileDialog { Title = $"{name} 고르기", Filter = LogFilter, Multiselect = true };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileNames : null;
    }

    /// <summary>글을 칸에 들어가는 줄로 나누고 판정의 색을 입힌다.</summary>
    private void Format(DataGridViewCellFormattingEventArgs e)
    {
        if (e.CellStyle is not { } style || e.RowIndex < 0 || e.RowIndex >= _lines.Length) return;
        style.Font = MainWindow.TextFont;
        if (e.Value is string { Length: > 0 } text && _grid.Columns[e.ColumnIndex].Width - style.Padding.Horizontal - LogicalToDeviceUnits(8) is > 0 and int room)
            e.Value = string.Join('\n', CompareGrid.Split(text, style.Font, room));
        WidgetPalette palette = _theme.Profile.Resolve(_theme.Mode);
        Color? color = e.ColumnIndex switch
        {
            0 => _lines[e.RowIndex].Verdict switch
            {
                TraceVerdict.Different => palette.Danger,
                TraceVerdict.Unknown or TraceVerdict.Caution => palette.Warning,
                _ => palette.MutedText,
            },
            1 or 3 => palette.MutedText,
            _ => null,
        };
        if (color is Color known) style.ForeColor = style.SelectionForeColor = known;
    }

    /// <summary>한쪽 로그를 고르는 줄. 고른 파일과 볼 시각을 적는다.</summary>
    internal sealed class Side
    {
        private string[] _paths = [];

        public Side(string name)
        {
            Name = name;
            Shown = new() { Text = NoLog, Tone = VisualTone.Neutral, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 8, 0), AccessibleName = name };
            Pick = MainWindow.Command("파일 고르기", () => PickAsked?.Invoke());
            Pick.AccessibleName = $"{name} 파일 고르기";
            (Since, Until) = (Time("시작 시각"), Time("끝 시각"));
            Controls = [new StatusTextWidget { Text = name, Font = MainWindow.StrongFont, Margin = new Padding(0, 0, 8, 0) }, Shown, Pick, Since, Until];
        }

        public event Action? PickAsked;

        public event Action? Changed;

        public string Name { get; }
        public Control[] Controls { get; }
        public StatusTextWidget Shown { get; }
        public ButtonWidget Pick { get; }
        public TextFieldWidget Since { get; }
        public TextFieldWidget Until { get; }
        public TraceSide Value => new(_paths, Since.Text, Until.Text);

        public bool Locked
        {
            set => Pick.Enabled = Since.Enabled = Until.Enabled = !value;
        }

        /// <summary>볼 시각을 미리 적어 둔다. 사람이 고칠 수 있다.</summary>
        public void Between(DateTimeOffset? since, DateTimeOffset? until) => (Since.Text, Until.Text) = (TextOf(since), TextOf(until));

        private static string TextOf(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? string.Empty;

        /// <param name="shown">경로 대신 보일 이름.</param>
        public void Take(string[] paths, string? shown = null)
        {
            _paths = paths;
            Shown.Text = shown ?? (paths.Length == 1 ? paths[0] : $"{Path.GetFileName(paths[0])} 외 {paths.Length - 1}개");
            Shown.Tone = null;
            Changed?.Invoke();
        }

        private TextFieldWidget Time(string what)
        {
            var input = new TextFieldWidget { AccessibleName = $"{Name} {what}", PlaceholderText = what, Width = 196, Margin = new Padding(0, 0, 8, 0) };
            input.TextChanged += (_, _) => Changed?.Invoke();
            return input;
        }
    }
}
