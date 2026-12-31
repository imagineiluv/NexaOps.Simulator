using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Traces.Tests
{
    public sealed class CommandTests
    {
        private static readonly string Profile = Path.Combine(AppContext.BaseDirectory, "indexer.json");

        private static (int Code, string Out, string Error) Run(params string[] args)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            int code = new CompareCommand(output, error, "NexaTestBench.Console") { Zone = TimeZoneInfo.Utc }.Run(args);
            return (code, output.ToString(), error.ToString());
        }

        [Theory]
        [InlineData(null, CompareCommand.Same)]
        [InlineData("빠짐", CompareCommand.Different)]
        public void 결과를_종료_코드와_파일로_남긴다(string? defect, int code)
        {
            using var lab = new Lab();
            string one = lab.Write("base", new Job(1, noise: false).Make()), other = lab.Write("test", new Job(4) { Defect = defect }.Make()), folder = Path.Combine(lab.Root, "out");
            (int actual, string output, string error) = Run(Profile, "--base", one, "--test", other, "--out", folder);
            Assert.True(actual == code, output + error);
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "compare.json")));
            Assert.Equal(code, json.RootElement.GetProperty("exitCode").GetInt32());
            string html = File.ReadAllText(Path.Combine(folder, "compare.html"));
            Assert.Contains(defect is null ? "OK" : "GLS-0006", html, StringComparison.Ordinal);
            Assert.DoesNotContain("http", html, StringComparison.Ordinal);
            // 앞의 결과와 섞이면 어느 비교의 것인지 알 수 없다.
            Assert.Equal(CompareCommand.Failed, Run(Profile, "--base", one, "--test", other, "--out", folder).Code);
        }

        [Fact]
        public void 두_로그에_없는_연결은_비교하지_않았다고_적는다()
        {
            using var lab = new Lab();
            string one = lab.Write("base", new Tape().Command(0, "RCAN", "C1|CANCEL")), other = lab.Write("test", new Tape().Command(0, "RCAN", "C1|CANCEL")), folder = Path.Combine(lab.Root, "out");
            (int code, string output, _) = Run(Profile, "--base", one, "--test", other, "--out", folder);
            Assert.Equal(CompareCommand.Same, code);
            const string Silent = "설비 신호(Mitsubishi MC 3E), 상위 보고(HSMS). 두 로그에 기록 없음.";
            Assert.Contains($"비교하지 않음: {Silent}", output, StringComparison.Ordinal);
            Assert.Contains(Silent, File.ReadAllText(Path.Combine(folder, "compare.html")), StringComparison.Ordinal);
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "compare.json")));
            Assert.Equal(new string?[] { "plc", "tc" }, json.RootElement.GetProperty("notCompared").EnumerateArray().Select(link => link.GetProperty("id").GetString()));
        }

        [Fact]
        public void 한쪽에라도_기록이_있으면_비교한다()
        {
            using var lab = new Lab();
            Tape Command() => new Tape().Command(0, "RCAN", "C1|CANCEL").Signal(3, "SendAble", true);
            TraceComparison result = lab.Compare(Command().Report(2, 1, "W1", "G1", "L1"), Command());
            Assert.Empty(result.NotCompared);
            Assert.Equal(TraceVerdict.Different, result.Verdict);
        }

        [Fact]
        public void 주기_메시지만_있는_연결도_비교하지_않은_것이다()
        {
            using var lab = new Lab();
            Tape Beat() => new Tape().Command(0, "RCAN", "C1|CANCEL").Signal(1, "SendAble", true).Message(2, false, "S1F1 W", 1, string.Empty);
            Assert.Equal("tc", Assert.Single(lab.Compare(Beat(), Beat()).NotCompared).Id);
        }

        [Fact]
        public void 볼_시간을_좁힌다()
        {
            using var lab = new Lab();
            string one = lab.Write("base", new Tape().Command(0, "RCAN", "C1|CANCEL").Command(100, "RCAN", "C2|CANCEL")), other = lab.Write("test", new Tape().Command(100, "RCAN", "C2|CANCEL"));
            Assert.Equal(CompareCommand.Unknown, Run(Profile, "--base", one, "--test", other).Code);
            Assert.Equal(CompareCommand.Same, Run(Profile, "--base", one, "--test", other, "--base-since", "2026-12-23 01:01").Code);
        }

        [Fact]
        public void 로그의_글이_보고서의_태그가_되지_않는다()
        {
            using var lab = new Lab();
            string one = lab.Write("base", new Tape().Command(0, "RCAN", "C1|CANCEL")), other = lab.Write("test", new Tape().Command(0, "RCAN", "C1|<script>")), folder = Path.Combine(lab.Root, "out");
            Assert.Equal(CompareCommand.Different, Run(Profile, "--base", one, "--test", other, "--out", folder).Code);
            Assert.DoesNotContain("<script>", File.ReadAllText(Path.Combine(folder, "compare.html")), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("프로필 파일을")]
        [InlineData("--base와", "P")]
        [InlineData("모르는 옵션", "P", "--bose", "x")]
        [InlineData("값을 적으세요", "P", "--base", "--test")]
        [InlineData("프로필을 열지", "없는.json", "--base", "a", "--test", "b")]
        [InlineData("시험 방식", "P", "--base", "a", "--test", "b", "--mode", "x")]
        [InlineData("시각을 읽을", "P", "--base", "a", "--test", "b", "--base-since", "언젠가")]
        [InlineData("target", "P", "--base", "a", "--test", "b", "--logged-by", "me")]
        [InlineData("한 번만", "P", "--base", "a", "--test", "b", "--mode", "all", "--mode", "all")]
        public void 잘못_적으면_비교하지_않고_까닭을_적는다(string word, params string[] args)
        {
            (int code, _, string error) = Run(args.Select(arg => arg == "P" ? Profile : arg).ToArray());
            Assert.Equal(CompareCommand.Failed, code);
            Assert.Contains(word, error, StringComparison.Ordinal);
        }

        [Fact]
        public void 로그가_없으면_OK가_아니라_확인_못_함이다() => Assert.Equal(CompareCommand.Unknown, Run(Profile, "--base", "/없음/a", "--test", "/없음/b").Code);
    }

    public sealed class ReplayCommandTests
    {
        private static readonly string Profile = Path.Combine(AppContext.BaseDirectory, "indexer.json");

        private static (int Code, string Said) Run(params string[] args)
        {
            using var said = new StringWriter();
            return (new ReplayCommand(said, said, "NexaTestBench.Console") { Zone = TimeZoneInfo.Utc }.Run(args), said.ToString());
        }

        [Fact]
        public void 저장한_프로필을_다시_열_수_있다()
        {
            using var lab = new Lab();
            string log = lab.Write("log", new Job(3) { Glasses = 2 }.Make()), file = Path.Combine(lab.Root, "new.json");
            (int code, string said) = Run(Profile, "--log", log, "--save", file, "--id", "R07", "--name", "느린 보고");
            Assert.True(code == ReplayCommand.Made, said);
            Assert.Equal("느린 보고", NexaTestBench.Core.ProfileFile.Open(file).Profile!.Scenarios[^1].Name);
            // 있는 파일은 원래 프로필일 수 있다.
            Assert.Equal(ReplayCommand.Failed, Run(Profile, "--log", log, "--save", file).Code);
        }

        [Fact]
        public void 상대의_메시지가_빠지면_종료_코드로_알린다()
        {
            using var lab = new Lab();
            string log = lab.Write("log", new Tape().Message(0, false, "S7F3 W", 1, "<S7F3 본문 마스킹됨>").Command(1, "RCAN", "C1|CANCEL"));
            (int code, string said) = Run(Profile, "--log", log, "--save", Path.Combine(lab.Root, "new.json"));
            Assert.Equal(ReplayCommand.Partly, code);
            Assert.Contains("S7F3", said, StringComparison.Ordinal);
        }

        [Fact]
        public void 적은_시각_바로_앞의_상태_사본에서_시작한다()
        {
            using var lab = new Lab();
            string log = lab.Write("log", new Tape().Command(1, "RCAN", "C1|CANCEL").Command(11, "RCAN", "C2|CANCEL").Command(21, "RCAN", "C3|CANCEL")), file = Path.Combine(lab.Root, "new.json");
            foreach (int second in (int[])new[] { 0, 10, 20 }) File.WriteAllText(State(log, second), $"상태 {second}");
            File.WriteAllText(Path.Combine(log, "state-mine.db"), "이름이 다른 파일");

            (int code, string said) = Run(Profile, "--log", log, "--save", file, "--from-state", Lab.Start.AddSeconds(15).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", null));

            Assert.True(code == ReplayCommand.Made, said);
            string state = Path.Combine(lab.Root, "new.state.db");
            Assert.Equal("상태 10", File.ReadAllText(state));
            Assert.Equal("상태 10", File.ReadAllText(State(log, 10)));
            NexaTestBench.Core.Profile made = NexaTestBench.Core.ProfileFile.Open(file).Profile!;
            NexaTestBench.Core.Scenario scenario = made.Scenarios[^1];
            Assert.Contains($"{state} Indexer는 --state-db", scenario.Prep!.For(made.Modes.First(mode => mode.Id == "all")), StringComparison.Ordinal);
            Assert.Equal(new[] { "C2|CANCEL", "C3|CANCEL" }, scenario.Steps.Where(step => step.Message == "RCAN").Select(step => step.Frame!.Body));
            Assert.Contains("다시 복사", said, StringComparison.Ordinal);
            Assert.Contains("온라인이었는지 로그에서 찾지 못함", said, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void 상태_사본에서_시작하면_앞의_온라인_요청을_맨_먼저_보낸다(bool offlineAgain)
        {
            using var lab = new Lab();
            Tape tape = new Tape().Message(1, false, "S1F17 W", 1, "<L[2] <A \"IDX\"> <U1[1] 3>>").Message(1.1, true, "S1F18", 1, "<L[3] <A \"IDX\"> <U1[1] 3> <U1[1] 0>>").Command(11, "RCAN", "C1|CANCEL");
            if (offlineAgain) tape.Message(2, false, "S1F15 W", 2, string.Empty).Message(2.1, true, "S1F16", 2, "<B[1] 0x00>");
            string log = lab.Write("log", tape), file = Path.Combine(lab.Root, "new.json");
            File.WriteAllText(State(log, 10), "상태");

            (int code, string said) = Run(Profile, "--log", log, "--save", file, "--from-state", "2030-01-01");

            Assert.True(code == ReplayCommand.Made, said);
            NexaTestBench.Core.Step[] steps = NexaTestBench.Core.ProfileFile.Open(file).Profile!.Scenarios[^1].Steps.Where(step => step.Message is not null).ToArray();
            Assert.Equal(offlineAgain ? new string?[] { "RCAN" } : new string?[] { "S1F17", "S1F18", "RCAN" }, steps.Select(step => step.Message));
            Assert.Equal(offlineAgain, said.Contains("온라인이었는지 로그에서 찾지 못함", StringComparison.Ordinal));
            // 로그에서는 0(수락)이었어도 다시 켠 시험 대상은 1(이미 온라인)로 답할 수 있다.
            if (!offlineAgain) Assert.Equal(new[] { "0", "1" }, System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!["scenarios"]!.AsArray()[^1]!["steps"]!.AsArray()
                .Single(step => (string?)step!["msg"] == "S1F18")!["items"]!.AsArray().Single(item => (string?)item![0] == "ONLACK")!.AsArray().Skip(1).Select(value => (string)value!).Order());
        }

        [Theory]
        [InlineData("상태 사본이 없습니다", false, "--from-state", "2030-01-01")]
        [InlineData("가장 이른 사본", true, "--from-state", "2020-01-01")]
        [InlineData("함께 적을 수 없습니다", true, "--from-state", "2030-01-01", "--since", "2020-01-01")]
        [InlineData("재생할 메시지", true, "--from-state", "2030-01-01")]
        public void 상태_사본에서_시작하지_못하면_아무_파일도_만들지_않는다(string word, bool copied, params string[] args)
        {
            using var lab = new Lab();
            string log = lab.Write("log", new Tape().Command(1, "RCAN", "C1|CANCEL")), file = Path.Combine(lab.Root, "x.json");
            if (copied) File.WriteAllText(State(log, 60), "상태");
            (int code, string said) = Run(new[] { Profile, "--log", log, "--save", file }.Concat(args).ToArray());
            Assert.Equal(ReplayCommand.Failed, code);
            Assert.Contains(word, said, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(lab.Root, "x.*"));
        }

        [Fact]
        public void 있는_상태_파일에는_쓰지_않는다()
        {
            using var lab = new Lab();
            string log = lab.Write("log", new Tape().Command(1, "RCAN", "C1|CANCEL")), state = Path.Combine(lab.Root, "x.state.db");
            File.WriteAllText(State(log, 0), "새 상태");
            File.WriteAllText(state, "쓰던 상태");
            Assert.Equal(ReplayCommand.Failed, Run(Profile, "--log", log, "--save", Path.Combine(lab.Root, "x.json"), "--from-state", "2030-01-01").Code);
            Assert.Equal("쓰던 상태", File.ReadAllText(state));
            Assert.False(File.Exists(Path.Combine(lab.Root, "x.json")));
        }

        private static string State(string log, int second) => Path.Combine(log, $"state-{Lab.Start.AddSeconds(second).UtcDateTime:yyyyMMdd'T'HHmmssfff'Z'}.db");

        [Theory]
        [InlineData("--log와")]
        [InlineData("실제 설비", "--log", "LOG", "--save", "x.json", "--mode", "vendor")]
        [InlineData("이미 있음", "--log", "LOG", "--save", "x.json", "--id", "S01")]
        [InlineData("재생할 메시지", "--log", "LOG", "--save", "x.json", "--since", "2030-01-01")]
        public void 바꾸지_못하면_파일을_만들지_않는다(string word, params string[] args)
        {
            using var lab = new Lab();
            string log = lab.Write("log", new Tape().Command(1, "RCAN", "C1|CANCEL")), file = Path.Combine(lab.Root, "x.json");
            (int code, string said) = Run(new[] { Profile }.Concat(args.Select(arg => arg switch { "LOG" => log, "x.json" => file, _ => arg })).ToArray());
            Assert.Equal(ReplayCommand.Failed, code);
            Assert.Contains(word, said, StringComparison.Ordinal);
            Assert.False(File.Exists(file), said);
        }
    }
}
