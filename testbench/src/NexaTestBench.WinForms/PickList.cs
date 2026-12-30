using System.ComponentModel;
using NexaFramework.Design.WinForms;

namespace NexaTestBench.WinForms;

/// <summary>편집 창의 목록 한 줄.</summary>
/// <param name="Problems">고칠 곳의 수. 있으면 <paramref name="Detail"/> 대신 보인다.</param>
/// <param name="Inner">위 줄에 딸린 줄이라서 들여 적는다.</param>
internal sealed record PickRow(string Name, string Detail, int Problems = 0, bool Inner = false);

/// <summary>편집 창에서 고칠 것을 고르는 목록.</summary>
internal sealed class PickList : TreeListWidget
{
    private IReadOnlyList<PickRow> _rows = [];
    private bool _showing;

    public PickList(string name)
    {
        AccessibleName = name;
        ColumnHeadersVisible = false;
        CellBorderStyle = DataGridViewCellBorderStyle.None;
        ScrollBars = ScrollBars.Vertical;
        (StandardTab, ThemedScrollBars, ReadOnly, MultiSelect, ShowCellToolTips) = (true, true, true, false, true);
        RowFocus.Watch(this);
        AddFillColumn("이름", "이름");
        AddTextColumn("내용", "내용", 80).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
    }

    /// <summary>사람이 다른 줄을 골랐을 때 알린다.</summary>
    public event Action<int>? Picked;

    [Browsable(false)]
    public int Current => CurrentCellAddress.Y;

    internal IReadOnlyList<PickRow> Shown => _rows;

    /// <summary>줄을 보이고 하나를 고른다. 고른 것이 바뀌어도 알리지 않는다.</summary>
    public void Show(IReadOnlyList<PickRow> rows, int current)
    {
        _showing = true;
        if (!rows.SequenceEqual(_rows))
        {
            _rows = rows;
            TreeRows = [.. rows.Select((row, index) => new TreeListRowItem(index.ToString(System.Globalization.CultureInfo.InvariantCulture), [row.Name, DetailOf(row)]))];
            AutoResizeColumn(1, DataGridViewAutoSizeColumnMode.AllCells);
        }

        if (current >= 0 && current < rows.Count && current != Current) CurrentCell = this[0, current];
        Invalidate();
        _showing = false;
    }

    private static string DetailOf(PickRow row) => row.Problems > 0 ? $"고칠 곳 {row.Problems}" : row.Detail;

    protected override void OnCurrentCellChanged(EventArgs e)
    {
        base.OnCurrentCellChanged(e);
        if (!_showing && Current >= 0 && Current < _rows.Count) Picked?.Invoke(Current);
    }

    /// <summary>이름이 칸에서 잘리면 마우스를 올렸을 때 다 보인다.</summary>
    protected override void OnCellToolTipTextNeeded(DataGridViewCellToolTipTextNeededEventArgs e)
    {
        base.OnCellToolTipTextNeeded(e);
        if (e.ColumnIndex != 0 || e.RowIndex < 0 || e.RowIndex >= _rows.Count) return;
        PickRow row = _rows[e.RowIndex];
        int room = Columns[0].Width - (row.Inner ? LogicalToDeviceUnits(16) : Columns[0].InheritedStyle!.Padding.Horizontal);
        if (TextRenderer.MeasureText(row.Name, MainWindow.TextFont).Width > room) e.ToolTipText = row.Name;
    }

    protected override void OnCellFormatting(DataGridViewCellFormattingEventArgs e)
    {
        base.OnCellFormatting(e);
        if (e.CellStyle is not { } style || e.RowIndex < 0 || e.RowIndex >= _rows.Count) return;
        style.Font = MainWindow.TextFont;
        if (e.ColumnIndex == 0)
        {
            if (_rows[e.RowIndex].Inner) style.Padding = new Padding(LogicalToDeviceUnits(16), 0, 0, 0);
            return;
        }

        style.Font = MainWindow.CaptionFont;
        style.ForeColor = _rows[e.RowIndex].Problems > 0 ? Palette.Danger : Palette.MutedText;
        // 고대비에서는 고른 줄의 바탕이 진해 색 글자가 읽히지 않는다.
        if (!Palette.IsHighContrast) style.SelectionForeColor = style.ForeColor;
        style.Alignment = DataGridViewContentAlignment.MiddleRight;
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
        e.Height = LogicalToDeviceUnits(36);
    }
}
