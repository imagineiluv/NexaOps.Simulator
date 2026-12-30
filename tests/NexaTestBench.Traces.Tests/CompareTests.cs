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
    /// <summary>정상인 두 로그를 다르다고 하지 않고, 넣어 둔 문제는 모두 찾는지 본다.</summary>
    public sealed class CompareTests
    {
        private const int Seeds = 40;

        [Fact]
        public void 같은_로그끼리는_차이가_없다()
        {
            using var lab = new Lab();
            TraceComparison result = lab.Compare(new Job(7).Make(), new Job(7).Make());
            Assert.Equal(TraceVerdict.Same, result.Verdict);
            Assert.Empty(result.Counts);
            Assert.Equal(10 * (2 + 2 + 1), result.Rows.Count);
            Assert.True(result.Periodic > 0);
        }

        [Fact]
        public void 번호와_시간과_신호의_앞뒤가_달라도_정상이면_OK다()
        {
            using var lab = new Lab();
            Tape good = new Job(1, noise: false).Make();
            for (int seed = 100; seed < 100 + Seeds; seed++)
            {
                TraceComparison result = lab.Compare(good, new Job(seed).Make());
                Assert.True(result.Verdict == TraceVerdict.Same, $"{seed}: {Say(result)}");
                // 느려짐은 OK를 막지 않지만, 흔들림을 느려짐으로 적어도 안 된다.
                Assert.True(result.Counts.All(count => count.Kind == DifferenceKind.Slow), $"{seed}: {Say(result)}");
            }
        }

        [Theory]
        [InlineData("빠짐", DifferenceKind.Missing)]
        [InlineData("두 번", DifferenceKind.Extra)]
        [InlineData("다른 글라스", DifferenceKind.Number)]
        [InlineData("목적지", DifferenceKind.Value)]
        [InlineData("CEID", DifferenceKind.Value)]
        [InlineData("거절", DifferenceKind.Value)]
        [InlineData("답 없음", DifferenceKind.NoReply)]
        [InlineData("순서", DifferenceKind.Order)]
        public void 넣어_둔_문제를_종류까지_맞게_찾는다(string defect, DifferenceKind kind)
        {
            using var lab = new Lab();
            Tape good = new Job(1, noise: false).Make();
            for (int seed = 100; seed < 100 + Seeds; seed++)
            {
                TraceComparison result = lab.Compare(good, new Job(seed) { Defect = defect }.Make());
                Assert.True(result.Verdict == TraceVerdict.Different, $"{seed}: {Say(result)}");
                TraceDifference[] wrong = result.Rows.SelectMany(row => row.Differences).Where(one => one.Verdict == TraceVerdict.Different).ToArray();
                // 하나를 넣었으면 하나만 나와야 한다. 뒤가 줄줄이 어긋나면 어디가 문제인지 알 수 없다.
                Assert.True(wrong.All(one => one.Kind == kind) && wrong.Length <= (defect is "거절" ? 2 : 1), $"{seed}: {Say(result)}");
            }
        }

        [Fact]
        public void 늦은_보고를_찾는다()
        {
            using var lab = new Lab();
            Tape good = new Job(1, noise: false).Make();
            for (int seed = 100; seed < 100 + Seeds; seed++)
            {
                TraceComparison result = lab.Compare(good, new Job(seed) { Defect = "보고 늦음" }.Make());
                TraceRow? late = result.Rows.FirstOrDefault(row => row.Any.Name == "S6F13" && row.Differences.Any(one => one.Kind is DifferenceKind.Slow or DifferenceKind.Order));
                Assert.True(late is not null, $"{seed}: {Say(result)}");
            }
        }

        [Fact]
        public void 되풀이되는_작업에서_빠진_글라스가_어느_것인지_안다()
        {
            using var lab = new Lab();
            TraceComparison result = lab.Compare(new Job(1, noise: false).Make(), new Job(3) { Defect = "빠짐" }.Make());
            TraceRow row = result.FirstDifferent!;
            Assert.Equal("GLS-0006", row.Base!.ValueOf("글라스"));
            Assert.Null(row.Test);
            Assert.Contains("GLS-0006", row.Differences[0].Text, StringComparison.Ordinal);
        }

        [Fact]
        public void 모든_값이_같은_작업을_되풀이해도_빠진_것을_찾는다()
        {
            using var lab = new Lab();
            TraceComparison result = lab.Compare(Same(8, null), Same(8, 3));
            Assert.Equal(1, result.CountOf(TraceVerdict.Different));
            Assert.Equal("B4", result.FirstDifferent!.Base!.ValueOf("글라스"));

            static Tape Same(int count, int? skip)
            {
                var tape = new Tape();
                string mark = skip is null ? "B" : "T";
                for (int at = 0; at < count; at++)
                {
                    tape.Command(at * 10, "RGET", $"{mark}CMD{at + 1}|L|P01:01|ARM:L|{mark}LOT|{mark}{at + 1}").Answer(at * 10 + 0.1, "RGET", $"{mark}CMD{at + 1}|ACK");
                    if (at != skip) tape.Report(at * 10 + 3, (uint)at, $"{mark}CMD{at + 1}", $"{mark}{at + 1}", $"{mark}LOT");
                }

                return tape;
            }
        }

        [Fact]
        public void 보고의_작업_번호가_다른_명령의_것이면_찾는다()
        {
            using var lab = new Lab();
            TraceComparison result = lab.Compare(Two("FLD-0001", "FLD-0002", false), Two("FLD-0101", "FLD-0102", true));
            Assert.Equal(TraceVerdict.Different, result.Verdict);
            Assert.True(result.Rows.SelectMany(row => row.Differences).All(one => one is { Kind: DifferenceKind.Number, Field: "작업 번호" }), Say(result));

            // 두 보고의 작업 번호가 서로 바뀌었다. 보고끼리만 보면 짝이 맞아 보인다.
            static Tape Two(string one, string other, bool swapped) => new Tape()
                .Command(0, "RPUT", $"{one}|L|ARM:L|P01:01|LOT|GLS-1").Answer(0.1, "RPUT", $"{one}|ACK").Report(1, 1, swapped ? other : one, "GLS-1", "LOT")
                .Command(10, "RPUT", $"{other}|L|ARM:L|P01:02|LOT|GLS-2").Answer(10.1, "RPUT", $"{other}|ACK").Report(11, 2, swapped ? one : other, "GLS-2", "LOT");
        }

        [Fact]
        public void 시험_로그가_먼저_끝나면_빠졌다고_하지_않고_확인_못_함으로_둔다()
        {
            using var lab = new Lab();
            Tape whole = new Tape().Command(0, "RGET", "C1|L|P01:01|ARM:L|LOT|G1").Answer(0.4, "RGET", "C1|ACK").Command(5, "RPUT", "C2|L|ARM:L|ST01|LOT|G1").Answer(5.4, "RPUT", "C2|ACK");
            TraceComparison cut = lab.Compare(whole, new Tape().Command(0, "RGET", "C8|L|P01:01|ARM:L|LOT|G7").Answer(0.4, "RGET", "C8|ACK"));
            Assert.Equal(TraceVerdict.Unknown, cut.Verdict);

            // 뒤에 다른 일이 더 있었으면 지켜본 것이므로 빠진 것이다.
            TraceComparison watched = lab.Compare(whole, new Tape().Command(0, "RGET", "C8|L|P01:01|ARM:L|LOT|G7").Answer(0.4, "RGET", "C8|ACK").Message(30, false, "S1F1 W", 1, string.Empty));
            Assert.Equal(TraceVerdict.Different, watched.Verdict);
        }

        [Fact]
        public void 가려진_본문은_같아_보여도_OK로_세지_않는다()
        {
            using var lab = new Lab();
            Tape tape = new Tape().Message(0, true, "S7F3 W", 1, "<S7F3 본문 마스킹됨>").Message(0.1, false, "S7F4", 1, "<B[1] 0x00>");
            TraceComparison result = lab.Compare(tape, tape);
            Assert.Equal(TraceVerdict.Unknown, result.Verdict);
            Assert.Equal(DifferenceKind.Unread, result.Rows[0].Differences[0].Kind);
        }

        [Fact]
        public void 프로필에_없는_메시지의_다른_값은_확인_못_함이다()
        {
            using var lab = new Lab();
            TraceComparison result = lab.Compare(new Tape().Message(0, true, "S2F31 W", 1, "<A \"1\">").Message(1, false, "S2F32", 1, "<B[1] 0x00>"), new Tape().Message(0, true, "S2F31 W", 1, "<A \"2\">").Message(1, false, "S2F32", 1, "<B[1] 0x00>"));
            Assert.Equal(TraceVerdict.Unknown, result.Verdict);
            Assert.Equal(DifferenceKind.Value, result.Rows[0].Differences[0].Kind);
        }

        [Fact]
        public void 시각을_적은_값은_달라도_된다()
        {
            using var lab = new Lab();
            Assert.Equal(TraceVerdict.Same, lab.Compare(new Tape().Message(0, true, "S2F31 W", 1, "<A \"20261223100000\">"), new Tape().Message(0, true, "S2F31 W", 1, "<A \"20261224113059\">")).Verdict);
        }

        [Fact]
        public void 주기_메시지가_없어지면_주의로_알린다()
        {
            using var lab = new Lab();
            Tape good = Beat(new Tape().Command(0, "RCAN", "C1|CANCEL").Command(60, "RCAN", "C1|CANCEL"));
            TraceComparison result = lab.Compare(good, new Tape().Command(0, "RCAN", "C1|CANCEL").Command(60, "RCAN", "C1|CANCEL"));
            Assert.Equal(TraceVerdict.Same, result.Verdict);
            Assert.Equal(DifferenceKind.Gone, result.Whole.Single().Kind);

            static Tape Beat(Tape tape)
            {
                for (int at = 1; at < 60; at += 5) tape.Message(at, false, "S1F1 W", (uint)at, string.Empty);
                return tape;
            }
        }

        [Fact]
        public void 전혀_다른_로그면_짝을_억지로_맞추지_않는다()
        {
            using var lab = new Lab();
            TraceComparison result = lab.Compare(Many("A"), Many("B"));
            Assert.Equal(TraceVerdict.Unknown, result.Verdict);
            Assert.Empty(result.Rows);

            static Tape Many(string mark)
            {
                var tape = new Tape();
                for (int at = 0; at < 2200; at++) tape.Command(at, "RGET", $"C{at}|L|{mark}{at}|ARM:L|LOT|G");
                return tape;
            }
        }

        [Fact]
        public void 까닭을_적은_차이는_넘기고_몇_건인지_남긴다()
        {
            using var lab = new Lab();
            (CompareRules? rules, string? problem) = CompareRules.Read("{\"accept\":[{\"message\":\"S6F13\",\"field\":\"CEID\",\"base\":\"81\",\"test\":\"82\",\"reason\":\"완료 보고 번호를 바꿈\"}]}", Lab.Profile);
            Assert.Null(problem);
            Tape good = new Job(1, noise: false).Make();
            TraceComparison result = lab.Compare(good, new Job(5) { Defect = "CEID" }.Make(), rules);
            Assert.Equal(TraceVerdict.Same, result.Verdict);
            Assert.Equal(1, result.CountOf(TraceVerdict.Accepted));
            // 적은 값과 다른 차이는 넘기지 않는다.
            Assert.Equal(TraceVerdict.Different, lab.Compare(good, new Job(5) { Defect = "목적지" }.Make(), rules).Verdict);
        }

        [Theory]
        [InlineData("{\"accept\":[{\"message\":\"S6F13\"}]}", "reason")]
        [InlineData("{\"accept\":[{\"reason\":\"그냥\"}]}", "message")]
        [InlineData("{\"accept\":[{\"message\":\"S6F13\",\"reason\":\"x\",\"kind\":\"다름\"}]}", "kind")]
        [InlineData("{\"ignored\":[\"DATAID\"]}", "형식")]
        [InlineData("null", "비어")]
        public void 잘못_적은_규칙은_쓰지_않는다(string json, string word)
        {
            (CompareRules? rules, string? problem) = CompareRules.Read(json, Lab.Profile);
            Assert.Null(rules);
            Assert.Contains(word, problem!, StringComparison.Ordinal);
        }

        internal static string Say(TraceComparison result) => $"{result.Verdict} " + string.Join(" / ", result.Whole.Concat(result.Rows.SelectMany(row => row.Differences)).Select(one => one.Text).Take(8));
    }
}
