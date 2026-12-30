using System.ComponentModel;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>시나리오를 묶음별로 보이는 목록. 묶음 제목은 고를 수 없다.</summary>
internal sealed class ScenarioList : TreeListWidget
{
    private const int LeastNumber = 64;

    private Scenario[] _scenarios = [];
    private Scenario?[] _rows = [];
    private RunVerdict?[] _verdicts = [];
    private bool _showing, _fitting;

    public ScenarioList()
    {
        AccessibleName = "시나리오";
        ColumnHeadersVisible = false;
        CellBorderStyle = DataGridViewCellBorderStyle.None;
        ScrollBars = ScrollBars.Vertical;
        ShowCellToolTips = true;
        StandardTab = true;
        ThemedScrollBars = true;
        RowFocus.Watch(this);
        AddTextColumn("번호", "번호", LeastNumber);
        AddFillColumn("이름", "이름").DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        DataGridViewColumn result = AddTextColumn("결과", "결과", 60);
        (result.MinimumWidth, result.Visible) = (24, false);
        // 이름이 들어갈 자리를 넓힌다. 이름 칸에 이미 여백이 있다.
        result.DefaultCellStyle.Padding = new Padding(0, 0, 4, 0);
    }

    /// <summary>사용자가 시나리오를 골랐을 때 알린다.</summary>
    public event EventHandler? ScenarioSelected;

    [Browsable(false)]
    public Scenario? Selected => CurrentCellAddress.Y is >= 0 and int row && row < _rows.Length ? _rows[row] : null;

    /// <summary>시험하는 동안 다른 시나리오를 고르지 못하게 한다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Locked { get; set; }

    /// <param name="verdictOf">시나리오의 마지막 결과. 시험한 적이 없으면 null.</param>
    public void Show(IEnumerable<Scenario> scenarios, Scenario selected, Func<Scenario, RunVerdict?> verdictOf)
    {
        // 사용자가 줄을 고르는 중에 줄을 다시 넣으면 고른 줄을 잃는다. 시나리오가 바뀌었을 때만 다시 넣는다.
        Scenario[] all = [.. scenarios];
        _showing = true;
        if (!_scenarios.SequenceEqual(all))
        {
            Fill(all);
            FitNumbers();
        }

        if (Selected != selected) CurrentCell = this[0, Array.IndexOf(_rows, selected)];
        _showing = false;

        RunVerdict?[] verdicts = [.. _rows.Select(scenario => scenario is null ? null : verdictOf(scenario))];
        if (verdicts.SequenceEqual(_verdicts)) return;
        _verdicts = verdicts;
        // 시험한 것이 없으면 칸을 비워 두지 않고 이름에 내준다.
        Columns[2].Visible = verdicts.Any(verdict => verdict is not null);
        AutoResizeColumn(2, DataGridViewAutoSizeColumnMode.AllCells);
        InvalidateColumn(2);
    }

    protected override void OnCellValueNeeded(DataGridViewCellValueEventArgs e)
    {
        base.OnCellValueNeeded(e);
        if (e.ColumnIndex == 2 && e.RowIndex < _verdicts.Length) e.Value = _verdicts[e.RowIndex] is RunVerdict verdict ? StepText.Of(verdict) : string.Empty;
    }

    private void Fill(Scenario[] scenarios)
    {
        var rows = new List<Scenario?>();
        var items = new List<TreeListRowItem>();
        foreach (IGrouping<string, Scenario> group in scenarios.GroupBy(scenario => scenario.Group ?? "시나리오"))
        {
            rows.Add(null);
            items.Add(new TreeListRowItem("묶음 " + group.Key, [group.Key, string.Empty, string.Empty]));
            foreach (Scenario scenario in group)
            {
                rows.Add(scenario);
                items.Add(new TreeListRowItem(scenario.Id, [scenario.Id, scenario.Name, string.Empty]));
            }
        }

        (_scenarios, _rows, _verdicts) = (scenarios, [.. rows], []);
        TreeRows = items;
    }

    // SelectionChanged는 지금 줄이 바뀌기 전에 올 수 있어 쓰지 않는다.
    protected override void OnCurrentCellChanged(EventArgs e)
    {
        base.OnCurrentCellChanged(e);
        if (!_showing && Selected is not null) ScenarioSelected?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnCellMouseDown(DataGridViewCellMouseEventArgs e)
    {
        if (!Locked && !IsTitle(e.RowIndex)) base.OnCellMouseDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Locked && e.KeyCode is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End)
        {
            e.Handled = true;
            return;
        }

        int now = CurrentCellAddress.Y, page = Math.Max(1, DisplayedRowCount(includePartialRow: false) - 1);
        (int start, int step)? move = e.Modifiers != Keys.None ? null : e.KeyCode switch
        {
            Keys.Up => (now - 1, -1),
            Keys.Down => (now + 1, 1),
            Keys.PageUp => (Math.Max(0, now - page), 1),
            Keys.PageDown => (Math.Min(_rows.Length - 1, now + page), -1),
            Keys.Home => (0, 1),
            Keys.End => (_rows.Length - 1, -1),
            _ => null,
        };
        // 기본 동작은 묶음 제목에도 멈추므로 쓰지 않는다.
        if (move is null)
        {
            base.OnKeyDown(e);
            return;
        }

        e.Handled = true;
        (int row, int direction) = move.Value;
        while (IsTitle(row)) row += direction;
        if (row >= 0 && row < _rows.Length) CurrentCell = this[0, row];
    }

    protected override void OnCellFormatting(DataGridViewCellFormattingEventArgs e)
    {
        base.OnCellFormatting(e);
        if (e.CellStyle is not { } style || e.RowIndex < 0) return;
        style.Font = MainWindow.TextFont;
        if (e.ColumnIndex == 2 && e.RowIndex < _verdicts.Length && _verdicts[e.RowIndex] is RunVerdict verdict)
        {
            // 정상은 흐리게, 사람이 볼 것만 색으로 적는다.
            style.Font = MainWindow.CaptionFont;
            style.ForeColor = RunText.ToneOf(verdict) switch { VisualTone.Danger => Palette.Danger, VisualTone.Warning => Palette.Warning, _ => Palette.MutedText };
            // 고대비에서는 고른 줄의 바탕이 진해 색 글자가 읽히지 않는다.
            if (!Palette.IsHighContrast) style.SelectionForeColor = style.ForeColor;
        }

        if (e.ColumnIndex == 1 && e.RowIndex < _rows.Length && _rows[e.RowIndex] is Scenario scenario) (e.Value, e.FormattingApplied) = (Wrapped(scenario), true);
        if (e.ColumnIndex != 0) return;
        style.Font = WidgetTypography.Get(WidgetTextRole.Caption, WidgetTextWeight.Regular, WidgetTextFamily.Monospace);
        if (e.RowIndex != CurrentCellAddress.Y) style.ForeColor = Palette.MutedText;
    }

    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
        base.ScaleControl(factor, specified);
        FitNumbers();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitNumbers();
    }

    /// <summary>번호가 잘리지 않는 폭. 배율에 따라 글자 폭이 고르게 커지지 않아 글을 직접 잰다. 고른 줄은 굵게 그려 더 넓다.</summary>
    private void FitNumbers()
    {
        if (Columns.Count < 3) return;
        using var font = new Font(WidgetTypography.Get(WidgetTextRole.Caption, WidgetTextWeight.Regular, WidgetTextFamily.Monospace), FontStyle.Bold);
        // 칸에는 들여 쓴 빈칸까지 적혀 있어 칸의 글을 잰다.
        int text = 0;
        for (int row = 0; row < Math.Min(RowCount, _rows.Length); row++) if (!IsTitle(row)) text = Math.Max(text, TextRenderer.MeasureText(Convert.ToString(this[0, row].Value), font).Width);
        Columns[0].Width = Math.Max(LogicalToDeviceUnits(LeastNumber), text + Columns[0].InheritedStyle!.Padding.Horizontal);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        // 폭이 바뀌면 줄 높이를 다시 재므로 그 뒤에 본다.
        if (IsHandleCreated) BeginInvoke(KeepSelectedInView);
    }

    /// <summary>안내가 나오거나 창이 작아져 목록이 짧아져도 고른 시나리오가 가려지지 않게 한다.</summary>
    private void KeepSelectedInView()
    {
        int row = CurrentCellAddress.Y, room = DisplayRectangle.Height;
        if (IsDisposed || row < 0 || row >= RowCount || room < Rows[row].Height) return;
        if (GetRowDisplayRectangle(row, cutOverflow: true).Height >= Rows[row].Height) return;
        int first = row;
        for (int height = Rows[row].Height; first > 0 && height + Rows[first - 1].Height <= room; first--) height += Rows[first - 1].Height;
        FirstDisplayedScrollingRowIndex = first;
    }

    protected override bool ShowFocusCues => false;

    protected override void OnRowPostPaint(DataGridViewRowPostPaintEventArgs e)
    {
        base.OnRowPostPaint(e);
        RowFocus.Paint(this, e, Palette);
    }

    protected override void OnRowHeightInfoNeeded(DataGridViewRowHeightInfoNeededEventArgs e)
    {
        base.OnRowHeightInfoNeeded(e);
        e.Height = IsTitle(e.RowIndex) ? LogicalToDeviceUnits(40) : Math.Max(LogicalToDeviceUnits(36), NameHeight(e.RowIndex) + LogicalToDeviceUnits(14));
    }

    /// <summary>이름이 칸보다 길면 줄을 바꾼 높이. 앞 글자가 같은 이름이 많아 자르면 구별할 수 없다.</summary>
    private int NameHeight(int row)
    {
        if (row < 0 || row >= _rows.Length || _rows[row] is not Scenario scenario || Columns.Count < 2) return 0;
        // 이미 줄을 나눈 글이라 폭을 주지 않고 잰다. 폭을 주면 여백을 더 빼고 재서 줄이 하나 더 늘 수 있다.
        return TextRenderer.MeasureText(Wrapped(scenario), MainWindow.TextFont, Size.Empty, TextFormatFlags.NoPrefix).Height;
    }

    // 표는 여백 안쪽에도 몇 점을 더 비우고 글을 쓴다.
    private int NameWidth => Columns[1].Width - Columns[1].InheritedStyle!.Padding.Horizontal - LogicalToDeviceUnits(8);

    /// <summary>띄어 쓴 곳에서 줄을 바꾼 이름. 그대로 두면 한글은 낱말 가운데에서 끊긴다.</summary>
    private string Wrapped(Scenario scenario) => NameWidth <= 0 ? scenario.Name : KeepAllText.Wrap(scenario.Name, MainWindow.TextFont, NameWidth);

    protected override void OnColumnWidthChanged(DataGridViewColumnEventArgs e)
    {
        base.OnColumnWidthChanged(e);
        if (e.Column.Index != 1 || _fitting || !IsHandleCreated) return;
        // 폭을 맞추는 동안에는 줄 높이를 바꿀 수 없어 다 맞춘 뒤에 다시 잰다.
        _fitting = true;
        BeginInvoke(() =>
        {
            _fitting = false;
            if (!IsDisposed && RowCount > 0) UpdateRowHeightInfo(0, updateToEnd: true);
        });
    }

    /// <summary>묶음 제목은 두 칸에 걸쳐 적는다. 칸마다 자기 부분만 그린다.</summary>
    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        if (!IsTitle(e.RowIndex) || e.Graphics is null)
        {
            base.OnCellPainting(e);
            return;
        }

        Rectangle row = GetRowDisplayRectangle(e.RowIndex, cutOverflow: false);
        Padding padding = e.CellStyle!.Padding;
        int left = LogicalToDeviceUnits(16);
        var title = new Rectangle(row.X + left, row.Y, row.Width - left - padding.Right, row.Height - LogicalToDeviceUnits(6));
        using var fill = new SolidBrush(RowFill);
        using Region clip = e.Graphics.Clip;
        e.Graphics.SetClip(e.CellBounds, System.Drawing.Drawing2D.CombineMode.Intersect);
        e.Graphics.FillRectangle(fill, e.CellBounds);
        TextRenderer.DrawText(e.Graphics, _rows[e.RowIndex + 1]!.Group ?? "시나리오", MainWindow.CaptionFont, title, Palette.MutedText,
            TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping);
        e.Graphics.Clip = clip;
        e.Handled = true;
    }

    private bool IsTitle(int row) => row >= 0 && row < _rows.Length && _rows[row] is null;
}
