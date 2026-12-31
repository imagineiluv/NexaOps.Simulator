using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class ChartTests
    {
        [Fact]
        public void Missing_signal_is_planned_but_never_drawn_as_observed() => PreviewTests.OnSta(() =>
        {
            var profile=ProfileFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"))).Profile!;
            var plan=new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios.First(s=>s.Id=="T2"));
            var record=new RunRecord(plan,DateTimeOffset.Now,Array.Empty<string>());
            record.Add(new(0,StepResult.Done,.2));
            record.Add(new(1,StepResult.Fail,5){Missed=true});
            record.Close(Array.Empty<string>(),new[] { "LoadRequest" });
            var rows=BenchViewModel.BuildRows(plan,record);
            var changes=SignalChart.Transitions(plan,rows);
            Assert.Contains(changes,change=>change.Signal=="LoadRequest" && change.Observed && change.Time==.2);
            Assert.Contains(changes,change=>change.Signal=="LoadReady" && !change.Observed);
            Assert.DoesNotContain(changes,change=>change.Signal=="LoadReady" && change.Observed);
            Assert.DoesNotContain(changes,change=>change.Observed && !change.On);
        });

        [Fact]
        public void Native_screen_content_renders_at_two_sizes_and_themes_without_hardware() => PreviewTests.OnSta(() =>
        {
            string temp=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
            try
            {
                var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),temp,_=>throw new InvalidOperationException("No live link"),action=>action());
                model.Profile=model.Profiles.First(p=>p.Profile.Id=="my-cim");
                model.Scenario=model.Scenarios.First(s=>s.Id=="T2");
                var window=new MainWindow(model);
                var root=(FrameworkElement)window.Content;
                foreach(var (width,height,dark) in new[]{(1280,800,false),(1920,1080,true)})
                {
                    window.SetDark(dark);
                    foreach(int tab in new[]{0,1,2,3})
                    {
                        window.SelectTab(tab);
                        root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
                        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
                        var pixels=new byte[width*height*4];bitmap.CopyPixels(pixels,width*4,0);
                        Assert.True(pixels.Any(value=>value!=0),"Blank WPF render");
                        if(Environment.GetEnvironmentVariable("NEXA_WPF_SCREENSHOTS") is {Length:>0} captures)
                        {
                            Directory.CreateDirectory(captures);
                            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using var file=File.Create(Path.Combine(captures,$"tab{tab}-{width}-{(dark?"dark":"light")}.png"));encoder.Save(file);
                        }
                    }
                }
                model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                window.Close();
            }
            finally{Directory.Delete(temp,true);}
        });
    }
}
