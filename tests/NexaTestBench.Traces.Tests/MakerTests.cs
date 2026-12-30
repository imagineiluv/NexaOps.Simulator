using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Traces.Tests
{
    /// <summary>창에서 시점을 골라 재생 시나리오를 만드는 것. 명령줄과 같은 코드로 바꾸고 저장한다.</summary>
    public sealed class MakerTests
    {
        private static readonly DateTimeOffset Now = Lab.Start.AddDays(1);

        private static (ReplayMaker? Maker, ReplayDraft? Draft, string? Problem) Try(TraceSide side, StateCopy? copy = null) =>
            ReplayMaker.Try(Lab.Profile, Lab.Mode, side, copy, new ReplayOptions { Id = "R01" }, Now, TimeZoneInfo.Utc);

        private static Tape Three => new Tape().Command(1, "RCAN", "C1|CANCEL").Command(11, "RCAN", "C2|CANCEL").Command(21, "RCAN", "C3|CANCEL").Message(22, false, "S1F1 W", 9, string.Empty);

        private static string Copy(string log, int second)
        {
            string path = Path.Combine(log, $"state-{Lab.Start.AddSeconds(second).UtcDateTime:yyyyMMdd'T'HHmmssfff'Z'}.db");
            File.WriteAllText(path, $"상태 {second}");
            return path;
        }

        [Fact]
        public void 시점마다_바로_뒤에_오간_것과_남은_건수를_보인다()
        {
            using var lab = new Lab();
            string log = lab.Write("log", Three);
            foreach (int second in (int[])new[] { 30, 10, 20 }) Copy(log, second);

            // 파일을 골라도 같은 폴더의 사본을 찾는다. 늘 답하는 S1F1은 세지 않는다.
            (IReadOnlyList<ReplayPoint> points, string? problem) = ReplayPoint.Find(Lab.Profile, Lab.Mode, Directory.GetFiles(log, "*.*").Where(path => !path.EndsWith(".db", StringComparison.Ordinal)).ToArray(), TimeZoneInfo.Utc);

            Assert.Null(problem);
            Assert.Equal(new double?[] { null, 10, 20, 30 }, points.Select(point => (point.Copy?.At - Lab.Start)?.TotalSeconds));
            Assert.Equal(new[] { 3, 2, 1, 0 }, points.Select(point => point.Left!.Value));
            Assert.Contains("RCAN", points[1].NextText, StringComparison.Ordinal);
            Assert.Equal(string.Empty, points[3].NextText);
        }

        [Fact]
        public void 어느_이송의_앞인지_글라스로_알아볼_수_있다()
        {
            using var lab = new Lab();
            ReplayPoint first = ReplayPoint.Find(Lab.Profile, Lab.Mode, new[] { lab.Write("log", new Job(1).Make()) }, TimeZoneInfo.Utc).Points[0];
            Assert.Contains("RGET", first.NextText, StringComparison.Ordinal);
            Assert.Contains("GLS-", first.NextText, StringComparison.Ordinal);
        }

        [Fact]
        public void 신호만_있는_로그도_바꾼다()
        {
            using var lab = new Lab();
            string log = lab.Write("log", new Tape().Signal(1, "SendAble", true).Signal(11, "SendAble", false).Signal(21, "SendAble", true));
            Copy(log, 10);
            Assert.Equal(new[] { "SendAble", "SendAble" }, ProfileFile.Read(Try(new(new[] { log }), StateCopy.Find(new[] { log })[0]).Draft!.Json!).Profile!.Scenarios[^1].Steps.Select(step => step.Signal).OfType<string>());
        }

        [Fact]
        public void 로그를_읽지_못해도_사유와_함께_사본_없는_시점을_돌려준다()
        {
            (IReadOnlyList<ReplayPoint> points, string? problem) = ReplayPoint.Find(Lab.Profile, Lab.Mode, Array.Empty<string>(), TimeZoneInfo.Utc);
            ReplayPoint point = Assert.Single(points);
            Assert.Null(point.Copy);
            Assert.True(problem is not null || point.Left == 0);
        }

        [Fact]
        public void 미리_본_것과_같은_것을_저장하고_상태를_옆에_복사한다()
        {
            using var lab = new Lab();
            string log = lab.Write("log", Three), file = Path.Combine(lab.Root, "new.json");
            string source = Copy(log, 10);
            StateCopy copy = Assert.Single(StateCopy.Find(new[] { log }));
            // 사본에서 시작하면 적어 둔 시작 시각은 보지 않는다.
            (ReplayMaker? maker, ReplayDraft? draft, string? problem) = Try(new(new[] { log }, "잘못 적은 시각"), copy);
            Assert.Null(problem);
            Assert.Empty(Directory.GetFiles(lab.Root));
            Assert.True(maker!.OnlineUnknown);

            // 미리 본 뒤에 로그가 늘어도 본 것을 저장한다.
            foreach (string path in Directory.GetFiles(log, "*.jsonl")) File.AppendAllLines(path, new[] { File.ReadLines(path).First() });
            Assert.Null(maker.TrySave(file));
            Scenario made = ProfileFile.Open(file).Profile!.Scenarios[^1];
            Assert.Equal((draft!.Steps, "R01"), (made.Steps.Count, made.Id));
            Assert.Equal(new[] { "C2|CANCEL", "C3|CANCEL" }, made.Steps.Where(step => step.Message == "RCAN").Select(step => step.Frame!.Body));
            // 원래 로그와 비교할 때 같은 범위만 볼 수 있게 시나리오에 남긴다.
            Assert.Equal((copy.At, null), (made.LogSince, made.LogUntil));
            Assert.Contains(ReplayMaker.StateOf(file), made.Prep!.For(Lab.Mode), StringComparison.Ordinal);
            Assert.Equal(("상태 10", "상태 10"), (File.ReadAllText(ReplayMaker.StateOf(file)), File.ReadAllText(source)));
            Assert.Equal("R02", ReplayMaker.FreeId(ProfileFile.Open(file).Profile!));
        }

        [Theory]
        [InlineData("new.json")]
        [InlineData("new.state.db")]
        public void 있는_파일에는_저장하지_않고_다른_파일도_남기지_않는다(string taken)
        {
            using var lab = new Lab();
            string log = lab.Write("log", Three), there = Path.Combine(lab.Root, taken);
            Copy(log, 10);
            File.WriteAllText(there, "쓰던 것");
            ReplayMaker maker = Try(new(new[] { log }), StateCopy.Find(new[] { log })[0]).Maker!;
            Assert.Contains(there, maker.TrySave(Path.Combine(lab.Root, "new.json")), StringComparison.Ordinal);
            Assert.Equal(new[] { "쓰던 것" }, Directory.GetFiles(lab.Root).Select(File.ReadAllText));
            // 폴더가 없어도 사유를 알리고, 사본도 남기지 않는다.
            Assert.StartsWith("저장 실패.", maker.TrySave(Path.Combine(lab.Root, "없는 폴더", "x.json")), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("", "2026-12-23 01:00:15", 2)]
        [InlineData("2026-12-23 01:00:05", "", 2)]
        [InlineData("2026-12-23 01:00:05", "2026-12-23 01:00:15", 1)]
        public void 사본_없이_시작하면_적은_시각만큼만_바꾼다(string since, string until, int count)
        {
            using var lab = new Lab();
            ReplayDraft draft = Try(new(new[] { lab.Write("log", Three) }, since, until)).Draft!;
            Scenario made = ProfileFile.Read(draft.Json!).Profile!.Scenarios[^1];
            Assert.Equal(count, made.Steps.Count(step => step.Message == "RCAN"));
            Assert.Equal((since.Length > 0, until.Length > 0), (made.LogSince is not null, made.LogUntil is not null));
        }

        [Theory]
        [InlineData("어제", "시각을 읽을 수 없음")]
        [InlineData("2030-01-01", "재생할 메시지")]
        public void 바꾸지_못하면_사유만_돌려준다(string since, string word)
        {
            using var lab = new Lab();
            (ReplayMaker? maker, ReplayDraft? draft, string? problem) = Try(new(new[] { lab.Write("log", Three) }, since));
            Assert.Null(maker);
            Assert.Null(draft);
            Assert.Contains(word, problem, StringComparison.Ordinal);
        }

        [Fact]
        public void 실제_설비에_보내는_시험_방식으로는_바꾸지_않는다()
        {
            using var lab = new Lab();
            TestMode real = Lab.Profile.Modes.First(mode => mode.Caution is not null);
            Assert.Contains("실제 설비", ReplayMaker.Try(Lab.Profile, real, new(new[] { lab.Write("log", Three) }), null, new ReplayOptions(), Now, TimeZoneInfo.Utc).Problem, StringComparison.Ordinal);
        }
    }
}
