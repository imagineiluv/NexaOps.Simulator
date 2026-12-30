using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

/// <summary>Explicit offline comparison for two already-read, unchanged native YAML files.</summary>
internal sealed class NativeCompatibilityPanel : UserControl
{
    private readonly SimulatorWorkspace _plc,_secs;
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBox _summary=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=112,MaxHeight=160};
    private readonly DataGrid _settings,_diagnostics;
    internal TextBox DeviceName {get;}=new(){MinWidth=160,MaxLength=128,Margin=new Thickness(4)};
    internal TextBox LinkName {get;}=new(){MinWidth=160,MaxLength=128,Margin=new Thickness(4)};
    internal Button InspectButton {get;}=new(){Content="호환성 사전 점검",Margin=new Thickness(4),Padding=new Thickness(10,6,10,6)};
    internal NativeCompatibilityReport? Result {get;private set;}
    internal string Status=>_status.Text;

    public NativeCompatibilityPanel(SimulatorWorkspace plc,SimulatorWorkspace secs)
    {
        _plc=plc;_secs=secs;
        var root=new DockPanel{Margin=new Thickness(8)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="PLC / SECS 호환성 사전 점검",FontSize=19,FontWeight=FontWeights.Bold,Margin=new Thickness(0,0,0,5)});
        header.Children.Add(Label("PLC와 SECS 탭에서 선택한 YAML을 각각 읽거나 저장한 뒤, 정확한 devices[].name 및 secs[].name을 입력하세요."));
        header.Children.Add(Label("연결 설정의 매핑 가능 여부만 확인합니다. Native 에뮬레이터/시뮬레이터 기능 전체와 동일하지 않습니다. 설정 반영, 통신, 실행, 외부 참조 접근을 하지 않습니다."));
        var selection=new WrapPanel{Margin=new Thickness(0,4,0,5)};
        selection.Children.Add(Label("PLC 장치 이름"));selection.Children.Add(DeviceName);
        selection.Children.Add(Label("SECS 링크 이름"));selection.Children.Add(LinkName);
        selection.Children.Add(InspectButton);header.Children.Add(selection);
        AutomationProperties.SetName(DeviceName,"호환성 PLC 장치 이름");AutomationProperties.SetName(LinkName,"호환성 SECS 링크 이름");
        AutomationProperties.SetName(InspectButton,"호환성 사전 점검");
        var useLink=new Button{Content="SECS 탭의 이름 가져오기",Margin=new Thickness(4),Padding=new Thickness(6,4,6,4)};
        useLink.Click+=(_,_)=>LinkName.Text=_secs.Paths.LinkName;
        selection.Children.Add(useLink);
        header.Children.Add(_status);header.Children.Add(_summary);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        _settings=GridOf(("YAML 항목",nameof(NativeCompatibilitySetting.Path),270),("상태",nameof(NativeCompatibilitySetting.Status),130),
            ("값 / 참조",nameof(NativeCompatibilitySetting.Value),180),("출처",nameof(NativeCompatibilitySetting.Origin),100),("설명",nameof(NativeCompatibilitySetting.Detail),450));
        _diagnostics=GridOf(("진단",nameof(NativeCompatibilityDiagnostic.Code),210),("위치",nameof(NativeCompatibilityDiagnostic.Path),280),
            ("심각도",nameof(NativeCompatibilityDiagnostic.Severity),90),("설명",nameof(NativeCompatibilityDiagnostic.Message),450));
        var tabs=new TabControl{Margin=new Thickness(0,5,0,0)};
        tabs.Items.Add(new TabItem{Header="설정별 매핑 상태",Content=_settings});
        tabs.Items.Add(new TabItem{Header="경고 / 차단 사유",Content=_diagnostics});
        root.Children.Add(tabs);Content=root;
        DeviceName.TextChanged+=(_,_)=>Invalidate();LinkName.TextChanged+=(_,_)=>Invalidate();
        InspectButton.Click+=(_,_)=>Inspect();
        Invalidate();
    }
    public void Invalidate()
    {
        Result=null;_summary.Clear();_settings.ItemsSource=null;_diagnostics.ItemsSource=null;
        _status.Text="YAML을 읽거나 저장한 후 점검을 실행하세요. 결과는 점검 시점의 스냅샷이며 변경 후 다시 점검해야 합니다.";
    }
    private void Inspect()
    {
        Invalidate();
        if(string.IsNullOrWhiteSpace(DeviceName.Text)||string.IsNullOrWhiteSpace(LinkName.Text))
        {_status.Text="PLC 장치 이름과 SECS 링크 이름을 각각 명시적으로 선택하세요.";return;}
        if(_plc.SnapshotForInspection(out string plcYaml) is string plcProblem)
        {_status.Text="PLC: "+plcProblem;return;}
        if(_secs.SnapshotForInspection(out string secsYaml) is string secsProblem)
        {_status.Text="SECS: "+secsProblem;return;}
        try
        {
            var inspection=NativeSimulatorConfigInspector.Inspect(plcYaml,secsYaml,DeviceName.Text,LinkName.Text);
            Result=NativeCompatibilityReport.From(inspection);
            _summary.Text=Result.Summary;_settings.ItemsSource=Result.Settings;_diagnostics.ItemsSource=Result.Diagnostics;
            _status.Text=$"오프라인 사전 점검 완료 · {Result.Settings.Count}개 설정, {Result.Diagnostics.Count}개 진단 · 원본 저장/실행/연결 없음";
        }
        catch(Exception)
        {
            // Parsing diagnostics can contain secrets in implementation error messages; never echo them.
            _status.Text="오프라인 점검을 완료하지 못했습니다. 원본 YAML과 선택 이름을 확인하세요.";
        }
    }
    private static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,3,4,3),VerticalAlignment=VerticalAlignment.Center};
    private static DataGrid GridOf(params (string Header,string Property,double Width)[] columns)
    {
        var grid=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
            EnableRowVirtualization=true,EnableColumnVirtualization=true,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        foreach(var column in columns)
            grid.Columns.Add(new DataGridTextColumn {Header=column.Header,Binding=new Binding(column.Property),Width=column.Width});
        return grid;
    }
}
