using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>Read-only, opt-in observation. Closing this window never stops the test.</summary>
    public sealed class RunMonitorWindow:Window
    {
        private readonly BenchViewModel _model;
        private readonly DispatcherTimer _timer;
        private readonly TextBlock _scope=Text("시험 범위"),_state=Text("시험 상태"),_current=Text("현재 실행"),_time=Text("경과 및 남은 시간"),
            _retention=Text("기록 보존 정책"),_resources=Text("프로세스 자원"),_log=Text("실제 기록 현황"),_linkScope=Text("연결 범위"),_recentNote=Text("표시 범위");
        private readonly ProgressBar _progress=new(){Height=9,Minimum=0,Maximum=1,Margin=new Thickness(0,5,0,3)};
        private readonly Dictionary<string,TextBlock> _counts=new(StringComparer.Ordinal);
        private readonly DataGrid _links=GridOf("실제 연결 상태"),_recent=GridOf("최근 시도");
        private RunMonitorResources? _initialResources;
        private IReadOnlyList<RunMonitorLink> _lastLinks=Array.Empty<RunMonitorLink>();
        private IReadOnlyList<RunMonitorAttempt> _lastRecent=Array.Empty<RunMonitorAttempt>();

        public RunMonitorWindow(BenchViewModel model,bool dark=false)
        {
            _model=model??throw new ArgumentNullException(nameof(model));Title="장시간 시험 모니터";Width=990;Height=690;MinWidth=720;MinHeight=520;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
            BenchTheme.Apply(this,dark);
            _progress.SetResourceReference(Control.BackgroundProperty,"Nx.SurfaceAlt");_progress.SetResourceReference(Control.ForegroundProperty,"Nx.Accent");
            _progress.SetResourceReference(Control.BorderBrushProperty,"Nx.Border");_progress.BorderThickness=new Thickness(1);
            var layout=new Grid();
            layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            layout.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
            layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var upper=new StackPanel();
            var header=new DockPanel{Margin=new Thickness(0,0,0,5)};
            var headline=Text("시험 모니터","Nx.FontTitle");headline.FontWeight=FontWeights.SemiBold;
            headline.Text="시험 진행 모니터";
            DockPanel.SetDock(_state,Dock.Right);_state.FontWeight=FontWeights.SemiBold;
            header.Children.Add(_state);header.Children.Add(headline);upper.Children.Add(header);
            upper.Children.Add(_scope);upper.Children.Add(_progress);upper.Children.Add(_time);
            upper.Children.Add(_current);
            var cards=new WrapPanel{Margin=new Thickness(0,6,0,4)};
            Card("요청","Nx.Text");Card("진행 중","Nx.Accent");Card("성공","Nx.Success");
            Card("실패","Nx.Danger");Card("운영자 취소","Nx.Warning");Card("중단","Nx.Warning");Card("미확인","Nx.Warning");Card("미실행","Nx.Text");
            upper.Children.Add(cards);
            var detail=new Grid{Margin=new Thickness(0,3,0,3)};
            detail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            detail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            var actual=new StackPanel{Margin=new Thickness(0,0,8,0)};
            actual.Children.Add(_log);actual.Children.Add(_retention);actual.Children.Add(_resources);
            actual.Children.Add(new TextBlock{Text="복구: 미계측 (자동 재송신 없음)",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)});
            detail.Children.Add(actual);
            var linkPanel=new DockPanel{Margin=new Thickness(7,0,0,0)};
            DockPanel.SetDock(_linkScope,Dock.Top);linkPanel.Children.Add(_linkScope);
            AddColumn(_links,"연결",nameof(RunMonitorLink.Name),new DataGridLength(2,DataGridLengthUnitType.Star),100);
            AddColumn(_links,"프로토콜",nameof(RunMonitorLink.Protocol),new DataGridLength(1,DataGridLengthUnitType.Star),76);
            AddColumn(_links,"실제 상태",nameof(RunMonitorLink.State),new DataGridLength(2,DataGridLengthUnitType.Star),100);
            _links.MaxHeight=118;_links.MinHeight=62;linkPanel.Children.Add(_links);
            Grid.SetColumn(linkPanel,1);detail.Children.Add(linkPanel);upper.Children.Add(detail);
            // The top summary can be scrolled at the minimum window size; never hide the only close button.
            layout.Children.Add(new ScrollViewer{Content=upper,MaxHeight=360,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            var rows=new DockPanel{Margin=new Thickness(0,8,0,4)};
            DockPanel.SetDock(_recentNote,Dock.Top);rows.Children.Add(_recentNote);
            AddColumn(_recent,"회차",nameof(RunMonitorAttempt.Number),new DataGridLength(52));
            AddColumn(_recent,"시나리오",nameof(RunMonitorAttempt.Scenario),new DataGridLength(2,DataGridLengthUnitType.Star),136);
            AddColumn(_recent,"판정",nameof(RunMonitorAttempt.Outcome),new DataGridLength(2,DataGridLengthUnitType.Star),100);
            AddColumn(_recent,"경과",nameof(RunMonitorAttempt.Duration),new DataGridLength(88));
            AddColumn(_recent,"근거",nameof(RunMonitorAttempt.Evidence),new DataGridLength(2,DataGridLengthUnitType.Star),170);
            rows.Children.Add(_recent);Grid.SetRow(rows,1);layout.Children.Add(rows);
            var footer=new DockPanel{Margin=new Thickness(0,6,0,0)};
            var close=new ButtonWidget{Content="닫기",Icon=Icons.Close,Variant=ButtonVariant.Secondary,IsCancel=false};
            close.Click+=(_,_)=>Close();AutomationProperties.SetName(close,"모니터만 닫기");
            DockPanel.SetDock(close,Dock.Right);footer.Children.Add(close);
            footer.Children.Add(new TextBlock{Text="읽기 전용 · 창을 닫아도 시험은 계속됩니다.",TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});
            Grid.SetRow(footer,2);layout.Children.Add(footer);
            var surface=new Border{Padding=new Thickness(16),Child=layout};surface.SetResourceReference(Border.BackgroundProperty,"Nx.Window");Content=surface;

            _timer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromSeconds(1)};
            _timer.Tick+=(_,_)=>Refresh();
            Loaded+=(_,_)=>{Refresh();_timer.Start();};Closed+=(_,_)=>_timer.Stop();
            Refresh();

            void Card(string name,string tone)
            {
                var label=Text(name);label.Text=name;label.SetResourceReference(TextBlock.ForegroundProperty,"Nx.TextMuted");
                var value=Text(name+" 건수","Nx.FontTitle");value.FontWeight=FontWeights.SemiBold;value.SetResourceReference(TextBlock.ForegroundProperty,tone);
                var panel=new StackPanel();panel.Children.Add(label);panel.Children.Add(value);
                var card=new Border{Padding=new Thickness(9,4,9,4),Margin=new Thickness(0,0,5,5),MinWidth=77,CornerRadius=new CornerRadius(6),BorderThickness=new Thickness(1),Child=panel};
                card.SetResourceReference(Border.BackgroundProperty,"Nx.Surface");card.SetResourceReference(Border.BorderBrushProperty,"Nx.Border");
                _counts.Add(name,value);cards.Children.Add(card);
            }
        }
        public void SetDark(bool dark)=>BenchTheme.Apply(this,dark);
        internal bool IsSampling=>_timer.IsEnabled;
        internal void Refresh()
        {
            var s=_model.CaptureRunMonitor();_state.Text=s.State;_scope.Text=$"{s.ModeText} · {(s.Scope.Length>0?s.Scope:"선택 실행 전")}";
            _progress.Maximum=Math.Max(1,s.Total);_progress.Value=Math.Min(s.Total,s.Completed);
            AutomationProperties.SetName(_progress,$"실제 완료 시도 {s.Completed}/{s.Total}");
            _time.Text=$"실제 완료 {s.Completed}/{s.Total} · 경과 {s.ElapsedText} · 남은 시간 {s.RemainingText}";
            _current.Text=s.Current.Length>0?s.Current:"현재 실행 단계 없음";
            Count("요청",s.Total);Count("진행 중",s.Running);Count("성공",s.Succeeded);Count("실패",s.Failed);
            Count("운영자 취소",s.Cancelled);Count("중단",s.Interrupted);Count("미확인",s.Unconfirmed);Count("미실행",s.NotRun);
            _log.Text=s.LogText+($" · SKIP {s.Skipped} (미실행에 포함) · 근거 미확인 {s.EvidenceIssues}");
            _retention.Text=s.RetentionText;
            if(s.Resources is { } resources){_initialResources??=resources;_resources.Text=resources.Display+" · "+resources.PrivateDeltaFrom(_initialResources);}
            else _resources.Text="TestBench 프로세스 자원 미계측";
            _linkScope.Text=s.LinkScope+(s.OtherLinks>0?$" · 추가 {s.OtherLinks}개 생략":"");
            _recentNote.Text=$"최근 시도 {s.Recent.Count}개"+(s.OlderAttempts>0?$" · 이전 {s.OlderAttempts}개는 총계에 포함, 결과 화면에서 확인":" · 실제 판정만 표시");
            if(!_lastLinks.SequenceEqual(s.Links)){_lastLinks=s.Links;_links.ItemsSource=_lastLinks;}
            if(!_lastRecent.SequenceEqual(s.Recent)){_lastRecent=s.Recent;_recent.ItemsSource=_lastRecent;}
        }
        private void Count(string label,int count)=>_counts[label].Text=count.ToString();
        private static TextBlock Text(string name,string font="Nx.FontBody")
        {
            var block=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,2)};
            block.SetResourceReference(TextBlock.FontSizeProperty,font);AutomationProperties.SetName(block,name);return block;
        }
        private static DataGrid GridOf(string name)
        {
            var grid=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,EnableRowVirtualization=true,EnableColumnVirtualization=true,CanUserAddRows=false,CanUserDeleteRows=false,HeadersVisibility=DataGridHeadersVisibility.Column};
            VirtualizingPanel.SetVirtualizationMode(grid,VirtualizationMode.Recycling);
            AutomationProperties.SetName(grid,name);return grid;
        }
        private static void AddColumn(DataGrid table,string label,string property,DataGridLength width,double min=48)=>table.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(property),Width=width,MinWidth=min});
    }
}