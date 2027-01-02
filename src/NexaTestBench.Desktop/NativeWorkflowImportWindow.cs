using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>Explicitly select local native artifacts, inspect the conversion result, then open only an unsaved draft.</summary>
    internal sealed class NativeWorkflowImportWindow : Window
    {
        private readonly NativeImportReview _review;
        private readonly TextBox _plcWorkflow = new() { IsReadOnly = true }, _map = new() { IsReadOnly = true },
            _secsScenario = new() { IsReadOnly = true }, _smd = new() { IsReadOnly = true };
        private readonly ComboBox _order = new() { ItemsSource = new[] { "순서 선택 (두 원본이면 필수)", "PLC → SECS", "SECS → PLC" , "PLC / SECS 교차 순서 직접 지정" }, SelectedIndex = 0 };
        private readonly TextBox _explicitOrder = new() { AcceptsReturn = true, MinHeight = 88, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 32768 };
        private readonly ComboBox _owner = new() { ItemsSource = new[] { "역할 선택", "상위 TC Host", "클라이언트 장비" }, SelectedIndex = 0 };
        private readonly TextBox _secsAddress = new() { Text = "127.0.0.1:57931" }, _t3 = new();
        internal TextBox PlcAddressBox { get; } = new() { Text = "127.0.0.1:57930" };
        internal ButtonWidget PreviewButton { get; } = BenchDialogs.Button("변환 검사", BenchIcons.Checklist);
        internal ButtonWidget AcceptButton { get; } = BenchDialogs.Button("초안 열기", null, null, ButtonVariant.Primary);
        internal TextBox DiagnosticBox { get; } = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(10,8,10,8), MinHeight = 120, Text = "원본 선택 후 변환 검사" };
        internal string? DraftJson { get; private set; }

        internal NativeWorkflowImportWindow(Func<NativeImportSelection, NativeImportPreview> convert)
        {
            _review = new(convert);
            Title = "PLC / SECS 원본 가져오기"; Width = 830; Height = 720; MinWidth = 560; MinHeight = 520;
            BenchDialogs.Dress(this);
            AcceptButton.IsEnabled = false; AcceptButton.DisabledReason = "변환 검사 필요";
            var root = new DockPanel { Margin = new Thickness(18) };
            var disclaimer = BenchDialogs.Muted("원본 파일은 그대로 유지. 지원하지 않는 노드와 메시지는 변환 검사에서 표시. 초안 열기는 저장, 연결, 실행을 하지 않음");
            DockPanel.SetDock(disclaimer, Dock.Top); root.Children.Add(disclaimer);

            var cancel = BenchDialogs.Button("취소"); cancel.IsCancel = true;
            var quality = BenchDialogs.Button("PLC 품질 검사", BenchIcons.Checklist, () => new WorkflowQualityWindow(_plcWorkflow.Text) { Owner = this }.ShowDialog());
            var buttons = BenchDialogs.Footer(BenchDialogs.HelpButton(this), quality, cancel, PreviewButton, AcceptButton);
            DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);

            var body = new StackPanel();
            FileRow(body, "PLC 워크플로우", _plcWorkflow, "PLC workflow (*.workflow)|*.workflow");
            FileRow(body, "PLC MAP XML", _map, "PLC MAP (*.xml)|*.xml");
            FileRow(body, "SECS 시나리오 YAML", _secsScenario, "SECS scenario (*.yaml, *.yml)|*.yaml;*.yml");
            FileRow(body, "SECS SMD", _smd, "SMD (*.smd, *.xml)|*.smd;*.xml");
            FieldRow(body, "통합 실행 순서", _order);
            FieldRow(body, "교차 실행 순서", _explicitOrder);
            var explicitOrderRow = (FrameworkElement)body.Children[body.Children.Count-1];
            explicitOrderRow.Visibility = Visibility.Collapsed;
            Appearance.SetPlaceholder(_explicitOrder, "한 줄에 하나의 단계 위치. 비워 두고 변환 검사를 누르면 필요한 단계 목록을 확인합니다.");
            FieldRow(body, "SECS 원본 역할", _owner);
            FieldRow(body, "PLC 로컬 주소", PlcAddressBox);
            FieldRow(body, "SECS 로컬 주소", _secsAddress);
            FieldRow(body, "SECS T3 (초)", _t3);
            Appearance.SetPlaceholder(_t3, "필요할 때만");
            var resultTitle = BenchDialogs.Heading("변환 결과"); resultTitle.Margin = new Thickness(3,12,3,5);
            body.Children.Add(resultTitle);
            body.Children.Add(DiagnosticBox);
            root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;
            foreach (var text in new[] { _plcWorkflow, _map, _secsScenario, _smd, PlcAddressBox, _secsAddress, _t3, _explicitOrder }) text.TextChanged += (_,_)=>Invalidate();
            _order.SelectionChanged += (_,_) => { UpdateExplicitOrder(); Invalidate(); }; _owner.SelectionChanged += (_,_) => Invalidate();
            _explicitOrder.TextChanged += (_,_) => UpdateExplicitOrder();
            void UpdateExplicitOrder() => explicitOrderRow.Visibility = _order.SelectedIndex == 3 || _explicitOrder.Text.Length != 0 ? Visibility.Visible : Visibility.Collapsed;
            PreviewButton.Click += (_,_) =>
            {
                var preview = _review.Preview(Selection());
                DiagnosticBox.Text = preview.Diagnostic + (preview.DraftJson is not null && preview.RequiresReview ? "\n경고 검토 후 초안 열기" : "");
                AcceptButton.IsEnabled = preview.DraftJson is not null;
            };
            AcceptButton.Click += (_,_) =>
            {
                DraftJson = _review.Accept(Selection());
                if (DraftJson is not null) DialogResult = true;
                else Invalidate();
            };
        }

        private NativeImportSelection Selection() => new(_plcWorkflow.Text, _map.Text, _secsScenario.Text, _smd.Text,
            _order.SelectedIndex, _owner.SelectedIndex, _t3.Text, PlcAddressBox.Text, _secsAddress.Text, _explicitOrder.Text);

        private void Invalidate()
        {
            _review.Invalidate();
            AcceptButton.IsEnabled = false;
            DraftJson = null;
            DiagnosticBox.Text = "입력 바뀜. 변환 검사 다시 필요";
        }

        private void FileRow(Panel panel, string label, TextBox field, string filter)
        {
            var row = new DockPanel();
            var clear = BenchDialogs.IconButton($"{label} 지우기", Icons.Close, field.Clear);
            DockPanel.SetDock(clear, Dock.Right); row.Children.Add(clear);
            var browse = BenchDialogs.IconButton($"{label} 선택", Icons.FolderOpen, () =>
            {
                var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true, Multiselect = false };
                if (dialog.ShowDialog(this) == true) field.Text = dialog.FileName;
            });
            // 고른 파일이 있을 때만 지우기가 보인다.
            clear.Visibility = Visibility.Collapsed;
            field.TextChanged += (_,_) => clear.Visibility = field.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Appearance.SetPlaceholder(field, "선택한 파일 없음");
            DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
            field.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(field);
            foreach (var button in new[] { clear, browse }) button.Margin = new Thickness(2,0,0,0);
            FieldRow(panel, label, row);
        }

        private static void FieldRow(Panel panel, string label, FrameworkElement field)
        {
            var row = new Grid { Margin = new Thickness(0,0,0,5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var title = new TextBlock { Text = label, Margin = new Thickness(3,0,0,0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            if (field is ComboBox) field.Margin = new Thickness(0);
            row.Children.Add(title);
            System.Windows.Automation.AutomationProperties.SetName(field is DockPanel files ? files.Children.OfType<TextBox>().Single() : field, label);
            Grid.SetColumn(field,1); row.Children.Add(field);
            panel.Children.Add(row);
        }
    }
}
