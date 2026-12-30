using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexa.Startup;
using Xunit;

namespace NexaTestBench.Wpf.Tests;

public class StartupImageTests
{
    [Fact]
    public void SplashCanCloseBeforeTheFirstWindowWithoutOwningIt() => PreviewTests.OnSta(() =>
    {
        var before = Application.Current?.MainWindow;
        using var data = new MemoryStream();
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(16, 9, 96, 96, PixelFormats.Bgr32, null, new byte[576], 64)));
        encoder.Save(data);
        var surface = Assert.IsType<HwndSource>(StartupImage.Show(() => new MemoryStream(data.ToArray())));
        try
        {
            Assert.Equal(before, Application.Current?.MainWindow);
            Assert.NotEqual(IntPtr.Zero, surface.Handle);
            Assert.IsType<DrawingVisual>(surface.RootVisual);
        }
        finally { surface.Dispose(); }
        Assert.True(surface.IsDisposed);
    });

    [Fact]
    public void MissingOrInvalidArtworkDoesNotBlockStartup() => PreviewTests.OnSta(() =>
    {
        Assert.Null(StartupImage.Show(() => throw new FileNotFoundException()));
        Assert.Null(StartupImage.Show(() => new MemoryStream([1, 2, 3])));
    });
}
