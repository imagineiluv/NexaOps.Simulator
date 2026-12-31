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
using System.Windows.Media.Imaging;
using NexaFramework.Design.Wpf;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class WindowWidgetTests
    {
        [Fact]
        public void Workflow_tab_buttons_are_widgets_except_connection_cards_and_the_table_select_all_template()=>WithWindow((window,_,root)=>
        {
            window.SelectTab(1);EmulatorShellTests.Arrange(root,1280,800);
            var buttons=OnScreen(root).OfType<Button>().ToArray();
            Assert.True(buttons.OfType<ButtonWidget>().Count()>=12);
            // An expanded result grid can include its framework-owned Select All corner.
            var plain=buttons.Where(b=>b is not ButtonWidget&& !(b.TemplatedParent is ScrollViewer && ReferenceEquals(b.Command,DataGrid.SelectAllCommand))).ToArray();
            Assert.All(plain,b=>Assert.Equal("연결 상세 열기",b.ToolTip));
            Assert.Equal(Assert.IsAssignableFrom<BenchViewModel>(window.DataContext).Links.Count(),plain.Length);
        });

        [Theory]
        [InlineData(1280,800,false)]
        [InlineData(1040,700,true)]
        public void Buttons_without_text_say_what_they_do(int width,int height,bool authorToolsFold)=>WithWindow((window,_,root)=>
        {
            var tools=Assert.IsType<StackPanel>(window.FindName("AuthorTools"));
            tools.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            EmulatorShellTests.Arrange(root,width,height);EmulatorShellTests.Arrange(root,width,height);
            Assert.All(tools.Children.OfType<ButtonWidget>(),b=>Assert.Equal(authorToolsFold,b.Content is null));
            var iconOnly=EmulatorShellTests.Descendants(root).Concat(OnScreen(root)).Distinct().OfType<ButtonWidget>().Where(b=>b.Content is null or "").ToArray();
            Assert.True(iconOnly.Length>=8);
            Assert.All(iconOnly,b=>
            {
                Assert.NotNull(b.Icon);
                Assert.False(string.IsNullOrWhiteSpace(b.ToolTip as string),$"{b.Name}: 풍선 도움말이 없습니다.");
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(b)),$"{b.Name}: 화면 읽기 이름이 없습니다.");
            });
            // 시험을 시작하고 멈추는 단추는 좁아도 글자가 남는다.
            foreach(string name in new[]{"RunMenuButton","StopRunButton","StartRunButton"})
            {
                var button=Assert.IsType<ButtonWidget>(window.FindName(name));
                Assert.NotNull(button.Content);
                var corner=button.TranslatePoint(new Point(button.ActualWidth,0),root);
                Assert.True(button.ActualWidth>45&&corner.X<=width,$"{name}: {corner.X} / {width}");
            }
        });

        [Fact]
        public void Every_icon_is_its_own_picture()
        {
            var pictures=typeof(BenchIcons).GetProperties().Select(p=>(p.Name,Shape:((Geometry)p.GetValue(null)!).GetFlattenedPathGeometry().ToString())).ToArray();
            // 처음/이전처럼 점을 다른 순서로 적은 같은 그림도 잡도록 그림이 지나는 자리로 견준다.
            var drawn=pictures.Select(p=>(p.Name,Dots:Dots(Geometry.Parse(p.Shape)))).ToArray();
            for(int a=0;a<drawn.Length;a++)for(int b=a+1;b<drawn.Length;b++)
            {
                int differ=drawn[a].Dots.Zip(drawn[b].Dots).Count(pair=>pair.First!=pair.Second);
                Assert.True(differ>=12,$"{drawn[a].Name} / {drawn[b].Name}: 다른 자리 {differ}곳");
            }
            static bool[] Dots(Geometry shape)
            {
                var pen=new Pen(Brushes.Black,1.6);
                return (from y in Enumerable.Range(0,24) from x in Enumerable.Range(0,24) select shape.StrokeContains(pen,new Point(x+0.5,y+0.5))).ToArray();
            }
        }

        [Fact]
        public void Header_icon_is_the_app_icon_without_a_tile_behind_it()=>WithWindow((window,_,_)=>
        {
            var icon=Assert.IsType<Image>(window.FindName("AppIcon"));
            Assert.True(Assert.IsAssignableFrom<BitmapSource>(icon.Source).PixelWidth>=64);
            Assert.IsAssignableFrom<Panel>(icon.Parent);
            Assert.NotNull(window.Icon);
        });

        [Fact]
        public void Batch_exclusion_row_shows_only_while_something_is_excluded()=>WithWindow((window,vm,root)=>
        {
            var row=Assert.IsType<DockPanel>(window.FindName("SkipRow"));
            Assert.Equal(Visibility.Collapsed,row.Visibility);
            Assert.True(vm.SetScenarioSkipped(vm.Scenarios[1].Id,true));EmulatorShellTests.Arrange(root,1280,800);
            Assert.Equal(Visibility.Visible,row.Visibility);
            vm.ClearScenarioSkips();EmulatorShellTests.Arrange(root,1280,800);
            Assert.Equal(Visibility.Collapsed,row.Visibility);
        });

        [Fact]
        public void Theme_switch_reaches_the_widgets()=>WithWindow((window,_,root)=>
        {
            var button=Assert.IsType<ButtonWidget>(window.FindName("RunMenuButton"));
            Color Text(){EmulatorShellTests.Arrange(root,1280,800);return Assert.IsType<SolidColorBrush>(button.Foreground).Color;}
            window.SetDark(false);var light=Text();
            window.SetDark(true);var dark=Text();
            Assert.True(light.R<90&&dark.R>165,$"밝은 화면 {light}, 어두운 화면 {dark}");
            Assert.Single(window.Resources.MergedDictionaries.OfType<NexaTheme>());
        });

        [Fact]
        public void Repeat_dialog_explains_a_wrong_count_and_stays_open()=>PreviewTests.OnSta(()=>
        {
            var dialog=new RepeatDialog(false);
            foreach(string wrong in new[]{"","1","101","다섯"})
            {
                dialog.Input.Text=wrong;
                Assert.False(dialog.Accept());Assert.True(dialog.Field.HasError);Assert.Equal(0,dialog.Count);
            }
            dialog.Input.Text="7";
            Assert.False(dialog.Field.HasError);
            Assert.True(dialog.Accept());Assert.Equal(7,dialog.Count);
            Assert.True(dialog.StartButton.IsDefault&&dialog.CancelButton.IsCancel);
            dialog.Close();
        });

        [Fact]
        public void Cards_use_short_text_and_keep_the_full_text_for_the_tooltip()=>WithWindow((_,vm,_)=>
        {
            foreach(var scenario in vm.Scenarios.ToArray())
            {
                vm.Scenario=scenario;
                var graph=CanvasGraph.ForRows(vm.Rows,vm.Plan);
                Assert.All(graph.Nodes.Zip(vm.Rows),pair=>
                {
                    var (node,row)=pair;
                    Assert.StartsWith(row.Direction+" | ",node.Summary());
                    Assert.Contains(row.KindText,node.Description);
                    Assert.Equal(row.KindText.Contains("판정하지 않음"),node.Summary().Contains("판정 없음"));
                    Assert.True(node.Summary().Length<=node.SummaryText.Length);
                });
            }
        });

        [Fact]
        public void Log_says_it_is_filtered_only_while_a_search_word_is_set()=>WithWindow((window,vm,root)=>
        {
            Assert.IsType<ButtonWidget>(window.FindName("EvidenceToggle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            EmulatorShellTests.Arrange(root,1280,800);
            var note=Assert.IsType<TextBlock>(window.FindName("LogFilterNote"));
            Assert.Equal(Visibility.Collapsed,note.Visibility);
            vm.LogFilter="S1F17";EmulatorShellTests.Arrange(root,1280,800);
            Assert.Equal(Visibility.Visible,note.Visibility);Assert.EndsWith("S1F17",note.Text);
            vm.LogFilter="";EmulatorShellTests.Arrange(root,1280,800);
            Assert.Equal(Visibility.Collapsed,note.Visibility);
        });

        [Fact]
        public void Screen_names_are_korean()=>WithWindow((_,_,root)=>
        {
            var names=OnScreen(root).OfType<FrameworkElement>().Select(AutomationProperties.GetName).Where(n=>n.Length>0).Distinct().ToArray();
            Assert.Contains("시나리오 찾기",names);
            Assert.DoesNotContain(names,n=>n.StartsWith("Workflow ",StringComparison.Ordinal)||n.StartsWith("Scenario ",StringComparison.Ordinal));
        });

        private static IEnumerable<DependencyObject> OnScreen(DependencyObject root)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);yield return child;
                foreach(var below in OnScreen(child))yield return below;
            }
        }
        [Fact]
        public void Help_names_the_tabs_and_answers_as_the_window_does()=>WithWindow((window,_,_)=>
        {
            var keys=HelpTopic.Workflow.Keys.ToDictionary(item=>item.Keys,item=>item.Work);
            var tabs=Assert.IsType<TabControl>(window.FindName("Tabs")).Items.Cast<TabItem>().Select(tab=>$"{tab.Header}").ToArray();
            Assert.Equal(tabs,Enumerable.Range(1,tabs.Length).Select(number=>keys[$"Ctrl+{number}"]));
            var answers=new[]{"PassButton","FailButton","UnknownButton"}.Select(name=>$"{Assert.IsType<ButtonWidget>(window.FindName(name)).Content}"[2..]);
            Assert.Equal(string.Join(", ",answers),keys["1  2  3"]);
            Assert.Contains("설비의 물리적 정지가 아닙니다",HelpWindow.Caution);
        });

        private static void WithWindow(Action<MainWindow,BenchViewModel,FrameworkElement> check)=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No live link"),a=>a());
                var window=new MainWindow(vm);window.SelectScenario();
                var root=(FrameworkElement)window.Content;EmulatorShellTests.Arrange(root,1280,800);
                check(window,vm,root);
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });
    }
}
