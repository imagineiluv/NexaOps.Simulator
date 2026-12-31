using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class WorkspaceUxTests
    {
        [Fact]
        public void Palette_matches_tokens_prefers_exact_ids_and_checks_permission_at_invocation()
        {
            var allowed=false;var calls=0;
            var first=new PaletteEntry("S6F11","PLC / SECS","equipment event",()=>allowed,()=>calls++);
            var second=new PaletteEntry("S6F110","SECS","equipment event",()=>true,()=>calls++);
            var entries=new[]{second,first};
            Assert.Same(first,PaletteEntry.Search(entries,"S6F11")[0]);
            Assert.Single(PaletteEntry.Search(entries,"PLC event"));
            Assert.False(first.TryInvoke());Assert.Equal(0,calls);
            allowed=true;Assert.True(first.TryInvoke());Assert.Equal(1,calls);
            Assert.Equal(100,PaletteEntry.Search(Enumerable.Repeat(first,1000),"").Count);
        }

        [Fact]
        public void Presets_focus_density_and_navigation_are_nonexecuting_and_restore_panes()=>PreviewTests.OnSta(()=>
        {
            var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No live link"),a=>a());
                var window=new MainWindow(vm);
                window.ApplyWorkspace(BenchWorkspace.Communications);
                Assert.Equal(0,((TabControl)window.FindName("Tabs")).SelectedIndex);
                window.ApplyWorkspace(BenchWorkspace.Results);
                Assert.Equal(2,((TabControl)window.FindName("Tabs")).SelectedIndex);
                window.ApplyWorkspace(BenchWorkspace.Edit);
                Assert.True(window.SetFocusLayout(true));
                Assert.Equal(0,((ColumnDefinition)window.FindName("ScenarioLeftColumn")).Width.Value);
                Assert.True(window.SetFocusLayout(false));
                Assert.True(((ColumnDefinition)window.FindName("ScenarioLeftColumn")).Width.Value>=195);
                window.SetVisualDensity(BenchDensity.Comfortable);
                Assert.Equal(15d,window.FontSize);
                Assert.Equal(15d,(double)window.Resources["Bench.BodySize"]);
                window.ApplyWorkspace(BenchWorkspace.Run);
                Assert.Equal(2,((TabControl)window.FindName("LowerPresentation")).SelectedIndex);
                var target=vm.Scenarios.Last();
                Assert.True(window.BuildPaletteEntries(true).First(x=>x.Title==target.Id+" · "+target.Name).TryInvoke());
                Assert.Equal(target.Id,vm.Scenario!.Id);
                Assert.Contains(window.BuildPaletteEntries(false),entry=>entry.Title=="장시간 시험 모니터");
                Assert.True(((FrameworkElement)window.FindName("RunMonitorButton")).IsEnabled);
                Assert.Null(vm.Record);
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });

        [Fact]
        public void Workspace_strip_stays_inside_tab_header_without_reducing_canvas_or_clipping_actions()=>PreviewTests.OnSta(()=>
        {
            var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var vm=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No live link"),a=>a());
                var window=new MainWindow(vm);window.ApplyWorkspace(BenchWorkspace.Edit);
                var root=(FrameworkElement)window.Content;
                foreach(var dark in new[]{false,true})
                foreach(var density in new[]{BenchDensity.Standard,BenchDensity.Compact,BenchDensity.Comfortable})
                foreach(var size in new[]{(960,620),(1280,800)})
                {
                    window.SetDark(dark);window.SetVisualDensity(density);EmulatorShellTests.Arrange(root,size.Item1,size.Item2);
                    var strip=(FrameworkElement)window.FindName("WorkspaceStrip");var left=(FrameworkElement)window.FindName("ScenarioLeftPanel");
                    var stripPoint=strip.TranslatePoint(new Point(),root);var bodyPoint=left.TranslatePoint(new Point(),root);
                    Assert.True(stripPoint.Y+strip.ActualHeight<=bodyPoint.Y+1,$"Strip bottom {stripPoint.Y+strip.ActualHeight} exceeds tab header {bodyPoint.Y}");
                    Assert.True(stripPoint.X>=200,"Workspace controls overlap the navigation tabs.");
                    var first=(FrameworkElement)window.FindName("WorkspaceEdit");var last=(FrameworkElement)window.FindName("DensityChoice");
                    Assert.True(first.TranslatePoint(new Point(),root).X>=stripPoint.X,"Workspace button clipped.");
                    Assert.True(last.TranslatePoint(new Point(last.ActualWidth,0),root).X<=size.Item1,"Density choice clipped.");
                    var result=(FrameworkElement)window.FindName("WorkspaceResult");var command=(FrameworkElement)window.FindName("CommandPaletteButton");
                    Assert.True(result.TranslatePoint(new Point(result.ActualWidth,0),root).X<=command.TranslatePoint(new Point(),root).X+1,"Workspace actions overlap command palette.");
                    if(Environment.GetEnvironmentVariable("NEXA_UX_CAPTURE") is string target&&!string.IsNullOrWhiteSpace(target)&&density==BenchDensity.Standard)
                    {
                        Directory.CreateDirectory(target);
                        foreach(double dpi in new[]{96d,144d,192d})
                        {
                            var png=new RenderTargetBitmap((int)(size.Item1*dpi/96),(int)(size.Item2*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
                            png.Render(root);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(png));
                            using var file=File.Create(Path.Combine(target,$"workspace-{size.Item1}x{size.Item2}-{(dark?"dark":"light")}-{dpi}.png"));
                            enc.Save(file);
                        }
                    }
                }
                Assert.Contains(window.BuildPaletteEntries(false),entry=>entry.Title=="장시간 시험 모니터");
                Assert.True(((FrameworkElement)window.FindName("RunMonitorButton")).IsEnabled);
                Assert.Null(vm.Record);
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });
        [Fact]
        public void Preferences_keep_density_and_backward_compatible_defaults()
        {
            var file=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");
            try
            {
                Assert.Equal(BenchDensity.Standard,WindowPrefs.Load(file).Density);
                var prefs=new WindowPrefs{Density=BenchDensity.Comfortable,WorkflowWorkspace=BenchWorkspace.Run};
                Assert.Null(prefs.Save(file));Assert.Equal(BenchDensity.Comfortable,WindowPrefs.Load(file).Density);Assert.Equal(BenchWorkspace.Run,WindowPrefs.Load(file).WorkflowWorkspace);
                File.WriteAllText(file,"{\"Density\":99}");Assert.Equal(BenchDensity.Standard,WindowPrefs.Load(file).Density);
            }
            finally{if(File.Exists(file))File.Delete(file);}
        }
    }
}