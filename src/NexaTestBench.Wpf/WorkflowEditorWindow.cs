using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

/// <summary>Native sequential workflow designer. The document remains a ProfileDraft; execution is elsewhere.</summary>
internal sealed class WorkflowEditorWindow : Window
{
    private WorkflowDraftWorkspace _workspace;
    private readonly ComboBox _scenarios=new(){MinWidth=180},_modes=new(){MinWidth=140};
    private readonly ListBox _cards=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly WorkflowCanvas _canvas=new();
    private readonly StackPanel _fields=new();
    private readonly ListBox _problems=new(){MaxHeight=115};
    private readonly TextBlock _notice=new(){TextWrapping=TextWrapping.Wrap},_path=new(){TextWrapping=TextWrapping.Wrap},_details=new(){TextWrapping=TextWrapping.Wrap};
    private readonly CheckBox _keepSlots=new(){Content="이동 시 시간 위치 유지",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,6,0)};
    private readonly ComboBox _template=new(){ItemsSource=new StepTemplate[]{new("Manual","사람 확인"),new("Message","메시지"),new("PLC","PLC 신호"),new("Wait","대기")},SelectedIndex=0,MinWidth=110,ToolTip="추가할 단계 종류"};
    private readonly ButtonWidget _undo,_redo,_useSaved,_import;
    private readonly Dictionary<string,(string Before,Func<string> Read,bool Json,bool Required)> _inputs=new(StringComparer.Ordinal);
    private bool _refreshing,_allowClose,_imported;
    private int _scenario,_index=-1;
    private Func<Window,string?>? _nativeImport;
    public Func<Window,string?>? NativeImport
    {
        get=>_nativeImport;
        set{_nativeImport=value;_import.Visibility=value is null?Visibility.Collapsed:Visibility.Visible;}
    }
    public string? SavedPath=>_workspace.SavedPath;
    internal int CardCount=>_cards.Items.Count;
    internal int SelectedScenario=>_scenario;
    internal WorkflowDraftWorkspace Workspace=>_workspace;

    public WorkflowEditorWindow(WorkflowDraftWorkspace workspace,string? scenarioId=null,string? modeId=null)
    {
        _workspace=workspace;
        Title="NexaTestBench · 워크플로우 편집기";Width=1180;Height=800;MinWidth=960;MinHeight=620;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;FontFamily=new FontFamily("Malgun Gothic");FontSize=13;
        WindowPlaces.Follow(this);
        UseLayoutRounding=true;SnapsToDevicePixels=true;
        BenchTheme.Apply(this,false);
        SetResourceReference(BackgroundProperty,"Surface");SetResourceReference(ForegroundProperty,"Text");
        _undo=Tool("실행 취소",BenchIcons.Undo,()=>Undo(false),"실행 취소 (Ctrl+Z)");_redo=Tool("다시 실행",BenchIcons.Redo,()=>Undo(true),"다시 실행 (Ctrl+Y)");
        _useSaved=Act("저장본 열기",Icons.FolderOpen,UseSaved,"마지막으로 저장한 프로필을 TestBench에서 열기");_useSaved.IsEnabled=false;
        _import=Act("PLC / SECS 원본 가져오기",Icons.FolderOpen,Import);_import.Visibility=Visibility.Collapsed;
        var root=new DockPanel();root.SetResourceReference(BackgroundProperty,"Surface");
        var title=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)};
        title.Children.Add(new TextBlock{Text="워크플로우 편집기",FontSize=15,FontWeight=FontWeights.SemiBold});
        _path.TextWrapping=TextWrapping.NoWrap;_path.TextTrimming=TextTrimming.CharacterEllipsis;_path.FontSize=11;
        _path.SetResourceReference(ForegroundProperty,"Nx.TextMuted");_path.SetBinding(ToolTipProperty,new System.Windows.Data.Binding("Text"){Source=_path});
        title.Children.Add(_path);
        var selectors=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        _scenarios.MaxWidth=215;_modes.MaxWidth=175;
        selectors.Children.Add(_scenarios);selectors.Children.Add(Tool("시나리오 그룹 편집",Icons.Edit,EditGroup));
        selectors.Children.Add(_modes);selectors.Children.Add(_import);
        var headerGrid=new DockPanel();DockPanel.SetDock(selectors,Dock.Right);headerGrid.Children.Add(selectors);headerGrid.Children.Add(title);
        var header=new Border{Child=headerGrid};header.SetResourceReference(StyleProperty,"Nx.HeaderBar");
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var toolbar=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
        toolbar.Children.Add(_template);toolbar.Children.Add(Act("단계 추가",Icons.Add,Add,"고른 단계 뒤에 추가"));toolbar.Children.Add(Divider());
        toolbar.Children.Add(Tool("위로 이동",BenchIcons.Up,()=>Move(-1),"위로 이동 (Ctrl+↑)"));toolbar.Children.Add(Tool("아래로 이동",BenchIcons.Down,()=>Move(1),"아래로 이동 (Ctrl+↓)"));
        toolbar.Children.Add(Tool("단계 삭제",Icons.Delete,Remove));
        toolbar.Children.Add(_keepSlots);toolbar.Children.Add(Divider());toolbar.Children.Add(_undo);toolbar.Children.Add(_redo);toolbar.Children.Add(Divider());
        var rehearse=Act("오프라인 리허설",Icons.Play,RehearseDraft,"설비 연결 없이 초안의 단계 순서 확인");rehearse.FillMode=WidgetFillMode.Flat;toolbar.Children.Add(rehearse);
        var canvasTools=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var toolRow=new DockPanel{Margin=new Thickness(8,3,8,3)};DockPanel.SetDock(canvasTools,Dock.Right);toolRow.Children.Add(canvasTools);toolRow.Children.Add(toolbar);
        var tools=new Border{Child=toolRow,BorderThickness=new Thickness(0,0,0,1)};
        tools.SetResourceReference(BackgroundProperty,"Nx.Surface");tools.SetResourceReference(BorderBrushProperty,"Nx.Border");
        DockPanel.SetDock(tools,Dock.Top);root.Children.Add(tools);
        var footer=new StackPanel();
        _notice.Margin=new Thickness(12,2,12,2);_notice.SetResourceReference(ForegroundProperty,"Nx.Warning");
        footer.Children.Add(_notice);footer.Children.Add(_problems);
        var save=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(8,3,8,3)};
        save.Children.Add(Act("닫기",null,Close));save.Children.Add(_useSaved);save.Children.Add(Act("검증",BenchIcons.Checklist,RefreshValidation));
        save.Children.Add(Act("다른 이름으로 저장",null,()=>Save(true)));save.Children.Add(Act("저장",Icons.Save,()=>Save(false),"저장 (Ctrl+S)",ButtonVariant.Primary));
        var footerBar=new Border{Child=save,BorderThickness=new Thickness(0,1,0,0)};
        footerBar.SetResourceReference(BackgroundProperty,"Nx.Surface");footerBar.SetResourceReference(BorderBrushProperty,"Nx.Border");footer.Children.Add(footerBar);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(215),MinWidth=150});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(6)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=200});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(6)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(340),MinWidth=300});
        var left=new DockPanel{Margin=new Thickness(10,8,8,8)};
        var head=Label("단계 순서");head.FontWeight=FontWeights.SemiBold;
        DockPanel.SetDock(head,Dock.Top);left.Children.Add(head);
        _cards.SetResourceReference(BackgroundProperty,"Surface");_cards.SetResourceReference(ForegroundProperty,"Text");
        _cards.SetResourceReference(StyleProperty,"Nx.CardList");AutomationProperties.SetName(_cards,"워크플로우 단계");
        ScrollViewer.SetHorizontalScrollBarVisibility(_cards,ScrollBarVisibility.Disabled);
        left.Children.Add(_cards);var sidebar=new Border{Child=left};sidebar.SetResourceReference(StyleProperty,"Nx.SideColumn");grid.Children.Add(sidebar);
        var splitter=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,Width=6};splitter.SetResourceReference(StyleProperty,"Nx.ColumnSplitter");
        Grid.SetColumn(splitter,1);grid.Children.Add(splitter);
        var canvasPanel=new Grid();
        _canvas.Zoom=.85;
        var scroller=new ScrollViewer{Content=_canvas,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        canvasPanel.Children.Add(scroller);
        // 확대 단추는 캔버스 위에 띄우지 않고 도구 줄에 둔다. 띄우면 아래쪽 단계 카드를 가린다.
        canvasTools.Children.Add(Tool("작게",BenchIcons.ZoomOut,()=>_canvas.ZoomAround(_canvas.Zoom-.1)));
        var zoomText=new TextBlock{Text="85%",Width=40,TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center,FontSize=11};
        _canvas.ZoomChanged+=(_,_)=>zoomText.Text=$"{_canvas.Zoom:P0}";canvasTools.Children.Add(zoomText);
        canvasTools.Children.Add(Tool("크게",BenchIcons.ZoomIn,()=>_canvas.ZoomAround(_canvas.Zoom+.1)));
        canvasTools.Children.Add(Tool("화면 맞춤",BenchIcons.Fit,()=>_canvas.FitToViewport(1.25),"화면 맞춤: 단계가 모두 보이게"));
        canvasTools.Children.Add(Tool("자동 배치",BenchIcons.Layout,ResetDraftCanvasLayout,"자동 배치: 보이는 위치만 초기화. 순서와 실행에는 영향 없음"));
        scroller.SizeChanged+=(_,_)=>MainWindow.UpdateCanvasViewport(scroller,_canvas);
        scroller.ScrollChanged+=(_,e)=>{if(e.ViewportWidthChange!=0||e.ViewportHeightChange!=0)MainWindow.UpdateCanvasViewport(scroller,_canvas);};
        AutomationProperties.SetName(_canvas,"워크플로우 캔버스");
        _canvas.SelectionChanged+=(_,id)=>
        {
            if(_refreshing)return;
            if(id is not null&&_canvas.Model?.FindNode(id) is { } node)_cards.SelectedIndex=node.OriginalIndex;
            SyncDraftCanvasSelection();
        };
        Grid.SetColumn(canvasPanel,2);grid.Children.Add(canvasPanel);
        var secondSplitter=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,Width=6};
        secondSplitter.SetResourceReference(StyleProperty,"Nx.ColumnSplitter");Grid.SetColumn(secondSplitter,3);grid.Children.Add(secondSplitter);
        var right=new DockPanel{Margin=new Thickness(10,8,10,8)};
        var editTop=new StackPanel();
        var apply=Act("적용",Icons.Check,()=>ApplyInspector(),"편집 내용을 초안에 적용");AutomationProperties.SetName(apply,"편집 내용 적용");
        var editTitle=new DockPanel();DockPanel.SetDock(apply,Dock.Right);editTitle.Children.Add(apply);
        editTitle.Children.Add(new TextBlock{Text="선택 단계 상세",FontWeight=FontWeights.SemiBold,FontSize=14,VerticalAlignment=VerticalAlignment.Center});
        editTop.Children.Add(editTitle);
        editTop.Children.Add(_details);
        DockPanel.SetDock(editTop,Dock.Top);right.Children.Add(editTop);
        right.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=_fields});
        var propertyPanel=new Border{Child=right,BorderThickness=new Thickness(1,0,0,0)};propertyPanel.SetResourceReference(BackgroundProperty,"Nx.Surface");propertyPanel.SetResourceReference(BorderBrushProperty,"Nx.Border");Grid.SetColumn(propertyPanel,4);grid.Children.Add(propertyPanel);root.Children.Add(grid);Content=root;
        _cards.SelectionChanged+=(_,_)=>SelectCard();_scenarios.SelectionChanged+=(_,_)=>SelectScenario();_modes.SelectionChanged+=(_,_)=>SelectMode();
        _problems.MouseDoubleClick+=(_,_)=>JumpProblem();
        PreviewKeyDown+=Keys;
        FillChoices(scenarioId,modeId);Refresh();
    }

    public void MatchTheme(Window owner)
    {
        bool dark=owner.TryFindResource("Nx.Window") is SolidColorBrush brush&&brush.Color.R<80;
        BenchTheme.Apply(this,dark);_canvas.Redraw();
    }
    private static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,5,5,3)};
    private static ButtonWidget Act(string text,Geometry? icon,Action run,string? tip=null,ButtonVariant variant=ButtonVariant.Secondary)
    {
        var button=BenchDialogs.Button(text,icon,run,variant);button.Margin=new Thickness(3);button.ToolTip=tip;
        AutomationProperties.SetName(button,text);return button;
    }
    private static ButtonWidget Tool(string name,Geometry icon,Action run,string? tip=null)
    {
        var button=BenchDialogs.IconButton(name,icon,run);button.Margin=new Thickness(0);if(tip is not null)button.ToolTip=tip;
        return button;
    }
    private static Border Divider()
    {
        var line=new Border{Width=1,Height=20,Margin=new Thickness(6,0,6,0)};line.SetResourceReference(BackgroundProperty,"Nx.Border");return line;
    }
    private string? ModeId=>_modes.SelectedItem is Choice selected?selected.Id:null;
    private sealed record Choice(string Id,string Name){public override string ToString()=>$"{Id} · {Name}";}
    private Choice[] Choices(DraftList list)=>_workspace.Draft.ItemsOf(list).Select(item=>new Choice(item.Id,(ProfileDraft.TextOf(item.Node,"name")??"")+
        (list==DraftList.Scenarios?$" [{ScenarioGroupChoice.Normalize(ProfileDraft.TextOf(item.Node,"group"))??"그룹 없음"}]":""))).ToArray();
    private void FillChoices(string? scenarioId,string? modeId)
    {
        _refreshing=true;
        var scenarios=Choices(DraftList.Scenarios);var modes=Choices(DraftList.Modes);
        _scenarios.ItemsSource=scenarios;_modes.ItemsSource=modes;
        _scenario=Math.Max(0,Array.FindIndex(scenarios,choice=>choice.Id==scenarioId));
        _scenarios.SelectedIndex=scenarios.Length==0?-1:_scenario;
        _modes.SelectedIndex=modes.Length==0?-1:Math.Max(0,Array.FindIndex(modes,choice=>choice.Id==modeId));
        AutomationProperties.SetName(_template,"추가할 단계 종류");AutomationProperties.SetName(_scenarios,"시나리오");AutomationProperties.SetName(_modes,"실행 모드");
        _refreshing=false;_index=-1;
    }
    private int StepCount=>_scenario>=0&&_scenario<_workspace.Draft.ItemsOf(DraftList.Scenarios).Count?_workspace.Draft.StepsOf(_scenario).Count:0;
    private bool Pending=>_inputs.Values.Any(input=>input.Read()!=input.Before);
    private bool ConfirmPending()
    {
        if(!Pending)return true;
        var choice=MessageBox.Show(this,"선택 단계의 편집 내용이 아직 적용되지 않았습니다. 버릴까요?","편집 확인",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No);
        return choice==MessageBoxResult.Yes;
    }
    private void SelectScenario()
    {
        if(_refreshing)return;
        if(!ConfirmPending()){_refreshing=true;_scenarios.SelectedIndex=_scenario;_refreshing=false;return;}
        _scenario=_scenarios.SelectedIndex;_index=-1;Refresh();
    }
    private void SelectMode()
    {
        if(_refreshing)return;
        // Mode is only a preview. Keep inspector edits and current card selection.
        if(Pending&&!ApplyInspector())return;
        Refresh();
    }
    private void SelectCard()
    {
        if(_refreshing)return;
        if(!ConfirmPending()){_refreshing=true;_cards.SelectedIndex=_index;_refreshing=false;SyncDraftCanvasSelection();return;}
        _index=_cards.SelectedIndex;RenderInspector();SyncDraftCanvasSelection();
    }
    private void Refresh(int? index=null)
    {
        _refreshing=true;
        _cards.Items.Clear();
        if(StepCount>0)
        {
            var cards=_workspace.Cards(_scenario,ModeId);
            foreach(var card in cards)_cards.Items.Add(Card(card,card.Index<cards.Count-1));
            _canvas.Model=CanvasGraph.ForDraft(cards);
            _canvas.SetWarnings(cards.Where(c=>c.Invalid).Select(c=>new CanvasWarning("step:"+c.Index,"검증 오류")));
            _index=Math.Clamp(index??_index,0,StepCount-1);_cards.SelectedIndex=_index;
            _cards.ScrollIntoView(_cards.SelectedItem);
        }
        else {_index=-1;_canvas.Model=CanvasGraph.ForDraft([]);}
        _refreshing=false;SyncDraftCanvasSelection();RenderInspector();RefreshValidation();
    }
    private void ResetDraftCanvasLayout()
    {
        // Reset only view coordinates. Pending inspector inputs are not committed or discarded.
        bool before=_refreshing;_refreshing=true;
        try
        {
            var cards=StepCount>0?_workspace.Cards(_scenario,ModeId):[];
            _canvas.Model=CanvasGraph.ForDraft(cards);
            _canvas.SetWarnings(cards.Where(c=>c.Invalid).Select(c=>new CanvasWarning("step:"+c.Index,"검증 오류")));
        }
        finally{_refreshing=before;}
        SyncDraftCanvasSelection();
    }
    private void SyncDraftCanvasSelection()
    {
        bool before=_refreshing;_refreshing=true;
        _canvas.Select(_index>=0?"step:"+_index:null);
        if(_index>=0&&_canvas.IsLoaded)_canvas.ScrollToNode("step:"+_index);
        _refreshing=before;
    }
    private ListBoxItem Card(WorkflowCard card,bool next)
    {
        var body=new StackPanel{ToolTip=$"{card.Caption}\n{card.Direction}\n{card.Description}"};
        var title=new TextBlock{Text=card.Caption,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
        body.Children.Add(title);
        var row=new DockPanel{Margin=new Thickness(0,4,0,0)};
        string type=CanvasGraph.NameOfType(CanvasGraph.TypeOfDraft(card));
        var badge=new TextBlock{Text=type,FontSize=10,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
        string tone=card.Invalid?"Nx.Danger":card.Protocol=="PLC"?"Nx.Success":card.Protocol=="SECS"?"Nx.Purple":"Nx.TextMuted";
        badge.SetResourceReference(ForegroundProperty,tone);DockPanel.SetDock(badge,Dock.Right);row.Children.Add(badge);
        if(card.SkipRequested)
        {
            title.TextDecorations=TextDecorations.Strikethrough;title.SetResourceReference(ForegroundProperty,"Nx.TextMuted");
            var skip=SkipBadge();DockPanel.SetDock(skip,Dock.Right);row.Children.Add(skip);
        }
        var timing=new TextBlock{Text=$"{card.Time}초 · {CanvasGraph.JudgeOfDraft(card)}",FontSize=10,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        timing.SetResourceReference(ForegroundProperty,"Nx.TextMuted");row.Children.Add(timing);body.Children.Add(row);
        if(card.Invalid||card.Included==false)
        {
            var hint=new TextBlock{Text=card.Invalid?"검증 오류":"현재 모드 제외",FontSize=10};
            hint.SetResourceReference(ForegroundProperty,"Nx.Warning");body.Children.Add(hint);
        }
        var item=new ListBoxItem{Content=body,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        item.SetResourceReference(StyleProperty,"Nx.CardItem");
        AutomationProperties.SetName(item,$"단계 {card.Index+1}, {type}, {card.Title}, {card.Time}초{(card.SkipRequested?", SKIP 요청, 미확인":"")}");
        return item;
    }
    /// <summary>시나리오 카드의 켜진 SKIP과 같은 색. 목록에서는 눌러 바꾸지 않으므로 단추가 아니라 표시만 한다.</summary>
    private static Border SkipBadge()
    {
        var text=new TextBlock{Text="SKIP",FontSize=10,FontWeight=FontWeights.SemiBold};text.SetResourceReference(TextBlock.ForegroundProperty,ThemeKeys.WarningText);
        var badge=new Border{Child=text,CornerRadius=new CornerRadius(4),BorderThickness=new Thickness(1),Padding=new Thickness(5,1,5,1),Margin=new Thickness(0,0,8,0),ToolTip="SKIP 요청. 실행하면 '확인 못 함'으로 남음"};
        badge.SetResourceReference(Border.BackgroundProperty,ThemeKeys.WarningSoft);badge.SetResourceReference(Border.BorderBrushProperty,"Nx.Warning");
        return badge;
    }
    /// <summary>추가할 단계 종류. Id는 초안에 넘기는 값이라 바꾸지 않고, 화면에는 Name만 보인다.</summary>
    private sealed record StepTemplate(string Id,string Name){public override string ToString()=>Name;}
    private void RenderInspector()
    {
        _fields.Children.Clear();_inputs.Clear();
        if(_index<0||_index>=StepCount){_details.Text="단계가 없습니다.";return;}
        var step=_workspace.Draft.StepsOf(_scenario)[_index];_details.Text=$"단계 {_index+1} · 수정 후 적용. 비워 둔 선택 필드는 삭제됩니다.";
        var basic=new StackPanel();var advanced=new StackPanel();
        Field(basic,step,"t","계획 시간(초)",true,true);
        Field(basic,step,"label","표시명",false,false);
        SkipField(basic,step);
        Field(basic,step,"at","참여자(로컬 확인)",false,false,Choices(DraftList.Participants).Select(choice=>choice.Id));
        Field(basic,step,"from","보내는 참여자",false,false,Choices(DraftList.Participants).Select(choice=>choice.Id));
        Field(basic,step,"to","받는 참여자",false,false,Choices(DraftList.Participants).Select(choice=>choice.Id));
        Field(basic,step,"link","연결 ID",false,false,Choices(DraftList.Links).Select(choice=>choice.Id));
        Field(basic,step,"msg","메시지 ID (SECS / 기타)",false,false,Choices(DraftList.Messages).Select(choice=>choice.Id));
        Field(basic,step,"sig","PLC 신호 ID",false,false,Choices(DraftList.Signals).Select(choice=>choice.Id));
        Field(basic,step,"on","PLC 값",true,false,new[]{"true","false"});
        Field(basic,step,"text","설명",false,true);
        Field(basic,step,"expect","기대 결과",false,false);Field(basic,step,"ask","수동 확인 질문",false,false);Field(basic,step,"note","참고",false,false);
        Field(basic,step,"limit","제한 시간 (JSON 문자열 또는 모드별 객체)",true,false);
        Field(basic,step,"since","기준 단계 (0부터 시작)",true,false);
        foreach(var key in new[]{"both","reply","wait","off","early"})Field(advanced,step,key,key,true,false,new[]{"true","false"});
        foreach(var key in new[]{"modes","do","check","frame","items","json","see"})Field(advanced,step,key,key+" (JSON)",true,false);
        foreach(var key in new[]{"tone","src","srcNote"})Field(advanced,step,key,key,false,false);
        _fields.Children.Add(basic);
        _fields.Children.Add(new Expander{Header="고급 (모드·타이머·메시지 본문·관측 조건)",Content=advanced,Margin=new Thickness(0,8,0,0),IsExpanded=false});
        _fields.Children.Add(new Expander{Header="원본 단계 JSON (읽기 전용)",Content=new TextBox{Text=step.ToJsonString(new JsonSerializerOptions{WriteIndented=true}),IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,MaxHeight=250,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},Margin=new Thickness(0,8,0,0)});
    }
    private void SkipField(StackPanel panel,JsonObject step)
    {
        // Explicit user edit only. Never rewrite check, action, timing or judgment to make a row eligible.
        string before=step["skip"]?.ToJsonString()??"";
        bool touched=false;
        var toggle=new SkipToggle{IsChecked=ProfileDraft.FlagOf(step,"skip"),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(5,2,5,2),ToolTip="정보만 표시하는 단계 건너뛰기"};
        AutomationProperties.SetName(toggle,"정보 단계 SKIP");
        var row=new Grid{Margin=new Thickness(0,2,0,0)};
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(152)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var caption=Label("정보 단계 건너뛰기");caption.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(caption);Grid.SetColumn(toggle,1);row.Children.Add(toggle);
        toggle.Checked+=(_,_)=>touched=true;toggle.Unchecked+=(_,_)=>touched=true;
        panel.Children.Add(row);
        var rule=Label("SKIP은 통과가 아닙니다. 실행하면 '확인 못 함'으로 남습니다. 정보만 표시하는 단계(check:none)에만 쓸 수 있고, 통신, PLC, 조작, 판정, 대기, 제한 시간, 의존성이 있는 단계와 fresh, replay, caution 시나리오에는 쓸 수 없습니다. 적용한 뒤 검증 결과를 확인하세요.");
        rule.FontSize=11;rule.SetResourceReference(ForegroundProperty,"Nx.TextMuted");panel.Children.Add(rule);
        _inputs["skip"]=(before,()=>touched?(toggle.IsChecked==true?"true":""):before,true,false);
    }
    private void Field(StackPanel panel,JsonObject step,string key,string label,bool json,bool required,IEnumerable<string>? choices=null)
    {
        string before=json?step[key]?.ToJsonString()??"":ProfileDraft.TextOf(step,key)??"";
        var row=new Grid{Margin=new Thickness(0,2,0,2)};
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(152)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var caption=Label(label);caption.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(caption);Func<string> read;Control control;
        if(choices is not null)
        {
            var combo=new ComboBox{ItemsSource=new[]{""}.Concat(choices).Distinct().ToArray(),IsEditable=true,Text=before,MinHeight=30,Margin=new Thickness(5,0,5,4)};
            control=combo;read=()=>combo.Text;
        }
        else
        {
            bool multi=key is "text" or "expect" or "ask" or "note" or "frame" or "items" or "json" or "see";
            var box=new TextBox{Text=before,Padding=new Thickness(6),MinHeight=multi?50:30,AcceptsReturn=multi,TextWrapping=multi?TextWrapping.Wrap:TextWrapping.NoWrap,Margin=new Thickness(5,0,5,4),MaxHeight=125,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            control=box;read=()=>box.Text;
        }
        AutomationProperties.SetName(control,label);Grid.SetColumn(control,1);row.Children.Add(control);panel.Children.Add(row);_inputs[key]=(before,read,json,required);
    }
    private bool ApplyInspector()
    {
        if(_index<0)return true;
        var patch=new Dictionary<string,JsonNode?>(StringComparer.Ordinal);
        try
        {
            foreach(var (key,input) in _inputs)
            {
                string value=input.Read();
                if(value==input.Before)continue;
                if(string.IsNullOrWhiteSpace(value)&&!input.Required){patch[key]=null;continue;}
                patch[key]=input.Json?JsonNode.Parse(value,documentOptions:new JsonDocumentOptions{AllowDuplicateProperties=false}):JsonValue.Create(value);
            }
            if(patch.Count>0){_workspace.Patch(_scenario,_index,patch);Refresh();}
            return true;
        }
        catch(JsonException){_notice.Text="JSON 또는 숫자 입력 형식을 확인하세요.";return false;}
    }

    private void Add(){if(_scenario<0||!ConfirmPending())return;Refresh(_workspace.Add(_scenario,_index,(_template.SelectedItem as StepTemplate)?.Id??"Manual"));}
    private void Remove()
    {
        if(_index<0||!ConfirmPending())return;
        if(MessageBox.Show(this,$"단계 {_index+1}을 삭제할까요? 시간 참조(since)와 타이머도 변경될 수 있습니다.","단계 삭제",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        _notice.Text=_workspace.Remove(_scenario,_index)??"단계 삭제 완료";Refresh();
    }
    private void Move(int by){if(_index<0||!ConfirmPending())return;Refresh(_workspace.Move(_scenario,_index,by,_keepSlots.IsChecked==true));}
    private void Undo(bool redo)
    {
        if(!ConfirmPending())return;
        var scenarioId=(_scenarios.SelectedItem as Choice)?.Id;var mode=ModeId;int index=_index;
        if(redo?_workspace.Draft.Redo():_workspace.Draft.Undo()){FillChoices(scenarioId,mode);Refresh(index);}
    }
    private void RefreshValidation()
    {
        var problems=_workspace.Draft.Check();_problems.Visibility=problems.Count>0?Visibility.Visible:Visibility.Collapsed;_problems.ItemsSource=problems;_problems.DisplayMemberPath=nameof(DraftProblem.Text);
        _undo.IsEnabled=_workspace.Draft.CanUndo;_redo.IsEnabled=_workspace.Draft.CanRedo;_useSaved.IsEnabled=_workspace.SavedPath is not null;
        _path.Text=(_workspace.SourcePath??"새 초안 (미저장)")+( _workspace.Draft.IsChanged||_imported?"  ·  변경됨":"")+"   |   "+(problems.Count==0?"검증 통과":$"검증 오류 {problems.Count}개");
    }
    private void JumpProblem()
    {
        if(_problems.SelectedItem is not DraftProblem problem||problem.List!=DraftList.Scenarios||problem.Item<0||problem.Step<0||!ConfirmPending())return;
        _refreshing=true;_scenario=problem.Item;_scenarios.SelectedIndex=_scenario;_refreshing=false;Refresh(problem.Step);
    }
    private void Save(bool asCopy)
    {
        if(!ApplyInspector())return;
        RefreshValidation();
        if(_workspace.Draft.Check().Count>0){_notice.Text="검증 오류를 먼저 수정하세요.";return;}
        string? path=_workspace.SourcePath;
        if(asCopy||path is null||_workspace.IsBundled(path))
        {
            var picker=new SaveFileDialog{Filter="프로파일 JSON (*.json)|*.json",DefaultExt=".json",AddExtension=true,OverwritePrompt=false,FileName="workflow-profile.json"};
            if(picker.ShowDialog(this)!=true)return;path=picker.FileName;
        }
        bool replace=File.Exists(path)&&!StringComparer.OrdinalIgnoreCase.Equals(_workspace.SourcePath,path);
        if(replace&&MessageBox.Show(this,"대상 파일을 백업하고 덮어쓸까요?","저장 확인",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        _notice.Text=_workspace.Save(path,replace)??"저장 완료. TestBench에서 열거나 편집을 계속하세요.";
        if(_workspace.SavedPath==path&&!_workspace.Draft.IsChanged)_imported=false;
        RefreshValidation();
    }
    private void EditGroup()
    {
        if(_scenario<0||_scenario>=_workspace.Draft.ItemsOf(DraftList.Scenarios).Count||!ApplyInspector())return;
        var current=_workspace.Draft.ItemsOf(DraftList.Scenarios)[_scenario];
        string? previous=ScenarioGroupChoice.Normalize(ProfileDraft.TextOf(current.Node,"group"));
        var groups=_workspace.Draft.ItemsOf(DraftList.Scenarios).Select(item=>ScenarioGroupChoice.Normalize(ProfileDraft.TextOf(item.Node,"group")))
            .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var dialog=new Window{Title="시나리오 그룹 편집",Owner=this,Width=460,Height=255,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        var panel=new StackPanel{Margin=new Thickness(12)};
        panel.Children.Add(Label($"{current.Id} · 기존 그룹을 선택하거나 새 이름을 입력하세요. 빈 값은 그룹 없음입니다."));
        var input=new ComboBox{IsEditable=true,ItemsSource=new[]{""}.Concat(groups),Text=previous??"",Margin=new Thickness(4),MinHeight=30};
        AutomationProperties.SetName(input,"워크플로우 그룹 이름");panel.Children.Add(input);
        var rename=new CheckBox{Content="현재 그룹의 모든 시나리오 이름 변경",IsEnabled=previous is not null,Margin=new Thickness(5,8,5,6)};
        panel.Children.Add(rename);
        var status=Label("");panel.Children.Add(status);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        actions.Children.Add(Act("적용",null,()=>
        {
            if(input.Text.Length>128||input.Text.Any(char.IsControl)){status.Text="그룹 이름은 128자 이하이고 제어 문자를 포함할 수 없습니다.";return;}
            dialog.DialogResult=true;
        }));
        actions.Children.Add(Act("취소",null,()=>dialog.DialogResult=false));panel.Children.Add(actions);dialog.Content=panel;
        if(dialog.ShowDialog()!=true)return;
        string? next=ScenarioGroupChoice.Normalize(input.Text);
        if(rename.IsChecked==true&&previous is not null)
        {
            int count=_workspace.Draft.ItemsOf(DraftList.Scenarios).Count(item=>StringComparer.Ordinal.Equals(
                ScenarioGroupChoice.Normalize(ProfileDraft.TextOf(item.Node,"group")),previous));
            if(MessageBox.Show(this,$"'{previous}' 그룹의 {count}개 시나리오를 '{next??"그룹 없음"}'으로 변경할까요?\n기존 같은 그룹 이름이 있으면 하나로 묶입니다.",
                "그룹 이름 변경",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            _workspace.RenameGroup(previous,next);
        }
        else _workspace.AssignGroup(_scenario,next);
        string? mode=ModeId;int index=_index;FillChoices(current.Id,mode);Refresh(index);_notice.Text="그룹 메타데이터 초안 변경. 저장 전 실행이나 원본 변경 없음.";
    }
    private void RehearseDraft()
    {
        if(!ApplyInspector())return;
        if(_workspace.Draft.Check().Count>0){_notice.Text="리허설 전에 초안 검증 오류를 수정하세요.";return;}
        var profile=ProfileFile.Read(_workspace.Draft.Written).Profile;
        if(profile is null||_scenario<0||_scenario>=profile.Scenarios.Count||profile.Modes.FirstOrDefault(mode=>mode.Id==ModeId) is not { } selected)
        {_notice.Text="리허설할 시나리오와 모드를 선택하세요.";return;}
        var scenario=profile.Scenarios[_scenario];
        if(!profile.ScenariosOf(selected).Contains(scenario)){_notice.Text="선택 실행 모드에 표시되지 않는 시나리오입니다.";return;}
        var rehearsal=new PlanRehearsalWindow(new ScenarioPlan(profile,selected,scenario)){Owner=this};
        rehearsal.MatchTheme(this);rehearsal.ShowDialog();
    }
    private void UseSaved()
    {
        if(_workspace.SavedPath is null)return;
        if((Pending||_workspace.Draft.IsChanged)&&MessageBox.Show(this,"저장되지 않은 변경을 버리고 마지막 저장본을 열까요?","저장본 열기",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        _allowClose=true;DialogResult=true;
    }
    private void Import()
    {
        if(_nativeImport is null)return;
        string? json=_nativeImport(this);if(json is null)return;
        if((Pending||_workspace.Draft.IsChanged||_imported)&&MessageBox.Show(this,"현재 초안을 버리고 가져온 새 초안을 열까요?","가져오기",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{_workspace=new WorkflowDraftWorkspace(null,json,_workspace.BundledFolder);_imported=true;FillChoices(null,null);Refresh();_notice.Text="가져온 초안입니다. 검증 후 별도 파일로 저장하세요.";}
        catch(InvalidDataException error){_notice.Text=error.Message;}
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if(!_allowClose&&(Pending||_workspace.Draft.IsChanged||_imported)&&MessageBox.Show(this,"저장하지 않은 워크플로우 변경을 버릴까요?","편집 종료",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes){e.Cancel=true;return;}
        base.OnClosing(e);
    }
    private void Keys(object sender,KeyEventArgs e)
    {
        if((Keyboard.Modifiers&ModifierKeys.Control)==0)return;
        if(e.Key==Key.S){Save(false);e.Handled=true;return;}
        if(Keyboard.FocusedElement is TextBox)return;
        switch(e.Key){case Key.Z:Undo(false);break;case Key.Y:Undo(true);break;case Key.Up:Move(-1);break;case Key.Down:Move(1);break;default:return;}
        e.Handled=true;
    }
}
