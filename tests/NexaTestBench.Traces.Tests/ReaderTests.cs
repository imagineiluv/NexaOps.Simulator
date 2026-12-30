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
    public sealed class ReaderTests
    {
        [Fact]
        public void 전문과_신호와_SECS를_시각_순서로_읽고_답을_요청에_잇는다()
        {
            using var lab = new Lab();
            Trace trace = lab.Read("a", new Tape()
                .Command(0, "RGET", "C1|L|P01:01|ARM:L|LOT1|G1").Answer(0.4, "RGET", "C1|ACK")
                .Signal(0.2, "SendAble", true).Signal(0.5, "ReceiveAble", true, "Indexer")
                .Report(1, 7, "C1", "G1", "LOT1").Message(1.1, false, "S6F14", 7, "<U1[1] 0>"));
            Assert.Empty(trace.Unread);
            Assert.Equal(new[] { "RGET", "SendAble", "RGET", "ReceiveAble", "S6F13", "S6F14" }, trace.Events.Select(one => one.Name));
            Assert.Equal(new[] { true, false, false, false, true, false }, trace.Events.Select(one => one.FromTarget));
            // 통합 시험의 프로필에서 Indexer 쪽 신호는 시험 대상인 CIM이 아니라 제어부가 켠다.
            Assert.Equal(new[] { "cim", "plc", "eqp", "idx", "cim", "tc" }, trace.Events.Select(one => one.Sender));
            Assert.Equal(new[] { "eqp", "plc", "eqp", "plc", "tc", "tc" }, trace.Events.Select(one => one.Link));
            Assert.True(trace.Events[2].Request == trace.Events[0] && trace.Events[0].Reply == trace.Events[2]);
            Assert.True(trace.Events[5].Request == trace.Events[4]);
            Assert.Equal("P01:01", trace.Events[0].ValueOf("출발"));
            Assert.Equal("G1", trace.Events[4].ValueOf("글라스"));
            Assert.Equal("81", trace.Events[4].ValueOf("CEID"));
            Assert.True(trace.Events.All(one => one.Known));
            Assert.Equal("글라스 완료 보고(S6F13)", trace.Events[4].Title);
        }

        [Fact]
        public void 상대가_남긴_SECS_로그는_보낸_쪽을_뒤집는다()
        {
            using var lab = new Lab();
            string folder = lab.Write("a", new Tape().Message(0, false, "S6F13 W", 1, "<U1[1] 0>"));
            Assert.True(Lab.Reader(byTarget: false).Read(new[] { folder }).Events.Single().FromTarget);
            Assert.False(Lab.Reader().Read(new[] { folder }).Events.Single().FromTarget);
        }

        [Fact]
        public void 깨진_줄은_파일과_줄_번호와_함께_남기고_OK를_막는다()
        {
            using var lab = new Lab();
            Tape good = new Tape().Command(0, "RCAN", "C1|CANCEL").Command(1, "RCAN", "C1|CANCEL");
            string one = lab.Write("a", good), other = lab.Write("b", good);
            string path = Path.Combine(other, "wire-trace.jsonl");
            File.AppendAllText(path, "{\"kind\":\"eqp\",\"at\":\"2026-12-23T01:00:0");
            Trace broken = Lab.Reader().Read(new[] { other });
            Assert.Contains("wire-trace.jsonl:3", broken.Unread.Single(), StringComparison.Ordinal);
            Assert.Equal(TraceVerdict.Unknown, TraceComparison.Run(Lab.Reader().Read(new[] { one }), broken, CompareRules.Of(Lab.Profile)).Verdict);
        }

        [Theory]
        [InlineData("{\"kind\":\"eqp\",\"at\":\"2026-12-23T01:00:00Z\",\"direction\":\"ToEquipment\",\"hex\":\"0102\"}")]
        [InlineData("{\"kind\":\"eqp\",\"at\":\"2026-12-23T01:00:00Z\",\"direction\":\"Sideways\",\"hex\":\"14000000524551004354004C3030303052474554\"}")]
        [InlineData("{\"kind\":\"eqp\",\"at\":\"어제\",\"direction\":\"ToEquipment\",\"hex\":\"14000000524551004354004C3030303052474554\"}")]
        [InlineData("{\"kind\":\"pio\",\"at\":\"2026-12-23T01:00:00Z\",\"owner\":\"Equipment\",\"signal\":\"SendAble\"}")]
        [InlineData("{\"kind\":\"door\",\"at\":\"2026-12-23T01:00:00Z\"}")]
        [InlineData("[]")]
        public void 모르는_줄은_건너뛰지_않고_알린다(string line)
        {
            using var lab = new Lab();
            string path = Path.Combine(lab.Write("a", new Tape().Signal(0, "SendAble", true)), "wire-trace.jsonl");
            File.AppendAllText(path, line + "\n");
            Trace trace = Lab.Reader().Read(new[] { path });
            Assert.Single(trace.Events);
            Assert.Single(trace.Unread);
        }

        [Fact]
        public void 머리의_길이와_다른_전문은_본문을_믿지_않는다()
        {
            using var lab = new Lab();
            string path = Path.Combine(lab.Write("a", new Tape().Command(0, "RCAN", "C1|CANCEL")), "wire-trace.jsonl");
            string text = File.ReadAllText(path);
            File.WriteAllText(path, text.Replace("\"hex\":\"1D00", "\"hex\":\"2D00", StringComparison.Ordinal));
            Assert.NotNull(Lab.Reader().Read(new[] { path }).Events.Single().Problem);
        }

        [Fact]
        public void 나뉜_기록_파일을_이어_읽는다()
        {
            using var lab = new Lab();
            string folder = lab.Write("a", new Tape().Answer(5, "RGET", "C1|ACK"));
            File.Move(Path.Combine(folder, "wire-trace.jsonl"), Path.Combine(folder, "hold.jsonl"));
            lab.Write("a", new Tape().Command(4.8, "RGET", "C1|L|P01:01|ARM:L|LOT|G1"));
            File.Move(Path.Combine(folder, "wire-trace.jsonl"), Path.Combine(folder, "wire-trace.1.jsonl"));
            File.Move(Path.Combine(folder, "hold.jsonl"), Path.Combine(folder, "wire-trace.jsonl"));
            Trace trace = Lab.Reader().Read(new[] { folder });
            Assert.Equal(2, trace.Files.Count);
            Assert.NotNull(trace.Events[0].Reply);
        }

        [Fact]
        public void 시간_범위의_끝에_걸친_답은_요청과_함께_남긴다()
        {
            using var lab = new Lab();
            string folder = lab.Write("a", new Tape().Command(0, "RCAN", "C0|CANCEL").Command(5, "RCAN", "C1|CANCEL").Answer(5.4, "RCAN", "C1|ACK").Command(9, "RCAN", "C2|CANCEL"));
            var reader = new TraceReader(Lab.Profile, Lab.Mode, TimeZoneInfo.Utc) { Since = Lab.Start.AddSeconds(1), Until = Lab.Start.AddSeconds(5.2) };
            Trace trace = reader.Read(new[] { folder });
            Assert.Equal(2, trace.Events.Count);
            Assert.NotNull(trace.Events[0].Reply);
        }

        [Fact]
        public void 없는_파일은_알린다() => Assert.Single(Lab.Reader().Read(new[] { "/없는/곳" }).Unread);
    }
}
