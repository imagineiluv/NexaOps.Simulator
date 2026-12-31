using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class EmulatorShellTests
    {
        [Fact]
        public void Balanced_shell_shows_evidence_and_keeps_both_panes_resizable()=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No live link"),a=>a());
                var window=new MainWindow(vm);
                var root=(FrameworkElement)window.Content;
                window.SelectScenario();
                foreach(bool dark in new[]{false,true})
                foreach(var (w,h) in new[]{(1280,800),(1440,900)})
                {
                    window.SetDark(dark);Arrange(root,w,h);
                    var header=Assert.IsAssignableFrom<FrameworkElement>(window.FindName("AppHeader"));
                    Assert.InRange(header.ActualHeight,56,64);
                    var status=Assert.IsAssignableFrom<FrameworkElement>(window.FindName("StatusFooter"));
                    Assert.InRange(status.ActualHeight,26,38);
                    var canvas=Assert.IsType<ScrollViewer>(window.FindName("CanvasViewport"));
                    Assert.True(canvas.ActualHeight>=210,$"Canvas is only {canvas.ActualHeight} DIPs");
                    Assert.True(canvas.ActualWidth>=520,$"Canvas is only {canvas.ActualWidth} DIPs");
                    Assert.Equal(Visibility.Visible,Assert.IsAssignableFrom<FrameworkElement>(window.FindName("EvidenceBody")).Visibility);
                    Assert.True(Assert.IsType<GridSplitter>(window.FindName("WaveSplitter")).ActualHeight>=7);
                    Assert.True(Assert.IsAssignableFrom<FrameworkElement>(window.FindName("EvidenceBody")).ActualHeight>=140);
                    Assert.Equal(vm.PositionText,Assert.IsType<TextBlock>(window.FindName("WorkflowPositionText")).Text);
                    Assert.True(Assert.IsType<DataGrid>(window.FindName("RunList")).MinRowHeight>=30);
                    var nav=Assert.IsType<ListBox>(window.FindName("WorkflowList"));
                    Assert.Same(window.FindResource("Nx.CardList"),nav.Style);
                    Assert.Equal(3,Assert.IsType<TabControl>(window.FindName("InspectorTabs")).Items.Count);
                    Assert.True(Assert.IsAssignableFrom<Button>(window.FindName("StartRunButton")).ActualWidth>45);
                    Capture(root,$"shell-{w}x{h}-{(dark?"dark":"light")}",w,h);
                }
                var open=Assert.IsAssignableFrom<Button>(window.FindName("EvidenceToggle"));
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Arrange(root,1280,800);
                Assert.Equal(Visibility.Collapsed,Assert.IsAssignableFrom<FrameworkElement>(window.FindName("EvidenceBody")).Visibility);
                Assert.True(Assert.IsType<ScrollViewer>(window.FindName("CanvasViewport")).ActualHeight>=420);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Arrange(root,1280,800);
                Assert.Equal(Visibility.Visible,Assert.IsAssignableFrom<FrameworkElement>(window.FindName("EvidenceBody")).Visibility);
                Assert.Null(vm.Record);
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });
        [Fact]
        public void Grouped_search_and_validation_are_navigation_only_and_overflow_keeps_commands()=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No live link"),a=>a());
                var window=new MainWindow(vm);window.SelectScenario();
                var root=(FrameworkElement)window.Content;Arrange(root,1280,800);
                var list=Assert.IsType<ListBox>(window.FindName("WorkflowList"));
                var view=Assert.IsType<System.Windows.Data.ListCollectionView>(list.ItemsSource);
                Assert.NotEmpty(view.Groups!);
                var visible=vm.VisibleScenarios.Select(s=>s.Id).ToArray();
                var target=vm.VisibleScenarios.Skip(1).First();
                Assert.IsType<TextBox>(window.FindName("ScenarioSearch")).Text=target.Id;
                Assert.IsAssignableFrom<Button>(window.FindName("ScenarioSearchButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(target.Id,vm.Scenario!.Id);Assert.Equal(ScenarioGroupKind.All,vm.GroupFilter.Kind);
                Assert.Equal(visible,vm.VisibleScenarios.Select(s=>s.Id));Assert.Empty(vm.SkippedScenarioIds);
                Assert.IsAssignableFrom<Button>(window.FindName("ValidateButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("검사 통과",vm.Notice);Assert.Null(vm.Record);
                string[] runCommands=Assert.IsAssignableFrom<Button>(window.FindName("RunMenuButton")).ContextMenu.Items.OfType<MenuItem>().Select(i=>(string)i.Header).ToArray();
                Assert.Contains("반복 시험",runCommands);Assert.Contains("이어서 시험",runCommands);Assert.Contains("그룹 전체 시험",runCommands);
                Assert.Contains("배치 결과",runCommands);Assert.Contains("오프라인 리허설 (중단점)",runCommands);
                string[] appCommands=Assert.IsAssignableFrom<Button>(window.FindName("AppMenuButton")).ContextMenu.Items.OfType<MenuItem>().Select(i=>(string)i.Header).ToArray();
                Assert.Contains("새 프로필",appCommands);Assert.Contains("Framework 워크플로우 내보내기",appCommands);Assert.Contains("로그 재생",appCommands);
                foreach(var scenario in vm.VisibleScenarios)Assert.True(vm.SetScenarioSkipped(scenario.Id,true));
                vm.RunGroupAsync().GetAwaiter().GetResult();Assert.Null(vm.Record);
                var batch=Assert.IsAssignableFrom<Button>(window.FindName("BatchSummaryButton"));
                Assert.Equal(Visibility.Visible,batch.Visibility);Assert.Contains("미실행",Assert.IsType<TextBlock>(batch.Content).Text);
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });
        [Fact]
        public void Hidden_selection_cannot_start_and_empty_history_is_explained()=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No live link"),a=>a());
                var window=new MainWindow(vm);window.SelectScenario();
                var root=(FrameworkElement)window.Content;Arrange(root,1280,800);
                var selected=vm.Scenario!;var group=vm.GroupFilter;
                var search=Assert.IsType<TextBox>(window.FindName("ScenarioSearch"));
                search.Text="__no-scenario-should-match__";Arrange(root,1280,800);
                Assert.Same(selected,vm.Scenario);Assert.Same(group,vm.GroupFilter);
                Assert.Null(Assert.IsType<ListBox>(window.FindName("WorkflowList")).SelectedItem);
                Assert.Contains(selected.Id,Assert.IsType<TextBlock>(window.FindName("SearchCount")).Text);
                Assert.False(window.IsSelectedScenarioVisible);
                Assert.False(window.StartSelectedAsync().GetAwaiter().GetResult());
                Assert.Contains("검색",vm.Notice);Assert.Null(vm.Record);Assert.False(vm.IsRunning);
                search.Clear();Arrange(root,1280,800);
                Assert.True(window.IsSelectedScenarioVisible);Assert.Same(selected,vm.Scenario);
                vm.ToggleRecord();Assert.Null(vm.Record);Assert.Contains("지난 결과 없음",vm.Notice);
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });

        [Fact]
        public void Choosing_a_profile_in_the_list_keeps_a_mode_and_its_scenarios()=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No live link"),a=>a());
                var window=new MainWindow(vm);window.SelectScenario();
                var root=(FrameworkElement)window.Content;Arrange(root,1280,800);
                ComboBox Named(string name)=>Descendants(root).OfType<ComboBox>().Single(box=>System.Windows.Automation.AutomationProperties.GetName(box)==name);
                ComboBox profiles=Named("프로필"),modes=Named("시험 방식");
                Assert.True(vm.Profiles.Count>2);
                foreach(var profile in vm.Profiles.Concat(vm.Profiles.Reverse()))
                {
                    profiles.SelectedItem=profile;Arrange(root,1280,800);
                    Assert.Same(profile,vm.Profile);
                    Assert.True(vm.Mode is not null,$"{profile.Profile.Id}: 시험 방식이 비었습니다.");
                    Assert.Contains(vm.Mode,vm.Modes);Assert.Same(vm.Mode,modes.SelectedItem);
                    Assert.NotEmpty(vm.Scenarios);Assert.NotNull(vm.Scenario);
                }
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });
        [Fact]
        public void Editor_visual_reset_keeps_unapplied_property_input_and_clean_editor_renders()=>PreviewTests.OnSta(()=>
        {
            var sample=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
            var workspace=new WorkflowDraftWorkspace(null,sample,Path.Combine(Path.GetTempPath(),"never-bundled"));
            var editor=new WorkflowEditorWindow(workspace,"T2","vendor");
            var root=(FrameworkElement)editor.Content;
            foreach(bool dark in new[]{false,true})
            {
                var owner=new Window();BenchTheme.Apply(owner,dark);editor.MatchTheme(owner);
                foreach(var (w,h) in new[]{(1280,800),(1440,900)}){Arrange(root,w,h);Capture(root,$"editor-clean-{w}x{h}-{(dark?"dark":"light")}",w,h);}
                owner.Close();
            }
            var all=Descendants(root).ToArray();
            var input=all.OfType<TextBox>().Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)=="표시명");
            string draft=workspace.Draft.Written;
            input.Text="pending property";
            all.OfType<Button>().Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)=="자동 배치").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("pending property",input.Text);Assert.Equal(draft,workspace.Draft.Written);
            input.Text=ProfileDraft.TextOf(workspace.Draft.StepsOf(1)[0],"label")??"";
            editor.Close();
        });
        [Fact]
        public void Fit_at_minimum_size_shows_all_cards_and_keyboard_selection_exposes_full_long_title()=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No live link"),a=>a());
                var window=new MainWindow(vm);window.SelectScenario();window.SetDark(true);
                var root=(FrameworkElement)window.Content;Arrange(root,960,620);
                var evidence=Assert.IsAssignableFrom<FrameworkElement>(window.FindName("EvidenceBody"));
                Assert.True(evidence.ActualHeight>=80,$"Evidence is only {evidence.ActualHeight} DIPs");
                Assert.IsAssignableFrom<Button>(window.FindName("EvidenceToggle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Arrange(root,960,620);
                var canvas=Assert.IsType<WorkflowCanvas>(window.FindName("ScenarioCanvas"));
                var view=Assert.IsType<ScrollViewer>(window.FindName("CanvasViewport"));
                MainWindow.UpdateCanvasViewport(view,canvas);
                Assert.IsAssignableFrom<Button>(window.FindName("FitCanvasButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Arrange(root,960,620);
                Assert.All(canvas.Model!.Nodes,node=>
                {
                    Assert.True((node.X+WorkflowCanvas.NodeWidth)*canvas.Zoom<=view.ActualWidth+2,$"Card width {(node.X+WorkflowCanvas.NodeWidth)*canvas.Zoom}, viewport {view.ActualWidth}, zoom {canvas.Zoom}");
                    Assert.True((node.Y+WorkflowCanvas.NodeHeight)*canvas.Zoom<=view.ActualHeight+2,$"Card height {(node.Y+WorkflowCanvas.NodeHeight)*canvas.Zoom}, viewport {view.ActualHeight}, zoom {canvas.Zoom}");
                });
                Assert.True(view.ExtentWidth<=view.ViewportWidth+3,$"Extent {view.ExtentWidth}, viewport {view.ViewportWidth}");
                canvas.Select(canvas.Model.Nodes[0].Id);
                Assert.True(canvas.MoveSelection(System.Windows.Input.Key.Right));
                Assert.Equal(vm.Rows[1].Index,vm.SelectedRow!.Index);
                string id=canvas.Model.Nodes[1].Id, label=canvas.Model.Nodes[1].Label;
                var card=canvas.Children.OfType<Border>().Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)=="node:"+id);
                Assert.Contains(label,Assert.IsType<string>(card.ToolTip));
                Assert.Contains(label,System.Windows.Automation.AutomationProperties.GetName(card));
                Assert.Contains("선택",System.Windows.Automation.AutomationProperties.GetItemStatus(card));
                Assert.True(WorkflowCanvas.NodeWidth>=230);Assert.True(WorkflowCanvas.NodeHeight>=106);
                canvas.SetNodeState(id,NodeVisualState.Failed);
                var failed=canvas.Children.OfType<Border>().Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)=="node:"+id);
                Assert.Contains("실패",System.Windows.Automation.AutomationProperties.GetItemStatus(failed));
                Assert.Contains("선택",System.Windows.Automation.AutomationProperties.GetItemStatus(failed));
                Assert.Equal(((SolidColorBrush)window.FindResource("Nx.Danger")).Color,((SolidColorBrush)failed.BorderBrush).Color);
                Assert.Equal(vm.PositionText,Assert.IsType<TextBlock>(window.FindName("WorkflowPositionText")).Text);
                Arrange(root,960,620);Capture(root,"shell-minimum-fit-dark",960,620);
                Assert.Null(vm.Record);
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });
        internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach(var next in Descendants(child))yield return next;
        }
        internal static void Arrange(FrameworkElement root,int w,int h){root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();}
        private static void Capture(FrameworkElement root,string name,int w,int h)
        {
            if(Environment.GetEnvironmentVariable("NEXA_EMULATOR_SHELL_CAPTURE") is not {Length:>0} folder)return;
            Directory.CreateDirectory(folder);
            foreach(double dpi in new[]{96d,144d})
            {
                var bmp=new RenderTargetBitmap((int)(w*dpi/96),(int)(h*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
                bmp.Render(root);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var file=File.Create(Path.Combine(folder,name+"-"+dpi+"dpi.png"));encoder.Save(file);
                Assert.True(file.Length>1000);
            }
        }
    }
}
