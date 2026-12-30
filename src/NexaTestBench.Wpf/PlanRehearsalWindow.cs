using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

/// <summary>Native offline debugger-style navigation. Breakpoints pause the UI preview only.</summary>
internal sealed class PlanRehearsalWindow : Window
{
    private readonly DispatcherTimer _play=new(){Interval=TimeSpan.FromMilliseconds(650)};
    private readonly TextBlock _state=new(){TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.Bold};
    private readonly TextBox _detail=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button _continue,_pause,_step,_previous;
    private bool _refreshing;
    internal PlanRehearsal Rehearsal {get;}
    internal DataGrid RowsGrid {get;}=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
        EnableRowVirtualization=true,HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single};

    private sealed record Item(int Index,int Number,string Cursor,string Breakpoint,string Kind,double PlannedTime,string Direction,string Name);
    public PlanRehearsalWindow(ScenarioPlan plan)
    {
        Rehearsal=new PlanRehearsal(plan);
        Title="NexaTestBench · OFFLINE REHEARSAL — 오프라인 단계 리허설";Width=1080;Height=680;MinWidth=680;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;FontFamily=new FontFamily("Malgun Gothic");FontSize=13;UseLayoutRounding=true;
        Resources["Surface"]=Brushes.WhiteSmoke;Resources["Panel"]=Brushes.White;Resources["Text"]=Brushes.Black;Resources["Border"]=Brushes.LightGray;
        SetResourceReference(BackgroundProperty,"Surface");SetResourceReference(ForegroundProperty,"Text");
        var root=new DockPanel{Margin=new Thickness(14)};root.SetResourceReference(BackgroundProperty,"Surface");
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="OFFLINE · 단계 리허설",FontSize=23,FontWeight=FontWeights.Bold});
        header.Children.Add(Label($"{plan.Profile.Id} · {plan.Mode.Name} · {plan.Scenario.Name}"));
        header.Children.Add(Label("연결·송신·PLC 쓰기·실행·판정 없음. 고정된 미리보기 속도로 실제 계획만 살펴봅니다. 중단점은 실제 장비나 SECS 타이머를 멈추지 않습니다."));
        var toolbar=new WrapPanel();
        _continue=Button("계속 (F5)",Continue);_pause=Button("일시 정지 (Shift+F5)",Pause);
        _step=Button("한 단계 (F10)",Step);_previous=Button("이전 단계 (Shift+F10)",Previous);
        foreach(var button in new[]{_continue,_pause,_step,_previous})toolbar.Children.Add(button);
        toolbar.Children.Add(Button("중단점 전환 (F9)",Toggle));toolbar.Children.Add(Button("중단점 모두 지우기",()=>{Rehearsal.ClearBreakpoints();Refresh(false);}));
        toolbar.Children.Add(Button("처음으로",Reset));toolbar.Children.Add(Button("닫기",Close));
        header.Children.Add(toolbar);header.Children.Add(_state);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var view=new Grid();
        view.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.2,GridUnitType.Star),MinWidth=310});
        view.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(6)});
        view.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=250});
        var cols=new[]{("현재",nameof(Item.Cursor),55d),("BP",nameof(Item.Breakpoint),50d),("단계",nameof(Item.Number),50d),
            ("종류",nameof(Item.Kind),78d),("계획(s)",nameof(Item.PlannedTime),80d),("방향",nameof(Item.Direction),125d),("단계명",nameof(Item.Name),200d)};
        foreach(var col in cols)RowsGrid.Columns.Add(new DataGridTextColumn{Header=col.Item1,Binding=new Binding(col.Item2),Width=col.Item3});
        AutomationProperties.SetName(RowsGrid,"오프라인 계획 단계 및 중단점");
        RowsGrid.SelectionChanged+=(_,_)=>{if(!_refreshing)RenderDetail();};view.Children.Add(RowsGrid);
        var splitter=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,Width=6};splitter.SetResourceReference(BackgroundProperty,"Border");Grid.SetColumn(splitter,1);view.Children.Add(splitter);
        var right=new DockPanel{Margin=new Thickness(9,0,0,0)};
        var title=Label("선택 단계 계획 상세 · 실제 결과 아님");title.FontWeight=FontWeights.Bold;DockPanel.SetDock(title,Dock.Top);right.Children.Add(title);
        AutomationProperties.SetName(_detail,"선택 단계 계획 상세");right.Children.Add(_detail);Grid.SetColumn(right,2);view.Children.Add(right);
        root.Children.Add(view);Content=root;
        Bind(Key.F5,ModifierKeys.None,Continue);Bind(Key.F5,ModifierKeys.Shift,Pause);
        Bind(Key.F10,ModifierKeys.None,Step);Bind(Key.F10,ModifierKeys.Shift,Previous);
        Bind(Key.F9,ModifierKeys.None,Toggle);
        _play.Tick+=(_,_)=>AdvancePlayback();
        Closed+=(_,_)=>_play.Stop();Refresh(true);
    }
    public void MatchTheme(Window owner)
    {
        foreach(string key in new[]{"Surface","Panel","Text","Border"})if(owner.TryFindResource(key) is Brush brush)Resources[key]=brush;
    }
    private static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,4,4,3)};
    private static Button Button(string caption,Action action)
    {
        var button=new Button{Content=caption,Margin=new Thickness(3),Padding=new Thickness(9,6,9,6),MinHeight=32};
        button.Click+=(_,_)=>action();AutomationProperties.SetName(button,caption);return button;
    }
    private sealed class ActionCommand(Action action):ICommand
    {
        public event EventHandler? CanExecuteChanged{add{}remove{}}
        public bool CanExecute(object? parameter)=>true;
        public void Execute(object? parameter)=>action();
    }
    private void Bind(Key key,ModifierKeys modifiers,Action action)=>InputBindings.Add(new KeyBinding(new ActionCommand(action),new KeyGesture(key,modifiers)));
    private void Continue(){if(Rehearsal.Continue())_play.Start();else _play.Stop();Refresh(false);}
    private void Pause(){_play.Stop();Rehearsal.Pause();Refresh(false);}
    private void Step(){_play.Stop();Rehearsal.Step();Refresh(true);}
    private void Previous(){_play.Stop();Rehearsal.Previous();Refresh(true);}
    private void Reset(){_play.Stop();Rehearsal.Reset();Refresh(true);}
    private void Toggle(){if(RowsGrid.SelectedItem is Item item)Rehearsal.ToggleBreakpoint(item.Index);Refresh(false);}
    internal void AdvancePlayback()
    {
        Rehearsal.Tick();
        if(Rehearsal.State!=RehearsalState.Playing)_play.Stop();
        Refresh(true);
    }
    private void Refresh(bool followCursor)
    {
        var selected=(RowsGrid.SelectedItem as Item)?.Index;
        _refreshing=true;
        var items=Rehearsal.Rows.Select(row=>new Item(row.Index,row.Number,Rehearsal.Current?.Index==row.Index?"➜":"",
            Rehearsal.HasBreakpoint(row.Index)?"●":"",row.Step.Skip?"계획 SKIP":row.Kind.ToString(),row.Step.Time,row.Direction,row.Description)).ToArray();
        RowsGrid.ItemsSource=items;
        int? target=followCursor?Rehearsal.Current?.Index:selected;
        RowsGrid.SelectedItem=items.FirstOrDefault(item=>item.Index==target)??items.FirstOrDefault();
        if(RowsGrid.SelectedItem is { } item)RowsGrid.ScrollIntoView(item);
        _refreshing=false;
        string state=Rehearsal.State switch
        {
            RehearsalState.Ready=>"계획 시작 전",RehearsalState.Playing=>"계획 미리보기 중",RehearsalState.Breakpoint=>"중단점에서 미리보기 일시 정지",
            RehearsalState.End=>"마지막 계획 단계에 도달 (실행 완료 아님)",_=>"미리보기 일시 정지"
        };
        _state.Text=$"{state} · {Rehearsal.Position+1} / {items.Length} · 중단점 {Rehearsal.BreakpointCount}개 · 실제 실행/판정 없음";
        _continue.IsEnabled=Rehearsal.Position<items.Length-1&&Rehearsal.State!=RehearsalState.Playing;
        _step.IsEnabled=Rehearsal.Position<items.Length-1;_previous.IsEnabled=Rehearsal.Position>=0;_pause.IsEnabled=Rehearsal.State==RehearsalState.Playing;
        RenderDetail();
    }
    private void RenderDetail()
    {
        var selected=RowsGrid.SelectedItem as Item;var row=selected is null?null:Rehearsal.Rows.FirstOrDefault(r=>r.Index==selected.Index);
        if(row is null){_detail.Text="표시할 계획 단계가 없습니다.";return;}
        var step=row.Step;
        var lines=new List<string>
        {
            $"[계획만] 단계 {row.Number} · {row.Kind} · {row.Step.Time:0.###}s",
            row.Direction,row.Description,step.Text,step.Note??"",
            $"기대: {step.Expect??""}",$"수동 확인: {step.Ask??""}",$"계획 제한: {row.Limit}",row.ActionText
        };
        if(step.Skip)lines.Add("계획 SKIP 요청: 실제 실행에서 승인된 정보 단계만 Unchecked/SKIP로 기록됩니다. 이 리허설은 판정하지 않습니다.");
        if(step.Signal is { } signal)lines.Add($"계획 PLC 신호: {signal} = {step.On?.ToString()??"(미지정)"} (값을 실제로 읽거나 쓰지 않음)");
        if(MessageContent.Of(step,Rehearsal.Plan.Profile) is { } content)
        {
            lines.Add("계획 메시지 내용 (관측값 아님)");
            lines.AddRange(content.Rows.Select(pair=>$"{pair.Key}: {pair.Value}"));
        }
        lines.Add("원본 계획 단계 JSON:");lines.Add(step.Written);
        _detail.Text=string.Join("\n",lines);
    }
}
