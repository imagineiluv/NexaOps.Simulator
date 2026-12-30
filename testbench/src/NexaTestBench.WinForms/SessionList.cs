using System.ComponentModel;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>시험 기록 목록. 새로 만든 기록을 위에 두고 이름 옆에 전체 결과를 적는다.</summary>
internal sealed class SessionList : TreeListWidget
{
    private RunSession[] _sessions = [];
    private ResultTally[] _tallies = [];
    private bool _showing;

    private const int OneLine = 36, TwoLines = 54, TextLeft = 16;

    public SessionList()
    {
        AccessibleName = "시험 기록";
        ColumnHeadersVisible = false;
        CellBorderStyle = DataGridViewCellBorderStyle.None;
        ScrollBars = ScrollBars.Vertical;
        (StandardTab, ThemedScrollBars, ReadOnly, MultiSelect) = (true, true, true, false);
        RowFocus.Watch(this);
        AddFillColumn("이름", "이름");
        AddTextColumn("결과", "결과", 96).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
    }

    /// <summary>사용자가 기록을 골랐을 때 알린다.</summary>
    public event EventHandler? SessionSelected;

    [Browsable(false)]
    public RunSession? Selected => CurrentCellAddress.Y is >= 0 and int row && row < _sessions.Length ? _sessions[row] : null;

    public void Show(IReadOnlyList<RunSession> sessions, RunSession? selected)
    {
        _showing = true;
        (_sessions, _tallies) = ([.. sessions], [.. sessions.Select(ResultTable.TallyOf)]);
        TreeRows = [.. _sessions.Select((session, index) => new TreeListRowItem(session.Name, [session.FullName, _tallies[index].OverallText]))];
        int pick = Array.IndexOf(_sessions, selected);
        // 보는 기록이 목록에 없으면 아무것도 고르지 않는다. 첫 줄이 골라져 있으면 눌러도 열리지 않는다.
        CurrentCell = pick >= 0 ? this[0, pick] : null;
        if (pick < 0) ClearSelection();
        AutoResizeColumn(1, DataGridViewAutoSizeColumnMode.AllCells);
        // 이름 아래에 적을 것이 생기거나 없어지면 줄의 높이가 달라진다.
        if (_sessions.Length > 0) UpdateRowHeightInfo(0, updateToEnd: true);
        Invalidate();
        _showing = false;
    }

    protected override void OnCurrentCellChanged(EventArgs e)
    {
        base.OnCurrentCellChanged(e);
        if (!_showing && Selected is not null) SessionSelected?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnCellFormatting(DataGridViewCellFormattingEventArgs e)
    {
        base.OnCellFormatting(e);
        if (e.CellStyle is not { } style || e.RowIndex < 0 || e.RowIndex >= _tallies.Length) return;
        style.Font = MainWindow.TextFont;
        if (e.ColumnIndex != 1) return;
        // 정상은 흐리게, 사람이 볼 것만 색으로 적는다.
        style.Font = MainWindow.CaptionFont;
        style.ForeColor = _tallies[e.RowIndex].Overall == RunVerdict.Fail ? Palette.Danger : Palette.MutedText;
        // 고대비에서는 고른 줄의 바탕이 진해 색 글자가 읽히지 않는다.
        if (!Palette.IsHighContrast) style.SelectionForeColor = style.ForeColor;
        style.Alignment = DataGridViewContentAlignment.MiddleRight;
    }

    /// <summary>이름 아래에 설비 번호와, 가져온 기록이면 그 사실을 흐리게 적는다.</summary>
    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        base.OnCellPainting(e);
        if (e.Handled || e.ColumnIndex != 0 || e.RowIndex < 0 || e.RowIndex >= _sessions.Length || e.Graphics is not { } graphics || e.CellStyle is not { } style) return;
        RunSession session = _sessions[e.RowIndex];
        bool selected = (e.State & DataGridViewElementStates.Selected) != 0, two = session.Detail.Length > 0;
        Color color = selected ? style.SelectionForeColor : style.ForeColor;
        int left = LogicalToDeviceUnits(TextLeft), middle = e.CellBounds.Height / 2;
        var name = new Rectangle(e.CellBounds.X + left, e.CellBounds.Y, e.CellBounds.Width - left, e.CellBounds.Height);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        e.PaintBackground(e.CellBounds, selected);
        if (two)
        {
            var below = new Rectangle(name.X, name.Y + middle, name.Width, name.Height - middle);
            name.Height = middle;
            TextRenderer.DrawText(graphics, session.Detail, MainWindow.CaptionFont, below, Palette.IsHighContrast ? color : Palette.MutedText, flags | TextFormatFlags.Top);
        }

        TextRenderer.DrawText(graphics, session.Name, MainWindow.TextFont, name, color, flags | (two ? TextFormatFlags.Bottom : TextFormatFlags.VerticalCenter));
        e.Handled = true;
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
        e.Height = LogicalToDeviceUnits(e.RowIndex >= 0 && e.RowIndex < _sessions.Length && _sessions[e.RowIndex].Detail.Length > 0 ? TwoLines : OneLine);
    }
}
