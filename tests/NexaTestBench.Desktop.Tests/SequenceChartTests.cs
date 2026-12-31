using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>순서 차트를 내리고, 가리키고, 키로 옮길 때.</summary>
    public sealed class SequenceChartTests
    {
        private const double Header=52,RowHeight=45;

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Participants_stay_on_top_while_the_steps_scroll(bool dark)=>With(dark,(viewer,chart)=>
        {
            int[] still=Pixels(viewer,out int width);
            Assert.Equal(0,chart.HeaderTop);
            viewer.ScrollToVerticalOffset(180);viewer.UpdateLayout();
            Assert.Equal(180,chart.HeaderTop);
            int[] scrolled=Pixels(viewer,out _);
            // 맨 위 띠는 내리기 전과 같고, 그 아래는 다른 단계로 바뀐다.
            int band=width*((int)Header-1);
            Assert.Equal(still.Take(band),scrolled.Take(band));
            Assert.NotEqual(still.Skip(band),scrolled.Skip(band));
            Capture(viewer,$"sequence-scrolled-{(dark?"dark":"light")}");
        });

        [Fact]
        public void Hovering_tells_the_full_step_and_participant()=>With(false,(viewer,chart)=>
        {
            var row=chart.Rows[2];
            string text=chart.TextAt(new Point(200,Header+2*RowHeight+10))!;
            Assert.StartsWith(row.Caption,text);Assert.Contains(row.Step.Text,text);Assert.Contains(row.Direction,text);
            Assert.Contains(chart.Plan!.Participants[0].Name,chart.TextAt(new Point(75,10)));
            Assert.Null(chart.TextAt(new Point(200,Header+chart.Rows.Count*RowHeight+5)));

            // 내린 뒤에는 이름 띠에 가린 단계를 가리키지 않는다.
            viewer.ScrollToVerticalOffset(180);viewer.UpdateLayout();
            Assert.Contains(chart.Plan.Participants[0].Name,chart.TextAt(new Point(75,190)));
            Assert.StartsWith(chart.Rows[4].Caption,chart.TextAt(new Point(200,Header+4*RowHeight+10)));
        });

        [Fact]
        public void Keys_move_the_selected_step_and_stop_at_the_ends()=>With(false,(viewer,chart)=>
        {
            var rows=chart.Rows;
            Assert.Same(rows[0],chart.Next(Key.Down));
            chart.SelectedRow=rows[1];
            Assert.Same(rows[2],chart.Next(Key.Down));Assert.Same(rows[0],chart.Next(Key.Up));
            Assert.Same(rows[^1],chart.Next(Key.End));Assert.Same(rows[0],chart.Next(Key.Home));
            Assert.True(chart.Next(Key.PageDown)!.Number>rows[2].Number);
            chart.SelectedRow=rows[^1];Assert.Same(rows[^1],chart.Next(Key.Down));
            Assert.Null(chart.Next(Key.A));
            Assert.Equal(rows[^1].Caption,AutomationProperties.GetItemStatus(chart));
            // 위로 옮길 때도 이름 띠 아래에 보이도록 띠만큼 더 넣는다.
            Assert.Equal(new Rect(0,3*RowHeight,chart.ActualWidth,Header+RowHeight),chart.PlaceOf(rows[3]));
        });

        private static void With(bool dark,Action<ScrollViewer,SequenceChart> test)=>PreviewTests.OnSta(()=>
        {
            var demo=ProfileFile.Open(Path.Combine(AppContext.BaseDirectory,"profiles","client-plc-tc-demo.json")).Profile!;
            var plan=new ScenarioPlan(demo,demo.Modes[0],demo.Scenarios[0]);
            var chart=new SequenceChart{Plan=plan,Rows=BenchViewModel.BuildRows(plan,null)};
            var viewer=new ScrollViewer{Content=chart,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            var window=new Window{Content=viewer};BenchTheme.Apply(window,dark);
            viewer.Measure(new Size(640,300));viewer.Arrange(new Rect(0,0,640,300));viewer.UpdateLayout();
            test(viewer,chart);window.Close();
        });

        private static RenderTargetBitmap Draw(FrameworkElement view)
        {
            var bitmap=new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(view);return bitmap;
        }

        /// <summary>스크롤 막대를 뺀 그림.</summary>
        private static int[] Pixels(FrameworkElement view,out int width)
        {
            var bitmap=Draw(view);width=bitmap.PixelWidth-30;
            var pixels=new int[width*bitmap.PixelHeight];bitmap.CopyPixels(new Int32Rect(0,0,width,bitmap.PixelHeight),pixels,width*4,0);return pixels;
        }

        private static void Capture(FrameworkElement view,string name)
        {
            if(Environment.GetEnvironmentVariable("NEXA_EMULATOR_SHELL_CAPTURE") is not { Length:>0 } folder)return;
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(Draw(view)));
            using var file=File.Create(Path.Combine(folder,name+".png"));encoder.Save(file);
        }
    }
}
