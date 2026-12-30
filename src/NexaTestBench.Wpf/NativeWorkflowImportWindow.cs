using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace NexaTestBench.Wpf;

/// <summary>Explicitly select local native artifacts, inspect the conversion result, then open only an unsaved draft.</summary>
internal sealed class NativeWorkflowImportWindow : Window
{
    private readonly NativeImportReview _review;
    private readonly TextBox _plcWorkflow = new() { IsReadOnly = true }, _map = new() { IsReadOnly = true },
        _secsScenario = new() { IsReadOnly = true }, _smd = new() { IsReadOnly = true };
    private readonly ComboBox _order = new() { ItemsSource = new[] { "순서 선택 (두 원본 사용 시 필수)", "PLC → SECS", "SECS → PLC" }, SelectedIndex = 0 };
    private readonly ComboBox _owner = new() { ItemsSource = new[] { "SECS 역할 선택", "상위 TC Host", "HCM Equipment" }, SelectedIndex = 0 };
    private readonly TextBox _secsAddress = new() { Text = "127.0.0.1:57931" }, _t3 = new();
    internal TextBox PlcAddressBox { get; } = new() { Text = "127.0.0.1:57930" };
    internal Button PreviewButton { get; } = new() { Content = "변환 검사", Padding = new Thickness(12, 5, 12, 5) };
    internal Button AcceptButton { get; } = new() { Content = "검토한 초안 열기", Padding = new Thickness(12, 5, 12, 5), IsEnabled = false };
    internal TextBox DiagnosticBox { get; } = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 120, Text = "원본 파일을 선택하고 변환 검사를 실행하세요." };
    internal string? DraftJson { get; private set; }

    internal NativeWorkflowImportWindow(Func<NativeImportSelection, NativeImportPreview> convert)
    {
        _review = new(convert);
        Title = "PLC / SECS 원본 가져오기"; Width = 830; Height = 720; MinWidth = 560; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(14) };
        var title = new TextBlock { Text = "기존 원본을 선택하여 통합 실행 초안 만들기", FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0,0,0,6), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(title, Dock.Top); root.Children.Add(title);
        var disclaimer = new TextBlock { Text = "파일은 읽기 전용입니다. 두 원본은 순서를 명시해야 하며 지원하지 않는 노드나 메시지는 검사에서 알려줍니다. 초안 열기는 저장·연결·실행을 하지 않습니다.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12) };
        DockPanel.SetDock(disclaimer, Dock.Top); root.Children.Add(disclaimer);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,10,0,0) };
        var cancel = new Button { Content = "취소", IsCancel = true, Padding = new Thickness(12,5,12,5) };
        foreach (var button in new[] { PreviewButton, AcceptButton, cancel }) { button.Margin = new Thickness(4,0,0,0); buttons.Children.Add(button); }
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);

        var body = new StackPanel();
        FileRow(body, "PLC 워크플로우", _plcWorkflow, "PLC workflow (*.workflow)|*.workflow");
        FileRow(body, "PLC MAP XML", _map, "PLC MAP (*.xml)|*.xml");
        FileRow(body, "SECS 시나리오 YAML", _secsScenario, "SECS scenario (*.yaml, *.yml)|*.yaml;*.yml");
        FileRow(body, "SECS SMD", _smd, "SMD (*.smd, *.xml)|*.smd;*.xml");
        FieldRow(body, "통합 실행 순서", _order);
        FieldRow(body, "SECS 원본 역할", _owner);
        FieldRow(body, "PLC 로컬 주소", PlcAddressBox);
        FieldRow(body, "SECS 로컬 주소", _secsAddress);
        FieldRow(body, "SECS T3 (초, 필요 시)", _t3);
        body.Children.Add(new TextBlock { Text = "변환 결과·검토 항목", FontWeight = FontWeights.Bold, Margin = new Thickness(0,10,0,3) });
        body.Children.Add(DiagnosticBox);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        foreach (var text in new[] { _plcWorkflow, _map, _secsScenario, _smd, PlcAddressBox, _secsAddress, _t3 }) text.TextChanged += (_,_)=>Invalidate();
        _order.SelectionChanged += (_,_) => Invalidate(); _owner.SelectionChanged += (_,_) => Invalidate();
        PreviewButton.Click += (_,_) =>
        {
            var preview = _review.Preview(Selection());
            DiagnosticBox.Text = preview.Diagnostic + (preview.DraftJson is not null && preview.RequiresReview ? "\n경고를 검토한 후 초안을 여세요." : "");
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
        _order.SelectedIndex, _owner.SelectedIndex, _t3.Text, PlcAddressBox.Text, _secsAddress.Text);

    private void Invalidate()
    {
        _review.Invalidate();
        AcceptButton.IsEnabled = false;
        DraftJson = null;
        DiagnosticBox.Text = "입력 변경됨. 변환 검사를 다시 실행하세요.";
    }

    private void FileRow(Panel panel, string label, TextBox field, string filter)
    {
        var row = new DockPanel();
        var clear = new Button { Content = "지우기", Margin = new Thickness(4,0,0,0) };
        clear.Click += (_,_) => field.Clear();
        DockPanel.SetDock(clear, Dock.Right); row.Children.Add(clear);
        var browse = new Button { Content = "찾기…", Margin = new Thickness(4,0,0,0) };
        browse.Click += (_,_) =>
        {
            var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true, Multiselect = false };
            if (dialog.ShowDialog(this) == true) field.Text = dialog.FileName;
        };
        DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
        field.ToolTip = label; row.Children.Add(field);
        FieldRow(panel, label, row);
    }

    private static void FieldRow(Panel panel, string label, FrameworkElement field)
    {
        var row = new Grid { Margin = new Thickness(0,0,0,5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var title = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        row.Children.Add(title);
        Grid.SetColumn(field,1); row.Children.Add(field);
        panel.Children.Add(row);
    }
}
