using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class SharedCanvasTests
    {
        private readonly Xunit.Abstractions.ITestOutputHelper _output;
        public SharedCanvasTests(Xunit.Abstractions.ITestOutputHelper output)=>_output=output;
        [Fact]
        public void Main_uses_shared_theme_and_canvas_of_visible_original_steps()=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No external connection"),a=>a());
                var main=new MainWindow(vm);
                var canvas=Assert.IsAssignableFrom<Canvas>(main.FindName("ScenarioCanvas"));
                Assert.Equal(Color.FromRgb(243,245,249),((SolidColorBrush)main.FindResource("Nx.Window")).Color);
                main.SetDark(true);
                Assert.NotEqual(Color.FromRgb(243,245,249),((SolidColorBrush)main.FindResource("Nx.Window")).Color);
                var graph=canvas.GetType().GetProperty("Model")!.GetValue(canvas)!;
                var ids=((System.Collections.IEnumerable)graph.GetType().GetProperty("Nodes")!.GetValue(graph)!).Cast<object>().Select(x=>(string)x.GetType().GetProperty("Id")!.GetValue(x)!).ToArray();
                Assert.Equal(vm.Rows.Select(row=>"step:"+row.Index),ids);
                if(ids.Length>1)
                {
                    canvas.GetType().GetMethod("Select")!.Invoke(canvas,new object[]{ids[1]});
                    Assert.Equal(vm.Rows[1].Index,vm.SelectedRow!.Index);
                }
                Assert.Null(vm.Record);
                Capture((FrameworkElement)main.Content,"main-dark",1440,900);
                main.SetDark(false);Capture((FrameworkElement)main.Content,"main-light",1440,900);
                main.Close();
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally{Directory.Delete(folder,true);}
        });
        [Fact]
        public void Editor_canvas_selects_authoritative_draft_and_add_undo_rebuilds_graph()=>PreviewTests.OnSta(()=>
        {
            var sample=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
            var workspace=new WorkflowDraftWorkspace(null,sample,Path.Combine(Path.GetTempPath(),"never-bundled"));
            var editor=new WorkflowEditorWindow(workspace,"T2","vendor");
            var canvas=Assert.Single(Descendants((DependencyObject)editor.Content).OfType<WorkflowCanvas>());
            Assert.Equal(4,canvas.Model!.Nodes.Count);
            canvas.Select("step:2");
            var inspector=Descendants((DependencyObject)editor.Content).OfType<TextBox>().Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)=="표시명");
            inspector.Text="Canvas authoritative edit";
            var buttons=Descendants((DependencyObject)editor.Content).OfType<Button>().ToArray();
            buttons.Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="편집 내용 적용").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Canvas authoritative edit",(string?)workspace.Draft.StepsOf(1)[2]["label"]);
            Assert.Contains("Canvas authoritative edit",canvas.Model.Nodes[2].Label);
            buttons.Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="실행 취소").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(workspace.Draft.IsChanged);
            Assert.DoesNotContain("Canvas authoritative edit",canvas.Model.Nodes[2].Label);
            buttons.Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="다시 실행").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Contains("Canvas authoritative edit",canvas.Model.Nodes[2].Label);
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try{string path=Path.Combine(folder,"copy.json");Assert.Null(workspace.Save(path));Assert.Equal("Canvas authoritative edit",ProfileFile.Open(path).Profile!.Scenarios[1].Steps[2].Label);Capture((FrameworkElement)editor.Content,"editor-light",1180,800);var owner=new Window();BenchTheme.Apply(owner,true);editor.MatchTheme(owner);Capture((FrameworkElement)editor.Content,"editor-dark",1180,800);owner.Close();editor.Close();}finally{Directory.Delete(folder,true);}
        });
        [Fact]
        public void Observed_state_never_marks_unchecked_or_unrecorded_as_pass()=>PreviewTests.OnSta(()=>
        {
            var profile=ProfileFile.Open(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json")).Profile!;
            var plan=new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios[1]);
            var rows=BenchViewModel.BuildRows(plan);
            var canvas=new WorkflowCanvas{Model=CanvasGraph.ForRows(rows,plan)};
            canvas.ApplyObservedRows(rows,null);
            Assert.All(canvas.Model.Nodes,n=>Assert.Equal(NodeVisualState.None,canvas.ObservedState(n.Id)));
            var record=new RunRecord(plan,DateTimeOffset.Now,Array.Empty<string>());
            record.Add(new(0,StepResult.Unchecked,0){Mark="SKIP"});
            record.Add(new(1,StepResult.Fail,1));
            rows=BenchViewModel.BuildRows(plan,record);
            canvas.ApplyObservedRows(rows,null);
            Assert.Equal(NodeVisualState.Warning,canvas.ObservedState("step:0"));
            Assert.Contains("SKIP",canvas.Model.FindNode("step:0")!.Summary());
            Assert.Equal(NodeVisualState.Failed,canvas.ObservedState("step:1"));
            Assert.Equal(NodeVisualState.None,canvas.ObservedState("step:2"));
        });
        [Fact]
        public void Cards_name_their_type_in_korean_with_an_icon_of_its_own()=>PreviewTests.OnSta(()=>
        {
            var types=new HashSet<string>();
            foreach(string path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory,"profiles"),"*.json"))
            {
                if(ProfileFile.Open(path).Profile is not { } profile)continue;
                foreach(var mode in profile.Modes)foreach(var scenario in profile.ScenariosOf(mode))
                {
                    var plan=new ScenarioPlan(profile,mode,scenario);
                    foreach(var node in CanvasGraph.ForRows(BenchViewModel.BuildRows(plan),plan).Nodes)
                    {
                        types.Add(node.TypeId);
                        Assert.DoesNotContain(".",node.DisplayName);Assert.Contains(node.DisplayName,letter=>letter is >='가' and <='힣');
                    }
                }
            }
            Assert.Contains("local.confirm",types);Assert.Contains("secs.send",types);Assert.Contains("plc.check",types);
            var icons=new[]{"plc.write","plc.check","secs.send","secs.receive","delay","local.confirm","local.work","local.note","message"}.Select(CanvasIcons.OfType).ToArray();
            Assert.Equal(icons.Length,icons.Distinct().Count());
            // 합격과 실패 그림은 결과가 난 카드에만 쓴다.
            Assert.DoesNotContain(CanvasIcons.Success,types.Select(CanvasIcons.OfType));Assert.DoesNotContain(CanvasIcons.Danger,types.Select(CanvasIcons.OfType));
        });
        [Fact]
        public void Draft_cards_say_how_a_step_is_judged_in_korean()
        {
            var nodes=CanvasGraph.ForDraft(new[] {
                new WorkflowCard(0,"A","LOCAL","equipment","0.5","Manual · SKIP 요청 (미확인)","",true,false),
                new WorkflowCard(1,"B","PLC","equipment","1","Send","",true,false),
                new WorkflowCard(2,"C","SECS","equipment","2","Hidden","",false,false),
                new WorkflowCard(3,"D","LOCAL","equipment","3","Draft","",null,false)}).Nodes;
            Assert.Equal(new[] { "사람 확인","PLC 쓰기","SECS 수신","표시" },nodes.Select(node=>node.DisplayName));
            Assert.Equal(new[] { "equipment | 사람 판정 · SKIP 요청 (미확인) | 0.5초","equipment | 송신 | 1초","equipment | 이 방식에서 제외 | 2초","equipment | 초안 | 3초" },nodes.Select(node=>node.Summary()));
        }
        [Fact]
        public void Draft_canvas_retains_hidden_steps_but_edges_follow_only_mode_visible_order()=>PreviewTests.OnSta(()=>
        {
            var cards=new[]{
                new WorkflowCard(0,"A","LOCAL","equipment","0","None","",true,false),
                new WorkflowCard(1,"Excluded","LOCAL","equipment","1","Hidden","",false,false),
                new WorkflowCard(2,"B","LOCAL","equipment","2","Manual","",true,false)
            };
            var graph=CanvasGraph.ForDraft(cards);
            Assert.Equal(new[]{"step:0","step:1","step:2"},graph.Nodes.Select(n=>n.Id));
            var edge=Assert.Single(graph.Edges);
            Assert.Equal("step:0",edge.FromNode);Assert.Equal("step:2",edge.ToNode);
        });
        [Fact]
        public void Layout_preferences_restore_canvas_zoom_panel_widths_and_tabs_without_connecting()=>PreviewTests.OnSta(()=>
        {
            var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var prefs=new WindowPrefs{LeftPane=250,RightPane=330,CanvasZoom=.7,Presentation=1,LowerTab=2,LowerRatio=.4,EvidenceExpanded=true};
                Assert.Null(prefs.Save(Path.Combine(folder,"window-wpf.json")));
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No link"),a=>a());
                var main=new MainWindow(vm);
                Assert.Equal(.7,Assert.IsType<WorkflowCanvas>(main.FindName("ScenarioCanvas")).Zoom);
                Assert.Equal(250,Assert.IsType<ColumnDefinition>(main.FindName("ScenarioLeftColumn")).Width.Value);
                Assert.Equal(330,Assert.IsType<ColumnDefinition>(main.FindName("ScenarioRightColumn")).Width.Value);
                Assert.Equal(1,Assert.IsType<TabControl>(main.FindName("ScenarioPresentation")).SelectedIndex);
                Assert.Equal(2,Assert.IsType<TabControl>(main.FindName("LowerPresentation")).SelectedIndex);
                Assert.Equal(.4,Assert.IsType<RowDefinition>(main.FindName("WaveRow")).Height.Value);
                main.Close();vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally{Directory.Delete(folder,true);}
        });
        [Fact]
        public void Large_viewport_realizes_bounded_children_and_scrolls_to_last_node()=>PreviewTests.OnSta(()=>
        {
            // Guard the RED test from constructing the former unbounded all-node Dijkstra renderer.
            Assert.NotNull(typeof(WorkflowCanvas).GetProperty("UsesViewportVirtualization"));
            var graph=CanvasGraph.ForDraft(Enumerable.Range(0,10000).Select(i=>new WorkflowCard(i,"Node "+i,"LOCAL","equipment","0","None","",true,false)));
            var canvas=new WorkflowCanvas{Viewport=new Size(670,440),Model=graph};
            bool Has(int index)=>canvas.Children.OfType<FrameworkElement>().Any(child=>System.Windows.Automation.AutomationProperties.GetAutomationId(child)=="node:step:"+index);
            Assert.Equal(10000,canvas.Model!.Nodes.Count);Assert.Equal(9999,canvas.Model.Edges.Count);
            Assert.True(canvas.Height>700000);Assert.True(Has(0));Assert.False(Has(9999));Assert.InRange(canvas.Children.Count,1,150);_output.WriteLine("Realized visual children: "+canvas.Children.Count);
            var scroll=new ScrollViewer{Content=canvas,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            EmulatorShellTests.Arrange(scroll,670,440);canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            canvas.Select("step:9999");canvas.SetNodeState("step:9999",NodeVisualState.Running);
            canvas.ScrollToNode("step:9999");
            RunTests.Wait(()=>{scroll.UpdateLayout();return Has(9999);});
            Assert.True(scroll.VerticalOffset>100000);Assert.False(Has(0));Assert.InRange(canvas.Children.Count,1,150);_output.WriteLine("Realized visual children: "+canvas.Children.Count);
            Assert.Equal("step:9999",canvas.SelectedNodeId);Assert.Equal(NodeVisualState.Running,canvas.ObservedState("step:9999"));
            canvas.ZoomAround(.4);scroll.UpdateLayout();
            RunTests.Wait(()=>{scroll.UpdateLayout();return canvas.Children.Count>0&&scroll.VerticalOffset<canvas.Height*canvas.Zoom;});
            Assert.InRange(canvas.Children.Count,1,300);_output.WriteLine("Zoomed visual children: "+canvas.Children.Count);
            // An edge crossing the viewport must be rendered even if both endpoint cards are offscreen.
            canvas.Zoom=1;graph.Nodes[0].X=30;graph.Nodes[0].Y=35;
            graph.Nodes[1].X=300;graph.Nodes[1].Y=30000;
            canvas.Redraw();scroll.ScrollToVerticalOffset(15000);scroll.UpdateLayout();
            RunTests.Wait(()=>{scroll.UpdateLayout();return Math.Abs(scroll.VerticalOffset-15000)<2&&canvas.Children.OfType<System.Windows.Shapes.Path>().Any(path=>path.Tag as string=="edge:step:0:step:1");});
            Assert.False(Has(0));Assert.False(Has(1));
            Assert.Contains(canvas.Children.OfType<System.Windows.Shapes.Path>(),path=>path.Tag as string=="edge:step:0:step:1");
            Assert.InRange(canvas.Children.Count,1,150);_output.WriteLine("Realized visual children: "+canvas.Children.Count);
            canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        });
        private static void Capture(FrameworkElement panel,string name,int width,int height)
        {
            string? folder=Environment.GetEnvironmentVariable("NEXA_SHARED_CANVAS_CAPTURE");
            if(string.IsNullOrWhiteSpace(folder))return;
            Directory.CreateDirectory(folder);
            panel.Measure(new Size(width,height));panel.Arrange(new Rect(0,0,width,height));panel.UpdateLayout();
            foreach(double dpi in new[]{96d,144d})
            {
                var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap((int)(width*dpi/96),(int)(height*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
                bmp.Render(panel);
                var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var stream=File.Create(Path.Combine(folder,$"{name}-{dpi:0}dpi.png"));encoder.Save(stream);
                Assert.True(stream.Length>1000);
            }
        }
        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach(var nested in Descendants(child))yield return nested;
        }
    }
}
