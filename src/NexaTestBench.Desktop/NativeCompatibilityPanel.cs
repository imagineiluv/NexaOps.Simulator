using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using NexaOps.Common.Wpf;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>Explicit offline comparison for two already-read, unchanged native YAML files.</summary>
    internal sealed class NativeCompatibilityPanel : UserControl
    {
        private readonly SimulatorWorkspace _plc,_secs;
        private readonly StatusBadgeWidget _verdict=new(){VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,0,8,0)};
        private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
        private readonly TextBox _summary=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalContentAlignment=VerticalAlignment.Top,Padding=new Thickness(10,8,10,8),Margin=new Thickness(3,6,3,4),MaxHeight=150};
        private readonly DataGrid _settings,_diagnostics;
        private readonly TabItem _settingsTab=new(),_diagnosticsTab=new();
        internal TextBox DeviceName {get;}=new(){MaxLength=128};
        internal TextBox LinkName {get;}=new(){MaxLength=128};
        internal ButtonWidget InspectButton {get;}=BenchDialogs.Button("점검",BenchIcons.Checklist,null,ButtonVariant.Primary);
        internal NativeCompatibilityReport? Result {get;private set;}
        internal string Status=>_status.Text;

        public NativeCompatibilityPanel(SimulatorWorkspace plc,SimulatorWorkspace secs)
        {
            _plc=plc;_secs=secs;
            var root=new DockPanel{Margin=new Thickness(10)};
            var header=new StackPanel();
            header.Children.Add(BenchDialogs.Muted("PLC와 SECS의 연결 설정을 TestBench에서 쓸 수 있는지만 확인. 설정 반영, 통신, 실행은 하지 않고 YAML에 적힌 다른 파일도 열지 않음"));

            var selection=new Grid{Margin=new Thickness(0,0,0,4)};
            foreach(var width in new[]{new GridLength(1,GridUnitType.Star),new GridLength(1,GridUnitType.Star),GridLength.Auto,GridLength.Auto})selection.ColumnDefinitions.Add(new(){Width=width});
            var useLink=BenchDialogs.Button("이름 가져오기",null,()=>LinkName.Text=_secs.Paths.LinkName);
            useLink.ToolTip="SECS 시뮬레이터 설정에 적은 링크 이름 가져오기";AutomationProperties.SetName(useLink,"SECS 링크 이름 가져오기");
            FrameworkElement[] cells=new FrameworkElement[]{NameField(DeviceName,"PLC 장치 이름","YAML의 devices에 적힌 name"),NameField(LinkName,"SECS 링크 이름","YAML의 secs에 적힌 name"),useLink,InspectButton};
            for(int column=0;column<cells.Length;column++){Grid.SetColumn(cells[column],column);selection.Children.Add(cells[column]);}
            // 이름 칸 아래에는 도움말이 있으므로 버튼은 입력 칸 높이에 맞춘다.
            useLink.VerticalAlignment=InspectButton.VerticalAlignment=VerticalAlignment.Top;useLink.Margin=new Thickness(0,22,6,0);InspectButton.Margin=new Thickness(3,22,3,0);
            AutomationProperties.SetName(InspectButton,"호환성 점검");
            header.Children.Add(selection);

            var line=new DockPanel{Margin=new Thickness(0,2,0,0)};
            DockPanel.SetDock(_verdict,Dock.Left);line.Children.Add(_verdict);line.Children.Add(_status);
            AutomationProperties.SetName(_summary,"점검 결과 요약");
            header.Children.Add(line);header.Children.Add(_summary);
            DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);

            _settings=GridOf("설정 목록",("상태",nameof(NativeCompatibilitySetting.StatusText),130),("YAML 항목",nameof(NativeCompatibilitySetting.Path),270),
                ("값",nameof(NativeCompatibilitySetting.Value),170),("출처",nameof(NativeCompatibilitySetting.Origin),70),("설명",nameof(NativeCompatibilitySetting.Detail),0));
            _diagnostics=GridOf("문제 목록",("구분",nameof(NativeCompatibilityDiagnostic.SeverityText),130),("위치",nameof(NativeCompatibilityDiagnostic.Path),270),
                ("설명",nameof(NativeCompatibilityDiagnostic.Message),0));
            _settingsTab.Content=_settings;_diagnosticsTab.Content=_diagnostics;
            var tabs=new TabControl{Margin=new Thickness(0,4,0,0)};
            tabs.Items.Add(_settingsTab);tabs.Items.Add(_diagnosticsTab);
            root.Children.Add(tabs);Content=root;
            DeviceName.TextChanged+=(_,_)=>Invalidate();LinkName.TextChanged+=(_,_)=>Invalidate();
            InspectButton.Click+=(_,_)=>Inspect();
            Invalidate();
        }
        public void Invalidate()
        {
            Result=null;_summary.Clear();_settings.ItemsSource=null;_diagnostics.ItemsSource=null;
            _summary.Visibility=_verdict.Visibility=Visibility.Collapsed;
            _settingsTab.Header="설정 목록";_diagnosticsTab.Header="문제 목록";
            _status.Text="점검 전. PLC와 SECS의 YAML을 읽은 뒤 점검. 설정을 바꾸면 다시 점검 필요";
        }
        private void Inspect()
        {
            Invalidate();
            if(string.IsNullOrWhiteSpace(DeviceName.Text)||string.IsNullOrWhiteSpace(LinkName.Text))
            {_status.Text="PLC 장치 이름과 SECS 링크 이름 필요";return;}
            if(_plc.SnapshotForInspection(out string plcYaml) is string plcProblem)
            {_status.Text="PLC: "+plcProblem;return;}
            if(_secs.SnapshotForInspection(out string secsYaml) is string secsProblem)
            {_status.Text="SECS: "+secsProblem;return;}
            try
            {
                var inspection=NativeSimulatorConfigInspector.Inspect(plcYaml,secsYaml,DeviceName.Text,LinkName.Text);
                Result=NativeCompatibilityReport.From(inspection);
                _summary.Text=Result.Summary;_settings.ItemsSource=Result.Settings;_diagnostics.ItemsSource=Result.Diagnostics;
                _verdict.Text=Result.Verdict;_verdict.Tone=Result.CanMapTransport?VisualTone.Success:VisualTone.Danger;
                _summary.Visibility=_verdict.Visibility=Visibility.Visible;
                _settingsTab.Header=$"설정 목록 ({Result.Settings.Count})";_diagnosticsTab.Header=$"문제 목록 ({Result.Diagnostics.Count})";
                // 쓸 수 없을 때는 사유가 있는 목록을 먼저 보인다.
                (Result.CanMapTransport?_settingsTab:_diagnosticsTab).IsSelected=true;
                _status.Text="점검한 때의 결과. 저장, 실행, 연결은 하지 않음";
            }
            catch(Exception)
            {
                // Parsing diagnostics can contain secrets in implementation error messages; never echo them.
                _status.Text="점검하지 못함. YAML과 입력한 이름 확인 필요";
            }
        }
        internal IEnumerable<GridLayout> Remember(LayoutStore store)=>new[]{TableMemory.Keep(_settings,"CheckSettings",store),TableMemory.Keep(_diagnostics,"CheckProblems",store)};
        private static FormFieldWidget NameField(TextBox input,string label,string hint)
        {
            var field=new FormFieldWidget{Label=label,Hint=hint,Content=input,Margin=new Thickness(3,0,8,0)};
            FormFieldWidget.SetLabelPlacement(field,LabelPlacement.Top);
            AutomationProperties.SetName(input,label);
            return field;
        }
        /// <summary>첫 열은 색 있는 배지로 보인다. 너비 0은 남는 자리를 모두 쓰고 긴 글은 줄을 바꾼다.</summary>
        private static DataGrid GridOf(string name,params (string Header,string Property,double Width)[] columns)
        {
            var grid=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
                EnableRowVirtualization=true,EnableColumnVirtualization=true,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
            AutomationProperties.SetName(grid,name);
            var badge=new Style(typeof(StatusBadgeWidget));badge.Setters.Add(new Setter(MarginProperty,new Thickness(6,0,6,0)));
            var wrap=new Style(typeof(TextBlock));wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));wrap.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            foreach(var (header,property,width) in columns)
            {
                DataGridBoundColumn column=grid.Columns.Count==0?new TableStatusColumn{ToneBinding=new Binding("Tone"),ElementStyle=badge}:new DataGridTextColumn{ElementStyle=wrap};
                column.Header=header;column.Binding=new Binding(property){Mode=BindingMode.OneWay};
                column.Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):width;if(width==0)column.MinWidth=260;
                grid.Columns.Add(column);
            }
            return grid;
        }
    }
}
