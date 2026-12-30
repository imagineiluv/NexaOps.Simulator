using System.Windows;
using NexaOps.Common.Wpf;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>창 크기와 최대화 기억하기.</summary>
    [Collection(WpfCollection.Name)]
    public class WindowPlaceTests
    {
        private readonly WpfThread _wpf;

        public WindowPlaceTests(WpfThread wpf) => _wpf = wpf;

        private static Window NewWindow() => new Window
        {
            Width = 900, Height = 700, MinWidth = 400, MinHeight = 300, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000,
        };

        [Fact]
        public void The_size_is_written_and_comes_back() => _wpf.Run(() =>
        {
            var store = new LayoutStore();
            var first = NewWindow();
            WindowPlace.Save(first, store, "window");
            Assert.Null(store["window"]); // 띄우지 않은 창

            first.Show();
            first.Width = 640;
            first.Height = 480;
            WpfThread.Settle();
            WindowPlace.Save(first, store, "window");
            first.Close();
            Assert.Equal("640x480", store["window"]);

            var next = NewWindow();
            WindowPlace.Restore(next, store, "window");
            Assert.Equal((640d, 480d), (next.Width, next.Height));
            Assert.Equal(WindowState.Normal, next.WindowState);
        });

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("640")]
        [InlineData("-5x480")]
        [InlineData("NaNx480")]
        [InlineData("99999x480")]
        public void What_cannot_be_read_leaves_the_first_size(string? text) => _wpf.Run(() =>
        {
            var window = NewWindow();
            WindowPlace.Restore(window, new LayoutStore { ["window"] = text }, "window");
            Assert.Equal((900d, 700d), (window.Width, window.Height));
        });

        [Fact]
        public void A_size_below_the_smallest_is_raised() => _wpf.Run(() =>
        {
            var window = NewWindow();
            WindowPlace.Restore(window, new LayoutStore { ["window"] = "10x20" }, "window");
            Assert.Equal((400d, 300d), (window.Width, window.Height));
        });
    }
}
