using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Traces.Tests
{
    /// <summary>창에서 고른 두 로그를 비교하고 표로 만드는 것.</summary>
    public sealed class SideTests
    {
        private static readonly DateTimeOffset Now = Lab.Start.AddDays(1);

        private static (TraceComparison? Result, string? Problem) Compare(TraceSide inBase, TraceSide inTest) => TraceSide.Compare(Lab.Profile, Lab.Mode, inBase, inTest, Now, TimeZoneInfo.Utc);

        [Fact]
        public void 다른_점을_시각과_로그_위치와_함께_보인다()
        {
            using var lab = new Lab();
            var bad = new Job(2) { Defect = "답 없음" };
            (TraceComparison? result, string? problem) = Compare(new(new[] { lab.Write("base", new Job(1).Make()) }), new(new[] { lab.Write("test", bad.Make()) }));

            Assert.Null(problem);
            Assert.Equal(TraceVerdict.Different, result!.Verdict);
            TraceLine[] lines = TraceReport.Table(result, TimeZoneInfo.Utc).ToArray();
            Assert.Equal(result.Whole.Count + result.Rows.Sum(row => row.Differences.Count), lines.Length);
            TraceLine line = Assert.Single(lines, line => line.Text.Contains("답 없음", StringComparison.Ordinal));
            Assert.Matches(@"^\d\d:\d\d:\d\d\.\d{3}$", line.At);
            Assert.Matches(@"^wire-trace\.jsonl:\d+$", line.Place);
        }

        [Fact]
        public void 기준에만_있는_것은_기준의_시각이라고_적는다()
        {
            using var lab = new Lab();
            TraceComparison result = Compare(new(new[] { lab.Write("base", new Job(1).Make()) }), new(new[] { lab.Write("test", new Job(2) { Defect = "빠짐" }.Make()) })).Result!;
            Assert.Contains(TraceReport.Table(result, TimeZoneInfo.Utc), line => line.At.EndsWith("\n(기준)", StringComparison.Ordinal) && line.Text.Contains("빠짐", StringComparison.Ordinal));
        }

        [Fact]
        public void 적은_시각만큼만_본다()
        {
            using var lab = new Lab();
            string folder = lab.Write("one", new Job(1).Make());
            TraceComparison all = Compare(new(new[] { folder }), new(new[] { folder })).Result!, part = Compare(new(new[] { folder }, "2026-12-23 01:00", "2026-12-23 01:00:20"), new(new[] { folder }, " ", "2026-12-23 01:00:20")).Result!;
            Assert.Equal((TraceVerdict.Same, TraceVerdict.Same), (all.Verdict, part.Verdict));
            Assert.True(part.Rows.Count > 0 && part.Rows.Count < all.Rows.Count);
        }

        [Fact]
        public void 읽지_못한_파일은_이름과_사유를_경로보다_먼저_적는다()
        {
            using var lab = new Lab();
            string folder = lab.Write("one", new Job(1).Make()), gone = Path.Combine(lab.Root, new string('긴', 80), "wire-R01.jsonl");
            TraceComparison result = Compare(new(new[] { gone }), new(new[] { folder })).Result!;
            Assert.Contains(result.Whole, one => one.Text == $"기준 로그 읽지 못함. wire-R01.jsonl: 없는 경로. 경로 {gone}");

            string broken = Path.Combine(folder, "wire-trace.jsonl");
            File.AppendAllText(broken, "{\"kind\":\"eqp\"");
            long line = File.ReadAllLines(broken).Length;
            Assert.Contains(Compare(new(new[] { folder }), new(new[] { folder })).Result!.Whole, one => one.Text.StartsWith($"시험 로그 읽지 못함. wire-trace.jsonl:{line}: ", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("어제", "시각을 읽을 수 없음")]
        [InlineData("", "없는-로그")]
        public void 비교하지_못하면_사유를_돌려준다(string since, string told)
        {
            using var lab = new Lab();
            string folder = lab.Write("one", new Job(1).Make());
            (TraceComparison? result, string? problem) = Compare(new(new string[] { since.Length > 0 ? folder : Path.Combine(lab.Root, "없는-로그") }, since), new(new[] { folder }));
            // 없는 파일은 읽지 못했다고 적고 OK로 세지 않는다.
            Assert.Contains(told, problem ?? string.Join("\n", result!.Whole.Select(one => one.Text)), StringComparison.Ordinal);
            Assert.NotEqual(TraceVerdict.Same, result?.Verdict);
        }
    }
}
