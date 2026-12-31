using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>따로 뜨는 창의 자리. 창은 화면에 띄우지 않고 손잡이만 만든다.</summary>
    public sealed class WindowPlacesTests
    {
        [Fact]
        public void A_window_comes_back_with_its_size_and_place()=>With((folder,places)=>
        {
            var work=SystemParameters.WorkArea;
            var window=Hidden(500,400);window.Left=work.Left+40;window.Top=work.Top+50;window.Width=640;window.Height=420;
            places.Keep(window);Assert.Null(places.Problem);window.Close();

            var next=Hidden(500,400);new WindowPlaces(folder).Restore(next);
            Assert.Equal((work.Left+40,work.Top+50,640d,420d),(next.Left,next.Top,next.Width,next.Height));
            next.Close();
        });

        [Fact]
        public void Each_kind_of_window_has_its_own_place()=>With((folder,places)=>
        {
            var one=Hidden(500,400);one.Width=600;places.Keep(one);one.Close();
            var other=new Other{Width=300,Height=200};new WindowInteropHelper(other).EnsureHandle();
            places.Restore(other);Assert.Equal(300,other.Width);
            other.Width=333;places.Keep(other);other.Close();
            var next=Hidden(500,400);places.Restore(next);Assert.Equal(600,next.Width);next.Close();
        });

        [Theory]
        [InlineData("깨진 파일")]
        [InlineData("null")]
        [InlineData("{\"Plain\":null}")]
        [InlineData("{\"Plain\":{\"X\":0,\"Y\":0,\"Width\":-5,\"Height\":100,\"Maximized\":false}}")]
        public void A_broken_file_leaves_the_window_as_it_is(string text)=>With((folder,places)=>
        {
            File.WriteAllText(Path.Combine(folder,WindowPlaces.FileName),text);
            var window=Hidden(500,400);places.Restore(window);
            Assert.Equal((500d,400d),(window.Width,window.Height));
            places.Keep(window);Assert.Null(places.Problem);window.Close();
        });

        [Fact]
        public void A_place_that_cannot_be_written_is_told()=>With((folder,_)=>
        {
            string file=Path.Combine(folder,"file");File.WriteAllText(file,"");
            var places=new WindowPlaces(Path.Combine(file,"below"));var window=Hidden(500,400);
            places.Keep(window);Assert.False(string.IsNullOrEmpty(places.Problem));window.Close();
        });

        [Fact]
        public void A_place_outside_the_screens_is_not_used()
        {
            var screens=new Rect(0,0,1920,1080);
            Assert.True(WindowPlaces.Reachable(new(100,100,800,600,false),screens));
            Assert.True(WindowPlaces.Reachable(new(-600,100,800,600,false),screens));
            Assert.False(WindowPlaces.Reachable(new(-750,100,800,600,false),screens));
            Assert.False(WindowPlaces.Reachable(new(2400,100,800,600,false),screens));
            // 제목 줄이 위로 넘어가면 창을 끌어 내릴 수 없다.
            Assert.False(WindowPlaces.Reachable(new(100,-200,800,600,false),screens));

            Assert.Equal(new Size(1000,700),WindowPlaces.Fit(new Size(4000,300),new Size(700,700),new Size(1000,900)));
        }

        [Fact]
        public void Dialogs_that_follow_their_text_are_left_out()=>PreviewTests.OnSta(()=>
        {
            Assert.False(WindowPlaces.CanResize(new Window{SizeToContent=SizeToContent.Height}));
            Assert.False(WindowPlaces.CanResize(new Window{ResizeMode=ResizeMode.NoResize}));
            Assert.True(WindowPlaces.CanResize(new Window()));
        });

        [Fact]
        public void Windows_opened_from_the_main_window_are_followed()=>With((folder,places)=>
        {
            var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>throw new Exception("No link"),run=>run());
            var main=new MainWindow(model);new WindowInteropHelper(main).EnsureHandle();
            Window Open()
            {
                var window=new Plain{Owner=main,Width=500,Height=400};BenchDialogs.Dress(window);
                new WindowInteropHelper(window).EnsureHandle();return window;
            }
            var first=Open();first.Width=655;first.Close();
            Assert.True(File.Exists(Path.Combine(folder,WindowPlaces.FileName)));
            var second=Open();Assert.Equal(655,second.Width);second.Close();

            // 주 창에서 열리지 않은 창은 기억하지도 바꾸지도 않는다.
            var alone=new Plain{Width=500,Height=400};BenchDialogs.Dress(alone);new WindowInteropHelper(alone).EnsureHandle();
            Assert.Equal(500,alone.Width);alone.Width=700;alone.Close();
            var third=Open();Assert.Equal(655,third.Width);third.Close();
            Assert.False(main.IsVisible);
        });

        private sealed class Plain:Window {}
        private sealed class Other:Window {}

        private static Window Hidden(double width,double height)
        {
            var window=new Plain{Width=width,Height=height,ShowInTaskbar=false};new WindowInteropHelper(window).EnsureHandle();
            Assert.False(window.IsVisible);return window;
        }

        private static void With(Action<string,WindowPlaces> test)=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),"wpf-places-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try{test(folder,new WindowPlaces(folder));}
            finally{Directory.Delete(folder,true);}
        });
    }
}
