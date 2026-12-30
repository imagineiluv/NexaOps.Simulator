using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.ViewModels;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

/// <summary>Native WPF profile editor; the existing ProfileDraft owns reference rewrites, ordering and validation.</summary>
internal sealed class ProfileEditorWindow : Window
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
    private readonly HashSet<TextBox> _invalidFields=[];
    private bool InvalidInput=>_invalidFields.Count>0;
    private readonly ButtonWidget _save=BenchDialogs.Button("저장",Icons.Save,null,ButtonVariant.Primary),
        _undo=BenchDialogs.IconButton("되돌리기",BenchIcons.Undo),_redo=BenchDialogs.IconButton("다시 하기",BenchIcons.Redo);
    private readonly ButtonWidget _rename;
    private readonly WrapPanel _itemTools=new(){Margin=new Thickness(0,6,0,0)};
    public string? SavedPath=>_workspace.SavedPath;
    public ProfileEditorWindow(ProfileEditWorkspace workspace)
    {
        _workspace=workspace;Title="프로필 편집";Width=1040;Height=760;MinWidth=760;MinHeight=510;BenchDialogs.Dress(this);
        var root=new DockPanel{Margin=new Thickness(12)};
        var top=new DockPanel{Margin=new Thickness(0,0,0,8),LastChildFill=false};
        foreach(var button in new[]{_undo,_redo,BenchDialogs.IconButton("전체 JSON 편집",BenchIcons.Braces,RawEditor)})top.Children.Add(button);
        _undo.Click+=(_,_)=>{if(Draft.Undo())FillItems();};_redo.Click+=(_,_)=>{if(Draft.Redo())FillItems();};
        _save.Click+=(_,_)=>Save(false);
        foreach(var button in new[]{_save,BenchDialogs.Button("다른 이름으로 저장",null,()=>Save(true))}){DockPanel.SetDock(button,Dock.Right);top.Children.Add(button);}
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var bottom=new StackPanel();bottom.Children.Add(_notice);bottom.Children.Add(BenchDialogs.Heading("검증 결과"));bottom.Children.Add(_problems);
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
            FillItems();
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
                    Draft.StepsOf(ScenarioIndex).Select((step,index)=>$"{index+1}. {ProfileDraft.TextOf(step,"label") ?? ProfileDraft.TextOf(step,"msg") ?? ProfileDraft.TextOf(step,"sig") ?? "단계"}").ToArray();
            }
            else if(General)_items.ItemsSource=new[]{"프로그램 정보"};
            else _items.ItemsSource=Draft.ItemsOf(List).Select(item=>$"{item.Id} {ProfileDraft.TextOf(item.Node,"name")??ProfileDraft.TextOf(item.Node,"title")}").ToArray();
            _items.SelectedIndex=_items.Items.Count>0?Math.Clamp(old,0,_items.Items.Count-1):-1;
        }
        finally{_filling=false;}
        RenderFields();
    }
    private JsonNode? Node()=>ItemIndex<0?null:General?Draft.Root:Steps?Draft.StepsOf(ScenarioIndex)[ItemIndex]:Draft.ItemsOf(List)[ItemIndex].Node;

    private void RenderFields()
    {
        _fields.Children.Clear();_invalidFields.Clear();
        _itemTools.IsEnabled=!General;_rename.IsEnabled=!Steps&&ItemIndex>=0;
        if(Node() is not JsonNode node){Validate();return;}
        if(node is JsonObject obj)
        {
            foreach(var pair in obj.ToArray())
            {
                if((!General && !Steps && pair.Key=="id") || (!General && !Steps && List==DraftList.Scenarios && pair.Key=="steps"))continue;
                if(General && pair.Key is "participants" or "modes" or "links" or "signals" or "messages" or "scenarios")continue;
                Field(pair.Key,pair.Value,value=>obj[pair.Key]=value);
            }
            var add=BenchDialogs.Button("필드 추가",Icons.Add,()=>
            {
                if(Prompt("필드 추가","필드 이름","",key=>key.Length==0?"필드 이름 필요":obj.ContainsKey(key)?"이미 있는 필드":null) is not { } added)return;
                Draft.Change(()=>obj[added]=JsonValue.Create(""));RenderFields();
            });
            add.HorizontalAlignment=HorizontalAlignment.Left;
            _fields.Children.Add(add);
        }
        else if(!General&&!Steps && List==DraftList.Signals)
        {
            string id=Draft.ItemsOf(List)[ItemIndex].Id;
            Field("PLC 주소",node,value=>Draft.Root["signals"]![id]=value);
        }
        Validate();
    }

    private void Field(string name,JsonNode? value,Action<JsonNode?> set)
    {
        bool plain=value is JsonValue scalar && scalar.TryGetValue<string>(out _);
        string original=plain?value!.GetValue<string>():value?.ToJsonString(new JsonSerializerOptions{WriteIndented=true})??"null";
        var input=new TextBox{Text=original,AcceptsReturn=!plain,TextWrapping=TextWrapping.Wrap,MinHeight=original.Contains('\n')?65:30,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        System.Windows.Automation.AutomationProperties.SetName(input,name);
        var field=new FormFieldWidget{Label=name,Content=input,Margin=new Thickness(3,0,3,10)};
        FormFieldWidget.SetLabelPlacement(field,LabelPlacement.Top);
        _fields.Children.Add(field);
        input.TextChanged+=(_,_)=>{
            if(_filling)return;
            try
            {
                JsonNode? next=plain?JsonValue.Create(input.Text):JsonNode.Parse(input.Text);
                Draft.Change(()=>set(next),typing:$"{_kind.SelectedIndex}/{ScenarioIndex}/{ItemIndex}/{name}");
                field.ErrorText=null;_invalidFields.Remove(input);Validate();
            }
            catch(JsonException){_invalidFields.Add(input);field.ErrorText="JSON 형식 오류";_save.IsEnabled=false;}
        };
    }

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
    private void Validate()
    {
        var problems=Draft.Check();_problems.Text=problems.Count==0?"검증 통과":string.Join("\n",problems.Select(problem=>$"{problem.Where} · {problem.Text}"));
        _save.IsEnabled=!InvalidInput&&problems.Count==0;
        _undo.IsEnabled=Draft.CanUndo;_redo.IsEnabled=Draft.CanRedo;
    }
    private void Save(bool asCopy)
    {
        if(InvalidInput||Draft.Check().Count>0){Validate();return;}
        string? path=_workspace.SourcePath;
        if(path is null||asCopy||_workspace.IsBundled(path))
        {
            var picker=new SaveFileDialog {Filter="시나리오 프로필 (*.json)|*.json",FileName=path is null?"profile.json":Path.GetFileName(path)};
            if(picker.ShowDialog(this)!=true)return;
            path=picker.FileName;
        }
        string? error=_workspace.Save(path,()=>BenchDialogs.Ask(this,"덮어쓰기 확인",$"이미 있거나 다른 곳에서 바뀐 파일\n{path}","덮어쓰기",destructive:true));
        if(error is not null){_notice.Text=error;return;}
        _closed=true;DialogResult=true;
    }
}
