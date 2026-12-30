using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

/// <summary>
/// Explicit, local configuration workspace for both installed simulator products.
/// It has no dependency on the simulator runtime or the TestBench run model.
/// </summary>
public partial class SimulatorSettingsPage : UserControl
{
    private readonly string _preferencesPath;
    private readonly SimulatorWorkspacePreferences _preferences;
    private readonly SimulatorWorkspace _plc,_secs;
    private readonly NativeCompatibilityPanel _compatibility;

    public SimulatorSettingsPage() : this(TesterFolder.Current) {}
    public SimulatorSettingsPage(string dataFolder) : this(dataFolder,new SimulatorProcessRunner()) {}
    internal SimulatorSettingsPage(string dataFolder,ISimulatorProcessRunner runner)
    {
        InitializeComponent();
        _preferencesPath=Path.Combine(dataFolder,"simulator-workspaces.json");
        _preferences=SimulatorWorkspacePreferences.Load(_preferencesPath);
        _plc=new(SimulatorKind.Plc,runner);_secs=new(SimulatorKind.Secs,runner);
        _plc.Configure(_preferences.Plc);_secs.Configure(_preferences.Secs);
        _compatibility=new NativeCompatibilityPanel(_plc,_secs);CompatibilityHost.Content=_compatibility;
        PlcHost.Content=BuildWorkspace(_plc);SecsHost.Content=BuildWorkspace(_secs);
        RefreshSnippet();
    }

    private void RefreshSnippet()
    {
        _preferences.Plc=_plc.Paths;_preferences.Secs=_secs.Paths;
        CoderText.Text=_preferences.CoderYaml();
    }
    private string? Persist()
    {
        RefreshSnippet();
        return _preferences.Save(_preferencesPath);
    }
    private Window? Owner=>Window.GetWindow(this);
    private bool ConfirmDiscard(SimulatorWorkspace model)
    {
        if(!model.IsDirty)return true;
        bool discard=MessageBox.Show(Owner,"저장하지 않은 YAML 변경이 있습니다. 버리고 계속할까요?","변경 확인",
            MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)==MessageBoxResult.OK;
        if(discard)model.DiscardEdits();
        return discard;
    }

    private UIElement BuildWorkspace(SimulatorWorkspace model)
    {
        bool plc=model.Kind==SimulatorKind.Plc;
        var dock=new DockPanel { Margin=new Thickness(8) };
        var paths=new Grid {Margin=new Thickness(0,0,0,6)};
        paths.ColumnDefinitions.Add(new(){Width=new GridLength(145)});
        paths.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        paths.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        paths.ColumnDefinitions.Add(new(){Width=new GridLength(180)});
        DockPanel.SetDock(paths,Dock.Top);dock.Children.Add(paths);
        var hint=new Expander { Header=plc?"PLC 전체 설정 및 에디터 기능":"SECS 전체 설정 및 에디터 기능",Margin=new Thickness(0,3,0,6),
            Content=new TextBlock {Margin=new Thickness(8),TextWrapping=TextWrapping.Wrap,Text=plc?
                "YAML: 장치/사용 여부/IP·포트/MAP/IOConfig/드라이버/초기값/워크플로우/스냅샷, 로그 및 원격 제어.\n기존 PLC 에디터: 장치 설정, MAP/태그/IOConfig, 워크플로우 편집 및 검증, 기대 시험·통신 로그·오류 설정.\n실제 장치 실행·태그 쓰기·오류 주입은 여기에서 수행하지 않습니다.":
                "YAML: 전체 연결 목록, 역할·Active/Passive, Device ID/주소·포트, SMD/시나리오 폴더, T3/T5/T6/T7/T8/Linktest, 자동 응답/S1F13, 사용 여부·파트너·로그·원격 제어.\n기존 SECS 에디터: SMD/메시지 본문 및 검사, 시나리오 및 트리거, 로그 변환·재생, 전체 타이머·통신 오류 설정.\n실제 메시지 송수신·연결은 여기에서 수행하지 않습니다." }};
        hint.SetResourceReference(Control.ForegroundProperty,"Text");
        DockPanel.SetDock(hint,Dock.Top);dock.Children.Add(hint);

        var status=new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,4,4,0) };
        System.Windows.Automation.AutomationProperties.SetName(status,"설정 상태");
        var diagnostic=new TextBox {IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=92,Visibility=Visibility.Collapsed,
            FontFamily=new FontFamily("Consolas"),Margin=new Thickness(0,4,0,0)};
        System.Windows.Automation.AutomationProperties.SetName(diagnostic,"검사 결과");
        diagnostic.TextChanged+=(_,_)=>diagnostic.Visibility=string.IsNullOrEmpty(diagnostic.Text)?Visibility.Collapsed:Visibility.Visible;
        var footer=new StackPanel { Margin=new Thickness(0,6,0,0) };
        var buttons=new WrapPanel();
        footer.Children.Add(buttons);footer.Children.Add(status);footer.Children.Add(diagnostic);
        DockPanel.SetDock(footer,Dock.Bottom);dock.Children.Add(footer);
        var yaml=new TextBox {AcceptsReturn=true,AcceptsTab=true,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas"),
            MaxLength=4*1024*1024,IsReadOnly=true,FontSize=13};
        System.Windows.Automation.AutomationProperties.SetName(yaml,"전체 YAML 편집");
        dock.Children.Add(yaml);

        bool filling=false,busy=false;
        TextBox? link=null;
        Button read=new() {Content="YAML 다시 읽기"},save=new(){Content="YAML 저장 (백업)"},checkButton=new(){Content="설정 검사 (--check --strict)"},
            editor=new(){Content=plc?"PLC 전체 설정 편집기":"SECS 전체 설정 편집기"};
        var fields=new List<(TextBox Box,TextBlock State,Func<string> Value,Func<string> Check)>();
        var pathButtons=new List<Button>();

        void Say(string text){status.Text=text;}
        void Refresh()
        {
            filling=true;
            try
            {
                foreach(var field in fields){field.Box.Text=field.Value();field.State.Text=field.Check();}
                yaml.Text=model.Text;yaml.IsReadOnly=busy||!model.IsLoaded;
            }
            finally{filling=false;}
            RefreshButtons();
        }
        void Select(WorkspacePaths next,bool loads)
        {
            if(model.Configure(next) is string problem){Say(problem);return;}
            _compatibility.Invalidate();
            if(loads)
            {
                string? error=model.Load();Say(error??"YAML을 읽었습니다. 수정·저장·검사는 각각 직접 실행합니다.");
                diagnostic.Clear();
            }
            if(Persist() is string persistence)Say(persistence);
            Refresh();
        }
        TextBox Row(string label,Func<string> value,Func<string> check,Action browse)
        {
            int row=paths.RowDefinitions.Count;
            paths.RowDefinitions.Add(new(){Height=GridLength.Auto});
            var caption=new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4)};
            var input=new TextBox{IsReadOnly=true,Margin=new Thickness(4,2,4,2),VerticalContentAlignment=VerticalAlignment.Center};
            System.Windows.Automation.AutomationProperties.SetName(input,label);
            var state=new TextBlock{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap,FontSize=12};
            var choose=new Button {Content="찾아보기…",Margin=new Thickness(4)};
            choose.Click+=(_,_)=>browse();pathButtons.Add(choose);
            Grid.SetRow(caption,row);Grid.SetRow(input,row);Grid.SetColumn(input,1);Grid.SetRow(choose,row);Grid.SetColumn(choose,2);
            Grid.SetRow(state,row);Grid.SetColumn(state,3);
            paths.Children.Add(caption);paths.Children.Add(input);paths.Children.Add(choose);paths.Children.Add(state);
            fields.Add((input,state,value,check));
            return input;
        }
        Row("작업 폴더",()=>model.Paths.Folder,()=>SimulatorWorkspace.LocalFolder(model.Paths.Folder)??"로컬 폴더",()=>{
            var dialog=new OpenFolderDialog{Title="PLC / SECS 작업 폴더 선택"};
            if(SimulatorWorkspace.LocalFolder(model.Paths.Folder) is null)dialog.InitialDirectory=model.Paths.Folder;
            if(dialog.ShowDialog(Owner)==true && ConfirmDiscard(model))Select(model.Paths with {Folder=dialog.FolderName,YamlPath=""},false);
        });
        Row("설정 YAML",()=>model.Paths.YamlPath,()=>SimulatorWorkspace.LocalFile(model.Paths.YamlPath,null)??"파일 있음",()=>{
            var dialog=new OpenFileDialog {Title="설정 YAML 선택",Filter="YAML (*.yaml;*.yml)|*.yaml;*.yml",CheckFileExists=true};
            if(SimulatorWorkspace.LocalFolder(model.Paths.Folder) is null)dialog.InitialDirectory=model.Paths.Folder;
            if(dialog.ShowDialog(Owner)==true && ConfirmDiscard(model))
                Select(model.Paths with {YamlPath=dialog.FileName,Folder=string.IsNullOrWhiteSpace(model.Paths.Folder)?Path.GetDirectoryName(dialog.FileName)!:model.Paths.Folder},true);
        });
        Row("검사 CLI",()=>model.Paths.CliPath,()=>model.ExecutableStatus(model.Paths.CliPath,model.CliName),()=>ChooseExe(true));
        Row("설정 전용 편집기",()=>model.Paths.EditorPath,()=>model.ExecutableStatus(model.Paths.EditorPath,model.EditorName),()=>ChooseExe(false));
        void ChooseExe(bool cli)
        {
            string expected=cli?model.CliName:model.EditorName;
            var dialog=new OpenFileDialog{Title=expected+" 선택",Filter=expected+"|"+expected,CheckFileExists=true};
            string prior=cli?model.Paths.CliPath:model.Paths.EditorPath;
            if(SimulatorWorkspace.LocalFile(prior,expected) is null)dialog.InitialDirectory=Path.GetDirectoryName(prior)!;
            if(dialog.ShowDialog(Owner)!=true)return;
            if(SimulatorWorkspace.LocalFile(dialog.FileName,expected) is string error){Say(error);return;}
            Select(cli?model.Paths with {CliPath=dialog.FileName}:model.Paths with {EditorPath=dialog.FileName},false);
        }
        if(!plc)
        {
            int row=paths.RowDefinitions.Count;
            paths.RowDefinitions.Add(new(){Height=GridLength.Auto});
            var label=new TextBlock{Text="SECS 링크 이름",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4)};
            link=new TextBox{Text=model.Paths.LinkName,Margin=new Thickness(4),MaxLength=128};
            System.Windows.Automation.AutomationProperties.SetName(link,"SECS 링크 이름");
            var note=new TextBlock{Text="YAML의 secs[].name (정확한 링크 이름)",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5),VerticalAlignment=VerticalAlignment.Center,FontSize=12};
            Grid.SetRow(label,row);Grid.SetRow(link,row);Grid.SetColumn(link,1);Grid.SetRow(note,row);Grid.SetColumn(note,2);Grid.SetColumnSpan(note,2);
            paths.Children.Add(label);paths.Children.Add(link);paths.Children.Add(note);
            link.TextChanged+=(_,_)=>{model.Configure(model.Paths with {LinkName=link.Text});_compatibility.Invalidate();RefreshButtons();};
            link.LostFocus+=(_,_)=>{if(Persist() is string problem)Say(problem);};
        }


        foreach(Button button in new[]{read,save,checkButton,editor})buttons.Children.Add(button);
        void RefreshButtons()
        {
            foreach(Button button in pathButtons)button.IsEnabled=!busy;
            if(link is not null)link.IsEnabled=!busy;
            read.IsEnabled=!busy&&!string.IsNullOrWhiteSpace(model.Paths.YamlPath);
            save.IsEnabled=!busy&&model.IsDirty;
            checkButton.IsEnabled=!busy&&model.IsLoaded&&!model.IsDirty&&!string.IsNullOrWhiteSpace(model.Paths.CliPath);
            editor.IsEnabled=!busy&&model.IsLoaded&&!model.IsDirty&&!string.IsNullOrWhiteSpace(model.Paths.EditorPath)&&(plc||!string.IsNullOrWhiteSpace(model.Paths.LinkName));
            yaml.IsReadOnly=busy||!model.IsLoaded;
        }
        yaml.TextChanged+=(_,_)=>{
            if(filling)return;
            model.Text=yaml.Text;_compatibility.Invalidate();
            Say(model.IsDirty?"저장하지 않은 변경이 있습니다. 저장은 장치 설정을 적용하지 않습니다.":"YAML 변경 없음.");
            diagnostic.Clear();RefreshButtons();
        };
        read.Click+=(_,_)=>{
            if(!ConfirmDiscard(model))return;
            _compatibility.Invalidate();
            Say(model.Load()??"YAML을 다시 읽었습니다.");diagnostic.Clear();Refresh();
        };
        save.Click+=(_,_)=>{
            _compatibility.Invalidate();
            string? problem=model.Save();
            Say(problem??($"YAML 저장 완료. 사용 전에 검사를 실행하세요. 자동 적용/장치 시작 없음. 백업: {model.LastBackup}"));
            diagnostic.Clear();Refresh();
        };
        checkButton.Click+=async (_,_)=>{
            busy=true;RefreshButtons();Say("검사 중 (최대 30초). 연결/장치 시작 없음.");diagnostic.Clear();
            try
            {
                var result=await model.CheckAsync(CancellationToken.None);
                Say(result.Success?"설정 검사 통과. 자동 적용 없음.":"설정 검사 실패 또는 취소. 장치 시작 없음.");
                diagnostic.Text=result.Diagnostic;
            }
            finally{busy=false;RefreshButtons();}
        };
        editor.Click+=(_,_)=>{
            // An explicit owner click is required. The only launch mode is --edit-only.
            var result=model.OpenEditor();Say(result.Message);diagnostic.Clear();
        };
        Refresh();
        Say("저장된 경로만 표시합니다. YAML을 읽거나 검사할 때까지 장치를 시작하지 않습니다.");
        return dock;
    }

    private void CopyCoder(object sender,RoutedEventArgs e)
    {
        try {Clipboard.SetText(CoderText.Text);}
        catch(System.Runtime.InteropServices.ExternalException){MessageBox.Show(Owner,"클립보드가 사용 중입니다.","복사 실패");}
    }
}
