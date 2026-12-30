using System.ComponentModel;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>결과 표의 한 줄: 시나리오, 그 아래의 판정 항목, 또는 앞서 NG였던 시나리오를 나누는 제목.</summary>
internal sealed record ResultLine(string Id, ResultRow? Row, ResultItem? Item, bool Open)
{
    public bool IsTitle => Row is null;

    public static string IdOf(ResultItem item) => $"{item.Plan.Scenario.Id}/{item.Round}/{item.Index}";
}

/// <summary>시나리오 줄 아래에 판정 항목을 묶은 결과 표. 줄 앞의 화살표나 오른쪽, 왼쪽 키로 펼치고 접는다.</summary>
/// <remarks>줄을 다시 넣어도 스크롤 위치와 고른 줄은 그대로 둔다.</remarks>
internal sealed class ResultGrid : TreeListWidget
{
    private const int ScenarioHeight = 40, ItemHeight = 36, LineHeight = 20, FoldWidth = 28, IdWidth = 52;

    private static readonly VectorIcon Folded = VectorIcon.FromSvg(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 14 14" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M5 3 9 7 5 11"/></svg>""");
    private static readonly VectorIcon Unfolded = VectorIcon.FromSvg(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 14 14" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M3 5 7 9 11 5"/></svg>""");
    private static readonly VectorIcon Off = VectorIcon.FromSvg(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 14 14" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"><path d="M3 7h8"/></svg>""");

    private static readonly Font Mono = WidgetTypography.Get(WidgetTextRole.Caption, WidgetTextWeight.Regular, WidgetTextFamily.Monospace);

    private ResultLine[] _lines = [];
    private bool _filling, _rounds, _compact;

    public ResultGrid()
    {
        AccessibleName = "결과 표";
        // 칸은 직접 그리므로 잘린 글을 알리는 풍선은 쓰지 않는다. 오른쪽 설명에 다 적는다.
        (ReadOnly, MultiSelect, StandardTab, ShowCellToolTips, ThemedScrollBars) = (true, false, true, false, true);
        (ScrollBars, SelectionMode, CellBorderStyle) = (ScrollBars.Vertical, DataGridViewSelectionMode.FullRowSelect, DataGridViewCellBorderStyle.SingleHorizontal);
        AllowUserToResizeColumns = false;
        AddTextColumn("이름", "시나리오와 판정 항목", 264);
        AddTextColumn("결과", "결과", 110);
        AddFillColumn("내용", "내용");
        AddTextColumn("시간", "걸린 시간", 112);
        foreach (DataGridViewColumn column in Columns)
            (column.SortMode, column.Resizable, column.HeaderCell.Style.Font) = (DataGridViewColumnSortMode.NotSortable, DataGridViewTriState.False, MainWindow.CaptionFont);
        Columns[3].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
    }

    /// <summary>사용자가 다른 줄을 골랐을 때 알린다.</summary>
    public event EventHandler? LineSelected;

    /// <summary>시나리오 줄을 펼치거나 접으라고 했을 때 알린다. 시나리오 번호와 펼칠지를 준다.</summary>
    public event Action<string, bool>? FoldAsked;

    [Browsable(false)]
    public ResultLine? Selected => CurrentCellAddress.Y is >= 0 and int row && row < _lines.Length ? _lines[row] : null;

    internal IReadOnlyList<ResultLine> Lines => _lines;

    /// <summary>창이 좁을 때 걸린 시간을 감춘다. 오른쪽 설명에 있다.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value) return;
            _compact = value;
            Columns[0].Width = LogicalToDeviceUnits(value ? 236 : 264);
            Columns[3].Visible = !value;
            Invalidate();
        }
    }

    /// <param name="isOpen">시나리오 줄을 펼쳐 둘지 알려 준다.</param>
    /// <param name="selected">고를 줄. 표에 없으면 첫 시나리오를 고른다.</param>
    /// <param name="rounds">판정 항목에 몇 번째 시험인지 적는다. NG로 거를 때 앞 회차의 NG도 보이기 때문이다.</param>
    /// <param name="keepScroll">보던 자리를 지킨다. 아니면 고른 줄이 보이게 맞춘다.</param>
    public void Show(IReadOnlyList<ResultRow> rows, Func<ResultRow, bool> isOpen, string? selected, bool rounds, bool keepScroll)
    {
        int top = FirstDisplayedScrollingRowIndex;
        var lines = new List<ResultLine>();
        var items = new List<TreeListRowItem>();
        bool pastShown = false;
        foreach (ResultRow row in rows)
        {
            if (row.Past && !pastShown)
            {
                pastShown = true;
                lines.Add(new ResultLine("past", null, null, false));
                items.Add(new TreeListRowItem("past", [ResultTable.PastTitle, string.Empty, string.Empty, string.Empty]));
            }

            bool open = row.Items.Count > 0 && isOpen(row);
            lines.Add(new ResultLine(row.Scenario.Id, row, null, open));
            if (open) lines.AddRange(row.Items.Select(item => new ResultLine(ResultLine.IdOf(item), row, item, false)));
            items.Add(new TreeListRowItem(row.Scenario.Id, CellsOf(row, null, open),
                [.. row.Items.Select(item => new TreeListRowItem(ResultLine.IdOf(item), CellsOf(row, item, false)))], open));
        }

        _filling = true;
        (_lines, _rounds) = ([.. lines], rounds);
        TreeRows = items;
        int pick = Array.FindIndex(_lines, line => line.Id == selected);
        if (pick < 0) pick = Array.FindIndex(_lines, line => !line.IsTitle);
        if (pick >= 0)
        {
            CurrentCell = this[0, pick];
            if (keepScroll && top >= 0 && top < RowCount)
            {
                FirstDisplayedScrollingRowIndex = top;
                if (pick < top || pick >= top + DisplayedRowCount(includePartialRow: false)) FirstDisplayedScrollingRowIndex = pick;
            }
        }

        _filling = false;
        Invalidate();
    }

    /// <summary>화면에 읽어 줄 글. 칸을 그릴 때는 이 글 대신 그림을 쓴다.</summary>
    private static string[] CellsOf(ResultRow row, ResultItem? item, bool open) => item is null
        ? [$"{row.Scenario.Id} {row.Scenario.Name}", ResultTable.NameOf(row.Verdict), string.Join(" · ", new[] { open ? null : row.Trouble, row.More }.Where(text => !string.IsNullOrEmpty(text))),
            row.Last is RunRecord last ? ResultTable.SpanOf(last) : string.Empty]
        : [$"{item.Position}단계 {StepText.NameOf(item.Step, item.Plan.Profile)}", ResultOf(item.Result).Text, string.Join(" · ", new[] { item.Want, Actual(item) }.Where(text => text.Length > 0)), item.Used];

    private static string Actual(ResultItem item) => item.Result is StepResult.Fail or StepResult.Stopped ? $"실제: {item.Got}" : string.Empty;

    internal static (string Text, VisualTone Tone, VectorIcon Icon) ResultOf(RunVerdict? verdict) => verdict switch
    {
        RunVerdict verdictKnown => (StepText.Of(verdictKnown), RunText.ToneOf(verdictKnown), verdictKnown == RunVerdict.Pass ? ScenarioChart.Ok : verdictKnown == RunVerdict.Fail ? ScenarioChart.Fail : RunText.ResultOf(StepResult.Unchecked)!.Value.Icon),
        _ => ("미실행", VisualTone.Neutral, Off),
    };

    internal static (string Text, VisualTone Tone, VectorIcon Icon) ResultOf(StepResult result) => RunText.ResultOf(result) ?? ("판정 안 함", VisualTone.Neutral, Off);

    protected override void OnCurrentCellChanged(EventArgs e)
    {
        base.OnCurrentCellChanged(e);
        if (!_filling && Selected is not null) LineSelected?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnCellMouseDown(DataGridViewCellMouseEventArgs e)
    {
        if (e.RowIndex >= 0 && e.RowIndex < _lines.Length && _lines[e.RowIndex].IsTitle) return;
        base.OnCellMouseDown(e);
    }

    protected override void OnCellMouseClick(DataGridViewCellMouseEventArgs e)
    {
        base.OnCellMouseClick(e);
        if (e.Button == MouseButtons.Left && e.ColumnIndex == 0 && e.X < LogicalToDeviceUnits(FoldWidth + 8) && LineAt(e.RowIndex) is { Item: null, Row.Items.Count: > 0 } line)
            FoldAsked?.Invoke(line.Id, !line.Open);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Modifiers == Keys.None && Selected is ResultLine line)
        {
            if (e.KeyCode == Keys.Right && line is { Item: null, Open: false, Row.Items.Count: > 0 })
            {
                e.Handled = true;
                FoldAsked?.Invoke(line.Id, true);
                return;
            }

            if (e.KeyCode == Keys.Left && (line.Item is not null || line.Open))
            {
                e.Handled = true;
                if (line.Item is not null) CurrentCell = this[0, Array.FindIndex(_lines, other => other.Item is null && other.Row == line.Row)];
                else FoldAsked?.Invoke(line.Id, false);
                return;
            }

            // 기본 동작은 나누는 제목에도 멈추므로 건너뛴다.
            if (e.KeyCode is Keys.Up or Keys.Down)
            {
                e.Handled = true;
                int step = e.KeyCode == Keys.Up ? -1 : 1, row = CurrentCellAddress.Y + step;
                while (LineAt(row)?.IsTitle == true) row += step;
                if (row >= 0 && row < _lines.Length) CurrentCell = this[0, row];
                return;
            }
        }

        base.OnKeyDown(e);
    }

    protected override void OnRowHeightInfoNeeded(DataGridViewRowHeightInfoNeededEventArgs e)
    {
        base.OnRowHeightInfoNeeded(e);
        if (LineAt(e.RowIndex) is not ResultLine line) return;
        int lines = line.IsTitle ? 1 : ContentOf(line).Count(part => part.Text.Length > 0);
        int least = line.IsTitle ? ScenarioHeight + 8 : line.Item is null ? ScenarioHeight : ItemHeight;
        e.Height = LogicalToDeviceUnits(Math.Max(least, (lines * LineHeight) + 12));
    }

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        if (e.Graphics is not Graphics graphics || LineAt(e.RowIndex) is not ResultLine line || e.ColumnIndex < 0)
        {
            base.OnCellPainting(e);
            return;
        }

        bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
        e.Paint(e.ClipBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground & ~DataGridViewPaintParts.Focus);
        Rectangle box = e.CellBounds;
        int gap = LogicalToDeviceUnits(8);
        // 고대비에서는 고른 줄의 바탕이 진해 흐린 글자나 색 글자가 읽히지 않는다. 모두 바탕에 맞춘다.
        bool plain = selected && Palette.IsHighContrast;
        Color text = selected ? SelectionText : Palette.Text, muted = plain ? text : Palette.MutedText;
        if (line.IsTitle)
        {
            if (e.ColumnIndex == 0) Draw(graphics, ResultTable.PastTitle, MainWindow.CaptionFont, muted, new Rectangle(box.X + gap, box.Y, Width, box.Height - LogicalToDeviceUnits(6)), TextFormatFlags.Bottom);
            e.Handled = true;
            return;
        }

        switch (e.ColumnIndex)
        {
            case 0: PaintName(graphics, line, box, text, muted); break;
            case 1: PaintResult(graphics, line, box, selected); break;
            case 2: PaintContent(graphics, line, box, text, muted, plain); break;
            default:
                string time = line.Item is ResultItem item ? item.Used : line.Row!.Last is RunRecord last ? ResultTable.SpanOf(last) : string.Empty;
                Draw(graphics, time, MainWindow.CaptionFont, muted, Rectangle.Inflate(box, -gap, 0), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                break;
        }

        e.Handled = true;
    }

    private void PaintName(Graphics graphics, ResultLine line, Rectangle box, Color text, Color muted)
    {
        int fold = LogicalToDeviceUnits(FoldWidth), id = LogicalToDeviceUnits(IdWidth), icon = LogicalToDeviceUnits(14);
        if (line.Item is ResultItem item)
        {
            var number = new Rectangle(box.X + fold, box.Y, id, box.Height);
            Draw(graphics, $"{item.Position}단계", MainWindow.CaptionFont, muted, number, TextFormatFlags.VerticalCenter);
            string name = StepText.NameOf(item.Step, item.Plan.Profile);
            var rest = new Rectangle(number.Right, box.Y, box.Right - number.Right - LogicalToDeviceUnits(8), box.Height);
            if (_rounds && line.Row!.Runs.Count > 1)
            {
                Draw(graphics, name, MainWindow.TextFont, text, rest with { Height = box.Height / 2 + LogicalToDeviceUnits(2) }, TextFormatFlags.Bottom);
                Draw(graphics, $"{item.Round + 1}회차", MainWindow.CaptionFont, muted, rest with { Y = box.Y + (box.Height / 2) + LogicalToDeviceUnits(2), Height = box.Height / 2 }, TextFormatFlags.Top);
            }
            else Draw(graphics, name, MainWindow.TextFont, text, rest, TextFormatFlags.VerticalCenter);
            return;
        }

        ResultRow row = line.Row!;
        if (row.Items.Count > 0)
        {
            (line.Open ? Unfolded : Folded).Draw(graphics, new RectangleF(box.X + ((fold - icon) / 2f), box.Y + ((box.Height - icon) / 2f), icon, icon), muted);
        }

        var code = new Rectangle(box.X + fold, box.Y, id, box.Height);
        Draw(graphics, row.Scenario.Id, Mono, muted, code, TextFormatFlags.VerticalCenter);
        Draw(graphics, row.Scenario.Name, MainWindow.TextFont, text, new Rectangle(code.Right, box.Y, box.Right - code.Right - LogicalToDeviceUnits(8), box.Height), TextFormatFlags.VerticalCenter);
    }

    private void PaintResult(Graphics graphics, ResultLine line, Rectangle box, bool selected)
    {
        (string label, VisualTone tone, VectorIcon icon) = line.Item is ResultItem item ? ResultOf(item.Result) : ResultOf(line.Row!.Verdict);
        // OK는 색 없이 체크 표시로 두고, 시험하지 않은 것은 흐리게 적는다.
        Color color = selected && Palette.IsHighContrast ? SelectionText : line.Item is null && line.Row!.Verdict is null ? Palette.MutedText : ToneColor(tone);
        int size = LogicalToDeviceUnits(14), left = box.X + LogicalToDeviceUnits(4);
        icon.Draw(graphics, new RectangleF(left, box.Y + ((box.Height - size) / 2f), size, size), color);
        // 고른 줄에서도 사람이 볼 결과는 글자 색을 남긴다. 고대비에서는 바탕이 진해 읽히지 않으므로 바탕에 맞춘다.
        bool toned = !Palette.IsHighContrast && tone is (VisualTone.Danger or VisualTone.Warning);
        Draw(graphics, label, line.Item is null ? MainWindow.TextFont : MainWindow.CaptionFont, selected && !toned ? SelectionText : color,
            new Rectangle(left + size + LogicalToDeviceUnits(6), box.Y, box.Right - left - size, box.Height), TextFormatFlags.VerticalCenter);
    }

    private void PaintContent(Graphics graphics, ResultLine line, Rectangle box, Color text, Color muted, bool plain)
    {
        (string Text, Color Color)[] parts = [.. ContentOf(line).Where(part => part.Text.Length > 0).Select(part => (part.Text, part.Tone switch
        {
            VisualTone.Danger when !plain => Palette.Danger,
            VisualTone.Warning when !plain => Palette.Warning,
            VisualTone.Neutral => muted,
            _ => text,
        }))];
        int height = LogicalToDeviceUnits(LineHeight), top = box.Y + ((box.Height - (parts.Length * height)) / 2);
        for (int index = 0; index < parts.Length; index++)
            Draw(graphics, parts[index].Text, MainWindow.TextFont, parts[index].Color, new Rectangle(box.X + LogicalToDeviceUnits(4), top + (index * height), box.Width - LogicalToDeviceUnits(12), height), TextFormatFlags.VerticalCenter);
    }

    /// <summary>내용 칸의 줄과 색. Info는 보통 글자, Neutral은 흐린 글자다.</summary>
    private static (string Text, VisualTone Tone)[] ContentOf(ResultLine line)
    {
        if (line.Item is ResultItem item)
            return [(item.Want, item.Result == StepResult.Pass ? VisualTone.Neutral : VisualTone.Info), (Actual(item), item.Result == StepResult.Fail ? VisualTone.Danger : VisualTone.Warning)];
        ResultRow row = line.Row!;
        return [(line.Open ? string.Empty : row.Trouble ?? string.Empty, VisualTone.Info), (row.More, VisualTone.Neutral)];
    }

    private Color ToneColor(VisualTone tone) => tone switch
    {
        VisualTone.Danger => Palette.Danger,
        VisualTone.Warning => Palette.Warning,
        _ => Palette.Text,
    };

    private ResultLine? LineAt(int row) => row >= 0 && row < _lines.Length ? _lines[row] : null;

    private static void Draw(Graphics graphics, string text, Font font, Color color, Rectangle bounds, TextFormatFlags flags) =>
        TextRenderer.DrawText(graphics, text, font, bounds, color, flags | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
}
