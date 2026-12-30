using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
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
    private readonly TextBox _problems=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Height=105};
    private readonly TextBlock _notice=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    private bool _filling,_closed;
    private readonly HashSet<TextBox> _invalidFields=[];
    private bool InvalidInput=>_invalidFields.Count>0;
    private readonly Button _save=new(){Content="저장",Padding=new Thickness(12,6,12,6)},_undo=new(){Content="되돌리기"},_redo=new(){Content="다시 하기"};
    public string? SavedPath=>_workspace.SavedPath;
    public ProfileEditorWindow(ProfileEditWorkspace workspace)
    {
        _workspace=workspace;Title="프로필 편집";Width=1040;Height=760;MinWidth=760;MinHeight=510;WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=14;
        var root=new DockPanel{Margin=new Thickness(12)};
        var top=new WrapPanel{Margin=new Thickness(0,0,0,8)};
        void Btn(Panel panel,string text,Action run){var button=new Button{Content=text,Margin=new Thickness(3),Padding=new Thickness(10,5,10,5)};button.Click+=(_,_)=>run();panel.Children.Add(button);}
        top.Children.Add(_undo);top.Children.Add(_redo);_undo.Click+=(_,_)=>{if(Draft.Undo())FillItems();};_redo.Click+=(_,_)=>{if(Draft.Redo())FillItems();};
        Btn(top,"전체 JSON",RawEditor);Btn(top,"검사",Validate);Btn(top,"다른 이름으로 저장",()=>Save(true));top.Children.Add(_save);_save.Click+=(_,_)=>Save(false);
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var bottom=new StackPanel();bottom.Children.Add(_notice);bottom.Children.Add(new TextBlock{Text="검증 결과",FontWeight=FontWeights.Bold,Margin=new Thickness(0,5,0,2)});bottom.Children.Add(_problems);
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        var body=new Grid();body.ColumnDefinitions.Add(new(){Width=new GridLength(270)});body.ColumnDefinitions.Add(new(){Width=new GridLength(5)});body.ColumnDefinitions.Add(new());root.Children.Add(body);
        var left=new DockPanel();
        _kind.Margin=new Thickness(2,2,2,6);DockPanel.SetDock(_kind,Dock.Top);left.Children.Add(_kind);
        _scenarios.Margin=new Thickness(2,0,2,6);DockPanel.SetDock(_scenarios,Dock.Top);left.Children.Add(_scenarios);
        var controls=new WrapPanel();Btn(controls,"추가",Add);Btn(controls,"복사",Copy);Btn(controls,"삭제",Remove);Btn(controls,"↑",()=>Move(-1));Btn(controls,"↓",()=>Move(1));Btn(controls,"ID 변경",Rename);
        DockPanel.SetDock(controls,Dock.Bottom);left.Children.Add(controls);left.Children.Add(_items);body.Children.Add(left);
        var split=new GridSplitter{Width=5,HorizontalAlignment=HorizontalAlignment.Stretch};Grid.SetColumn(split,1);body.Children.Add(split);
        var scroll=new ScrollViewer{Content=_fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Grid.SetColumn(scroll,2);body.Children.Add(scroll);
        Content=root;
        _kind.SelectionChanged+=(_,_)=>FillItems();_scenarios.SelectionChanged+=(_,_)=>{if(!_filling)FillItems();};_items.SelectionChanged+=(_,_)=>{if(!_filling)RenderFields();};
        Loaded+=(_,_)=>{
            if(File.Exists(_workspace.DraftPath)&&MessageBox.Show(this,"저장하지 않은 초안을 이어서 편집할까요?","초안 확인",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.Yes)==MessageBoxResult.Yes)_workspace.RestoreDraft();
            FillItems();
        };
        Closing+=(_,e)=>{
            if(_closed||!Draft.IsChanged)return;
            var answer=MessageBox.Show(this,"변경 내용을 초안으로 남길까요?\n예: 초안 저장, 아니오: 버리기, 취소: 편집 계속","편집 닫기",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
            if(answer==MessageBoxResult.Cancel){e.Cancel=true;return;}
            if(answer==MessageBoxResult.No){_workspace.DiscardDraft();return;}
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
        if(Node() is not JsonNode node){Validate();return;}
        if(node is JsonObject obj)
        {
            foreach(var pair in obj.ToArray())
            {
                if((!General && !Steps && pair.Key=="id") || (!General && !Steps && List==DraftList.Scenarios && pair.Key=="steps"))continue;
                if(General && pair.Key is "participants" or "modes" or "links" or "signals" or "messages" or "scenarios")continue;
                Field(pair.Key,pair.Value,value=>obj[pair.Key]=value);
            }
            var add=new Button{Content="필드 추가",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(4,12,4,4)};
            add.Click+=(_,_)=>{if(Prompt("필드 이름","새 필드") is {Length:>0} key && !obj.ContainsKey(key))
                {Draft.Change(()=>obj[key]=JsonValue.Create(""));RenderFields();}};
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
        _fields.Children.Add(new TextBlock{Text=name,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,3)});
        bool plain=value is JsonValue scalar && scalar.TryGetValue<string>(out _);
        string original=plain?value!.GetValue<string>():value?.ToJsonString(new JsonSerializerOptions{WriteIndented=true})??"null";
        var input=new TextBox{Text=original,AcceptsReturn=!plain,TextWrapping=TextWrapping.Wrap,MinHeight=plain?30:65,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        _fields.Children.Add(input);
        input.TextChanged+=(_,_)=>{
            if(_filling)return;
            try
            {
                JsonNode? next=plain?JsonValue.Create(input.Text):JsonNode.Parse(input.Text);
                Draft.Change(()=>set(next),typing:$"{_kind.SelectedIndex}/{ScenarioIndex}/{ItemIndex}/{name}");
                input.ClearValue(Border.BorderBrushProperty);_invalidFields.Remove(input);Validate();
            }
            catch(JsonException){_invalidFields.Add(input);input.BorderBrush=System.Windows.Media.Brushes.Red;_notice.Text=$"{name}: JSON 형식을 확인하세요.";_save.IsEnabled=false;}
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
        if(ItemIndex<0||General||MessageBox.Show(this,"선택 항목을 삭제할까요?","삭제",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        if(Steps)_notice.Text=Draft.RemoveStep(ScenarioIndex,ItemIndex)??"단계 삭제";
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
        if(Prompt("ID 변경",id) is string next)
        {
            if(Draft.Rename(List,ItemIndex,next) is string problem)_notice.Text=problem;
            else FillItems();
        }
    }
    private string? Prompt(string title,string value)
    {
        var window=new Window{Title=title,Width=420,Height=150,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new StackPanel{Margin=new Thickness(12)};var input=new TextBox{Text=value};panel.Children.Add(input);
        var okay=new Button{Content="확인",IsDefault=true,Margin=new Thickness(0,8,0,0)};okay.Click+=(_,_)=>window.DialogResult=true;panel.Children.Add(okay);window.Content=panel;
        return window.ShowDialog()==true?input.Text:null;
    }
    private void RawEditor()
    {
        var window=new Window{Title="전체 JSON 편집",Width=800,Height=630,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var root=new DockPanel{Margin=new Thickness(10)};var edit=new TextBox{Text=Draft.Written,AcceptsReturn=true,AcceptsTab=true,FontFamily=new System.Windows.Media.FontFamily("Consolas"),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        var accept=new Button{Content="적용",Padding=new Thickness(12,6,12,6)};DockPanel.SetDock(accept,Dock.Bottom);root.Children.Add(accept);root.Children.Add(edit);window.Content=root;
        accept.Click+=(_,_)=>{if(ProfileDraft.Read(edit.Text) is not { } next){MessageBox.Show(window,"프로필 JSON 형식 오류");return;}Draft.Replace(next);window.DialogResult=true;};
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
        string? error=_workspace.Save(path,()=>MessageBox.Show(this,"파일이 다른 곳에서 변경되었거나 이미 있습니다. 덮어쓸까요?","파일 확인",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)==MessageBoxResult.OK);
        if(error is not null){_notice.Text=error;return;}
        _closed=true;DialogResult=true;
    }
}
