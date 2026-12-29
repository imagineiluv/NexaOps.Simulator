using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using NexaOps.Common.Wpf;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>둥근 틀 안의 표가 틀의 모서리 선을 덮지 않는지.</summary>
    [Collection(WpfCollection.Name)]
    public class RoundedClipTests
    {
        private const int Size = 40;
        private readonly WpfThread _wpf;

        public RoundedClipTests(WpfThread wpf) => _wpf = wpf;

        private static Border Frame(bool clip, Thickness padding = default)
        {
            var frame = new Border
            {
                Width = Size, Height = Size, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = padding,
                BorderBrush = Brushes.Lime, Background = Brushes.White, SnapsToDevicePixels = true, Child = new Border { Background = Brushes.Red },
            };
            RoundedClip.SetIsEnabled(frame, clip);
            Arrange(frame, Size);
            return frame;
        }

        private static void Arrange(FrameworkElement element, double size)
        {
            element.Measure(new Size(size, size));
            element.Arrange(new Rect(0, 0, size, size));
            element.UpdateLayout();
        }

        /// <summary>그 자리에 그려진 색. 모서리의 곡선 바깥인 (1, 1)은 비어 있어야 한다.</summary>
        private static (byte Red, byte Green, byte Alpha) Pixel(Visual visual, int x, int y)
        {
            var bitmap = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            return (pixel[2], pixel[1], pixel[3]);
        }

        [Fact]
        public void 네_모서리의_선을_내용이_덮지_않는다() => _wpf.Run(() =>
        {
            var plain = Frame(false);
            var clipped = Frame(true);
            foreach (var (x, y) in new[] { (1, 1), (Size - 2, 1), (1, Size - 2), (Size - 2, Size - 2) })
            {
                Assert.True(Pixel(plain, x, y).Red > 200, "자르지 않으면 덮여야 이 시험이 뜻이 있다.");
                Assert.Equal(0, Pixel(clipped, x, y).Alpha);
            }

            Assert.True(Pixel(clipped, Size / 2, Size / 2).Red > 200);
            Assert.True(Pixel(clipped, 1, Size / 2).Red > 200, "곧은 변에서는 선 바로 옆까지 내용이 보인다.");
        });

        [Fact]
        public void 크기가_바뀌면_다시_자른다() => _wpf.Run(() =>
        {
            var frame = Frame(true);
            frame.Width = frame.Height = 80;
            Arrange(frame, 80);
            Assert.Equal(new Rect(0, 0, 78, 78), frame.Child.Clip.Bounds);
        });

        [Fact]
        public void 안쪽_여백이_있어도_틀의_모서리에_맞춘다() => _wpf.Run(() =>
        {
            var frame = Frame(true, new Thickness(5, 3, 5, 3));
            Assert.Equal(new Rect(-5, -3, Size - 2, Size - 2), frame.Child.Clip.Bounds);
        });

        [Fact]
        public void 끄면_자르지_않는다() => _wpf.Run(() =>
        {
            var frame = Frame(true);
            RoundedClip.SetIsEnabled(frame, false);
            Assert.Null(frame.Child.Clip);
        });

        /// <summary>ClipToBounds는 네모로 자르므로, 둥근 틀에 쓰면 모서리 선이 끊긴다.</summary>
        [Fact]
        public void 둥근_틀은_네모로_자르지_않는다()
        {
            var bad = Directory.GetFiles(Path.Combine(TestSupport.RepoRoot(), "src", "NexaEmulator.Desktop"), "*.xaml", SearchOption.AllDirectories)
                .SelectMany(file => XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "Border" && (string?)e.Attribute("ClipToBounds") == "True" &&
                                                                                 (e.Attribute("CornerRadius") != null || ((string?)e.Attribute("Style") ?? string.Empty).Contains("Nx.Card")))
                    .Select(e => Path.GetFileName(file) + ": " + e.ToString().Split('\n')[0])).ToList();
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        }
    }
}
