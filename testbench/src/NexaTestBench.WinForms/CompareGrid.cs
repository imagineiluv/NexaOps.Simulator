using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>기대한 값과 실제 값을 나란히 보이는 표. 다른 값만 빨갛게 적는다.</summary>
internal sealed class CompareGrid : DataGridWidget
{
    private const int RowPadding = 6, ColumnGap = 12;

    private IReadOnlyList<ValueCheck> _checks = [];

    public CompareGrid()
    {
        (AccessibleName, ReadOnly, TabStop) = ("기대한 값과 실제 값", true, false);
        (AllowUserToResizeColumns, AllowUserToResizeRows, ScrollBars) = (false, false, ScrollBars.None);
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        (AdvancedColumnHeadersBorderStyle.All, AdvancedColumnHeadersBorderStyle.Bottom) = (DataGridViewAdvancedCellBorderStyle.None, DataGridViewAdvancedCellBorderStyle.Single);
        foreach (string title in new[] { "항목", "기대", "실제" })
        {
            DataGridViewColumn column = AddTextColumn(title, title, 80);
            (column.AutoSizeMode, column.SortMode) = (DataGridViewAutoSizeColumnMode.None, DataGridViewColumnSortMode.NotSortable);
            (column.HeaderCell.Style.Font, column.HeaderCell.Style.Padding) = (MainWindow.CaptionFont, new Padding(0, 0, 1, 0));
        }

        DefaultCellStyle.WrapMode = DataGridViewTriState.True;
    }

    public void Show(IReadOnlyList<ValueCheck> checks)
    {
        _checks = checks;
        Rows.Clear();
        foreach (ValueCheck check in checks) Rows.Add(check.Name, check.Expected, check.Actual);
        ClearSelection();
    }

    /// <summary>폭에 맞춰 칸과 줄을 나누고, 스크롤하지 않고 다 보일 높이로 맞춘다.</summary>
    public void Fit(int width)
    {
        if (width <= 0 || _checks.Count == 0) return;
        int gap = LogicalToDeviceUnits(ColumnGap), names = Math.Min(_checks.Max(check => WidthOf(check.Name, MainWindow.TextFont)) + gap, width * 2 / 5);
        (Columns[0].Width, Columns[1].Width) = (names, (width - names) / 2);
        Columns[2].Width = width - names - Columns[1].Width;
        ColumnHeadersHeight = LogicalToDeviceUnits(30);
        int height = ColumnHeadersHeight;
        for (int row = 0; row < _checks.Count; row++)
        {
            ValueCheck check = _checks[row];
            string[] parts = [check.Name, check.Expected, check.Actual];
            int lines = 1;
            for (int column = 0; column < parts.Length; column++)
            {
                string[] split = Split(parts[column], FontOf(row, column), Columns[column].Width - gap);
                Rows[row].Cells[column].Value = string.Join('\n', split);
                lines = Math.Max(lines, split.Length);
            }

            Rows[row].Height = (lines * MainWindow.TextFont.Height) + (LogicalToDeviceUnits(RowPadding) * 2);
            height += Rows[row].Height;
        }

        Height = height;
    }

    protected override void OnCellFormatting(DataGridViewCellFormattingEventArgs e)
    {
        base.OnCellFormatting(e);
        if (e.CellStyle is not { } style || e.RowIndex < 0 || e.RowIndex >= _checks.Count) return;
        style.Font = FontOf(e.RowIndex, e.ColumnIndex);
        style.Padding = new Padding(0, 0, LogicalToDeviceUnits(ColumnGap), 0);
        if (e.ColumnIndex == 0) style.ForeColor = Palette.MutedText;
        else if (e.ColumnIndex == 2 && _checks[e.RowIndex].State == ValueState.Different) style.ForeColor = Palette.Danger;
    }

    // 보기만 하는 표라 고른 줄을 만들지 않는다.
    protected override void OnSelectionChanged(EventArgs e)
    {
        base.OnSelectionChanged(e);
        if (SelectedRows.Count > 0 || SelectedCells.Count > 0) ClearSelection();
    }

    private Font FontOf(int row, int column) => (column == 1 ? _checks[row].Expected : column == 2 ? _checks[row].Actual : string.Empty) is { Length: > 0 } text && text.All(char.IsAscii)
        ? WidgetTypography.Get(WidgetTextRole.Caption, WidgetTextWeight.Regular, WidgetTextFamily.Monospace) : MainWindow.TextFont;

    /// <summary>낱말 사이에서 줄을 바꾸고, 낱말 하나가 칸보다 길면 글자 사이에서 바꾼다. 표는 그런 낱말을 나누지 않고 감춘다.</summary>
    internal static string[] Split(string text, Font font, int width)
    {
        var lines = new List<string>();
        foreach (string line in KeepAllText.Wrap(text, font, width).Split(KeepAllText.Break))
        {
            string rest = line;
            while (rest.Length > 1 && WidthOf(rest, font) > width)
            {
                // 들어가는 가장 긴 앞부분을 반씩 좁혀 찾는다. 그릴 때마다 재므로 긴 경로를 한 글자씩 재면 느리다.
                (int take, int over) = (1, rest.Length);
                while (over - take > 1)
                {
                    int half = (take + over) / 2;
                    if (WidthOf(rest[..half], font) > width) over = half;
                    else take = half;
                }

                lines.Add(rest[..take]);
                rest = rest[take..];
            }

            lines.Add(rest);
        }

        return [.. lines];
    }

    // 표는 글자 양옆에 여백을 두고 그린다.
    private static int WidthOf(string text, Font font) => TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPrefix).Width;
}
