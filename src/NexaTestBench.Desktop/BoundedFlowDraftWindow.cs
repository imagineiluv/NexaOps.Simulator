using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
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
        internal ButtonWidget AddRepeatButton { get; } = BenchDialogs.Button("반복 추가", Icons.Add);
        internal ButtonWidget AddBranchButton { get; } = BenchDialogs.Button("분기 추가", Icons.Add);
        internal ButtonWidget RemoveButton { get; } = BenchDialogs.IconButton("선택 블록 삭제", Icons.Delete);
        internal ButtonWidget PreviewButton { get; } = BenchDialogs.Button("검증", BenchIcons.Checklist);
        internal ButtonWidget AcceptButton { get; } = BenchDialogs.Button("초안 열기", null, null, ButtonVariant.Primary);
        internal ListBox OperationList { get; } = new() { DisplayMemberPath = nameof(BoundedFlowOperation.Description), MinHeight = 60 };
        internal TextBox DiagnosticBox { get; } = new()
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(10,8,10,8), MinHeight = 65, MaxHeight = 92
        };
        internal string? DraftJson { get; private set; }
        internal ScenarioFlowDraftResult? AcceptedPreview { get; private set; }

        internal BoundedFlowDraftWindow(string profileJson, string modeId, string scenarioId, Func<string>? currentSource = null)
        {
            _review = new(profileJson, modeId, scenarioId, currentSource);
            Title = "분기 / 반복 초안";
            Width = 1020; Height = 740; MinWidth = 780; MinHeight = 610;
            BenchDialogs.Dress(this);
            AcceptButton.DisabledReason = "검증 통과 필요";
            var root = new DockPanel { Margin = new Thickness(14) };
            var header = new StackPanel();
            header.Children.Add(BenchDialogs.Heading(_review.SourceTitle));
            header.Children.Add(BenchDialogs.Muted("검토용 초안. 분기는 시험 방식으로만 결정. PLC/SECS 실행 조건, 재시도, 안전과 시간 기준은 바꾸지 않음"));
            DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

            var cancel = BenchDialogs.Button("취소"); cancel.IsCancel = true;
            PreviewButton.IsDefault = true;
            var footer = BenchDialogs.Footer(BenchDialogs.HelpButton(this), cancel, PreviewButton, AcceptButton);
            DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.42, GridUnitType.Star), MinWidth = 260 });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.58, GridUnitType.Star), MinWidth = 420 });
            var source = new DockPanel();
            var sourceTitle = BenchDialogs.Heading("원본 단계 (바뀌지 않음)");
            DockPanel.SetDock(sourceTitle, Dock.Top); source.Children.Add(sourceTitle);
            AddColumn(SourceGrid, "번호", nameof(BoundedFlowSourceRow.Number), 54);
            AddColumn(SourceGrid, "단계", nameof(BoundedFlowSourceRow.Label), 1, star: true);
            AddColumn(SourceGrid, "종류", nameof(BoundedFlowSourceRow.Kind), 84);
            AddColumn(SourceGrid, "표시", nameof(BoundedFlowSourceRow.Visibility), 58);
            SourceGrid.ItemsSource = _review.SourceRows;
            source.Children.Add(SourceGrid); body.Children.Add(source);

            var right = new DockPanel();
            Grid.SetColumn(right, 2); body.Children.Add(right);
            TabControl configuration = ConfigurationTabs;
            BoundedFlowSourceRow[] choices = _review.SourceRows.Where(row => row.Visible).ToArray();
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
            Row(repeat, "시작 단계", RepeatStart);
            Row(repeat, "단계 수 (시작 포함)", RepeatCount);
            Row(repeat, "반복 횟수", RepeatTimes);
            Row(repeat, " ", AddRepeatButton);
            configuration.Items.Add(new TabItem { Header = "반복", Content = repeat });

            var branch = Form();
            Row(branch, "시험 방식", ConditionMode);
            Row(branch, "시작 단계", BranchStart);
            Row(branch, "이 방식의 단계 수", ThenCount);
            Row(branch, "다른 방식의 단계 수", ElseCount);
            ThenCount.ToolTip = "시작 단계부터, 고른 시험 방식에서만 실행할 단계 수";
            ElseCount.ToolTip = "바로 뒤에 이어지는, 다른 시험 방식에서만 실행할 단계 수";
            Row(branch, " ", AddBranchButton);
            configuration.Items.Add(new TabItem { Header = "분기", Content = branch });
            DockPanel.SetDock(configuration, Dock.Top); right.Children.Add(configuration);

            var list = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            var operationHeader = new DockPanel();
            DockPanel.SetDock(RemoveButton, Dock.Right); operationHeader.Children.Add(RemoveButton);
            var operationTitle = BenchDialogs.Heading("적용할 블록"); operationTitle.VerticalAlignment = VerticalAlignment.Center;
            operationHeader.Children.Add(operationTitle);
            DockPanel.SetDock(operationHeader, Dock.Top); list.Children.Add(operationHeader);
            OperationList.MaxHeight = 90; list.Children.Add(OperationList);
            DockPanel.SetDock(list, Dock.Top); right.Children.Add(list);

            var diagnostic = new StackPanel { Margin = new Thickness(0, 0, 0, 7) };
            diagnostic.Children.Add(BenchDialogs.Heading("검증 결과"));
            diagnostic.Children.Add(DiagnosticBox);
            DockPanel.SetDock(diagnostic, Dock.Top); right.Children.Add(diagnostic);

            var preview = new DockPanel();
            var previewTitle = BenchDialogs.Heading("펼친 단계");
            DockPanel.SetDock(previewTitle, Dock.Top); preview.Children.Add(previewTitle);
            AddColumn(OccurrenceGrid, "원본", nameof(BoundedFlowOutputRow.SourceNumber), 56);
            AddColumn(OccurrenceGrid, "단계", nameof(BoundedFlowOutputRow.Label), 1, star: true);
            AddColumn(OccurrenceGrid, "회차", nameof(BoundedFlowOutputRow.Occurrence), 56);
            AddColumn(OccurrenceGrid, "초안 순서", nameof(BoundedFlowOutputRow.OutputNumber), 84);
            AddColumn(OccurrenceGrid, "상태", nameof(BoundedFlowOutputRow.State), 72);
            TableMemory.Follow(this, SourceGrid, "FlowSource");
            TableMemory.Follow(this, OccurrenceGrid, "FlowOutput");
            preview.Children.Add(OccurrenceGrid); right.Children.Add(preview);
            root.Children.Add(body); Content = root;

            bool valid = _review.SourceProblems.Count == 0;
            AddRepeatButton.IsEnabled = AddBranchButton.IsEnabled = valid;
            RefreshOperations();
            Invalidate(valid ? "원본 단계와 범위를 골라 블록 추가. 추가한 블록만 검증" : string.Join("\n", _review.SourceProblems));

            foreach (TextBox box in new[] { RepeatCount, ThenCount, ElseCount })
                box.TextChanged += (_, _) => Invalidate("입력 바뀜. 블록 추가 후 다시 검증 필요");
            foreach (ComboBox box in new[] { RepeatStart, RepeatTimes, BranchStart, ConditionMode })
                box.SelectionChanged += (_, _) => Invalidate("입력 바뀜. 블록 추가 후 다시 검증 필요");
            OperationList.SelectionChanged += (_, _) => RemoveButton.IsEnabled = OperationList.SelectedIndex >= 0;
            AddRepeatButton.Click += (_, _) =>
            {
                if (RepeatStart.SelectedItem is not BoundedFlowSourceRow row ||
                    !CountOf(RepeatCount, out int count) || RepeatTimes.SelectedItem is not int times)
                {
                    Invalidate($"시작 단계, 1 이상의 단계 수, 2~{ScenarioFlowDraftCompiler.MaximumRepeat}회 반복 횟수 필요");
                    return;
                }
                if (!_review.AddRepeat(row.Index, count, times))
                {
                    Invalidate("블록 수 제한 초과"); return;
                }
                RefreshOperations(); Invalidate("반복 블록 추가됨. 검증 필요");
            };
            AddBranchButton.Click += (_, _) =>
            {
                if (BranchStart.SelectedItem is not BoundedFlowSourceRow row ||
                    !CountOf(ThenCount, out int thenCount) || !CountOf(ElseCount, out int elseCount) ||
                    ConditionMode.SelectedItem is not BoundedFlowMode mode)
                {
                    Invalidate("시작 단계, 두 묶음에 1 이상의 단계 수, 시험 방식 필요");
                    return;
                }
                if (!_review.AddBranch(row.Index, thenCount, elseCount, mode.Id))
                {
                    Invalidate("블록 수 제한 초과"); return;
                }
                RefreshOperations(); Invalidate("분기 블록 추가됨. 검증 필요");
            };
            RemoveButton.Click += (_, _) =>
            {
                _review.RemoveAt(OperationList.SelectedIndex);
                RefreshOperations(); Invalidate("블록 목록 바뀜. 다시 검증 필요");
            };
            PreviewButton.Click += (_, _) =>
            {
                var result = _review.Preview();
                DraftJson = null; AcceptedPreview = null;
                AcceptButton.IsEnabled = result.IsSuccess && result.RequiresReview;
                OccurrenceGrid.ItemsSource = result.Occurrences.Select(row => BoundedFlowOutputRow.Of(row, _review.SourceRows)).ToArray();
                DiagnosticBox.Text = result.IsSuccess
                    ? $"검증됨 · 선택 {result.Occurrences.Count(row => row.Disposition == ScenarioFlowDisposition.Selected)}개 · 미선택 {result.Occurrences.Count(row => row.Disposition == ScenarioFlowDisposition.NotSelected)}개 · 숨김 {result.Occurrences.Count(row => row.Disposition == ScenarioFlowDisposition.NotVisible)}개\n" +
                        "미선택과 숨김 단계는 실행이나 합격으로 세지 않음. 초안을 열어도 자동 실행 없음\n" +
                        "원본 확인값: " + result.SourceRevision[..12]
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
                Invalidate("원본이나 블록이 바뀜. 다시 검증하거나 창을 새로 열기");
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
        private static StackPanel Form() => new() { Margin = new Thickness(7, 4, 7, 4) };

        private static void Row(Panel panel, string label, FrameworkElement field)
        {
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            if (field is ComboBox) field.Margin = new Thickness(0);
            if (field is Button) field.HorizontalAlignment = HorizontalAlignment.Left;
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
}
