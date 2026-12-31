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
    /// <summary>차트의 글자와 선이 밝은 화면과 어두운 화면에서 모두 읽히는지 본다.</summary>
    public sealed class ChartColorTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Verdict_text_and_marker_lines_stand_out_on_plain_and_selected_rows(bool dark)=>PreviewTests.OnSta(()=>
        {
            var window=new Window();BenchTheme.Apply(window,dark);
            Color Of(string key)=>((SolidColorBrush)window.FindResource(key)).Color;
            var plain=Of("Panel");var selected=Mix(Of("Accent"),plain,SequenceChart.HighlightOpacity);
            foreach(var back in new[]{plain,selected})
            {
                foreach(string key in new[]{"Nx.Success","Nx.Danger","Nx.TextMuted","Text"})
                    Assert.True(Contrast(Of(key),back)>=4.5,$"{key} {Contrast(Of(key),back):0.00}");
                foreach(string key in new[]{"Nx.Warning","Nx.Accent","Nx.Purple"})
                    Assert.True(Contrast(Of(key),back)>=3,$"{key} {Contrast(Of(key),back):0.00}");
            }
            window.Close();
        });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Charts_paint_pass_and_fail_with_the_theme(bool dark)=>PreviewTests.OnSta(()=>
        {
            var profile=ProfileFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"))).Profile!;
            var plan=new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios.First(s=>s.Id=="T2"));
            var record=new RunRecord(plan,DateTimeOffset.FromUnixTimeSeconds(0),Array.Empty<string>());
            record.Add(new(0,StepResult.Pass,.2));record.Add(new(1,StepResult.Fail,5){Missed=true});record.Close(Array.Empty<string>(),new[] { "LoadRequest" });
            var chart=new SequenceChart{Plan=plan,Rows=BenchViewModel.BuildRows(plan,record)};
            var window=new Window{Content=chart};BenchTheme.Apply(window,dark);
            chart.Measure(new Size(600,400));chart.Arrange(new Rect(0,0,600,400));chart.UpdateLayout();
            var bitmap=new RenderTargetBitmap(600,400,96,96,PixelFormats.Pbgra32);bitmap.Render(chart);
            var pixels=new int[600*400];bitmap.CopyPixels(pixels,600*4,0);
            var painted=pixels.Select(value=>Color.FromRgb((byte)(value>>16),(byte)(value>>8),(byte)value)).ToHashSet();
            Assert.Contains(((SolidColorBrush)window.FindResource("Nx.Success")).Color,painted);
            Assert.Contains(((SolidColorBrush)window.FindResource("Nx.Danger")).Color,painted);
            Assert.DoesNotContain(Colors.SeaGreen,painted);Assert.DoesNotContain(Colors.IndianRed,painted);
            window.Close();
        });

        private static Color Mix(Color top,Color back,double opacity)
        {
            byte One(byte a,byte b)=>(byte)Math.Round(a*opacity+b*(1-opacity));
            return Color.FromRgb(One(top.R,back.R),One(top.G,back.G),One(top.B,back.B));
        }

        /// <summary>WCAG 2.1의 명암비.</summary>
        internal static double Contrast(Color one,Color other)
        {
            static double Part(byte value){double part=value/255.0;return part<=.04045?part/12.92:Math.Pow((part+.055)/1.055,2.4);}
            static double Light(Color color)=>.2126*Part(color.R)+.7152*Part(color.G)+.0722*Part(color.B);
            double a=Light(one),b=Light(other);
            return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
        }
    }
}
