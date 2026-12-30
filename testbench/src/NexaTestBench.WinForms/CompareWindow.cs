using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>시험 기록 두 개의 결과를 나란히 보이는 창. 보기만 하고 아무것도 바꾸지 않는다.</summary>
internal sealed class CompareWindow : Form
{
    private readonly RunSession _session;
    private readonly RunSession[] _others;
    private readonly ThemeController _theme;
    private readonly SelectWidget _pick = new() { AccessibleName = "비교할 기록", Width = 400, MouseWheelBehavior = MouseWheelBehavior.Never };
    private readonly StatusTextWidget _summary = new() { AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 8, 0) };
    private readonly NoticeLabelWidget _differences = new() { Dock = DockStyle.Top, Visible = false, AccessibleName = "두 기록의 다른 조건" };
    private readonly DataGridWidget _grid = new()
    {
        Dock = DockStyle.Fill, AccessibleName = "비교 표", ReadOnly = true, MultiSelect = false, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells,
        StandardTab = true, ThemedScrollBars = true, ScrollBars = ScrollBars.Vertical, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
    };

    /// <param name="session">보고 있던 기록.</param>
    /// <param name="others">비교할 수 있는 기록. 최근 것부터이며 비어 있으면 안 된다.</param>
    public CompareWindow(RunSession session, IReadOnlyList<RunSession> others, ThemeMode mode)
    {
        (_session, _others) = (session, [.. others]);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        (Text, Icon) = ("시험 기록 비교", MainWindow.AppIcon);
        Font = MainWindow.TextFont;
        ClientSize = new Size(1000, 600);
        MinimumSize = new Size(960, 420);
        StartPosition = FormStartPosition.CenterParent;
        (ShowInTaskbar, MinimizeBox) = (false, false);

        foreach ((string name, int width) in new[] { ("바뀐 것", 96), ("시나리오", 232), ("앞", 168), ("뒤", 168) }) _grid.AddTextColumn(name, name, width).AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        _grid.AddFillColumn("내용", "내용");
        foreach (DataGridViewColumn column in _grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            (column.DefaultCellStyle.WrapMode, column.DefaultCellStyle.Padding) = (DataGridViewTriState.True, new Padding(10, 7, 0, 7));
            // 기록의 이름이 두 줄로 나뉘면 시각이 잘린다.
            (column.HeaderCell.Style.Font, column.HeaderCell.Style.WrapMode) = (MainWindow.CaptionFont, DataGridViewTriState.False);
        }

        _grid.CellFormatting += (_, e) => Colour(e);

        ButtonWidget close = MainWindow.Command("닫기", Close, weight: ButtonWeight.Large);
        CancelButton = close;
        Controls.Add(_grid);
        Controls.Add(_differences);
        Controls.Add(MainWindow.Band(DockStyle.Top, 56, ChromeEdge.Bottom, stretched: 2,
            new StatusTextWidget { Text = $"{session.Name} 기록과 비교", Font = MainWindow.StrongFont, Margin = new Padding(0, 0, 8, 0) }, _pick,
            new StatusTextWidget { Text = "시나리오마다 마지막 시험끼리 비교합니다.", Tone = VisualTone.Neutral, Margin = new Padding(8, 0, 0, 0) }));
        Controls.Add(MainWindow.Band(DockStyle.Bottom, MainWindow.FootHeight, ChromeEdge.Top, stretched: 0, _summary, close));
        _summary.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        ResumeLayout(performLayout: true);

        _theme = new ThemeController(this, mode) { Profile = WidgetThemeProfiles.IndustrialPrecision };
        _pick.Items.AddRange([.. _others.Select(other => other.FullName)]);
        _pick.SelectedIndexChanged += (_, _) => Fill();
        // 바로 앞의 기록이 가장 궁금하다. 가장 오래된 기록을 보고 있었으면 바로 뒤의 것을 고른다.
        int before = Array.FindIndex(_others, other => SessionComparison.Of(other, session).Before == other);
        _pick.SelectedIndex = before >= 0 ? before : _others.Length - 1;
    }

    internal SessionComparison Comparison { get; private set; } = null!;
    internal DataGridWidget Grid => _grid;
    internal SelectWidget Pick => _pick;
    internal string SummaryText => _summary.Text;
    internal string DifferenceText => _differences.Visible ? _differences.Text : string.Empty;

    protected override void Dispose(bool disposing)
    {
        if (disposing) _theme.Dispose();
        base.Dispose(disposing);
    }

    // 표는 처음 보일 때 첫 줄을 고른다. 고른 적이 없는데 고른 것처럼 보이지 않게 지운다.
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _pick.Select();
        _grid.ClearSelection();
    }

    private void Fill()
    {
        Comparison = SessionComparison.Of(_session, _others[_pick.SelectedIndex]);
        _summary.Text = Comparison.Text;
        (_differences.Text, _differences.Tone) = (string.Join('\n', Comparison.Differences), VisualTone.Info);
        _differences.Height = (Comparison.Differences.Count * _differences.Font.Height) + LogicalToDeviceUnits(12);
        _differences.Visible = Comparison.Differences.Count > 0;
        (_grid.Columns[2].HeaderText, _grid.Columns[3].HeaderText) = (Comparison.Before.Name, Comparison.Now.Name);
        _grid.Rows.Clear();
        foreach (ScenarioChange change in Comparison.Changes)
            _grid.Rows.Add(SessionComparison.NameOf(change.Kind), $"{change.Id}  {change.Name}", ResultTable.NameOf(change.Before), ResultTable.NameOf(change.Now), string.Join('\n', change.Notes));
        _grid.ClearSelection();
    }

    /// <summary>나빠진 것만 색으로 알린다.</summary>
    private void Colour(DataGridViewCellFormattingEventArgs e)
    {
        if (e.CellStyle is not { } style || e.RowIndex < 0 || e.RowIndex >= Comparison.Changes.Count) return;
        ScenarioChange change = Comparison.Changes[e.RowIndex];
        style.Font = MainWindow.TextFont;
        WidgetPalette palette = _theme.Profile.Resolve(_theme.Mode);
        Color? color = e.ColumnIndex switch
        {
            0 => change.Kind switch
            {
                ChangeKind.NewFail or ChangeKind.StillFail => palette.Danger,
                ChangeKind.Changed or ChangeKind.Slower => palette.Warning,
                ChangeKind.Same or ChangeKind.NotRun => palette.MutedText,
                _ => null,
            },
            2 => ColorOf(change.Before, palette),
            3 => ColorOf(change.Now, palette),
            _ => null,
        };
        if (color is Color known) style.ForeColor = style.SelectionForeColor = known;
    }

    private static Color? ColorOf(RunVerdict? verdict, WidgetPalette palette) => verdict switch
    {
        null => palette.MutedText,
        RunVerdict.Pass => null,
        RunVerdict.Fail => palette.Danger,
        _ => palette.Warning,
    };
}
