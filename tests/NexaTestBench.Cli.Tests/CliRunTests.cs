using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using Xunit;

namespace NexaTestBench.Cli.Tests
{
    /// <summary>명령줄로 A를 시험한다. A는 이 PC 안에서 다른 테스터가 실제 통신으로 흉내 낸다.</summary>
    public sealed class CliRunTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("scenario-cli-").FullName;
        private readonly StringWriter _output = new(), _error = new();
        private readonly CancellationTokenSource _stop = new();

        private string Out => Path.Combine(_folder, "out");
        private string LinkFile => Path.Combine(_folder, "links.json");
        private string Said => $"{_output}\n{_error}";

        public void Dispose()
        {
            _stop.Dispose();
            Directory.Delete(_folder, recursive: true);
        }

        [Fact]
        public async Task An_ok_ends_with_zero_and_leaves_files()
        {
            int code = await PlayAsync(Mirror());
            Assert.True(code == CliRun.AllPassed, Said);
            JsonNode result = Result();
            Assert.Equal((0, "of-a", "pass"), ((int)result["exitCode"]!, (string)result["mode"]!, (string)result["scenarios"]![0]!["result"]!));
            Assert.True(File.Exists(Path.Combine(Out, (string)result["report"]!)));
            Assert.Contains("시험을 시작했습니다", File.ReadAllText(Path.Combine(Out, "links.log")), StringComparison.Ordinal);
            Assert.Contains("13/13", Said, StringComparison.Ordinal);
            // 줄이지 않은 기록. 한 줄에 한 건이라 화면의 글과 달리 본문이 모두 있다.
            string[] wire = File.ReadAllLines(Path.Combine(Out, "wire-P01.jsonl"));
            Assert.Contains("\"scenario\":\"P01\"", wire[0], StringComparison.Ordinal);
            Assert.Contains(wire, line => line.Contains("\"kind\":\"secs\"", StringComparison.Ordinal) && line.Contains("\"sent\":false", StringComparison.Ordinal));

            // 창의 결과 화면이 읽는 것과 같은 기록이다.
            string records = Directory.CreateDirectory(Path.Combine(_folder, "records")).FullName;
            File.Copy(Path.Combine(Out, (string)result["record"]!), Path.Combine(records, "one.json"));
            var book = new RunBook(records);
            Assert.Empty(book.Load(Array.Empty<Profile>()));
            Assert.Equal(RunVerdict.Pass, Assert.Single(Assert.Single(book.Sessions).Runs).Verdict);
        }

        [Fact]
        public void Compare_goes_to_the_log_comparison()
        {
            var run = new CliRun(_output, _error, LinkFile, _stop.Token);
            Assert.Equal(CliRun.AllPassed, run.Start(new[] { "compare", "--help" }));
            Assert.Contains("--base", _output.ToString(), StringComparison.Ordinal);
            Assert.Equal(CliRun.Failed, run.Start(new[] { "compare", "없는.json", "--base", "a", "--test", "b" }));
        }

        [Fact]
        public void Replay_turns_a_log_into_a_profile()
        {
            var run = new CliRun(_output, _error, LinkFile, _stop.Token);
            Assert.Equal(CliRun.AllPassed, run.Start(new[] { "replay", "--help" }));
            Assert.Contains("--save", _output.ToString(), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(false, "not-run")]
        [InlineData(true, "stopped")]
        public async Task An_ng_ends_with_one_and_the_rest_waits_unless_told_to_go_on(bool goOn, string next)
        {
            string wrong = Mirror().Replace("\"size\":3", "\"size\":4", StringComparison.Ordinal);
            // 두 번째 시나리오에는 답할 상대가 없다. 제한 시간도 없으므로 --wait만큼 기다리고 중단한다.
            string two = "{\"id\":\"P02\",\"name\":\"기다리기\",\"goal\":\"상대가 없을 때를 봅니다.\",\"modes\":[\"of-a\"],\"fresh\":true,\"steps\":[{\"t\":0,\"from\":\"a\",\"to\":\"b\",\"sig\":\"Start\",\"on\":true,\"text\":\"신호\",\"expect\":\"켬\"}]}";
            int code = await PlayAsync(With(Mirror(), two), With(wrong, two), goOn ? new[] { "--go-on", "--wait", "2" } : new[] { "--wait", "2" });
            Assert.True(code == CliRun.SomeFailed, Said);
            JsonNode result = Result();
            Assert.Equal("fail", (string)result["scenarios"]![0]!["result"]!);
            Assert.Contains("기대 3, 실제 4", Said, StringComparison.Ordinal);
            Assert.Equal(next, (string)result["scenarios"]![1]!["result"]!);
            Assert.Contains(goOn ? "2초를 기다리고" : "앞의 P01에서 멈췄습니다. 결과: NG", (string)result["scenarios"]![1]!["why"]!, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(false, CliRun.PersonLeft, "unchecked")]
        [InlineData(true, CliRun.SomeFailed, "fail")]
        public async Task Only_what_a_person_must_see_is_left_when_the_rest_is_ok(bool wrong, int expected, string result)
        {
            // 마지막 단계 뒤에 사람이 볼 단계를 붙인다.
            string look = Mirror().TrimEnd();
            int end = look.LastIndexOf("}", look.LastIndexOf(']', look.LastIndexOf(']') - 1), StringComparison.Ordinal) + 1;
            look = look.Insert(end, ",{\"t\":1,\"at\":\"a\",\"label\":\"램프 보기\",\"text\":\"램프가 켜집니다.\",\"ask\":\"켜져 있음\"}");
            int code = await PlayAsync(look, wrong ? look.Replace("\"size\":3", "\"size\":4", StringComparison.Ordinal) : look, Array.Empty<string>());
            Assert.True(code == expected, Said);
            Assert.Equal((expected, result), ((int)Result()["exitCode"]!, (string)Result()["scenarios"]![0]!["result"]!));
        }

        [Theory]
        [InlineData("\"prep\":\"문을 닫으세요.\",\"steps\"", "문을 닫으세요.")]
        [InlineData(null, "명령에 연결되지 않았습니다.")]
        public void What_was_not_tested_is_never_ok(string? work, string why)
        {
            string profile = Mirror().Replace("\"fresh\":true,", string.Empty, StringComparison.Ordinal);
            if (work is not null) profile = profile.Replace("\"steps\"", work, StringComparison.Ordinal);
            UsePorts(profile);
            int code = Start(profile, "--mode", "of-a", "--wait", "0.3");
            Assert.True(code == CliRun.SomeOpen, Said);
            JsonNode scenario = Result()["scenarios"]![0]!;
            Assert.Equal("not-run", (string)scenario["result"]!);
            Assert.Contains(why, (string)scenario["why"]!, StringComparison.Ordinal);
            Assert.Contains(why, File.ReadAllText(Path.Combine(Out, "report.html")), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("indexer.json", "vendor", "--prepared")]
        [InlineData("sample-conveyor.json", "설비 검증", "--go-on")]
        [InlineData("sample-minimal.json", "vendor", "--prepared")]
        public void Real_equipment_is_never_tested(string profile, string mode, string option)
        {
            int code = Start(File.ReadAllText(Path.Combine("profiles", profile)), "--mode", mode, option);
            Assert.Equal(CliRun.Failed, code);
            Assert.Contains("실제 설비에 보내는 시험 방식", Said, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Out));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_log_replay_goes_to_another_computer_only_when_it_is_allowed(bool allowed)
        {
            // A를 시험할 때 테스터는 기다리기만 한다. 접속하는 쪽이 되도록 연결 하나를 뒤집는다.
            string profile = Mirror().Replace("\"id\":\"P01\"", "\"replay\":true,\"id\":\"P01\"", StringComparison.Ordinal).Replace("\"fresh\":true,", string.Empty, StringComparison.Ordinal)
                .Replace("\"id\":\"json\",\"name\":\"작업\",\"client\":\"a\",\"server\":\"b\"", "\"id\":\"json\",\"name\":\"작업\",\"client\":\"b\",\"server\":\"a\"", StringComparison.Ordinal);
            UsePorts(profile);
            JsonNode saved = JsonNode.Parse(File.ReadAllText(LinkFile))!;
            // 문서에 쓰라고 비워 둔 주소라 아무도 답하지 않는다.
            saved["mirror/of-a/json"]!["host"] = "192.0.2.1";
            File.WriteAllText(LinkFile, saved.ToJsonString());
            Assert.Equal(CliRun.SomeOpen, Start(profile, new[] { "--mode", "of-a", "--wait", "0.3" }.Concat(allowed ? new[] { "--allow", "192.0.2.1" } : Array.Empty<string>()).ToArray()));
            string why = (string)Result()["scenarios"]![0]!["why"]!;
            Assert.Contains(allowed ? "연결되지 않았습니다" : "이 PC가 아닙니다(작업 192.0.2.1", why, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Stopping_keeps_the_result()
        {
            string profile = Mirror().Replace("\"limit\":\"5초\"", "\"limit\":\"50초\"", StringComparison.Ordinal);
            UsePorts(profile);
            Task<int> running = Task.Run(() => Start(profile, "--mode", "of-a"));
            for (int turn = 0; turn < 200 && !File.Exists(Path.Combine(Out, "links.log")); turn++) await Task.Delay(50);
            _stop.Cancel();
            Assert.Equal(CliRun.SomeOpen, await running.WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal("stopped", (string)Result()["scenarios"]![0]!["result"]!);
        }

        [Fact]
        public void Earlier_results_are_not_mixed_or_overwritten()
        {
            Directory.CreateDirectory(Out);
            File.WriteAllText(Path.Combine(Out, "result.json"), "앞의 결과");
            Assert.Equal(CliRun.Failed, Start(Mirror(), "--mode", "of-a"));
            Assert.Equal("앞의 결과", File.ReadAllText(Path.Combine(Out, "result.json")));
            Assert.Single(Directory.GetFiles(Out));
        }

        [Theory]
        [InlineData("--mode에 시험 방식을 적으세요: of-a(A를 시험), of-b(B를 시험)")]
        [InlineData("시험 방식 x가 없습니다", "--mode", "x")]
        [InlineData("없는 시나리오입니다: P09", "--mode", "of-a", "--scenario", "P01,P09")]
        [InlineData("모르는 옵션입니다: --moed", "--moed", "of-a")]
        [InlineData("--mode 뒤에 값을 적으세요.", "--mode", "--go-on")]
        [InlineData("--wait에는", "--mode", "of-a", "--wait", "0")]
        [InlineData("프로필은 하나만", "--mode", "of-a", "other.json")]
        public void What_is_written_wrong_is_told_and_nothing_starts(string told, params string[] args)
        {
            Assert.Equal(CliRun.Failed, Start(Mirror(), args));
            Assert.Contains(told, _error.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(Out));
        }

        [Fact]
        public void The_list_shows_what_can_be_tested_without_a_person()
        {
            Assert.Equal(CliRun.AllPassed, Start(File.ReadAllText(Path.Combine("profiles", "indexer.json")), "--list"));
            Assert.Contains("S06 TC가 끊긴 동안의 보고 · 사람이 할 일이 있음", Said, StringComparison.Ordinal);
            Assert.Contains("vendor · 설비 검증 · 실제 설비에 보내므로 명령줄로 시험하지 않음", Said, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Out));
        }

        private static string Mirror() => File.ReadAllText("mirror.json");

        private static string With(string profile, string scenario) => profile[..(profile.LastIndexOf(']'))] + "," + scenario + "]}";

        private JsonNode Result() => JsonNode.Parse(File.ReadAllText(Path.Combine(Out, "result.json")))!;

        private int Start(string profile, params string[] args)
        {
            string path = Path.Combine(_folder, "profile.json");
            File.WriteAllText(path, profile);
            return new CliRun(_output, _error, LinkFile, _stop.Token).Start(new[] { path, "--out", Out }.Concat(args).ToArray());
        }

        /// <summary>창에서 포트를 바꿔 저장한 것과 같은 파일을 만든다.</summary>
        private Dictionary<string, string> UsePorts(string profile)
        {
            ProfileReadResult result = ProfileFile.Read(profile);
            Assert.Empty(result.Problems);
            Profile read = result.Profile!;
            Dictionary<string, string> ports = read.Links.ToDictionary(link => link.Id, _ => FreePort());
            var saved = new JsonObject();
            foreach ((string link, string port) in ports) saved[$"{read.Id}/of-a/{link}"] = new JsonObject { ["port"] = port };
            File.WriteAllText(LinkFile, saved.ToJsonString());
            return ports;
        }

        private Task<int> PlayAsync(string profile) => PlayAsync(profile, profile, Array.Empty<string>());

        /// <summary>명령줄은 B를 맡아 A를 시험하고, 다른 테스터가 A를 맡아 첫 시나리오에 답한다.</summary>
        private async Task<int> PlayAsync(string profile, string other, string[] args)
        {
            Dictionary<string, string> ports = UsePorts(profile);
            Task<int> tested = Task.Run(() => Start(profile, new[] { "--mode", "of-a" }.Concat(args).ToArray()));
            Profile played = ProfileFile.Read(other).Profile!;
            await Task.Run(() =>
            {
                var thread = new OneThread();
                return thread.Run(async () =>
                {
                    var desk = new LinkDesk(new LinkChanges(Path.Combine(_folder, "other.json")), action => thread.Post(_ => action(), null));
                    TestMode mode = played.Modes.Single(item => item.Id == "of-b");
                    foreach (LinkItem item in desk.ItemsOf(played, mode)) item.Setup.Set(LinkSetup.PortField, ports[item.Setup.Link.Id]);
                    var run = new ScenarioRun(desk, new ScenarioPlan(played, mode, played.Scenarios[0])) { IsConfirmed = true };
                    Task<RunRecord> running = run.RunAsync();
                    await Task.WhenAny(running, tested);
                    run.Stop();
                    await running;
                    // 마지막에 보낸 것을 상대가 받을 때까지 연결을 둔다.
                    if (args.Length == 0) await tested;
                    await desk.DisposeAsync();
                    return 0;
                });
            });
            return await tested.WaitAsync(TimeSpan.FromSeconds(60));
        }

        private static string FreePort()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            return ((IPEndPoint)probe.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
