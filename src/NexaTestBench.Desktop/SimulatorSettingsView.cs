using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NexaEmulator.Desktop;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>시뮬레이터 하나의 설정 파일 화면. 파일을 고르고, 읽고, 고쳐 저장하고, 검사한다. 단추는 모두 사람이 직접 누르며 장치를 시작하거나 연결하지 않는다.</summary>
    internal sealed class SimulatorSettingsView : UserControl
    {
        private readonly SimulatorWorkspace _model;
        private readonly Func<string?> _persist;
        private readonly Action _changed;
        private readonly List<(FormFieldWidget Field,TextBox Box,Func<string> Value,Func<string?> Problem,Func<string?> Detail)> _paths=new();
        private readonly List<ButtonWidget> _browse=new();
        private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,10,0)};
        private readonly TextBox _diagnostic=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Top,
            MaxHeight=110,Visibility=Visibility.Collapsed,FontFamily=new FontFamily("Consolas"),Padding=new Thickness(10,8,10,8),Margin=new Thickness(3,6,3,0)};
        private bool _filling,_busy;

        internal SimulatorSettingsView(SimulatorWorkspace model,Func<string?> persist,Action changed)
        {
            (_model,_persist,_changed)=(model,persist,changed);
            bool plc=model.Kind==SimulatorKind.Plc;
            ReadButton=BenchDialogs.Button("읽기",Icons.Refresh,Read);SaveButton=BenchDialogs.Button("저장",Icons.Save,Save);
            CheckButton=BenchDialogs.Button("설정 검사",BenchIcons.Checklist);CheckButton.Click+=async(_,_)=>await CheckAsync();
            EditorButton=BenchDialogs.Button("전용 편집기",Icons.Edit,OpenEditor);
            SaveButton.ToolTip="원래 파일을 백업한 뒤 저장";CheckButton.ToolTip="검사 프로그램으로 저장한 설정 파일만 검사. 장치 시작이나 연결 없음";EditorButton.ToolTip="설정 편집만 하는 프로그램 열기. 장치 시작이나 연결 없음";
            foreach(var (button,name) in new[]{(ReadButton,"설정 파일 읽기"),(SaveButton,"설정 파일 저장"),(CheckButton,"설정 검사"),(EditorButton,"전용 편집기 열기")})AutomationProperties.SetName(button,name);

            var root=new DockPanel{Margin=new Thickness(10)};
            var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            top.Children.Add(BenchDialogs.Muted(plc?"PLC 에뮬레이터의 설정 파일만 편집하는 화면. 여기서는 장치 실행, 연결, 태그 쓰기, 오류 주입을 하지 않음":
                "SECS 시뮬레이터의 설정 파일만 편집하는 화면. 여기서는 연결과 메시지 송수신을 하지 않음"));
            PathRow(top,"작업 폴더","폴더 선택",()=>model.Paths.Folder,()=>SimulatorWorkspace.LocalFolder(model.Paths.Folder),null,ChooseFolder);
            FileButton=PathRow(top,"설정 파일","파일 선택",()=>model.Paths.YamlPath,()=>SimulatorWorkspace.LocalFile(model.Paths.YamlPath,null),null,ChooseYaml);
            if(!plc)
            {
                LinkName=new TextBox{Text=model.Paths.LinkName,MaxLength=128};
                top.Children.Add(Row("링크 이름",LinkName,"YAML의 secs에 적힌 name. 전용 편집기에서 열 링크"));
                LinkName.TextChanged+=(_,_)=>{model.Configure(model.Paths with{LinkName=LinkName.Text});_changed();RefreshButtons();};
                LinkName.LostFocus+=(_,_)=>{if(_persist() is string problem)Say(problem,VisualTone.Danger);};
            }
            var tools=new StackPanel{Margin=new Thickness(0,6,0,0)};
            PathRow(tools,"검사 프로그램","파일 선택",()=>model.Paths.CliPath,()=>SimulatorWorkspace.LocalFile(model.Paths.CliPath,model.CliName),()=>model.ExecutableStatus(model.Paths.CliPath,model.CliName),()=>ChooseProgram(true));
            PathRow(tools,"전용 편집기","파일 선택",()=>model.Paths.EditorPath,()=>SimulatorWorkspace.LocalFile(model.Paths.EditorPath,model.EditorName),()=>model.ExecutableStatus(model.Paths.EditorPath,model.EditorName),()=>ChooseProgram(false));
            // 둘 다 골라 두었으면 접어 둔다. 고르지 않았으면 검사와 편집기를 쓸 수 없는 사유가 보이게 편다.
            Programs=new Expander{Header="검사 프로그램과 전용 편집기의 위치",Content=tools,Margin=new Thickness(3,2,3,4),
                IsExpanded=string.IsNullOrWhiteSpace(model.Paths.CliPath)||string.IsNullOrWhiteSpace(model.Paths.EditorPath)};
            top.Children.Add(Programs);

            var bar=new DockPanel{Margin=new Thickness(0,2,0,6)};
            var left=new StackPanel{Orientation=Orientation.Horizontal};foreach(var button in new[]{ReadButton,SaveButton,CheckButton})left.Children.Add(button);
            var right=new StackPanel{Orientation=Orientation.Horizontal};
            right.Children.Add(EditorButton);
            right.Children.Add(BenchDialogs.IconButton("편집할 수 있는 설정",BenchIcons.Help,()=>BenchDialogs.Tell(Window.GetWindow(this),"편집할 수 있는 설정",Editable(plc))));
            DockPanel.SetDock(left,Dock.Left);DockPanel.SetDock(right,Dock.Right);bar.Children.Add(left);bar.Children.Add(right);bar.Children.Add(_status);
            AutomationProperties.SetName(_status,"설정 상태");AutomationProperties.SetLiveSetting(_status,AutomationLiveSetting.Polite);
            top.Children.Add(bar);

            AutomationProperties.SetName(_diagnostic,"검사 결과");
            _diagnostic.TextChanged+=(_,_)=>_diagnostic.Visibility=string.IsNullOrEmpty(_diagnostic.Text)?Visibility.Collapsed:Visibility.Visible;
            DockPanel.SetDock(_diagnostic,Dock.Bottom);root.Children.Add(_diagnostic);
            AutomationProperties.SetName(Yaml,"설정 파일 내용");
            root.Children.Add(Yaml);Content=root;

            Yaml.TextChanged+=(_,_)=>
            {
                if(_filling)return;
                model.Text=Yaml.Text;_changed();
                if(model.IsDirty)Say("저장하지 않은 변경 있음. 저장해도 장치에는 적용하지 않음",VisualTone.Warning);else Say("바뀐 내용 없음");
                _diagnostic.Clear();RefreshButtons();
            };
            Refresh();
            Say(string.IsNullOrWhiteSpace(model.Paths.YamlPath)?"설정 파일 선택 필요":"읽기 전. 지난번에 고른 경로만 표시");
        }

        internal ButtonWidget ReadButton{get;}
        internal ButtonWidget SaveButton{get;}
        internal ButtonWidget CheckButton{get;}
        internal ButtonWidget EditorButton{get;}
        internal ButtonWidget FileButton{get;}
        internal Expander Programs{get;}
        internal TextBox? LinkName{get;}
        internal TextBox Yaml{get;}=new(){AcceptsReturn=true,AcceptsTab=true,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalContentAlignment=VerticalAlignment.Top,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas"),FontSize=13,MaxLength=4*1024*1024,IsReadOnly=true,Padding=new Thickness(10,8,10,8),Margin=new Thickness(3,0,3,0)};
        internal string Status=>_status.Text;
        internal bool HasUnsavedChanges=>_model.IsDirty;

        private static string Editable(bool plc)=>plc?
            "설정 파일: 장치, 사용 여부, IP와 포트, MAP, IOConfig, 드라이버, 초기값, 워크플로우, 스냅샷, 로그, 원격 제어\n\n전용 편집기: 장치 설정, MAP과 태그, IOConfig, 워크플로우 편집과 검증, 기대 시험, 통신 로그, 오류 설정":
            "설정 파일: 연결 목록, 역할과 Active/Passive, Device ID, 주소와 포트, SMD와 시나리오 폴더, T3/T5/T6/T7/T8, Linktest, 자동 응답, S1F13, 사용 여부, 로그, 원격 제어\n\n전용 편집기: SMD와 메시지 본문, 시나리오와 트리거, 로그 변환과 재생, 타이머, 통신 오류 설정";

        private static FormFieldWidget Row(string label,FrameworkElement content,string? hint=null)=>
            new(){Label=label,Content=content,Hint=hint,LabelWidth=100,Margin=new Thickness(3,0,3,5)};

        private ButtonWidget PathRow(Panel panel,string label,string choose,Func<string> value,Func<string?> problem,Func<string?>? detail,Action browse)
        {
            var box=new TextBox{IsReadOnly=true,VerticalContentAlignment=VerticalAlignment.Center};
            Appearance.SetPlaceholder(box,"선택 전");AutomationProperties.SetName(box,label);
            var button=BenchDialogs.Button(choose,Icons.FolderOpen,browse);button.Margin=new Thickness(6,0,0,0);
            AutomationProperties.SetName(button,$"{label} 선택");
            var line=new DockPanel();DockPanel.SetDock(button,Dock.Right);line.Children.Add(button);line.Children.Add(box);
            var field=Row(label,line);panel.Children.Add(field);
            _paths.Add((field,box,value,problem,detail??(()=>null)));_browse.Add(button);
            return button;
        }

        private void Say(string text,VisualTone tone=VisualTone.Neutral)
        {
            _status.Text=text;
            _status.SetResourceReference(TextBlock.ForegroundProperty,tone switch{VisualTone.Danger=>"Nx.Danger",VisualTone.Warning=>"Nx.Warning",VisualTone.Success=>"Nx.Success",_=>"Nx.TextMuted"});
        }
        private void Refresh()
        {
            _filling=true;
            try
            {
                foreach(var (field,box,value,problem,detail) in _paths)
                {
                    string path=value();bool chosen=!string.IsNullOrWhiteSpace(path);
                    string? wrong=chosen?problem():null;
                    box.Text=path;box.ToolTip=chosen?path:null;field.ErrorText=wrong;field.Hint=chosen&&wrong is null?detail():null;
                }
                Yaml.Text=_model.Text;
            }
            finally{_filling=false;}
            RefreshButtons();
        }
        private void RefreshButtons()
        {
            bool chosen=!string.IsNullOrWhiteSpace(_model.Paths.YamlPath);
            string? unread=_model.IsLoaded?null:chosen?"설정 파일 읽기 필요":"설정 파일 선택 필요";
            string? unsaved=unread??(_model.IsDirty?"저장하지 않은 변경 있음":null);
            void Allow(ButtonWidget button,string? reason){button.IsEnabled=!_busy&&reason is null;button.DisabledReason=_busy?"설정 검사 중":reason;}
            Allow(ReadButton,chosen?null:"설정 파일 선택 필요");
            Allow(SaveButton,unread??(_model.IsDirty?null:"바뀐 내용 없음"));
            Allow(CheckButton,unsaved??(string.IsNullOrWhiteSpace(_model.Paths.CliPath)?"검사 프로그램 선택 필요":null));
            Allow(EditorButton,unsaved??(string.IsNullOrWhiteSpace(_model.Paths.EditorPath)?"전용 편집기 선택 필요":LinkName is not null&&string.IsNullOrWhiteSpace(_model.Paths.LinkName)?"링크 이름 필요":null));
            foreach(var button in _browse)Allow(button,null);
            if(LinkName is not null)LinkName.IsEnabled=!_busy;
            ReadButton.Content=_model.IsLoaded?"다시 읽기":"읽기";
            // 다음에 할 일 하나만 도드라지게 한다: 파일 선택, 읽기, 저장, 검사 순서.
            var next=!chosen?FileButton:!_model.IsLoaded?ReadButton:_model.IsDirty?SaveButton:CheckButton;
            foreach(var button in new[]{FileButton,ReadButton,SaveButton,CheckButton})button.Variant=ReferenceEquals(button,next)&&button.IsEnabled?ButtonVariant.Primary:ButtonVariant.Secondary;
            Yaml.IsReadOnly=_busy||!_model.IsLoaded;
        }

        private bool ConfirmDiscard()
        {
            if(!_model.IsDirty)return true;
            bool discard=BenchDialogs.Ask(Window.GetWindow(this),"변경 버리기","저장하지 않은 설정 변경이 있습니다. 버리고 계속할까요?","버리고 계속",destructive:true);
            if(discard)_model.DiscardEdits();
            return discard;
        }
        private void Select(WorkspacePaths next,bool loads)
        {
            if(_model.Configure(next) is string problem){Say(problem,VisualTone.Danger);return;}
            if(loads)
            {
                if(_model.Load() is string error)Say(error,VisualTone.Danger);else Say("설정 파일을 읽음");
                _diagnostic.Clear();
            }
            else Say(string.IsNullOrWhiteSpace(_model.Paths.YamlPath)?"설정 파일 선택 필요":"경로를 바꿈");
            if(_persist() is string persistence)Say(persistence,VisualTone.Danger);
            _changed();Refresh();
        }
        private void ChooseFolder()
        {
            string? start=SimulatorWorkspace.LocalFolder(_model.Paths.Folder) is null?_model.Paths.Folder:null;
            if(FolderPicker.Pick(Window.GetWindow(this)!,"작업 폴더 선택",start) is string folder && ConfirmDiscard())Select(_model.Paths with{Folder=folder,YamlPath=""},false);
        }
        private void ChooseYaml()
        {
            var dialog=new OpenFileDialog{Title="설정 파일 선택",Filter="YAML (*.yaml;*.yml)|*.yaml;*.yml",CheckFileExists=true};
            if(SimulatorWorkspace.LocalFolder(_model.Paths.Folder) is null)dialog.InitialDirectory=_model.Paths.Folder;
            if(dialog.ShowDialog(Window.GetWindow(this))==true && ConfirmDiscard())
                Select(_model.Paths with{YamlPath=dialog.FileName,Folder=string.IsNullOrWhiteSpace(_model.Paths.Folder)?Path.GetDirectoryName(dialog.FileName)!:_model.Paths.Folder},true);
        }
        private void ChooseProgram(bool cli)
        {
            string expected=cli?_model.CliName:_model.EditorName;
            var dialog=new OpenFileDialog{Title=expected+" 선택",Filter=expected+"|"+expected,CheckFileExists=true};
            string prior=cli?_model.Paths.CliPath:_model.Paths.EditorPath;
            if(SimulatorWorkspace.LocalFile(prior,expected) is null)dialog.InitialDirectory=Path.GetDirectoryName(prior)!;
            if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
            if(SimulatorWorkspace.LocalFile(dialog.FileName,expected) is string error){Say(error,VisualTone.Danger);return;}
            Select(cli?_model.Paths with{CliPath=dialog.FileName}:_model.Paths with{EditorPath=dialog.FileName},false);
        }
        private void Read()
        {
            if(!ConfirmDiscard())return;
            if(_model.Load() is string problem)Say(problem,VisualTone.Danger);else Say("설정 파일을 읽음");
            _diagnostic.Clear();_changed();Refresh();
        }
        internal bool SaveForSwitch()
        {
            if(!HasUnsavedChanges)return true;
            if(_busy)return false;
            Save();
            return !HasUnsavedChanges;
        }

        private void Save()
        {
            if(_model.Save() is string problem)Say(problem,VisualTone.Danger);
            else Say($"저장함. 장치에는 적용하지 않음. 쓰기 전에 설정 검사 필요. 백업: {_model.LastBackup}",VisualTone.Success);
            _diagnostic.Clear();_changed();Refresh();
        }
        private async Task CheckAsync()
        {
            _busy=true;CheckButton.IsLoading=true;RefreshButtons();Say("검사 중 (최대 30초). 연결이나 장치 시작 없음",VisualTone.Info);_diagnostic.Clear();
            try
            {
                var result=await _model.CheckAsync(CancellationToken.None);
                if(result.Success)Say("설정 검사 통과. 장치에는 적용하지 않음",VisualTone.Success);else Say("설정 검사 실패 또는 취소. 장치 시작 없음",VisualTone.Danger);
                _diagnostic.Text=result.Diagnostic;
            }
            finally{_busy=false;CheckButton.IsLoading=false;RefreshButtons();}
        }
        private void OpenEditor()
        {
            // An explicit owner click is required. The only launch mode is --edit-only.
            var result=_model.OpenEditor();Say(result.Message,result.Pid is null?VisualTone.Danger:VisualTone.Neutral);_diagnostic.Clear();
        }
    }
}
