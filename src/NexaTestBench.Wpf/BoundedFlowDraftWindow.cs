using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Data;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

/// <summary>Bounded flow compiler front end. Accept returns a separate unsaved draft; never saves or runs it.</summary>
internal sealed class BoundedFlowDraftWindow : Window
{
    private readonly BoundedFlowDraftReview _review;

    internal TabControl ConfigurationTabs { get; } = new() { Margin = new Thickness(0, 0, 0, 8) };
    internal DataGrid SourceGrid { get; } = ReadOnlyGrid();
    internal DataGrid OccurrenceGrid { get; } = ReadOnlyGrid();
    internal ComboBox RepeatStart { get; } = new();
    internal TextBox RepeatCount { get; } = new() { Text = "1", MinWidth = 50 };
    internal ComboBox RepeatTimes { get; } = new() { ItemsSource = Enumerable.Range(2, ScenarioFlowDraftCompiler.MaximumRepeat - 1).ToArray(), SelectedIndex = 0 };
    internal ComboBox BranchStart { get; } = new();
    internal TextBox ThenCount { get; } = new() { Text = "1", MinWidth = 50 };
    internal TextBox ElseCount { get; } = new() { Text = "1", MinWidth = 50 };
    internal ComboBox ConditionMode { get; } = new();
    internal Button AddRepeatButton { get; } = ButtonOf("반복 추가");
    internal Button AddBranchButton { get; } = ButtonOf("분기 추가");
    internal Button RemoveButton { get; } = ButtonOf("선택 블록 삭제");
    internal Button PreviewButton { get; } = ButtonOf("검증 미리보기");
    internal Button AcceptButton { get; } = ButtonOf("별도 검토 초안 열기");
    internal ListBox OperationList { get; } = new() { DisplayMemberPath = nameof(BoundedFlowOperation.Description), MinHeight = 60 };
    internal TextBox DiagnosticBox { get; } = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        MinHeight = 65, MaxHeight = 92
    };
    internal string? DraftJson { get; private set; }
    internal ScenarioFlowDraftResult? AcceptedPreview { get; private set; }

    internal BoundedFlowDraftWindow(string profileJson, string modeId, string scenarioId, Func<string>? currentSource = null)
    {
        _review = new(profileJson, modeId, scenarioId, currentSource);
        Title = "FLOW 반복 / 모드 분기 초안";
        Width = 1020; Height = 740; MinWidth = 780; MinHeight = 610;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(14) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(new TextBlock { Text = "반복 · 모드 분기 구성", FontSize = 18, FontWeight = FontWeights.Bold });
        header.Children.Add(new TextBlock { Text = _review.SourceTitle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 3) });
        header.Children.Add(new TextBlock
        {
            Text = "로컬 검토용입니다. 반복은 2–8회, 분기는 선택한 시험 모드 ID로만 결정됩니다. 실제 PLC/SECS 실행 조건, 재시도, 안전·시간 기준 변경은 지원하지 않습니다.",
            TextWrapping = TextWrapping.Wrap
        });
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var cancel = ButtonOf("취소"); cancel.IsCancel = true;
        PreviewButton.IsDefault = true;
        foreach (Button button in new[] { PreviewButton, AcceptButton, cancel })
        {
            button.Margin = new Thickness(5, 0, 0, 0);
            footer.Children.Add(button);
        }
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.42, GridUnitType.Star), MinWidth = 260 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.58, GridUnitType.Star), MinWidth = 420 });
        var source = new DockPanel();
        var sourceTitle = new TextBlock { Text = "원본 단계 (변경되지 않음)", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 5) };
        DockPanel.SetDock(sourceTitle, Dock.Top); source.Children.Add(sourceTitle);
        AddColumn(SourceGrid, "번호", nameof(BoundedFlowSourceRow.Number), 45);
        AddColumn(SourceGrid, "index", nameof(BoundedFlowSourceRow.Index), 48);
        AddColumn(SourceGrid, "단계", nameof(BoundedFlowSourceRow.Label), 1, star: true);
        AddColumn(SourceGrid, "종류", nameof(BoundedFlowSourceRow.Kind), 68);
        AddColumn(SourceGrid, "표시", nameof(BoundedFlowSourceRow.Visibility), 48);
        SourceGrid.ItemsSource = _review.SourceRows;
        source.Children.Add(SourceGrid); body.Children.Add(source);

        var right = new DockPanel();
        Grid.SetColumn(right, 2); body.Children.Add(right);
        TabControl configuration = ConfigurationTabs;
        BoundedFlowSourceRow[] choices = [.. _review.SourceRows.Where(row => row.Visible)];
        foreach (ComboBox box in new[] { RepeatStart, BranchStart })
        {
            box.ItemsSource = choices;
            box.DisplayMemberPath = nameof(BoundedFlowSourceRow.Choice);
            box.SelectedIndex = choices.Length == 0 ? -1 : 0;
        }
        ConditionMode.ItemsSource = _review.Modes;
        ConditionMode.DisplayMemberPath = nameof(BoundedFlowMode.Choice);
        ConditionMode.SelectedIndex = _review.Modes.Count == 0 ? -1 : 0;

        var repeat = Form();
        Row(repeat, "원본 시작 단계", RepeatStart);
        Row(repeat, "연속 원본 단계 수", RepeatCount);
        Row(repeat, "반복 횟수", RepeatTimes);
        Row(repeat, " ", AddRepeatButton);
        configuration.Items.Add(new TabItem { Header = "유한 반복", Content = repeat });

        var branch = Form();
        Row(branch, "원본 시작 단계", BranchStart);
        Row(branch, "then 연속 단계 수", ThenCount);
        Row(branch, "else 연속 단계 수", ElseCount);
        Row(branch, "일치할 모드 ID", ConditionMode);
        Row(branch, " ", AddBranchButton);
        configuration.Items.Add(new TabItem { Header = "모드 분기 (then / else)", Content = branch });
        DockPanel.SetDock(configuration, Dock.Top); right.Children.Add(configuration);

        var list = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var operationHeader = new DockPanel();
        DockPanel.SetDock(RemoveButton, Dock.Right); operationHeader.Children.Add(RemoveButton);
        operationHeader.Children.Add(new TextBlock { Text = "적용할 블록 목록", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(operationHeader, Dock.Top); list.Children.Add(operationHeader);
        OperationList.MaxHeight = 90; list.Children.Add(OperationList);
        DockPanel.SetDock(list, Dock.Top); right.Children.Add(list);

        var diagnostic = new StackPanel { Margin = new Thickness(0, 0, 0, 7) };
        diagnostic.Children.Add(new TextBlock { Text = "검증 결과 · 원본 SHA-256", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 3) });
        diagnostic.Children.Add(DiagnosticBox);
        DockPanel.SetDock(diagnostic, Dock.Top); right.Children.Add(diagnostic);

        var preview = new DockPanel();
        var previewTitle = new TextBlock { Text = "선택 / 미선택 발생 목록 (index는 0부터)", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 3) };
        DockPanel.SetDock(previewTitle, Dock.Top); preview.Children.Add(previewTitle);
        AddColumn(OccurrenceGrid, "원본", nameof(ScenarioFlowOccurrence.SourceIndex), 44);
        AddColumn(OccurrenceGrid, "회차", nameof(ScenarioFlowOccurrence.Occurrence), 44);
        AddColumn(OccurrenceGrid, "출력", nameof(ScenarioFlowOccurrence.OutputIndex), 44);
        AddColumn(OccurrenceGrid, "상태", nameof(ScenarioFlowOccurrence.Disposition), 92);
        AddColumn(OccurrenceGrid, "발생 ID", nameof(ScenarioFlowOccurrence.OccurrenceId), 1, star: true);
        preview.Children.Add(OccurrenceGrid); right.Children.Add(preview);
        root.Children.Add(body); Content = root;

        bool valid = _review.SourceProblems.Count == 0;
        AddRepeatButton.IsEnabled = AddBranchButton.IsEnabled = valid;
        RefreshOperations();
        Invalidate(valid ? "원본 단계와 블록 범위를 선택하여 추가하세요. 목록에 추가한 블록만 검증합니다." : string.Join("\n", _review.SourceProblems));

        foreach (TextBox box in new[] { RepeatCount, ThenCount, ElseCount })
            box.TextChanged += (_, _) => Invalidate("입력 변경. 필요한 블록을 목록에 추가한 뒤 다시 검증하세요.");
        foreach (ComboBox box in new[] { RepeatStart, RepeatTimes, BranchStart, ConditionMode })
            box.SelectionChanged += (_, _) => Invalidate("입력 변경. 필요한 블록을 목록에 추가한 뒤 다시 검증하세요.");
        OperationList.SelectionChanged += (_, _) => RemoveButton.IsEnabled = OperationList.SelectedIndex >= 0;
        AddRepeatButton.Click += (_, _) =>
        {
            if (RepeatStart.SelectedItem is not BoundedFlowSourceRow row ||
                !CountOf(RepeatCount, out int count) || RepeatTimes.SelectedItem is not int times)
            {
                Invalidate("반복 시작 단계, 양의 연속 단계 수, 2–8회 반복 횟수를 선택하세요.");
                return;
            }
            if (!_review.AddRepeat(row.Index, count, times))
            {
                Invalidate("추가 블록 수가 제한을 초과했습니다."); return;
            }
            RefreshOperations(); Invalidate("반복 블록 추가됨. 검증 미리보기를 실행하세요.");
        };
        AddBranchButton.Click += (_, _) =>
        {
            if (BranchStart.SelectedItem is not BoundedFlowSourceRow row ||
                !CountOf(ThenCount, out int thenCount) || !CountOf(ElseCount, out int elseCount) ||
                ConditionMode.SelectedItem is not BoundedFlowMode mode)
            {
                Invalidate("분기 시작 단계, 양의 then/else 단계 수, 정확한 모드 ID를 선택하세요.");
                return;
            }
            if (!_review.AddBranch(row.Index, thenCount, elseCount, mode.Id))
            {
                Invalidate("추가 블록 수가 제한을 초과했습니다."); return;
            }
            RefreshOperations(); Invalidate("분기 블록 추가됨. 검증 미리보기를 실행하세요.");
        };
        RemoveButton.Click += (_, _) =>
        {
            _review.RemoveAt(OperationList.SelectedIndex);
            RefreshOperations(); Invalidate("블록 목록 변경. 다시 검증하세요.");
        };
        PreviewButton.Click += (_, _) =>
        {
            var result = _review.Preview();
            DraftJson = null; AcceptedPreview = null;
            AcceptButton.IsEnabled = result.IsSuccess && result.RequiresReview;
            OccurrenceGrid.ItemsSource = result.Occurrences;
            DiagnosticBox.Text = result.IsSuccess
                ? $"검증됨 · 선택 {result.Occurrences.Count(row => row.Disposition == ScenarioFlowDisposition.Selected)}개 · NotSelected (미선택) {result.Occurrences.Count(row => row.Disposition == ScenarioFlowDisposition.NotSelected)}개 · NotVisible (숨김) {result.Occurrences.Count(row => row.Disposition == ScenarioFlowDisposition.NotVisible)}개\n" +
                    "미선택/숨김 단계는 실행 또는 합격으로 계산하지 않습니다. 별도 초안을 검토한 뒤 명시적으로 실행하세요.\n" +
                    "원본 SHA-256: " + result.SourceRevision
                : string.Join("\n", result.Diagnostics);
        };
        AcceptButton.Click += (_, _) =>
        {
            if (ConfirmReview()) DialogResult = true;
        };
    }

    /// <summary>Final explicit confirmation of the exact reviewed source and block list.
    /// This returns data only; the caller owns any separate save/open/run workflow.</summary>
    internal bool ConfirmReview()
    {
        ScenarioFlowDraftResult? result = _review.Accept();
        if (result?.DraftJson is null)
        {
            Invalidate("원본 또는 블록이 변경되었습니다. 다시 검증하거나 원본에서 새 창을 여세요.");
            return false;
        }
        (DraftJson, AcceptedPreview) = (result.DraftJson, result);
        return true;
    }

    private void RefreshOperations()
    {
        OperationList.ItemsSource = _review.Operations.ToArray();
        RemoveButton.IsEnabled = OperationList.SelectedIndex >= 0;
        PreviewButton.IsEnabled = _review.SourceProblems.Count == 0 && _review.Operations.Count != 0;
    }

    private void Invalidate(string message)
    {
        _review.Invalidate();
        (DraftJson, AcceptedPreview) = (null, null);
        AcceptButton.IsEnabled = false;
        OccurrenceGrid.ItemsSource = null;
        DiagnosticBox.Text = message;
    }

    private static bool CountOf(TextBox box, out int value) => int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value is > 0 and <= ScenarioFlowDraftCompiler.MaximumSteps;
    private static Button ButtonOf(string text) => new() { Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 1, 0, 1) };
    private static StackPanel Form() => new() { Margin = new Thickness(7, 4, 7, 4) };

    private static void Row(Panel panel, string label, FrameworkElement field)
    {
        var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetName(field, label.Trim().Length == 0 ? (field as Button)?.Content?.ToString() ?? string.Empty : label);
        Grid.SetColumn(field, 1); row.Children.Add(field);
        panel.Children.Add(row);
    }

    private static DataGrid ReadOnlyGrid() => new()
    {
        IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
        CanUserReorderColumns = false, CanUserSortColumns = false, SelectionMode = DataGridSelectionMode.Single,
        HeadersVisibility = DataGridHeadersVisibility.Column, EnableRowVirtualization = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static void AddColumn(DataGrid grid, string label, string field, double width, bool star = false) =>
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = label, Binding = new Binding(field),
            Width = new DataGridLength(width, star ? DataGridLengthUnitType.Star : DataGridLengthUnitType.Pixel)
        });
}
