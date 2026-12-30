using System.Drawing.Imaging;
using Xunit;

namespace NexaTestBench.WinForms.Tests;

public class StartupImageTests
{
    [Fact]
    public void ArtworkIsOptionalAndTheWindowOwnsOnlyItsImage() => WindowTest.OnStaThread(() =>
    {
        Assert.Null(StartupImage.Open(() => throw new FileNotFoundException()));
        Assert.Null(StartupImage.Open(() => new MemoryStream([1, 2, 3])));
        using var data = new MemoryStream();
        using var image = new Bitmap(160, 90);
        image.Save(data, ImageFormat.Jpeg);
        using var splash = StartupImage.Open(() => new MemoryStream(data.ToArray()));
        Assert.NotNull(splash);
        Assert.True(splash.Visible);
        Assert.False(splash.ShowInTaskbar);
        Assert.False(splash.TopMost);
        Assert.Equal(image.Size, splash.BackgroundImage!.Size);
    });
}
