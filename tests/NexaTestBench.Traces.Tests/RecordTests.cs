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
    /// <summary>테스터가 시험하면서 남긴 기록 읽기.</summary>
    public sealed class RecordTests
    {
        private const string Head = "{\"kind\":\"record\",\"schema\":\"nexa-wire/0.1\",\"profile\":\"indexer\",\"mode\":\"all\",\"scenario\":\"R01\",\"name\":\"로그 재생\",\"tester\":\"0.1.0\"}";

        private static Trace Read(Lab lab, params string[] lines)
        {
            File.WriteAllLines(Path.Combine(lab.Root, "wire-R01.jsonl"), lines);
            return Lab.Reader().Read(new[] { lab.Root });
        }

        private static string At(int second) => $"2026-12-24T01:00:{second:00}.0000000+09:00";

        private static string Signal(int second, string name, bool on) => $@"{{""kind"":""signal"",""at"":""{At(second)}"",""link"":""plc"",""signal"":""{name}"",""on"":{(on ? "true" : "false")}}}";

        private static string Secs(int second, bool sent, string code, int number, string body) => $@"{{""kind"":""secs"",""at"":""{At(second)}"",""link"":""tc"",""sent"":{(sent ? "true" : "false")},""code"":""{code}"",""wait"":false,""number"":{number},""body"":""{body}""}}";

        [Fact]
        public void 시작_상태를_맞춘_신호는_빼고_시험_대상이_먼저_보낸_것은_남긴다()
        {
            using var lab = new Lab();
            Trace trace = Read(lab, Head, Signal(1, "ReceiveAble", false), Secs(2, false, "S6F13", 1, "<L[0]>"), $@"{{""kind"":""begin"",""at"":""{At(3)}""}}", Signal(4, "ReceiveAble", true), Secs(5, true, "S6F14", 1, "<U1[1] 0>"));
            Assert.Empty(trace.Unread);
            Assert.True(trace.FromTester);
            Assert.Equal(new[] { "S6F13", "ReceiveAble", "S6F14" }, trace.Events.Select(one => one.Name));
            Assert.Equal(new[] { true, false, false }, trace.Events.Select(one => one.FromTarget));
            Assert.Same(trace.Events[0], trace.Events[2].Request);
        }

        [Fact]
        public void 테스터가_번호_없이_적은_요청을_먼저_보낸_것부터_답과_잇는다()
        {
            using var lab = new Lab();
            Trace trace = Read(lab, Head, $@"{{""kind"":""begin"",""at"":""{At(1)}""}}", Secs(2, true, "S1F17", 0, ""), Secs(3, true, "S1F17", 0, ""), Secs(4, true, "S2F41", 0, "<L[0]>"),
                Secs(5, false, "S1F18", 71, "<B[1] 0x00>"), Secs(6, false, "S1F18", 72, "<B[1] 0x01>"), Secs(7, false, "S2F42", 73, "<L[0]>"), Secs(8, false, "S1F18", 74, "<B[1] 0x00>"));
            Assert.Empty(trace.Unread);
            Assert.Equal(new[] { 0, 1, 2, -1 }, trace.Events.Where(one => one.IsReply).Select(one => trace.Events.ToList().IndexOf(one.Request!)));
            Assert.All(trace.Events.Take(3), one => Assert.Same(one, one.Reply!.Request));
        }

        // 고른 시점부터 재생하면 테스터가 온라인 요청을 맨 먼저 보낸다. 그 시점부터 자른 기준에는 없다.
        [Theory]
        [InlineData(false, 2, TraceVerdict.Same)]
        [InlineData(true, 2, TraceVerdict.Same)]
        [InlineData(false, 5, TraceVerdict.Unknown)]
        public void 맨_먼저_보낸_온라인_요청만_비교에서_뺀다(bool inBaseToo, int sent, TraceVerdict verdict)
        {
            using var lab = new Lab();
            var tape = new Tape();
            if (inBaseToo) tape.Message(0, false, "S1F17 W", 1, string.Empty).Message(0.1, true, "S1F18", 1, "<B[1] 0x00>");
            Trace inBase = lab.Read("base", tape.Report(3, 5, "FLD-1", "GL-1", "LOT-1").Message(3.1, false, "S6F14", 5, "<U1[1] 0>"));
            string folder = Directory.CreateDirectory(Path.Combine(lab.Root, "test")).FullName;
            File.WriteAllLines(Path.Combine(folder, "wire-R01.jsonl"), new[] { Head, $@"{{""kind"":""begin"",""at"":""{At(1)}""}}" }.Concat(new (int At, string Text)[]
            {
                (sent, Secs(sent, true, "S1F17", 0, "")), (sent + 1, Secs(sent + 1, false, "S1F18", 71, "<B[1] 0x00>")),
                (4, Secs(4, false, "S6F13", 5, "<L[3] <U1[1] 0> <U2[1] 81> <L[1] <L[2] <U1[1] 10> <L[4] <A 'FLD-1'> <A 'GlassCompleted'> <A 'GL-1'> <A 'LOT-1'>>>>>".Replace("'", "\\\"", StringComparison.Ordinal))),
                (5, Secs(5, true, "S6F14", 5, "<U1[1] 0>")),
            }.OrderBy(line => line.At).Select(line => line.Text)).ToArray());
            TraceComparison result = TraceComparison.Run(inBase, Lab.Reader().Read(new[] { folder }), CompareRules.Of(Lab.Profile));
            Assert.True(verdict == result.Verdict, CompareTests.Say(result));
        }

        [Fact]
        public void 결과_폴더를_주면_같은_일을_줄여_적은_연결_기록은_읽지_않는다()
        {
            using var lab = new Lab();
            File.WriteAllText(Path.Combine(lab.Root, "links.log"), "2026-12-24 01:00:02.000\t상위 보고\t받음: S6F13 <L[0]>\n");
            Trace trace = Read(lab, Head, Secs(2, false, "S6F13", 1, "<L[0]>"));
            Assert.Single(trace.Events);
            Assert.EndsWith("wire-R01.jsonl", Assert.Single(trace.Files), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("다른 프로필", "{\"kind\":\"record\",\"schema\":\"nexa-wire/0.1\",\"profile\":\"conveyor\",\"mode\":\"all\"}")]
        [InlineData("다른 시험 방식", "{\"kind\":\"record\",\"schema\":\"nexa-wire/0.1\",\"profile\":\"indexer\",\"mode\":\"vendor\"}")]
        [InlineData("모르는 형식", "{\"kind\":\"record\",\"schema\":\"nexa-wire/9.0\",\"profile\":\"indexer\",\"mode\":\"all\"}")]
        [InlineData("JSON 메시지는 아직", Head, "{\"kind\":\"json\",\"at\":\"2026-12-24T01:00:01+09:00\",\"link\":\"eqp\",\"sent\":true,\"text\":\"{}\"}")]
        [InlineData("프로필에 없는 연결", Head, "{\"kind\":\"signal\",\"at\":\"2026-12-24T01:00:01+09:00\",\"link\":\"nope\",\"signal\":\"A\",\"on\":true}")]
        [InlineData("중간에 끊겼거나", Head, "{\"kind\":\"signal\",\"at\":\"2026-")]
        public void 읽지_못한_줄은_남겨_OK로_판정하지_않게_한다(string word, params string[] lines)
        {
            using var lab = new Lab();
            Trace trace = Read(lab, lines);
            Assert.Contains(word, Assert.Single(trace.Unread), StringComparison.Ordinal);
        }

        [Fact]
        public void 통신을_확인하는_메시지는_테스터의_기록에_없어도_차이가_아니다()
        {
            using var lab = new Lab();
            Trace inBase = lab.Read("base", new Tape().Message(0, true, "S1F13 W", 1, "<L[2] <A \"IDX\"> <A \"1\">>").Message(0.1, false, "S1F14", 1, "<L[2] <B[1] 0x00> <L[0]>>")
                .Message(1, false, "S1F1 W", 2, string.Empty).Message(1.1, true, "S1F2", 2, "<L[2] <A \"IDX\"> <A \"1\">>").Signal(2, "ReceiveAble", true));
            string folder = Directory.CreateDirectory(Path.Combine(lab.Root, "test")).FullName;
            File.WriteAllLines(Path.Combine(folder, "wire-R01.jsonl"), new[] { Head, $@"{{""kind"":""begin"",""at"":""{At(3)}""}}", Signal(4, "ReceiveAble", true) });
            Assert.Equal(TraceVerdict.Same, TraceComparison.Run(inBase, Lab.Reader().Read(new[] { folder }), CompareRules.Of(Lab.Profile)).Verdict);
        }
    }
}
