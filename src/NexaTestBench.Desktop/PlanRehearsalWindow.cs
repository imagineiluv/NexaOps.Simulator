using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>Native offline debugger-style navigation. Breakpoints pause the UI preview only.</summary>
    internal sealed class PlanRehearsalWindow : Window
    {
        private readonly DispatcherTimer _play=new(){Interval=TimeSpan.FromMilliseconds(650)};
        private readonly TextBlock _state=new(){TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.Bold};
        private readonly TextBox _detail=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        private readonly ButtonWidget _continue,_pause,_step,_previous;
        private bool _refreshing;
        internal PlanRehearsal Rehearsal {get;}
        internal DataGrid RowsGrid {get;}=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
            EnableRowVirtualization=true,HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single};

        private sealed record Item(int Index,int Number,string Cursor,string Breakpoint,string Kind,double PlannedTime,string Direction,string Name);
        public PlanRehearsalWindow(ScenarioPlan plan)
        {
            Rehearsal=new PlanRehearsal(plan);
            Title="단계 리허설 (오프라인)";Width=1080;Height=680;MinWidth=680;MinHeight=420;
            BenchDialogs.Dress(this);
            var root=new DockPanel{Margin=new Thickness(14)};root.SetResourceReference(BackgroundProperty,"Surface");
            var header=new StackPanel();
            header.Children.Add(new TextBlock{Text=plan.Scenario.Name,FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,0,3,2)});
            header.Children.Add(BenchDialogs.Muted($"{plan.Profile.Id} · {plan.Mode.Name}\n계획만 보는 화면. 연결, 송신, PLC 쓰기, 실행, 판정 없음. 중단점은 실제 장비나 SECS 타이머를 멈추지 않음"));
            var toolbar=new WrapPanel{Margin=new Thickness(0,0,0,6)};
            _continue=BenchDialogs.IconButton("계속 (F5)",Icons.Play,Continue);_pause=BenchDialogs.IconButton("일시 정지 (Shift+F5)",BenchIcons.Pause,Pause);
            _step=BenchDialogs.IconButton("다음 단계 (F10)",BenchIcons.Next,Step);_previous=BenchDialogs.IconButton("이전 단계 (Shift+F10)",BenchIcons.Previous,Previous);
            foreach(var button in new[]{BenchDialogs.IconButton("처음으로",BenchIcons.First,Reset),_previous,_continue,_pause,_step,
                BenchDialogs.IconButton("중단점 켜기 / 끄기 (F9)",BenchIcons.Breakpoint,Toggle),
                BenchDialogs.IconButton("중단점 모두 지우기",BenchIcons.BreakpointsOff,()=>{Rehearsal.ClearBreakpoints();Refresh(false);}),BenchDialogs.HelpButton(this)})toolbar.Children.Add(button);
            _state.VerticalAlignment=VerticalAlignment.Center;_state.Margin=new Thickness(10,0,0,0);toolbar.Children.Add(_state);
            header.Children.Add(toolbar);
            DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            var view=new Grid();
            view.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.2,GridUnitType.Star),MinWidth=310});
            view.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(6)});
            view.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=250});
            var cols=new[]{("현재",nameof(Item.Cursor),56d),("중단점",nameof(Item.Breakpoint),68d),("단계",nameof(Item.Number),56d),
                ("종류",nameof(Item.Kind),84d),("계획(초)",nameof(Item.PlannedTime),72d),("단계명",nameof(Item.Name),180d),("방향",nameof(Item.Direction),220d)};
            foreach(var col in cols)RowsGrid.Columns.Add(new DataGridTextColumn{Header=col.Item1,Width=col.Item3,
                Binding=new Binding(col.Item2){StringFormat=col.Item2==nameof(Item.PlannedTime)?"0.###":null}});
            TableMemory.Follow(this,RowsGrid,"Rehearsal",keepsSort:false);
            AutomationProperties.SetName(RowsGrid,"오프라인 계획 단계 및 중단점");
            RowsGrid.SelectionChanged+=(_,_)=>{if(!_refreshing)RenderDetail();};view.Children.Add(RowsGrid);
            var splitter=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,Width=6};splitter.SetResourceReference(BackgroundProperty,"Border");Grid.SetColumn(splitter,1);view.Children.Add(splitter);
            var right=new DockPanel{Margin=new Thickness(9,0,0,0)};
            var title=BenchDialogs.Heading("단계 계획 (실제 결과 아님)");DockPanel.SetDock(title,Dock.Top);right.Children.Add(title);
            AutomationProperties.SetName(_detail,"선택 단계 계획 상세");right.Children.Add(_detail);Grid.SetColumn(right,2);view.Children.Add(right);
            root.Children.Add(view);Content=root;
            Bind(Key.F5,ModifierKeys.None,Continue);Bind(Key.F5,ModifierKeys.Shift,Pause);
            Bind(Key.F10,ModifierKeys.None,Step);Bind(Key.F10,ModifierKeys.Shift,Previous);
            Bind(Key.F9,ModifierKeys.None,Toggle);Bind(Key.Escape,ModifierKeys.None,Close);
            _play.Tick+=(_,_)=>AdvancePlayback();
            Closed+=(_,_)=>_play.Stop();Refresh(true);
        }
        public void MatchTheme(Window owner)=>BenchTheme.Apply(this,BenchTheme.IsDark(owner));
        private sealed class ActionCommand:ICommand
        {
            private readonly Action _action;

            public ActionCommand(Action action)
            {
                _action = action;
            }

            public event EventHandler? CanExecuteChanged{add{}remove{}}
            public bool CanExecute(object? parameter)=>true;
            public void Execute(object? parameter)=>_action();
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
                Rehearsal.HasBreakpoint(row.Index)?"●":"",row.Step.Skip?"계획 SKIP":StepText.ShortKindOf(row.Kind),row.Step.Time,row.Direction,row.Description)).ToArray();
            RowsGrid.ItemsSource=items;
            int? target=followCursor?Rehearsal.Current?.Index:selected;
            RowsGrid.SelectedItem=items.FirstOrDefault(item=>item.Index==target)??items.FirstOrDefault();
            if(RowsGrid.SelectedItem is { } item)RowsGrid.ScrollIntoView(item);
            _refreshing=false;
            string state=Rehearsal.State switch
            {
                RehearsalState.Ready=>"시작 전",RehearsalState.Playing=>"미리보기 중",RehearsalState.Breakpoint=>"중단점에서 멈춤",
                RehearsalState.End=>"마지막 단계 (실행 완료 아님)",_=>"멈춤"
            };
            _state.Text=$"{state} · {Rehearsal.Position+1} / {items.Length} · 중단점 {Rehearsal.BreakpointCount}개";
            _continue.IsEnabled=Rehearsal.Position<items.Length-1&&Rehearsal.State!=RehearsalState.Playing;
            _step.IsEnabled=Rehearsal.Position<items.Length-1;_previous.IsEnabled=Rehearsal.Position>=0;_pause.IsEnabled=Rehearsal.State==RehearsalState.Playing;
            RenderDetail();
        }
        /// <summary>프로필 파일 안에서 들여 쓴 만큼을 뺀다.</summary>
        private static string Level(string json)
        {
            string[] lines=json.ReplaceLineEndings("\n").Split('\n');
            int extra=lines.Length<2?0:lines[^1].Length-lines[^1].TrimStart().Length;
            return string.Join("\n",lines.Select((line,index)=>index==0||line.Length<extra||line[..extra].Trim().Length>0?line:line[extra..]));
        }

        private void RenderDetail()
        {
            var selected=RowsGrid.SelectedItem as Item;var row=selected is null?null:Rehearsal.Rows.FirstOrDefault(r=>r.Index==selected.Index);
            if(row is null){_detail.Text="계획 단계 없음";return;}
            var step=row.Step;
            var lines=new List<string>
            {
                $"단계 {row.Number} · {StepText.ShortKindOf(row.Kind)} · {row.Step.Time:0.###}초",
                row.Direction,row.Description
            };
            // 비어 있는 항목과 설명에 이미 나온 글은 적지 않는다.
            void Add(string text){if(!string.IsNullOrWhiteSpace(text)&&!lines.Contains(text))lines.Add(text);}
            Add(step.Text);Add(step.Note??"");
            if(!string.IsNullOrWhiteSpace(step.Expect))lines.Add($"기대: {step.Expect}");
            if(!string.IsNullOrWhiteSpace(step.Ask))lines.Add($"수동 확인: {step.Ask}");
            if(!string.IsNullOrWhiteSpace(row.Limit))lines.Add($"계획 제한: {row.Limit.Trim()}");
            Add(row.ActionText);
            if(step.Skip)lines.Add("SKIP 요청: 실제 실행에서는 승인된 정보 단계만 Unchecked/SKIP으로 기록");
            if(step.PlcItem is { } item&&Rehearsal.Plan.Profile.PlcItems.TryGetValue(item,out var definition))
                lines.Add($"계획 PLC 데이터: {item} ({definition.Address}, {definition.Representation}, {definition.Points}) = {System.Text.Json.JsonSerializer.Serialize(step.PlcValue)} (실제 통신 증거가 아님)");
            if(step.Signal is { } signal)lines.Add($"계획 PLC 신호: {signal} = {step.On?.ToString()??"(미지정)"} (값을 실제로 읽거나 쓰지 않음)");
            if(MessageContent.Of(step,Rehearsal.Plan.Profile) is { } content)
            {
                lines.Add("메시지 내용 (계획값, 관측값 아님)");
                lines.AddRange(content.Rows.Select(pair=>$"{pair.Key}: {pair.Value}"));
            }
            lines.Add("단계 JSON:");lines.Add(Level(step.Written));
            _detail.Text=string.Join("\n",lines);
        }
    }
}
