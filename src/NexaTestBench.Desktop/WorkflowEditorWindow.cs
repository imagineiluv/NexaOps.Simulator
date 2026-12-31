using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>Native sequential workflow designer. The document remains a ProfileDraft; execution is elsewhere.</summary>
    internal sealed partial class WorkflowEditorWindow : Window
    {
        private WorkflowDraftWorkspace _workspace;
        private readonly ComboBox _scenarios=new(){MinWidth=180},_modes=new(){MinWidth=140};
        private readonly ListBox _cards=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,SelectionMode=SelectionMode.Extended};
        private readonly WorkflowCanvas _canvas=new();
        private readonly StackPanel _fields=new();
        private readonly ListBox _problems=new(){MaxHeight=115};
        private readonly TextBlock _notice=new(){TextWrapping=TextWrapping.Wrap},_path=new(){TextWrapping=TextWrapping.Wrap},_details=new(){TextWrapping=TextWrapping.Wrap};
        private readonly CheckBox _keepSlots=new(){Content="이동 시 시간 위치 유지",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,6,0)};
        private readonly ComboBox _template=new(){ItemsSource=new StepTemplate[]{new("Manual","사람 확인"),new("Message","메시지"),new("PLC","PLC 신호"),new("PLCData","PLC 데이터"),new("Wait","대기")},SelectedIndex=0,MinWidth=110,ToolTip="추가할 단계 종류"};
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
            selectors.Children.Add(_modes);selectors.Children.Add(_import);selectors.Children.Add(BenchDialogs.HelpButton(this));
            var headerGrid=new DockPanel();DockPanel.SetDock(selectors,Dock.Right);headerGrid.Children.Add(selectors);headerGrid.Children.Add(title);
            var header=new Border{Child=headerGrid};header.SetResourceReference(StyleProperty,"Nx.HeaderBar");
            DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            DockPanel.SetDock(_scenarioTabs,Dock.Top);root.Children.Add(_scenarioTabs);
            var toolbar=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
            toolbar.Children.Add(_template);toolbar.Children.Add(Act("단계 추가",Icons.Add,Add,"고른 단계 뒤에 추가"));toolbar.Children.Add(Divider());
            toolbar.Children.Add(Tool("위로 이동",BenchIcons.Up,()=>Move(-1),"위로 이동 (Ctrl+↑)"));toolbar.Children.Add(Tool("아래로 이동",BenchIcons.Down,()=>Move(1),"아래로 이동 (Ctrl+↓)"));
            toolbar.Children.Add(Tool("단계 삭제",Icons.Delete,Remove));
            toolbar.Children.Add(Act("복사",null,()=>CopySelected(false),"Ctrl+C: 내부 복사"));toolbar.Children.Add(Act("붙여넣기",null,()=>PasteSelected(false),"Ctrl+V: 내부 붙여넣기"));
            toolbar.Children.Add(Act("복제",null,DuplicateSelected,"선택 단계 복제"));toolbar.Children.Add(Act("시간",null,BulkTimeout,"선택 단계 제한 시간 일괄 변경"));
            toolbar.Children.Add(Act("클립보드",null,ClipboardMenu,"시스템 클립보드 복사/붙여넣기 (명시적 선택)"));
            toolbar.Children.Add(_selectionStatus);toolbar.Children.Add(_keepSlots);toolbar.Children.Add(Divider());toolbar.Children.Add(_undo);toolbar.Children.Add(_redo);toolbar.Children.Add(Divider());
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
            _scenarioTabs.SelectionChanged+=(_,e)=>{if(e.Source==_scenarioTabs&&!_refreshing)SelectScenarioTab(_scenarioTabs.SelectedIndex);};
            _cards.SelectionChanged+=(_,_)=>SelectCard();_scenarios.SelectionChanged+=(_,_)=>SelectScenario();_modes.SelectionChanged+=(_,_)=>SelectMode();
            _problems.MouseDoubleClick+=(_,_)=>JumpProblem();
            _fields.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((_,_)=>UpdateCurrentScenarioHeader()));
            _fields.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,new SelectionChangedEventHandler((_,_)=>UpdateCurrentScenarioHeader()));
            _fields.AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent,new RoutedEventHandler((_,_)=>UpdateCurrentScenarioHeader()));
            _fields.AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent,new RoutedEventHandler((_,_)=>UpdateCurrentScenarioHeader()));
            PreviewKeyDown+=Keys;
            CaptureScenarioSaved();FillChoices(scenarioId,modeId);Refresh();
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
            AutomationProperties.SetName(_template,"추가할 단계 종류");AutomationProperties.SetName(_scenarios,"시나리오");AutomationProperties.SetName(_modes,"시험 방식");
            FillScenarioTabs(scenarios);_refreshing=false;_index=-1;_selected=Array.Empty<int>();
        }
        private int StepCount=>_scenario>=0&&_scenario<_workspace.Draft.ItemsOf(DraftList.Scenarios).Count?_workspace.Draft.StepsOf(_scenario).Count:0;
        private bool Pending=>_inputs.Values.Any(input=>input.Read()!=input.Before);
        private bool ConfirmPending()
        {
            if(!Pending)return true;
            return BenchDialogs.Ask(this,"적용하지 않은 편집 내용","선택한 단계에서 고친 내용이 아직 초안에 적용되지 않았습니다. 버리면 되돌릴 수 없습니다.","버리기",destructive:true,cancel:"계속 편집");
        }
        private void SelectScenario()
        {
            if(_refreshing)return;
            SelectScenarioTab(_scenarios.SelectedIndex);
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
            var next=_cards.SelectedItems.Cast<object>().Select(item=>_cards.Items.IndexOf(item)).OrderBy(i=>i).ToArray();
            if(Pending&&!ApplyInspector()){_refreshing=true;ApplySelection(_selected);_refreshing=false;SyncDraftCanvasSelection();return;}
            SelectSteps(next);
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
                _index=Bcl.Clamp(index??_index,0,StepCount-1);
                var wanted=index is not null?new[]{_index}:_selected.Where(i=>i>=0&&i<StepCount).ToArray();
                if(wanted.Length==0)wanted=new[]{_index};
                ApplySelection(wanted);
                _cards.ScrollIntoView(_cards.SelectedItem);
            }
            else {_index=-1;_selected=Array.Empty<int>();_canvas.Model=CanvasGraph.ForDraft(Array.Empty<WorkflowCard>());}
            _refreshing=false;SyncDraftCanvasSelection();RenderInspector();RefreshValidation();UpdateSelectionStatus();
        }
        private void ResetDraftCanvasLayout()
        {
            // Reset only view coordinates. Pending inspector inputs are not committed or discarded.
            bool before=_refreshing;_refreshing=true;
            try
            {
                var cards=StepCount>0?_workspace.Cards(_scenario,ModeId):Array.Empty<WorkflowCard>();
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
                var hint=new TextBlock{Text=card.Invalid?"검증 오류":"이 방식에서 제외",FontSize=10};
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

        private void Add(){if(_scenario<0||!ConfirmPending())return;Refresh(_workspace.Add(_scenario,SelectedSteps.Length==0?_index:SelectedSteps.Last(),(_template.SelectedItem as StepTemplate)?.Id??"Manual"));}
        private void Remove()
        {
            if(_index<0||!ConfirmPending())return;
            if(SelectedSteps.Length>1){_notice.Text="삭제는 한 단계씩 선택하세요.";return;}
            if(!BenchDialogs.Ask(this,$"단계 {_index+1} 삭제","시간 참조(since)와 타이머도 바뀔 수 있습니다.","삭제",destructive:true))return;
            _notice.Text=_workspace.Remove(_scenario,_index)??"단계 삭제 완료";Refresh();
        }
        private void Move(int by)
        {
            if(_index<0||!ApplyInspector())return;
            var error=_workspace.MoveBatch(_scenario,SelectedSteps,by,_keepSlots.IsChecked==true,out var moved);
            if(error is not null){_notice.Text=error;return;}
            Refresh();SelectSteps(moved);
            _notice.Text="선택 단계 이동 완료. 계획 시간 및 조건을 검토하세요.";
        }
        private void Undo(bool redo)
        {
            if(!ConfirmPending())return;
            var scenarioId=(_scenarios.SelectedItem as Choice)?.Id;var mode=ModeId;int index=_index;var selected=SelectedSteps;
            if(redo?_workspace.Draft.Redo():_workspace.Draft.Undo()){FillChoices(scenarioId,mode);Refresh(index);if(selected.Any(i=>i<StepCount))SelectSteps(selected);}
        }
        private void RefreshValidation()
        {
            var problems=_workspace.Check();_problems.Visibility=problems.Count>0?Visibility.Visible:Visibility.Collapsed;_problems.ItemsSource=problems;_problems.DisplayMemberPath=nameof(DraftProblem.Text);
            _undo.IsEnabled=_workspace.Draft.CanUndo;_redo.IsEnabled=_workspace.Draft.CanRedo;_useSaved.IsEnabled=_workspace.SavedPath is not null;
            _path.Text=(_workspace.SourcePath??"새 초안 (미저장)")+( _workspace.Draft.IsChanged||_imported?"  ·  변경됨":"")+"   |   "+(problems.Count==0?"검증 통과":$"검증 오류 {problems.Count}개");
            UpdateScenarioHeaders();
        }
        private void JumpProblem()
        {
            if(_problems.SelectedItem is not DraftProblem problem||problem.List!=DraftList.Scenarios||problem.Item<0||problem.Step<0||!ConfirmPending())return;
            _refreshing=true;_scenario=problem.Item;_scenarios.SelectedIndex=_scenario;_scenarioTabs.SelectedIndex=_scenario;_refreshing=false;Refresh(problem.Step);
        }
        private void Save(bool asCopy)
        {
            if(!ApplyInspector())return;
            RefreshValidation();
            if(_workspace.Check().Count>0){_notice.Text="검증 오류를 먼저 수정하세요.";return;}
            string? path=_workspace.SourcePath;
            if(asCopy||path is null||_workspace.IsBundled(path))
            {
                var picker=new SaveFileDialog{Filter="프로필 JSON (*.json)|*.json",DefaultExt=".json",AddExtension=true,OverwritePrompt=false,FileName="workflow-profile.json"};
                if(picker.ShowDialog(this)!=true)return;path=picker.FileName;
            }
            bool replace=File.Exists(path)&&!StringComparer.OrdinalIgnoreCase.Equals(_workspace.SourcePath,path);
            if(replace&&!BenchDialogs.Ask(this,"덮어쓰기 확인",$"{path}\n지금 파일은 백업한 뒤 덮어씁니다.","덮어쓰기",destructive:true))return;
            _notice.Text=_workspace.Save(path,replace)??"저장 완료. TestBench에서 열거나 편집을 계속하세요.";
            if(_workspace.SavedPath==path&&!_workspace.Draft.IsChanged){_imported=false;CaptureScenarioSaved();}
            RefreshValidation();
        }
        private void EditGroup()
        {
            if(_scenario<0||_scenario>=_workspace.Draft.ItemsOf(DraftList.Scenarios).Count||!ApplyInspector())return;
            var current=_workspace.Draft.ItemsOf(DraftList.Scenarios)[_scenario];
            string? previous=ScenarioGroupChoice.Normalize(ProfileDraft.TextOf(current.Node,"group"));
            var groups=_workspace.Draft.ItemsOf(DraftList.Scenarios).Select(item=>ScenarioGroupChoice.Normalize(ProfileDraft.TextOf(item.Node,"group")))
                .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var dialog=new GroupDialog(current.Id,previous,groups){Owner=this};
            if(dialog.ShowDialog()!=true)return;
            string? next=ScenarioGroupChoice.Normalize(dialog.Input.Text);
            if(dialog.WholeGroup.IsChecked==true&&previous is not null)
            {
                int count=_workspace.Draft.ItemsOf(DraftList.Scenarios).Count(item=>StringComparer.Ordinal.Equals(
                    ScenarioGroupChoice.Normalize(ProfileDraft.TextOf(item.Node,"group")),previous));
                string change=next is null?$"'{previous}' 그룹의 시나리오 {count}개를 그룹 없음으로 바꿉니다.":$"'{previous}' 그룹의 시나리오 {count}개를 '{next}' 그룹으로 바꿉니다. 같은 이름의 그룹이 이미 있으면 하나로 묶입니다.";
                if(!BenchDialogs.Ask(this,"그룹 전체 변경",change,"변경"))return;
                _workspace.RenameGroup(previous,next);
            }
            else _workspace.AssignGroup(_scenario,next);
            string? mode=ModeId;int index=_index;FillChoices(current.Id,mode);Refresh(index);_notice.Text="그룹 메타데이터 초안 변경. 저장 전 실행이나 원본 변경 없음.";
        }
        private void RehearseDraft()
        {
            if(!ApplyInspector())return;
            if(_workspace.Check().Count>0){_notice.Text="리허설 전에 초안 검증 오류를 수정하세요.";return;}
            var profile=_workspace.ReadDraft(_workspace.Draft.Written).Profile;
            if(profile is null||_scenario<0||_scenario>=profile.Scenarios.Count||profile.Modes.FirstOrDefault(mode=>mode.Id==ModeId) is not { } selected)
            {_notice.Text="리허설할 시나리오와 시험 방식을 선택하세요.";return;}
            var scenario=profile.Scenarios[_scenario];
            if(!profile.ScenariosOf(selected).Contains(scenario)){_notice.Text="선택한 시험 방식에 표시되지 않는 시나리오입니다.";return;}
            var rehearsal=new PlanRehearsalWindow(new ScenarioPlan(profile,selected,scenario)){Owner=this};
            rehearsal.MatchTheme(this);rehearsal.ShowDialog();
        }
        private void UseSaved()
        {
            if(_workspace.SavedPath is null)return;
            if((Pending||_workspace.Draft.IsChanged)&&!BenchDialogs.Ask(this,"저장본 열기","저장하지 않은 변경을 버리고 마지막 저장본을 엽니다.","버리고 열기",destructive:true,cancel:"계속 편집"))return;
            _allowClose=true;DialogResult=true;
        }
        private void Import()
        {
            if(_nativeImport is null)return;
            string? json=_nativeImport(this);if(json is null)return;
            if((Pending||_workspace.Draft.IsChanged||_imported)&&!BenchDialogs.Ask(this,"가져온 초안 열기","현재 초안을 버리고 가져온 새 초안을 엽니다.","버리고 열기",destructive:true,cancel:"계속 편집"))return;
            try{_workspace=new WorkflowDraftWorkspace(null,json,_workspace.BundledFolder);_imported=true;_scenarioSelections.Clear();CaptureScenarioSaved();FillChoices(null,null);Refresh();_notice.Text="가져온 초안입니다. 검증 후 별도 파일로 저장하세요.";}
            catch(InvalidDataException error){_notice.Text=error.Message;}
        }
        protected override void OnClosing(CancelEventArgs e)
        {
            if(!_allowClose&&(Pending||_workspace.Draft.IsChanged||_imported)&&!BenchDialogs.Ask(this,"저장하지 않은 변경","편집기를 닫으면 저장하지 않은 워크플로우 변경이 사라집니다.","버리고 닫기",destructive:true,cancel:"계속 편집")){e.Cancel=true;return;}
            base.OnClosing(e);
        }
        private void Keys(object sender,KeyEventArgs e)
        {
            if((Keyboard.Modifiers&ModifierKeys.Control)==0)return;
            if(e.Key==Key.S){Save(false);e.Handled=true;return;}
            if(Keyboard.FocusedElement is TextBox)return;
            switch(e.Key){case Key.Z:Undo(false);break;case Key.Y:Undo(true);break;case Key.Up:Move(-1);break;case Key.Down:Move(1);break;case Key.C:CopySelected(false);break;case Key.V:PasteSelected(false);break;case Key.D:DuplicateSelected();break;default:return;}
            e.Handled=true;
        }
    }
}
