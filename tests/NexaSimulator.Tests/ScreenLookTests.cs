using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Xml.Linq;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaSimulator.Desktop.Controls;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>창들이 라이브러리의 그림, 색, 틀로 보이는지. 창을 띄우지 않고 부품과 XAML만 본다.</summary>
    public sealed class ScreenLookTests
    {
        private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static IEnumerable<(string File, XElement Element)> Elements() =>
            Directory.GetFiles(Path.Combine(TestSupport.RepoRoot(), "src", "NexaSimulator.Desktop"), "*.xaml", SearchOption.AllDirectories)
                .SelectMany(file => XDocument.Load(file).Descendants().Select(e => (Path.GetFileName(file), e)));

        private static string First(XElement element) => element.ToString().Split('\n')[0].Trim();

        private static bool Has(XElement element, string name) =>
            element.Attributes().Any(a => a.Name.LocalName == name) || element.Elements().Any(e => e.Name.LocalName.EndsWith("." + name, StringComparison.Ordinal));

        /// <summary>표의 행(ScenarioRows, SecsRows)과 실행 단추가 쓰는 글자에는 그림이 있어야 한다. 없으면 빈 원으로 보인다.</summary>
        [Theory]
        [InlineData("\uE71A")]
        [InlineData("\uE71B")]
        [InlineData("\uE71C")]
        [InlineData("\uE711")]
        [InlineData("\uE73E")]
        [InlineData("\uE74A")]
        [InlineData("\uE74B")]
        [InlineData("\uE768")]
        [InlineData("\uE7BA")]
        [InlineData("\uE823")]
        [InlineData("\uE8EE")]
        public void 표시_글자마다_그림이_있다(string glyph) => Assert.NotSame(Icons.Neutral, SimulatorIcons.Of(glyph));

        [Fact]
        public void 그림은_모두_24칸_안에_있다()
        {
            foreach (var icon in typeof(SimulatorIcons).GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => typeof(Geometry).IsAssignableFrom(p.PropertyType)))
            {
                var shape = (Geometry)icon.GetValue(null)!;
                Assert.True(shape.IsFrozen, icon.Name);
                Assert.True(shape.Bounds.Left >= 1 && shape.Bounds.Top >= 1 && shape.Bounds.Right <= 23 && shape.Bounds.Bottom <= 23, icon.Name + ": " + shape.Bounds);
            }
        }

        [Theory]
        [InlineData("success", VisualTone.Success)]
        [InlineData("warning", VisualTone.Warning)]
        [InlineData("danger", VisualTone.Danger)]
        [InlineData("accent", VisualTone.Info)]
        [InlineData("", VisualTone.Neutral)]
        [InlineData(null, VisualTone.Neutral)]
        public void 색_이름마다_상태_색이_있다(string? name, VisualTone tone) => Assert.Equal(tone, SimulatorIcons.ToneOf(name));

        /// <summary>ClipToBounds는 네모로 자르므로, 둥근 틀에 쓰면 표가 모서리 선을 덮는다. RoundedClip을 쓴다.</summary>
        [Fact]
        public void 둥근_틀은_네모로_자르지_않는다()
        {
            var bad = Elements().Where(x => x.Element.Name.LocalName == "Border" && (string?)x.Element.Attribute("ClipToBounds") == "True" &&
                                            (x.Element.Attribute("CornerRadius") != null || ((string?)x.Element.Attribute("Style") ?? string.Empty).Contains("Nx.Card")))
                .Select(x => x.File + ": " + First(x.Element)).ToList();
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        }

        /// <summary>그림만 있는 단추는 화면 읽기 프로그램이 읽을 이름과 마우스를 올렸을 때의 설명이 있어야 한다.</summary>
        [Fact]
        public void 그림만_있는_단추에는_이름이_있다()
        {
            var bare = Elements().Where(x => x.Element.Name.LocalName == "ButtonWidget" && !Has(x.Element, "Content") && !x.Element.Elements().Any(e => !e.Name.LocalName.Contains(".")))
                .Where(x => !Has(x.Element, "ToolTip") || !Has(x.Element, "AutomationProperties.Name")).Select(x => x.File + ": " + First(x.Element)).ToList();
            Assert.True(bare.Count == 0, string.Join("\n", bare));
        }

        /// <summary>표는 비면 스스로 "표시할 항목 없음"을 보인다. 이 창의 표는 할 일을 적은 글이 따로 있으므로 그것을 꺼야 두 글이 겹쳐 보이지 않는다.</summary>
        [Fact]
        public void 표마다_빈_화면의_글이_정해져_있다()
        {
            var unset = Elements().Where(x => x.Element.Name.LocalName == "DataGrid" && x.File != "TransmissionWindow.xaml" && !Has(x.Element, "TableAppearance.EmptyText"))
                .Select(x => x.File + ": " + First(x.Element)).ToList();
            Assert.True(unset.Count == 0, string.Join("\n", unset));
        }

        /// <summary>화면의 글은 두 제품 모두 명사형으로 끝낸다. "~합니다", "~하세요", "~했다"로 끝나는 글이 섞이면 말투가 창마다 달라진다.</summary>
        [Fact]
        public void 화면의_글은_명사형으로_끝난다()
        {
            var folder = Path.Combine(TestSupport.RepoRoot(), "src", "NexaSimulator.Desktop");
            var ending = new Regex("(니다|세요|까요|(?<!마|보)다)(?=[.:!?(]|$)", RegexOptions.Multiline);

            // 창의 알림이 그대로 보이는 로직 쪽 글도 본다. SecsCommands는 콘솔 명령이라 뺀다.
            var core = Path.Combine(TestSupport.RepoRoot(), "src", "NexaSimulator.Core");
            var files = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                .Concat(Directory.GetFiles(Path.Combine(core, "Secs"), "*.cs").Where(f => Path.GetFileName(f) != "SecsCommands.cs"))
                .Concat(Directory.GetFiles(Path.Combine(core, "Scenarios"), "*.cs"));
            var texts = Elements().SelectMany(x => x.Element.Attributes().Select(a => (x.File, Text: a.Value)))
                .Concat(files
                    .SelectMany(f => File.ReadAllLines(f).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                        .SelectMany(line => Regex.Matches(line, "\"((?:[^\"\\\\]|\\\\.)*)\"").Cast<Match>())
                        .Select(m => (File: Path.GetFileName(f), Text: m.Groups[1].Value.Replace("\\n", "\n")))))
                .Concat(File.ReadAllLines(Path.Combine(folder, "Help.txt")).Select(line => (File: "Help.txt", Text: line)));
            var spoken = texts.Where(t => ending.IsMatch(t.Text)).Select(t => t.File + ": " + t.Text).ToList();
            Assert.True(spoken.Count == 0, string.Join("\n", spoken));
        }

        /// <summary>창이 좁아지면 표가 칸을 줄인다. 상태를 알리는 칸은 줄이지 않는다("맞음"이 ".."로 보이면 색만 남는다).</summary>
        [Fact]
        public void 상태_칸은_좁아지지_않는다()
        {
            var narrow = Elements().Where(x => x.Element.Name.LocalName == "TableStatusColumn" || (x.Element.Name.LocalName == "DataGridTemplateColumn" && (string?)x.Element.Attribute("Header") == "방향"))
                .Where(x => x.Element.Attribute("MinWidth") is null).Select(x => x.File + ": " + (string?)x.Element.Attribute("Header")).ToList();
            Assert.True(narrow.Count == 0, string.Join("\n", narrow));
        }

        /// <summary>1920x1080 화면을 150%로 쓰면 작업 표시줄을 뺀 높이가 672다. 최소 높이가 그보다 크면 맨 아래의 보내기 단추가 화면 밖으로 나간다.</summary>
        [Fact]
        public void 창의_최소_높이는_150퍼센트_화면에_들어간다()
        {
            var tall = Elements().Where(x => x.Element.Name.LocalName == "Window" && (double?)x.Element.Attribute("MinHeight") > 672).Select(x => x.File).ToList();
            Assert.True(tall.Count == 0, string.Join("\n", tall));
        }

        /// <summary>고대비에서는 고른 칸의 바탕색이 옆 칸과 같으므로 붙은 단추(항목·글, 밝게·어둡게, 호스트·장비)에 선이 따로 있어야 한다.</summary>
        [Fact]
        public void 고대비에서도_고른_단추가_보인다()
        {
            var shared = XDocument.Load(Path.Combine(TestSupport.RepoRoot(), "src", "NexaOps.Common.Wpf", "Themes", "Shared.xaml"));
            var segment = shared.Descendants().Single(e => (string?)e.Attribute(X + "Key") == "Segment");
            var trigger = segment.Descendants().Single(e => e.Name.LocalName == "MultiDataTrigger");
            Assert.Contains(trigger.Descendants(), e => ((string?)e.Attribute("Binding") ?? string.Empty).Contains("SystemParameters.HighContrast"));
            Assert.Contains(trigger.Elements(), e => (string?)e.Attribute("TargetName") == "Mark" && (string?)e.Attribute("Value") == "Visible");
        }
    }
}
