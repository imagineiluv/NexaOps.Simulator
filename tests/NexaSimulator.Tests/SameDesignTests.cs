using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>NexaEmulator와 NexaSimulator의 창이 같은 모양인지. 창을 띄우지 않고 XAML만 본다.</summary>
    public sealed class SameDesignTests
    {
        private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static readonly string[] Products = { "NexaEmulator.Desktop", "NexaSimulator.Desktop" };

        private static string Src(params string[] parts) => Path.Combine(new[] { TestSupport.RepoRoot(), "src" }.Concat(parts).ToArray());

        private static IEnumerable<(string File, XElement Element)> Elements(string product) =>
            Directory.GetFiles(Src(product), "*.xaml", SearchOption.AllDirectories)
                .Where(file => !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                .SelectMany(file => XDocument.Load(file).Descendants().Select(e => (Path.GetFileName(file), e)));

        /// <summary>같이 쓰는 모양(Shared.xaml)을 제품이 따로 다시 적으면 한쪽만 바뀐다.</summary>
        [Fact]
        public void 같이_쓰는_모양을_제품에서_다시_적지_않는다()
        {
            var shared = XDocument.Load(Src("NexaOps.Common.Wpf", "Themes", "Shared.xaml")).Root!.Elements()
                .Select(e => (string?)e.Attribute(X + "Key")).Where(key => key != null).ToList();
            Assert.Contains("FloatingToolbar", shared);
            var again = Products.SelectMany(Elements).Where(e => shared.Contains((string?)e.Element.Attribute(X + "Key")))
                .Select(e => e.File + ": " + (string?)e.Element.Attribute(X + "Key")).ToList();
            Assert.True(again.Count == 0, string.Join("\n", again));
        }

        /// <summary>둥근 모서리는 테마의 두 값(칸, 카드)만 쓴다.</summary>
        [Fact]
        public void 모서리는_테마의_값을_쓴다()
        {
            var own = Products.SelectMany(Elements)
                .Select(e => (e.File, Value: (string?)e.Element.Attribute("CornerRadius")))
                .Where(e => double.TryParse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var radius) && radius > 4)
                .Select(e => e.File + ": " + e.Value).ToList();
            Assert.True(own.Count == 0, string.Join("\n", own));
        }

        /// <summary>메인 창의 뼈대: 옆 칸, 탭 위 도구 줄, 캔버스 도구 줄, 속성 칸 너비.</summary>
        [Fact]
        public void 메인_창의_뼈대가_같다()
        {
            foreach (var product in Products)
            {
                var all = Elements(product).Select(e => e.Element).ToList();
                bool Uses(string style) => all.Any(e => (string?)e.Attribute("Style") == "{StaticResource " + style + "}");
                Assert.True(Uses("Nx.SideColumn"), product);
                Assert.True(Uses("FloatingToolbar"), product);
                Assert.Contains(all, e => e.Name.LocalName == "NoticeCenter");
                Assert.True(Uses("SegmentGroup"), product);
                // 200% 배율(960×540)에서 작업 표시줄을 뺀 자리에 들어간다. 좁으면 옆 칸을 접고, 낮으면 스크롤한다.
                Assert.Contains(all, e => e.Name.LocalName == "Window" && (string?)e.Attribute("MinWidth") == "800" && (string?)e.Attribute("MinHeight") == "460");
                Assert.Contains(all, e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "SideButton"));
                Assert.True(all.Count(e => e.Name.LocalName == "TallView") >= 2, product);
                Assert.True(all.Count(e => e.Name.LocalName == "ToolRowPanel") >= 2, product);
                Assert.Contains(all, e => e.Name.LocalName == "ColumnDefinition" && (string?)e.Attribute("Width") == "320"
                    && (string?)e.Attribute("MinWidth") == "280" && (string?)e.Attribute("MaxWidth") == "560");
            }
        }
    }
}
