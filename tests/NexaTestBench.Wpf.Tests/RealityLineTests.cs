using System.IO;
using System.Windows;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Wpf.Tests;

public class RealityLineTests
{
    [Theory]
    [InlineData(LabelTemplate.Combined, true)]
    [InlineData(LabelTemplate.Printer, false)]
    [InlineData(LabelTemplate.Cognex, false)]
    public void Reality_entry_is_available_only_for_combined_profile(LabelTemplate template, bool expected) =>
        PreviewTests.OnSta(() =>
        {
            var tmp = Directory.CreateTempSubdirectory();
            try
            {
                var project = BenchProject.Create(tmp.FullName, "reality", [], template: template);
                var vm = new BenchViewModel(project.Profiles, project.Data, _ => throw new Exception("Opening a monitor must not connect"), a => a());
                var window = new MainWindow(vm);
                try
                {
                    var entry = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("RealityLineStart"));
                    Assert.Equal(expected ? Visibility.Visible : Visibility.Collapsed, entry.Visibility);
                    if (expected) Assert.True(entry.IsEnabled);
                }
                finally
                {
                    vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    window.Close();
                }
            }
            finally { tmp.Delete(true); }
        });

    [Fact]
    public void Monitor_counts_only_identity_matched_plc_receipts_and_rejects_duplicate_events()
    {
        var type = typeof(MainWindow).Assembly.GetType("NexaTestBench.Wpf.RealityLineState");
        Assert.NotNull(type);
        var state = Activator.CreateInstance(type!, true)!;
        var observe = type!.GetMethod("Observe")!;
        int Count(string name) => (int)type.GetProperty(name)!.GetValue(state)!;
        var time = DateTimeOffset.UtcNow;
        bool Event(int seq, string device, string action, string? value) =>
            (bool)observe.Invoke(state, new object[]{new NexaTestBench.Links.LabelSuite.LineEvent(seq,time,"job-1","LOT-204",device,action,1,value,null)})!;
        Assert.True(Event(1,"pc-mock","dispatch","LOT-204"));
        Assert.True(Event(2,"printer","판독 대기","LOT-204"));
        Assert.True(Event(3,"reader","불일치","ABC123"));
        Assert.Equal(0,Count("Good"));
        Assert.Equal(0,Count("Rejected"));
        Assert.Equal(1,Count("Pending"));
        Assert.True(Event(4,"plc-mock","NG","ABC123"));
        Assert.Equal(1,Count("Rejected"));
        Assert.Equal(0,Count("Pending"));
        Assert.False(Event(4,"plc-mock","NG","ABC123"));
        Assert.False(Event(5,"plc-mock","NG","ABC123"));
        Assert.Equal(1,Count("Rejected"));
        type.GetMethod("Reset")!.Invoke(state,null);
        Assert.Equal(0,Count("Rejected"));
        Assert.Equal(0,Count("Pending"));
    }

    [Theory]
    [InlineData("line-misread", "sensor-retry", 1, 1)]
    [InlineData("line-reconnect", "normal", 2, 0)]
    public async Task Monitor_replays_actual_two_job_loopback_receipts(string id, string feed, int good, int rejected)
    {
        var tmp=Directory.CreateTempSubdirectory();
        try
        {
            var project=BenchProject.Create(tmp.FullName,"reality",[],template:LabelTemplate.Combined);
            var profile=ProfileFile.Open(ProfileFile.BundledPaths(project.Profiles).Single()).Profile!;
            var suite=new NexaTestBench.Links.LabelSuite(profile);
            var events=new System.Collections.Concurrent.ConcurrentQueue<NexaTestBench.Links.LabelSuite.LineEvent>();
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await suite.RunLineAsync(id,limit.Token,events.Enqueue,"LOT-204","||>SCAN",feed);
            Assert.Contains(events,e=>e.Device=="printer" && e.Code128!=null);
            Assert.Contains(events,e=>e.Device=="reader" && e.Value!=null);
            Assert.Equal(2,events.Where(e=>e.Device=="plc-mock" && e.State is "OK" or "NG").Count());
            Assert.Equal(2,events.Select(e=>e.Job).Distinct().Count());
            PreviewTests.OnSta(()=>
            {
                var window=new RealityLineWindow(profile,true);
                try
                {
                    foreach(var item in events)window.ApplyEvent(item);
                    Assert.Equal(good,window.Good);
                    Assert.Equal(rejected,window.Rejected);
                    Assert.Equal(0,window.Pending);
                    Assert.Equal(events.Count,window.Observed.Count);
                    // Render the actual native content without showing a foreground window.
                    var content=(FrameworkElement)window.Content;
                    content.Measure(new Size(1280,780));
                    content.Arrange(new Rect(0,0,1280,780));
                    content.UpdateLayout();
                    var grid=Assert.IsType<System.Windows.Controls.Grid>(content);
                    Assert.Single(grid.Children.OfType<System.Windows.Controls.Border>(),
                        b=>System.Windows.Controls.Grid.GetRow(b)==4);
                    var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(1280,780,96,96,System.Windows.Media.PixelFormats.Pbgra32);
                    bitmap.Render(content);
                    var bytes=new byte[1280*780*4];bitmap.CopyPixels(bytes,1280*4,0);
                    Assert.Contains(bytes.Where((_,i)=>i%4==3),alpha=>alpha!=0);
                    var path=Environment.GetEnvironmentVariable("NEXA_REALITY_SCREENSHOTS");
                    if(!String.IsNullOrWhiteSpace(path))
                    {
                        Directory.CreateDirectory(path);
                        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                        using var file=File.Create(Path.Combine(path,id+".png"));encoder.Save(file);
                    }
                }
                finally{window.Close();}
            });
        }
        finally{tmp.Delete(true);}
    }

    [Fact]
    public void Operator_window_runs_actual_line_and_reports_completed_after_dispatcher_receipts() =>
        PreviewTests.OnSta(() =>
        {
            var tmp=Directory.CreateTempSubdirectory();
            try
            {
                var project=BenchProject.Create(tmp.FullName,"reality",[],template:LabelTemplate.Combined);
                var profile=ProfileFile.Open(ProfileFile.BundledPaths(project.Profiles).Single()).Profile!;
                var w=new RealityLineWindow(profile,true);
                try
                {
                    var type=w.GetType();
                    var execute=type.GetMethod("ExecuteAsync",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                    var task=(Task)execute.Invoke(w,null)!;
                    var frame=new System.Windows.Threading.DispatcherFrame();
                    var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    _=task.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)));
                    var timer=new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromSeconds(20) };
                    timer.Tick+=(_,_)=>frame.Continue=false;
                    timer.Start();
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    timer.Stop();
                    Assert.True(task.IsCompletedSuccessfully,task.Exception?.ToString()??task.Status.ToString());
                    Assert.Equal(1,w.Good);Assert.Equal(1,w.Rejected);Assert.Equal(0,w.Pending);
                    var field=type.GetField("status",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                    Assert.Equal("검증 완료",((System.Windows.Controls.TextBlock)field.GetValue(w)!).Text);
                    var content=(FrameworkElement)w.Content;
                    content.Measure(new Size(1280,780));content.Arrange(new Rect(0,0,1280,780));content.UpdateLayout();
                    var scene=FindScene(content);
                    Assert.NotNull(scene);
                    Assert.True(scene!.ActualHeight>=180);
                    var path=Environment.GetEnvironmentVariable("NEXA_REALITY_SCREENSHOTS");
                    if(!String.IsNullOrWhiteSpace(path))
                    {
                        Directory.CreateDirectory(path);
                        var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(1280,780,96,96,System.Windows.Media.PixelFormats.Pbgra32);
                        bmp.Render(content);
                        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                        using var file=File.Create(Path.Combine(path,"actual-operator.png"));encoder.Save(file);
                    }
                }
                finally {w.Close();}
            }
            finally{tmp.Delete(true);}
        });

    private static RealityLineScene? FindScene(DependencyObject node)
    {
        if(node is RealityLineScene result)return result;
        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var match=FindScene(System.Windows.Media.VisualTreeHelper.GetChild(node,i));
            if(match!=null)return match;
        }
        return null;
    }

    [Fact]
    public void Producer_does_not_wait_for_dispatcher_and_burst_keeps_all_evidence() => PreviewTests.OnSta(()=>
    {
        var tmp=Directory.CreateTempSubdirectory();
        try
        {
            var project=BenchProject.Create(tmp.FullName,"reality",[],template:LabelTemplate.Combined);
            var profile=ProfileFile.Open(ProfileFile.BundledPaths(project.Profiles).Single()).Profile!;
            var w=new RealityLineWindow(profile,true);
            try
            {
                var type=w.GetType();
                var queue=type.GetMethod("QueueEvent",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
                var flush=type.GetMethod("FlushPending",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
                Assert.NotNull(queue);Assert.NotNull(flush);
                var time=DateTimeOffset.UtcNow;
                var engine=Task.Run(()=>
                {
                    int n=0;
                    for(int i=1;i<=100;i++)
                    {
                        var job="job-"+i;var code="LOT-"+i;
                        foreach(var e in new[]{
                            new NexaTestBench.Links.LabelSuite.LineEvent(++n,time,job,code,"pc-mock","dispatch",null,code,null),
                            new NexaTestBench.Links.LabelSuite.LineEvent(++n,time,job,code,"printer","판독 대기",i,code,"0001010100101000"),
                            new NexaTestBench.Links.LabelSuite.LineEvent(++n,time,job,code,"reader","일치",i,code,null),
                            new NexaTestBench.Links.LabelSuite.LineEvent(++n,time,job,code,"plc-mock","OK",i,code,null)})
                            queue!.Invoke(w,new object[]{e});
                    }
                });
                var sw=System.Diagnostics.Stopwatch.StartNew();
                Assert.True(engine.Wait(TimeSpan.FromSeconds(2)),"Producer blocked waiting for the UI thread");
                var queuedMs=sw.Elapsed.TotalMilliseconds;
                Assert.Empty(w.Observed);
                sw.Restart();
                flush!.Invoke(w,null);
                var drainMs=sw.Elapsed.TotalMilliseconds;
                Assert.Equal(400,w.Observed.Count);Assert.Equal(100,w.Good);
                Assert.Equal(0,w.Rejected);Assert.Equal(0,w.Pending);
                Assert.True(drainMs<3000,$"400-event UI drain took {drainMs:F0} ms");

                    var content=(FrameworkElement)w.Content;
                    content.Measure(new Size(1280,780));content.Arrange(new Rect(0,0,1280,780));content.UpdateLayout();
                    var scene=FindScene(content)!;
                    Assert.NotNull(scene);
                    Assert.True(scene.StaticMeshBatchCount<=60);
                    Assert.True(scene.StaticTriangleCount<=15000);
                    var renderMs=new List<double>();
                    for(int frame=0;frame<10;frame++)
                    {
                        var watch=System.Diagnostics.Stopwatch.StartNew();
                        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(1280,780,96,96,System.Windows.Media.PixelFormats.Pbgra32);
                        bitmap.Render(content);
                        renderMs.Add(watch.Elapsed.TotalMilliseconds);
                    }
                    renderMs.Sort();
                    var p50=renderMs[4];var p95=renderMs[9];
                    Assert.True(p95<2000,$"Offscreen render p95: {p95:F0} ms");
                    content.Measure(new Size(960,540));content.Arrange(new Rect(0,0,960,540));content.UpdateLayout();
                    Assert.True(scene.ActualHeight>=130,"3D viewport collapsed at 960 x 540 logical");
                    var path=Environment.GetEnvironmentVariable("NEXA_REALITY_SCREENSHOTS");
                    if(!String.IsNullOrWhiteSpace(path))
                    {
                        Directory.CreateDirectory(path);
                        File.WriteAllText(Path.Combine(path,"performance.json"),System.Text.Json.JsonSerializer.Serialize(new{
                            events=400,queuedMs,drainMs,staticMeshBatches=scene.StaticMeshBatchCount,staticTriangles=scene.StaticTriangleCount,
                            offscreenFrames=renderMs.Count,p50,p95,renderTier=System.Windows.Media.RenderCapability.Tier>>16,
                            smallViewportHeight=scene.ActualHeight}));
                    }

            }
            finally{w.Close();}
        }
        finally{tmp.Delete(true);}
    });
}
