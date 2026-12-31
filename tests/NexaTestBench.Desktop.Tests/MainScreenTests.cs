using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using Xunit;
using static NexaTestBench.Desktop.Tests.WorkflowGroupTests;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>워크플로우 화면이 상태를 글자만이 아니라 색 있는 배지와 자리로 보이는지 본다. 창은 화면에 띄우지 않는다.</summary>
    public sealed class MainScreenTests
    {
        [Fact]
        public void Scenario_cards_show_the_last_verdict_of_the_current_record()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=Open(model);
            Assert.Empty(model.ScenarioMarks);Assert.Empty(CardBadges(panel));
            Run(model,"A1",StepResult.Pass);Run(model,"A3",StepResult.Fail);Run(model,"B1",StepResult.Unchecked);
            Assert.Equal(new[]{"OK","NG","확인 필요"},new[]{"A1","A3","B1"}.Select(id=>model.ScenarioMarks[id].Text));
            Assert.Equal(new[]{VisualTone.Success,VisualTone.Danger,VisualTone.Warning},new[]{"A1","A3","B1"}.Select(id=>model.ScenarioMarks[id].Tone));
            Assert.StartsWith("마지막 시험 ",model.ScenarioMarks["A1"].Tip);
            Layout(panel);
            Assert.Equal(new Dictionary<string,string>{["A1"]="OK",["A3"]="NG",["B1"]="확인 필요"},CardBadges(panel));
            // 다시 시험하면 마지막 판정으로 바뀐다.
            Run(model,"A3",StepResult.Pass);Layout(panel);Assert.Equal("OK",CardBadges(panel)["A3"]);
            foreach(bool dark in new[]{false,true}){BenchTheme.Apply(window,dark);Layout(panel);Capture(panel,$"main-results-{(dark?"dark":"light")}");}
            // 다른 시험 방식이나 새 기록에서는 앞의 판정이 남아 있으면 안 된다.
            model.Mode=model.Modes.Single(mode=>mode.Id=="two");Layout(panel);Assert.Empty(CardBadges(panel));
            model.Mode=model.Modes.Single(mode=>mode.Id=="one");Layout(panel);Assert.Equal(3,CardBadges(panel).Count);
            model.NewSession();Layout(panel);Assert.Empty(CardBadges(panel));
            window.Close();
        });

        [Fact]
        public void Step_verdicts_are_badges_and_a_sent_step_never_looks_like_a_pass()=>PreviewTests.OnSta(()=>
        {
            Assert.Equal(VisualTone.Neutral,StateMark.ToneOf(StepResult.Done));
            Assert.Equal(new[]{VisualTone.Success,VisualTone.Danger,VisualTone.Warning,VisualTone.Warning},
                new[]{StepResult.Pass,StepResult.Fail,StepResult.Unchecked,StepResult.Stopped}.Select(StateMark.ToneOf));
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=Open(model);
            var step=Assert.IsType<StateBadge>(window.FindName("StepBadge"));
            var none=Assert.IsType<TextBlock>(window.FindName("NoStepRecord"));
            Assert.Equal(Visibility.Collapsed,step.Visibility);Assert.All(model.Rows,row=>Assert.Null(row.Mark));Assert.Equal(Visibility.Visible,none.Visibility);
            // 아래 결과 표도 같다. 시험하지 않은 단계에는 빈 배지를 남기지 않는다.
            Assert.IsAssignableFrom<Button>(window.FindName("EvidenceToggle")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.IsType<TabControl>(window.FindName("LowerPresentation")).SelectedIndex=2;Layout(panel);
            StatusBadgeWidget Cell()=>Visuals(panel).OfType<StatusBadgeWidget>().Single(badge=>badge is not StateBadge&&badge.DataContext is PlanRow);
            Assert.Equal(Visibility.Collapsed,Cell().Visibility);
            Run(model,"A1",StepResult.Fail);Layout(panel);
            Assert.Equal(("NG",VisualTone.Danger,Visibility.Visible),(Cell().Text,Cell().Tone,Cell().Visibility));Capture(panel,"main-steps-light");
            Assert.Equal(Visibility.Visible,step.Visibility);Assert.Equal("NG",step.Text);Assert.Equal(VisualTone.Danger,step.Tone);Assert.Equal(Visibility.Collapsed,none.Visibility);
            window.Close();
        });

        [Fact]
        public void Link_cards_show_the_state_as_a_badge()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=Open(model);
            var badge=Visuals(panel).OfType<StateBadge>().Single(item=>item.DataContext is LinkRow&&item.IsVisibleIn(panel));
            Assert.Equal("연결 안 됨",badge.Text);Assert.Equal(VisualTone.Neutral,badge.Tone);
            Assert.Equal(model.Links[0].State,badge.Text);Assert.Equal(0,fixture.Opened);
            window.Close();
        });

        [Fact]
        public void Answers_differ_in_colour_and_place_and_only_usable_ones_are_shown()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=Open(model);
            ButtonWidget Find(string name)=>Assert.IsType<ButtonWidget>(window.FindName(name));
            var (pass,fail,unknown)=(Find("PassButton"),Find("FailButton"),Find("UnknownButton"));
            model.Confirm=(_,_)=>true;model.Scenario=model.Scenarios.Single(scenario=>scenario.Id=="A1");
            Task run=model.StartAsync();Wait(()=>model.IsAnswering);Layout(panel);
            Assert.All(new[]{pass,fail,unknown},button=>Assert.True(button.IsVisibleIn(panel)));
            Assert.All(new[]{Find("FinishButton"),Find("MissButton")},button=>Assert.False(button.IsVisibleIn(panel)));
            foreach(bool dark in new[]{false,true})
            {
                BenchTheme.Apply(window,dark);Layout(panel);
                Color[] fills=new[]{Fill(pass),Fill(fail),Fill(unknown)};Assert.Equal(3,fills.Distinct().Count());
                foreach(var button in new[]{pass,fail})
                    Assert.True(ChartColorTests.Contrast(((SolidColorBrush)button.Foreground).Color,Fill(button))>=4.5,$"{button.Content} {(dark?"어두운":"밝은")} 화면");
                Capture(panel,$"main-answer-{(dark?"dark":"light")}");
            }
            Rect left=Place(pass,panel),right=Place(fail,panel),below=Place(unknown,panel);
            Assert.True(right.Left-left.Right>=5&&below.Top>=left.Bottom,$"{left} {right} {below}");Assert.True(left.Height>=40);
            fail.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Wait(()=>run.IsCompleted);
            Assert.Equal("NG",model.ScenarioMarks["A1"].Text);
            window.Close();
        });

        [Fact]
        public void A_test_can_be_stopped_on_every_tab_and_over_an_open_window()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=Open(model);var tabs=Assert.IsType<TabControl>(window.FindName("Tabs"));
            var stop=Assert.IsType<ButtonWidget>(window.FindName("StopAnywhereButton"));var own=Assert.IsType<ButtonWidget>(window.FindName("StopRunButton"));
            model.Confirm=(_,_)=>true;model.Scenario=model.Scenarios.Single(scenario=>scenario.Id=="A1");
            foreach(int tab in new[]{0,1,2}){tabs.SelectedIndex=tab;Assert.Equal(Visibility.Collapsed,stop.Visibility);}
            // 화면에 띄우지 않고 핸들만 만들어야 주인 창이 될 수 있다.
            new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            var help=new HelpWindow(HelpTopic.Links){Owner=window,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000};
            Assert.False(MainWindow.StopFrom(help));Assert.False(MainWindow.StopFrom(window));

            tabs.SelectedIndex=1;Task run=model.StartAsync();Wait(()=>model.IsAnswering);
            Assert.Equal(Visibility.Collapsed,stop.Visibility);Assert.True(own.IsEnabled);
            foreach(int tab in new[]{2,0})
            {
                tabs.SelectedIndex=tab;Layout(panel);Assert.True(stop.IsVisibleIn(panel));Capture(panel,$"stop-tab{tab}-light");
            }
            Layout(panel,new Size(960,620));Capture(panel,"stop-narrow-light");Assert.True(stop.IsVisibleIn(panel));
            stop.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Wait(()=>run.IsCompleted);
            Assert.False(model.IsRunning);Assert.Equal(Visibility.Collapsed,stop.Visibility);

            run=model.StartAsync();Wait(()=>model.IsAnswering);
            bool closed=false;help.Closed+=(_,_)=>closed=true;
            Assert.True(MainWindow.StopFrom(help));Assert.True(closed);Wait(()=>run.IsCompleted);Assert.False(model.IsRunning);

            // 내용을 적거나 보던 창은 닫지 않고 시험만 멈춘다.
            run=model.StartAsync();Wait(()=>model.IsAnswering);
            var other=new Window{Owner=window};closed=false;other.Closed+=(_,_)=>closed=true;
            Assert.True(MainWindow.StopFrom(other));Wait(()=>run.IsCompleted);Assert.False(closed);other.Close();
            window.Close();
        });

        [Fact]
        public void The_connection_table_shows_every_column_in_a_narrow_window()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();
            var (window,panel)=Open(fixture.Model);Assert.IsType<TabControl>(window.FindName("Tabs")).SelectedIndex=0;
            foreach(var size in new[]{new Size(1350,820),new Size(960,620),new Size(1350,820)})
            {
                Layout(panel,size);
                var table=Visuals(panel).OfType<DataGrid>().Single(grid=>grid.Name=="LinkTable");
                Assert.Equal("사유",table.Columns.Last().Header);
                Assert.InRange(table.Columns.Sum(column=>column.ActualWidth),size.Width/2,table.ActualWidth);
                // 좁혔다가 넓혀도 남는 자리를 역할과 사유가 나눠 갖는다.
                double role=table.Columns.Single(column=>Equals(column.Header,"역할")).ActualWidth;
                Assert.InRange(role/table.Columns.Last().ActualWidth,1.3,1.7);
                Capture(panel,$"links-{size.Width}-light");
            }
            // 가장 긴 상태 이름도 잘리지 않는다.
            var badge=Visuals(panel).OfType<StatusBadgeWidget>().First(item=>item.Text=="연결 안 됨");
            double room=((FrameworkElement)VisualTreeHelper.GetParent(badge)).ActualWidth;
            foreach(string state in new[]{"연결 안 됨","기다리는 중","필요 없음","접속 실패"})
            {
                badge.Text=state;badge.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                Assert.True(badge.DesiredSize.Width<=room,$"{state}: {badge.DesiredSize.Width} / {room}");
            }
            window.Close();
        });

        [Fact]
        public void Scenario_list_keeps_its_surface_while_a_test_runs()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=Open(model);BenchTheme.Apply(window,true);Layout(panel);
            var list=Assert.IsType<ListBox>(window.FindName("WorkflowList"));
            Color? Surface()=>(Visuals(list).OfType<Border>().First().Background as SolidColorBrush)?.Color;
            Assert.True(list.IsEnabled);var before=Surface();
            model.Confirm=(_,_)=>true;model.Scenario=model.Scenarios.Single(scenario=>scenario.Id=="A1");
            Task run=model.StartAsync();Wait(()=>model.IsAnswering);Layout(panel);
            var (enabled,during)=(list.IsEnabled,Surface());Capture(panel,"main-running-dark");
            model.Answer(StepResult.Pass);Wait(()=>run.IsCompleted);
            Assert.False(enabled);Assert.Equal(before,during);Assert.NotEqual(Colors.White,during);
            window.Close();
        });

        [Fact]
        public void Search_filters_while_typing_without_changing_the_batch_or_the_selection()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=Open(model);
            var list=Assert.IsType<ListBox>(window.FindName("WorkflowList"));var count=Assert.IsType<TextBlock>(window.FindName("SearchCount"));
            var box=Assert.IsType<TextBox>(window.FindName("ScenarioSearch"));
            string[] Shown()=>list.Items.Cast<Scenario>().Select(scenario=>scenario.Id).ToArray();
            var before=model.Scenario;string[] all=Shown();Assert.Equal(5,all.Length);Assert.Equal(Visibility.Collapsed,count.Visibility);
            box.Text="manual b";
            Assert.Equal(new[] { "B1" },Shown());Assert.Equal($"5개 중 1개 표시 / 현재 선택 {before!.Id} (목록에 없음) · 선택 실행 불가 · 그룹 시험 범위는 그대로",count.Text);Assert.Equal(Visibility.Visible,count.Visibility);
            // 거르기만으로 고른 시나리오나 그룹 시험의 범위가 바뀌면 다른 시험을 시작하게 된다.
            Assert.Same(before,model.Scenario);Assert.Equal(all,model.VisibleScenarios.Select(scenario=>scenario.Id));Assert.Null(list.SelectedItem);
            Layout(panel);Capture(panel,"main-search-light");
            box.Text="zzz";Assert.Empty(Shown());Assert.Equal($"검색 결과 없음 / 현재 선택 {before!.Id} (목록에 없음) · 선택 실행 불가 · 그룹 시험 범위는 그대로",count.Text);Assert.Same(before,model.Scenario);
            box.Text="";Assert.Equal(all,Shown());Assert.Equal(Visibility.Collapsed,count.Visibility);Assert.Same(before,list.SelectedItem);
            window.Close();
        });

        [Fact]
        public void Zoom_tools_never_cover_the_cards_or_the_tab_names()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=Open(model);
            var tools=Assert.IsType<Border>(window.FindName("CanvasTools"));var viewport=Assert.IsType<ScrollViewer>(window.FindName("CanvasViewport"));
            var tabs=Assert.IsType<TabControl>(window.FindName("ScenarioPresentation"));
            foreach(var size in new[]{new Size(960,620),new Size(1350,820)})
            {
                Layout(panel,size);
                Rect bar=Place(tools,panel);
                Assert.True(bar.Bottom<=Place(viewport,panel).Top+.5,$"{size}: 막대 {bar}, 그림 {Place(viewport,panel)}");
                foreach(TabItem tab in tabs.Items)Assert.True(Place(tab,panel).Right<=bar.Left,$"{size}: 탭 {tab.Header} {Place(tab,panel)}, 막대 {bar}");
                Capture(panel,$"main-zoom-{size.Width}");
            }
            tabs.SelectedIndex=1;Layout(panel);Assert.False(tools.IsVisibleIn(panel));
            window.Close();
        });

        [Fact]
        public void Empty_details_hide_their_name_too()=>PreviewTests.OnSta(()=>
        {
            var field=new DetailField{Label="메모"};Assert.Equal(Visibility.Collapsed,field.Visibility);
            field.Text="확인";Assert.Equal(Visibility.Visible,field.Visibility);
            field.Text=" ";Assert.Equal(Visibility.Collapsed,field.Visibility);
            using var fixture=new Fixture();var (window,panel)=Open(fixture.Model);
            var names=Visuals(panel).OfType<DetailField>().Where(item=>item.IsVisibleIn(panel)).Select(item=>item.Label).ToArray();
            Assert.Contains("단계 이름",names);Assert.Contains("설명",names);Assert.DoesNotContain("메모",names);
            window.Close();
        });

        internal static (MainWindow Window,FrameworkElement Panel) Open(BenchViewModel model)
        {
            // 앱에서처럼 시험의 이어지는 일이 화면 스레드로 돌아오게 한다.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var window=new MainWindow(model);window.SelectScenario();
            var panel=(FrameworkElement)window.Content;Layout(panel);
            return (window,panel);
        }
        internal static void Layout(FrameworkElement panel,Size? size=null)
        {
            Size room=size??new Size(1350,820);
            panel.Measure(room);panel.Arrange(new Rect(room));panel.UpdateLayout();
        }
        private static Dictionary<string,string> CardBadges(FrameworkElement panel)=>Visuals(panel).OfType<StateBadge>()
            .Where(badge=>badge.DataContext is Scenario&&badge.Visibility==Visibility.Visible).ToDictionary(badge=>((Scenario)badge.DataContext).Id,badge=>badge.Text);
        private static Rect Place(FrameworkElement element,Visual panel)=>element.TransformToAncestor(panel).TransformBounds(new Rect(element.RenderSize));
        private static Color Fill(Control control)=>((SolidColorBrush)control.Background).Color;
        internal static void Run(BenchViewModel model,string id,StepResult answer)
        {
            model.Confirm=(_,_)=>true;model.Scenario=model.Scenarios.Single(scenario=>scenario.Id==id);
            Task run=model.StartAsync();Wait(()=>model.IsAnswering||run.IsCompleted);
            model.Answer(answer);Wait(()=>run.IsCompleted);run.GetAwaiter().GetResult();
        }
        private static void Wait(Func<bool> ready)
        {
            var until=DateTime.UtcNow.AddSeconds(10);
            while(!ready())
            {
                Assert.True(DateTime.UtcNow<until,"시험이 10초 안에 끝나지 않았습니다.");
                Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Background);Thread.Sleep(5);
            }
        }
    }

    internal static class Placement
    {
        /// <summary>창을 띄우지 않은 시험에서는 IsVisible이 언제나 false라, 위쪽까지 접힌 것이 없는지 직접 본다.</summary>
        internal static bool IsVisibleIn(this FrameworkElement element,FrameworkElement panel)
        {
            for(DependencyObject? at=element;at is not null;at=VisualTreeHelper.GetParent(at))
            {
                if(at is UIElement{Visibility:not Visibility.Visible})return false;
                if(ReferenceEquals(at,panel))return element.ActualWidth>0;
            }
            return false;
        }
    }
}
