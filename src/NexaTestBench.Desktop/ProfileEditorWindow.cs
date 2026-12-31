using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.ViewModels;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>Native WPF profile editor; the existing ProfileDraft owns reference rewrites, ordering and validation.</summary>
    internal sealed partial class ProfileEditorWindow : Window
    {
        private readonly ProfileEditWorkspace _workspace;
        private ProfileDraft Draft=>_workspace.Draft;
        private readonly ComboBox _kind=new(){ItemsSource=new[]{"기본","참여자","시험 방식","연결","신호","메시지","시나리오","시나리오 단계"},SelectedIndex=0};
        private readonly ComboBox _scenarios=new(){Visibility=Visibility.Collapsed};
        private readonly ListBox _items=new();
        private readonly StackPanel _fields=new(){Margin=new Thickness(8)};
        private readonly TextBox _problems=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=105};
        private readonly TextBlock _notice=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
        private bool _filling,_closed;
        private readonly HashSet<TextBox> _invalidFields=new();
        private bool InvalidInput=>_invalidFields.Count>0;
        private readonly ButtonWidget _save=BenchDialogs.Button("저장",Icons.Save,null,ButtonVariant.Primary),
            _undo=BenchDialogs.IconButton("되돌리기",BenchIcons.Undo),_redo=BenchDialogs.IconButton("다시 하기",BenchIcons.Redo);
        private readonly ButtonWidget _rename;
        private readonly ButtonWidget _saveAs;
        private int _repairIndex=-1;
        private IReadOnlyList<DraftProblem> _currentProblems=Array.Empty<DraftProblem>();
        internal bool SaveAllowed=>_save.IsEnabled&&_saveAs.IsEnabled;
        private readonly WrapPanel _itemTools=new(){Margin=new Thickness(0,6,0,0)};
        public string? SavedPath=>_workspace.SavedPath;
        public ProfileEditorWindow(ProfileEditWorkspace workspace)
        {
            _workspace=workspace;Title="프로필 편집";Width=1040;Height=760;MinWidth=760;MinHeight=510;BenchDialogs.Dress(this);
            if(workspace.IsBlankDraft)
            {
                Title="빈 프로필 초안 편집";
                _notice.Text="빈 초안: 참여자 → 시험 방식 → 연결(필요한 경우) → 시나리오 → 단계 순서로 직접 추가하세요. 실제 시나리오와 판정이 완료되기 전에는 실행용 프로필 저장을 할 수 없습니다. 닫을 때 초안으로 남길 수 있습니다.";
            }
            if(workspace.IsRepair)
            {
                Title="프로필 오류 수정 (연결 / 실행 잠금)";
                _notice.Text="잘못된 프로필을 수정 전용으로 열었습니다. 실제 PLC 주소와 형식을 확인하세요. WORD / WORD-BIT 주소를 임의의 비트 주소로 바꾸지 마세요. 오류를 모두 수정하기 전까지 저장, 연결, 실행이 금지됩니다.";
            }
            var root=new DockPanel{Margin=new Thickness(12)};
            var top=new DockPanel{Margin=new Thickness(0,0,0,8),LastChildFill=false};
            foreach(var button in new[]{_undo,_redo,BenchDialogs.IconButton("전체 JSON 편집",BenchIcons.Braces,RawEditor),BenchDialogs.HelpButton(this)})top.Children.Add(button);
            if(workspace.IsRepair)top.Children.Add(BenchDialogs.Button("MAP 기준 자료형 변환",null,BrowseLegacyMap,ButtonVariant.Primary));
            _undo.Click+=(_,_)=>{if(Draft.Undo())FillItems();};_redo.Click+=(_,_)=>{if(Draft.Redo())FillItems();};
            _save.Click+=(_,_)=>Save(false);
            _saveAs=BenchDialogs.Button("다른 이름으로 저장",null,()=>Save(true));
            foreach(var button in new[]{_save,_saveAs}){DockPanel.SetDock(button,Dock.Right);top.Children.Add(button);}
            DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            var bottom=new StackPanel();bottom.Children.Add(_notice);bottom.Children.Add(BenchDialogs.Heading("검증 결과"));bottom.Children.Add(_problems);
            var validationActions=new WrapPanel();
            validationActions.Children.Add(BenchDialogs.Button("선택 오류로 이동",Icons.ChevronRight,SelectedProblem));
            validationActions.Children.Add(BenchDialogs.Button("다음 오류로 이동",Icons.ChevronRight,NextRepairProblem));
            bottom.Children.Add(validationActions);
            _problems.ToolTip="오류 줄을 선택하거나 두 번 클릭하면 해당 편집 항목으로 이동합니다. 값은 변경하지 않습니다.";
            _problems.MouseDoubleClick+=(_,_)=>SelectedProblem();
            DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            var body=new Grid();body.ColumnDefinitions.Add(new(){Width=new GridLength(270)});body.ColumnDefinitions.Add(new(){Width=new GridLength(5)});body.ColumnDefinitions.Add(new());root.Children.Add(body);
            var left=new DockPanel();
            _kind.Margin=new Thickness(2,2,2,6);DockPanel.SetDock(_kind,Dock.Top);left.Children.Add(_kind);
            _scenarios.Margin=new Thickness(2,0,2,6);DockPanel.SetDock(_scenarios,Dock.Top);left.Children.Add(_scenarios);
            _rename=BenchDialogs.IconButton("ID 변경",Icons.Edit,Rename);
            foreach(var button in new[]{BenchDialogs.IconButton("추가",Icons.Add,Add),BenchDialogs.IconButton("복사",Icons.Copy,Copy),_rename,
                BenchDialogs.IconButton("위로",Icons.ChevronUp,()=>Move(-1)),BenchDialogs.IconButton("아래로",Icons.ChevronDown,()=>Move(1)),
                BenchDialogs.IconButton("삭제",Icons.Delete,Remove)})_itemTools.Children.Add(button);
            DockPanel.SetDock(_itemTools,Dock.Bottom);left.Children.Add(_itemTools);left.Children.Add(_items);body.Children.Add(left);
            var split=new GridSplitter{Width=5,HorizontalAlignment=HorizontalAlignment.Stretch};Grid.SetColumn(split,1);body.Children.Add(split);
            var scroll=new ScrollViewer{Content=_fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Grid.SetColumn(scroll,2);body.Children.Add(scroll);
            Content=root;
            _kind.SelectionChanged+=(_,_)=>FillItems();_scenarios.SelectionChanged+=(_,_)=>{if(!_filling)FillItems();};_items.SelectionChanged+=(_,_)=>{if(!_filling)RenderFields();};
            Loaded+=(_,_)=>{
                if(File.Exists(_workspace.DraftPath)&&BenchDialogs.Ask(this,"저장하지 않은 초안 있음",null,"이어서 편집",cancel:"저장본 열기"))_workspace.RestoreDraft();
                FillItems();if(workspace.IsRepair)NavigateFirstRepairProblem();
            };
            Closing+=(_,e)=>{
                if(_closed||!Draft.IsChanged)return;
                var answer=MessageDialog.Show(this,new DialogQuestion("저장하지 않은 변경 있음","초안으로 남기면 다음에 이어서 편집 가능")
                    {AcceptText="초안으로 남기기",AlternativeText="버리기",CancelText="계속 편집",Tone=VisualTone.Warning});
                if(answer==DialogAnswer.Cancel){e.Cancel=true;return;}
                if(answer==DialogAnswer.Alternative){_workspace.DiscardDraft();return;}
                if(_workspace.KeepDraft() is string error){_notice.Text=error;e.Cancel=true;}
            };
            FillItems();
            if(workspace.IsRepair)NavigateFirstRepairProblem();
        }

        private void NavigateFirstRepairProblem()
        {
            _repairIndex=0;
            var errors=_workspace.Check();
            if(errors.Count>0)NavigateToProblem(errors[0]);
        }
        private void SelectedProblem()
        {
            if(_currentProblems.Count==0)return;
            int index=_problems.Text.Take(_problems.SelectionStart).Count(c=>c=='\n');
            if(index>=_currentProblems.Count)return;
            _repairIndex=index;NavigateToProblem(_currentProblems[index]);
        }
        private void NextRepairProblem()
        {
            var errors=_workspace.Check();
            if(errors.Count==0)return;
            _repairIndex=(_repairIndex+1)%errors.Count;
            NavigateToProblem(errors[_repairIndex]);
        }
        internal bool NavigateToProblem(DraftProblem problem)
        {
            if(problem.List is not { } list){_kind.SelectedIndex=0;FillItems(0);}
            else if(problem.Step>=0&&list==DraftList.Scenarios)
            {
                _kind.SelectedIndex=7;
                _scenarios.SelectedIndex=problem.Item;
                FillItems(problem.Step);
            }
            else
            {
                _kind.SelectedIndex=(int)list+1;
                FillItems(problem.Item<0?0:problem.Item);
            }
            if(problem.Field is string field && _shown.TryGetValue(field.Split('/')[0],out var widget))
            {
                widget.BringIntoView();
                if(widget.Content is FrameworkElement input){input.Focus();if(input is TextBox box)box.SelectAll();}
                return true;
            }
            return false;
        }

        private bool General=>_kind.SelectedIndex==0;
        private bool Steps=>_kind.SelectedIndex==7;
        private DraftList List=>(DraftList)(_kind.SelectedIndex-1);
        private int ItemIndex=>_items.SelectedIndex;
        private int ScenarioIndex=>Math.Max(0,_scenarios.SelectedIndex);
        private void FillItems(int? selection=null)
        {
            if(_filling)return;
            _filling=true;
            try
            {
                int old=selection ?? ItemIndex;
                _invalidFields.Clear();
                _scenarios.Visibility=Steps?Visibility.Visible:Visibility.Collapsed;
                if(Steps)
                {
                    int scenario=ScenarioIndex;
                    _scenarios.ItemsSource=Draft.ItemsOf(DraftList.Scenarios).Select(item=>$"{item.Id} {ProfileDraft.TextOf(item.Node,"name")}").ToArray();
                    _scenarios.SelectedIndex=Math.Min(scenario,_scenarios.Items.Count-1);
                    _items.ItemsSource=_scenarios.Items.Count==0?Array.Empty<string>():
                        Draft.StepsOf(ScenarioIndex).Select(NameOf).ToArray();
                }
                else if(General)_items.ItemsSource=new[]{"프로그램 정보"};
                else _items.ItemsSource=Draft.ItemsOf(List).Select(item=>$"{item.Id} {ProfileDraft.TextOf(item.Node,"name")??ProfileDraft.TextOf(item.Node,"title")}").ToArray();
                _items.SelectedIndex=_items.Items.Count>0?Bcl.Clamp(old,0,_items.Items.Count-1):-1;
            }
            finally{_filling=false;}
            RenderFields();
        }
        private JsonNode? Node()=>ItemIndex<0?null:General?Draft.Root:Steps?Draft.StepsOf(ScenarioIndex)[ItemIndex]:Draft.ItemsOf(List)[ItemIndex].Node;

        private void Add()
        {
            if(General)return;
            if(Steps){if(_scenarios.Items.Count==0)return;int index=ItemIndex+1;Draft.InsertStep(ScenarioIndex,index,Draft.NewStep(ScenarioIndex,ItemIndex));FillItems(index);}
            else FillItems(Draft.Add(List));
        }
        private void Copy()
        {
            if(ItemIndex<0||General)return;
            if(Steps){int index=ItemIndex+1;Draft.InsertStep(ScenarioIndex,index,(JsonObject)Draft.StepsOf(ScenarioIndex)[ItemIndex].DeepClone());FillItems(index);}
            else FillItems(Draft.Copy(List,ItemIndex));
        }
        private void Remove()
        {
            if(ItemIndex<0||General||!BenchDialogs.Ask(this,"선택 항목 삭제",_items.SelectedItem?.ToString(),"삭제",destructive:true))return;
            if(Steps)_notice.Text=Draft.RemoveStep(ScenarioIndex,ItemIndex)??"";
            else Draft.Remove(List,ItemIndex);
            FillItems();
        }
        private void Move(int direction)
        {
            if(ItemIndex<0||General)return;
            FillItems(Steps?Draft.MoveStep(ScenarioIndex,ItemIndex,direction):Draft.Move(List,ItemIndex,direction));
        }
        private void Rename()
        {
            if(ItemIndex<0||General||Steps)return;
            string id=Draft.ItemsOf(List)[ItemIndex].Id;
            if(Prompt("ID 변경","새 ID",id,next=>Draft.Rename(List,ItemIndex,next)) is not null)FillItems();
        }
        private string? Prompt(string title,string label,string value,Func<string,string?> accept)
        {
            var window=new TextPrompt(title,label,value,accept){Owner=this};
            return window.ShowDialog()==true?window.Input.Text.Trim():null;
        }
        private void RawEditor()
        {
            var window=new Window{Title="전체 JSON 편집",Width=800,Height=630,MinWidth=420,MinHeight=300,Owner=this};BenchDialogs.Dress(window);
            var root=new DockPanel{Margin=new Thickness(10)};var edit=new TextBox{Text=Draft.Written,AcceptsReturn=true,AcceptsTab=true,FontFamily=new System.Windows.Media.FontFamily("Consolas"),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
            var field=new FormFieldWidget{Label="프로필 JSON",Content=edit};FormFieldWidget.SetLabelPlacement(field,LabelPlacement.Top);edit.TextChanged+=(_,_)=>field.ErrorText=null;
            var cancel=BenchDialogs.Button("취소");cancel.IsCancel=true;
            var accept=BenchDialogs.Button("적용",Icons.Check,()=>{if(ProfileDraft.Read(edit.Text) is not { } next){field.ErrorText="프로필 JSON 형식 오류";return;}Draft.Replace(next);window.DialogResult=true;},ButtonVariant.Primary);
            var footer=BenchDialogs.Footer(cancel,accept);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(field);window.Content=root;
            if(window.ShowDialog()==true)FillItems();
        }
        private void Save(bool asCopy)
        {
            if(InvalidInput||_workspace.Check().Count>0){Validate();return;}
            string? path=_workspace.SourcePath;
            if(path is null||asCopy||_workspace.IsRepair||_workspace.IsBundled(path))
            {
                var picker=new SaveFileDialog {Filter="시나리오 프로필 (*.json)|*.json",FileName=path is null?"profile.json":_workspace.IsRepair?Path.GetFileNameWithoutExtension(path)+"-repaired.json":Path.GetFileName(path)};
                if(picker.ShowDialog(this)!=true)return;
                path=picker.FileName;
            }
            string? error=_workspace.IsRepair?_workspace.SaveNew(path):_workspace.Save(path,()=>BenchDialogs.Ask(this,"덮어쓰기 확인",$"이미 있거나 다른 곳에서 바뀐 파일\n{path}","덮어쓰기",destructive:true));
            if(error is not null){_notice.Text=error;return;}
            _closed=true;DialogResult=true;
        }
    }
}
