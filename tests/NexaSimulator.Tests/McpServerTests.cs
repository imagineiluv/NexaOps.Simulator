using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Common.Mcp;
using NexaSimulator.Configuration;
using NexaSimulator.Mcp;
using NexaSimulator.Runtime;
using NexaSimulator.Scenarios;
using NexaSimulator.Secs;
using NexaSimulator.Testing;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary><c>--mcp</c>: 에이전트가 부르는 stdio MCP 도구, 그리고 클라이언트 대신 붙는 상대(<c>--partner</c>).</summary>
    public sealed class McpServerTests
    {
        [Fact]
        public void Options_take_mcp_only_with_a_settings_file_and_partner_only_when_links_run()
        {
            Assert.True(HeadlessOptions.Parse(new[] { "simulator.yaml", "--mcp" }).Mcp);
            Assert.Contains("설정 파일", Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "--mcp" })).Message);
            Assert.Contains("--check는 --mcp", Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "simulator.yaml", "--mcp", "--check" })).Message);
            Assert.Contains("--mcp는 --smd-from-log", Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "--smd-from-log", "a.log", "--mcp" })).Message);
            Assert.True(HeadlessOptions.Parse(new[] { "simulator.yaml", "--expect", "a.expect.yaml", "--partner" }).Partner);
            Assert.True(HeadlessOptions.Parse(new[] { "simulator.yaml", "--run", "A", "--partner" }).Partner);
            Assert.Contains("--partner는 --check", Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "simulator.yaml", "--check", "--partner" })).Message);
            Assert.Contains("--mcp ", HeadlessOptions.Usage);
            Assert.Contains("--partner ", HeadlessOptions.Usage);
        }

        /// <summary>MCP에는 확인할 사람이 없다. 이 PC 밖의 주소면 접속하지 않고, 까닭을 알린다. 192.0.2.7은 문서용 주소다.</summary>
        [Fact]
        public async Task The_tools_do_not_connect_outside_this_pc_and_say_which_ones_reach_a_peer()
        {
            using var folder = new ExampleFolder();
            folder.Write("simulator.yaml", "secs:\n  - { name: HOST, role: host, mode: active, address: 192.0.2.7, port: 5000, smdFile: example.smd }\nlogs:\n  enabled: false\n");
            folder.Write("start.expect.yaml", "secs:\n  - send: S2F41_Start\n");
            await using var mcp = new Harness(folder.Settings);

            var (start, startIsError) = await mcp.CallAsync("sim_start");
            Assert.True(startIsError, start);
            Assert.Contains("이 PC 밖(192.0.2.7:5000)이라 접속하지 않았다.", start);
            Assert.True((await mcp.CallAsync("sim_send", new JsonObject { ["message"] = "S2F41_Start" })).IsError);
            var (expect, _) = await mcp.CallAsync("sim_expect", new JsonObject { ["file"] = "start.expect.yaml", ["partner"] = false });
            Assert.Contains("이 PC 밖(192.0.2.7:5000)이라 접속하지 않았다.", expect);

            var tools = ((JsonArray)(await mcp.RequestAsync("tools/list"))["result"]!["tools"]!).Cast<JsonObject>().ToList();
            foreach (var hint in new[] { "destructiveHint", "openWorldHint" })
                Assert.Equal(new[] { "sim_expect", "sim_start", "sim_send", "sim_run" }, tools.Where(t => (bool)t["annotations"]![hint]!).Select(t => (string?)t["name"]));
        }

        [Fact]
        public async Task Initialize_names_the_product_and_lists_the_tools()
        {
            using var folder = new ExampleFolder();
            await using var mcp = new Harness(folder.Settings);

            var init = await mcp.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = McpServer.LatestProtocolVersion });
            Assert.Equal("NexaSimulator", (string?)init["result"]!["serverInfo"]!["name"]);
            Assert.Contains("일하는 순서", (string?)init["result"]!["instructions"]);
            var tools = ((JsonArray)(await mcp.RequestAsync("tools/list"))["result"]!["tools"]!).Cast<JsonObject>().ToList();
            Assert.Equal(new[] { "sim_links", "sim_messages", "sim_guide", "sim_check", "sim_expect", "sim_start", "sim_stop", "sim_send", "sim_run", "sim_log" }, tools.Select(t => (string?)t["name"]));
            Assert.Equal(new[] { "sim_links", "sim_messages", "sim_guide", "sim_check", "sim_log" },
                tools.Where(t => (bool)t["annotations"]!["readOnlyHint"]!).Select(t => (string?)t["name"]));
            // 도구 설명은 요청마다 컨텍스트를 쓴다.
            Assert.All(tools, t => Assert.True(((string?)t["description"])!.Length < 400, (string?)t["name"] + " 설명이 길다"));
        }

        /// <summary>빈 폴더에서도 시작한다. 쓰는 법대로 쓴 파일은 바로 읽힌다.</summary>
        [Fact]
        public async Task A_folder_without_settings_can_be_filled_by_following_the_guide()
        {
            using var folder = new ExampleFolder(empty: true);
            await using var mcp = new Harness(folder.Settings);

            foreach (var tool in new[] { "sim_links", "sim_messages", "sim_check", "sim_start" })
            {
                var (missing, isError) = await mcp.CallAsync(tool);
                Assert.True(isError, tool);
                Assert.Contains("설정 파일이 아직 없다: " + folder.Settings, missing);
                Assert.Contains("sim_guide {\"part\": \"settings\"}", missing);
            }

            var (settings, _) = await mcp.CallAsync("sim_guide", new JsonObject { ["part"] = "settings" });
            var (smd, _) = await mcp.CallAsync("sim_guide", new JsonObject { ["part"] = "smd" });
            folder.Write("simulator.yaml", Example(settings, "secs:"));
            folder.Write("equipment.smd", Example(smd, "<?xml"));
            var (links, linksIsError) = await mcp.CallAsync("sim_links");
            Assert.False(linksIsError, links);
            Assert.Contains("연결 EQ01: 장비(equipment), passive로 127.0.0.1:5000에서 기다린다", links);
            Assert.Contains("SMD equipment.smd (메시지 1개", links);
            Assert.Contains("시나리오 폴더 scenarios (아직 없다", links);
            Assert.Empty(SmdLint.Check(SmdFile.Load(Path.Combine(folder.Path, "equipment.smd"))).Where(p => !p.IsNote));
        }

        /// <summary>모델은 예를 그대로 베낀다. 예가 틀리면 틀린 파일이 나온다.</summary>
        [Fact]
        public async Task The_scenario_and_expectation_in_the_guide_run_as_written()
        {
            using var folder = new ExampleFolder();
            await using var mcp = new Harness(folder.Settings);
            var (scenario, _) = await mcp.CallAsync("sim_guide");
            Assert.Empty(Scenario.Parse(Example(scenario, "name:")).Problems(SmdFile.Load(TestSupport.Sample("secs", "example.smd"))).Select(p => p.ToString()));

            var (expect, _) = await mcp.CallAsync("sim_guide", new JsonObject { ["part"] = "expect" });
            folder.Write("guide.expect.yaml", Example(expect, "name:"));
            var (result, isError) = await mcp.CallAsync("sim_expect", new JsonObject { ["file"] = "guide.expect.yaml" });
            Assert.False(isError, result);
            Assert.StartsWith("종료 코드 0: 정상", result);
            Assert.Contains("통과: SECS 단계 (3/3)", result);
            Assert.DoesNotContain("Ctrl+C", result);
        }

        [Fact]
        public async Task Messages_are_found_by_name_number_or_item_and_one_match_shows_the_body()
        {
            using var folder = new ExampleFolder();
            await using var mcp = new Harness(folder.Settings);
            async Task<string> FindAsync(string query)
            {
                var (text, isError) = await mcp.CallAsync("sim_messages", new JsonObject { ["query"] = query });
                Assert.False(isError, text);
                return text;
            }

            Assert.Contains("메시지 16개", await FindAsync(string.Empty));
            var lot = await FindAsync("lot started");
            Assert.StartsWith("S6F11_LotStarted  S6F11 W  장비가 보낸다", lot);
            Assert.Contains("LOTID=<A [6] \"LOT001\">", lot);
            Assert.Contains("답: S6F12_EventReportAck", lot);
            Assert.Contains("2개", await FindAsync("S6F11"));
            Assert.Contains("맞는 메시지가 없다", await FindAsync("S6F1"));

            // 원격 명령의 값은 짝의 이름으로 찾고 적는다.
            Assert.Contains("S2F41_Start  S2F41 W  호스트가 보낸다", await FindAsync("RECIPE"));
            Assert.Contains("set에 적는 항목 이름: RCMD, LOTID, RECIPE", await FindAsync("S2F41_Start"));
        }

        [Fact]
        public async Task Check_reads_the_files_again_at_every_call()
        {
            using var folder = new ExampleFolder();
            await using var mcp = new Harness(folder.Settings);
            Assert.EndsWith("종료 코드 0: 정상", (await mcp.CallAsync("sim_check")).Text);

            folder.Write(@"scenarios\new.scenario.yaml", "name: 새 것\nsteps:\n  - send: S6F11_LotStart\n");
            var (bad, _) = await mcp.CallAsync("sim_check");
            Assert.Contains("S6F11_LotStart", bad);
            Assert.EndsWith("종료 코드 2: 설정·SMD·기대 파일 오류", bad);
            Assert.Contains("새 것 (new.scenario.yaml) · 시작 manual (고칠 곳 1개. sim_check)", (await mcp.CallAsync("sim_links")).Text);

            folder.Write(@"scenarios\new.scenario.yaml", "name: 새 것\nsteps:\n  - send: S6F11_LotStarted\n");
            Assert.EndsWith("종료 코드 0: 정상", (await mcp.CallAsync("sim_check")).Text);
        }

        [Fact]
        public async Task A_failed_expectation_says_why_and_a_broken_file_comes_back_with_the_guide()
        {
            using var folder = new ExampleFolder();
            await using var mcp = new Harness(folder.Settings);
            folder.Write("late.expect.yaml", "name: 오지 않는 이벤트\ntimeout: 20s\nsecs:\n  - wait: connected\n  - link: EQ01-partner\n    receive: S6F11_LotEnded\n    within: 300ms\n");
            var (failed, failedIsError) = await mcp.CallAsync("sim_expect", new JsonObject { ["file"] = "late.expect.yaml" });
            Assert.False(failedIsError);
            Assert.StartsWith("종료 코드 4: 실패한 단계가 있다", failed);
            Assert.Contains("S6F11_LotEnded", failed);
            Assert.Contains("verbose: true", failed);

            folder.Write("broken.expect.yaml", "name: 틀린 것\nsteps:\n  - send: S6F11_LotStarted\n");
            var (broken, brokenIsError) = await mcp.CallAsync("sim_expect", new JsonObject { ["file"] = "broken.expect.yaml" });
            Assert.True(brokenIsError);
            Assert.Contains("link: EQ01-partner", broken);

            // 예의 연결 이름은 이 설정의 이름으로 바꾼다.
            folder.Write("simulator.yaml", File.ReadAllText(folder.Settings).Replace("EQ01", "LINE7"));
            Assert.Contains("link: LINE7-partner", (await mcp.CallAsync("sim_guide", new JsonObject { ["part"] = "expect" })).Text);
        }

        [Fact]
        public async Task Started_links_send_run_and_log_until_they_are_stopped()
        {
            using var folder = new ExampleFolder();
            await using var mcp = new Harness(folder.Settings);
            var (early, earlyIsError) = await mcp.CallAsync("sim_send", new JsonObject { ["message"] = "S6F11_LotStarted" });
            Assert.True(earlyIsError);
            Assert.Contains("sim_start를 먼저", early);

            var (started, startedIsError) = await mcp.CallAsync("sim_start", new JsonObject { ["partner"] = true });
            Assert.False(startedIsError, started);
            Assert.Contains("EQ01-partner: 붙어 있다", started);
            Assert.Contains("이미 띄워 두었다", (await mcp.CallAsync("sim_start")).Text);

            // 값 묶음을 글로 보내도 받는다. 작은 모델이 그렇게 보낸다.
            var (sent, sentIsError) = await mcp.CallAsync("sim_send", new JsonObject { ["message"] = "S6F11_LotStarted", ["set"] = "{\"LOTID\": \"LOT9\"}" });
            Assert.False(sentIsError, sent);
            Assert.Contains("<A [4] \"LOT9\">", sent);
            Assert.Contains("답 S6F12", sent);
            var (plain, _) = await mcp.CallAsync("sim_send", new JsonObject { ["stream"] = 1, ["function"] = 1, ["link"] = "EQ01-partner" });
            Assert.Contains("답 S1F2", plain);
            var (unknown, unknownIsError) = await mcp.CallAsync("sim_send", new JsonObject { ["message"] = "LotStart" });
            Assert.True(unknownIsError);
            Assert.Contains("비슷한 것: S6F11_LotStarted", unknown);

            // 상대가 보낸 명령을 받아 저절로 시작한 시나리오.
            var (command, commandIsError) = await mcp.CallAsync("sim_send", new JsonObject { ["message"] = "S2F41_Start", ["link"] = "EQ01-partner", ["set"] = new JsonObject { ["LOTID"] = "LOT77" } });
            Assert.False(commandIsError, command);
            await TestSupport.EventuallyAsync(async () => (await mcp.CallAsync("sim_log", new JsonObject { ["link"] = "EQ01", ["max"] = 500 })).Text,
                text => text.Contains("보냄 S6F11 W S6F11_LotStarted") && text.Contains("\"LOT77\"") && text.Contains("시나리오 LOT 진행 끝"), "받은 LOTID로 이벤트를 보내야 한다", 15000);

            var (run, runIsError) = await mcp.CallAsync("sim_run", new JsonObject { ["scenario"] = "연결 확인" });
            Assert.False(runIsError, run);
            Assert.StartsWith("시나리오 연결 확인: 끝까지 했다", run);
            Assert.Contains("있는 시나리오: ", (await mcp.CallAsync("sim_run", new JsonObject { ["scenario"] = "없는 것" })).Text);

            folder.Write(@"scenarios\alive.scenario.yaml", File.ReadAllText(Path.Combine(folder.Path, "scenarios", "alive.scenario.yaml")) + "\n");
            Assert.Contains(@"띄운 뒤에 바뀐 파일이 있다: scenarios\alive.scenario.yaml", (await mcp.CallAsync("sim_send", new JsonObject { ["message"] = "S5F1_AlarmReport" })).Text);
            Assert.Equal("닫았다.", (await mcp.CallAsync("sim_stop")).Text);
            Assert.Equal("띄운 연결이 없다.", (await mcp.CallAsync("sim_stop")).Text);
            Assert.False(Directory.Exists(Path.Combine(folder.Path, "logs")), "상대를 같이 띄운 시험은 기록 파일을 남기지 않는다");
        }

        [Fact]
        public void A_partner_is_the_other_side_on_a_free_port_and_the_settings_stay_as_they_were()
        {
            var settings = SimulatorSettings.Parse(
                "secs:\n  - name: EQ01\n    role: equipment\n    mode: passive\n    address: 0.0.0.0\n    port: 5000\n    autoReply: marked\n    scenarioFolder: scenarios\n" +
                "  - name: HOST\n    role: host\n    mode: active\n    address: 10.0.0.1\n    port: 5001\n    sendS1F13: true\n  - name: OFF\n    port: 5002\n    enabled: false\n");
            var paired = PartnerLinks.Add(settings);
            Assert.Equal(new[] { "EQ01", "HOST", "OFF" }, settings.Secs.Select(s => s.Name));
            Assert.Equal((5000, "0.0.0.0", false), (settings.Secs[0].Port, settings.Secs[0].Address, settings.Secs[0].IsPartner));

            SecsLinkSettings Link(string name) => paired.Secs.Single(s => s.Name == name);
            Assert.Equal(("host", "active", "all"), (Link("EQ01-partner").Role, Link("EQ01-partner").Mode, Link("EQ01-partner").AutoReply));
            Assert.Equal(("equipment", "passive"), (Link("HOST-partner").Role, Link("HOST-partner").Mode));
            Assert.Equal("marked", Link("EQ01").AutoReply);
            Assert.Null(Link("EQ01-partner").ScenarioFolder);
            Assert.True(Link("HOST").SendS1F13);
            Assert.False(Link("HOST-partner").SendS1F13);
            Assert.DoesNotContain(paired.Secs, s => s.Name == "OFF-partner");
            foreach (var name in new[] { "EQ01", "HOST" })
            {
                Assert.Equal(("127.0.0.1", Link(name).Port), (Link(name + "-partner").Address, Link(name + "-partner").Port));
                Assert.Equal("127.0.0.1", Link(name).Address);
                Assert.True(paired.Secs.FindIndex(s => s.Port == Link(name).Port && s.Listens) < paired.Secs.FindIndex(s => s.Port == Link(name).Port && !s.Listens), "포트를 여는 쪽이 먼저다");
            }

            Assert.NotEqual(Link("EQ01").Port, Link("HOST").Port);
            Assert.False(paired.Logs!.Enabled);
        }

        /// <summary>포트를 연 쪽은 접속한 쪽보다 조금 먼저 붙는다. 한쪽만 보고 넘어가면 상대가 바로 보낼 때 "연결 안 됨"이 된다.</summary>
        [Fact]
        public async Task A_link_with_a_partner_is_ready_only_when_both_sides_are_connected()
        {
            var settings = SimulatorSettings.Parse(
                "secs:\n  - name: EQ01\n    role: equipment\n    mode: passive\n    port: 5000\n  - name: HOST\n    role: host\n    mode: active\n    port: 5001\n");
            for (var i = 0; i < 15; i++)
            {
                await using var host = SimulatorHost.Start(PartnerLinks.Add(settings));
                var links = host.Secs.ToDictionary(s => s.Name, s => s.Link!);
                foreach (var name in new[] { "EQ01", "HOST" })
                {
                    var (link, partner) = (links[name], links[name + PartnerLinks.Suffix]);
                    Assert.True(SpinWait.SpinUntil(() => link.IsReady, TimeSpan.FromSeconds(10)), name + ": " + link.StateText);
                    Assert.True(link.IsConnected && partner.IsConnected && partner.IsReady, name + ": " + link.StateText + " / " + partner.StateText);
                }
            }
        }

        /// <summary>콘솔에서도 클라이언트 없이 끝까지 돈다. link를 적지 않은 단계는 상대가 아니라 설정의 연결이다.</summary>
        [Fact]
        public async Task The_console_tests_and_runs_a_scenario_without_a_client()
        {
            using var folder = new ExampleFolder();
            async Task<(int Code, string Output)> RunAsync(params string[] args)
            {
                var output = new StringWriter();
                var code = await HeadlessRunner.RunAsync(HeadlessOptions.Parse(new[] { folder.Settings, "--partner", "--seconds", "30" }.Concat(args).ToArray()), TextWriter.Synchronized(output), CancellationToken.None);
                return (code, output.ToString());
            }

            var expect = RunAsync("--expect", Path.Combine(folder.Path, "simulator.expect.yaml"));
            var run = RunAsync("--run", "연결 확인");
            var (expectCode, expectOutput) = await expect;
            Assert.True(expectCode == HeadlessExitCode.Ok, expectOutput);
            Assert.Contains("[EQ01] 통과: SECS 단계 (3/3)", expectOutput);
            Assert.Contains("[EQ01-partner] 상대 · 호스트 · 접속할 곳 127.0.0.1:", expectOutput);
            var (runCode, runOutput) = await run;
            Assert.True(runCode == HeadlessExitCode.Ok, runOutput);
            Assert.Contains("[EQ01] 시나리오 연결 확인 끝", runOutput);
        }

        /// <summary>쓰는 법의 글에서 예만: <paramref name="first"/>로 시작하는 줄부터 설명("- "로 시작하는 줄) 앞까지.</summary>
        private static string Example(string guide, string first) =>
            string.Join("\n", guide.Split('\n').SkipWhile(l => !l.StartsWith(first, StringComparison.Ordinal)).TakeWhile(l => !l.StartsWith("- ", StringComparison.Ordinal))) + "\n";

        /// <summary>예제(samples\secs)를 옮긴 임시 폴더.</summary>
        private sealed class ExampleFolder : IDisposable
        {
            public ExampleFolder(bool empty = false)
            {
                Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nexasim-mcp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(System.IO.Path.Combine(Path, "scenarios"));
                if (empty)
                {
                    Directory.Delete(System.IO.Path.Combine(Path, "scenarios"));
                    return;
                }

                foreach (var name in new[] { "simulator.yaml", "simulator.expect.yaml", "example.smd" }) File.Copy(TestSupport.Sample("secs", name), System.IO.Path.Combine(Path, name));
                foreach (var file in Directory.GetFiles(TestSupport.Sample("secs", "scenarios"))) File.Copy(file, System.IO.Path.Combine(Path, "scenarios", System.IO.Path.GetFileName(file)));
            }

            public string Path { get; }

            public string Settings => System.IO.Path.Combine(Path, "simulator.yaml");

            public void Write(string name, string text) => File.WriteAllText(System.IO.Path.Combine(Path, name), text, new UTF8Encoding(false));

            public void Dispose() => Directory.Delete(Path, true);
        }

        private sealed class Harness : IAsyncDisposable
        {
            private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);
            private readonly LineQueue _input = new LineQueue();
            private readonly Replies _output = new Replies();
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly Task<int> _server;
            private int _nextId;

            public Harness(string settings)
            {
                _server = SimulatorMcpServer.RunAsync(settings, _input, _output, TextWriter.Null, _stop.Token);
            }

            public void Send(string line) => _input.Add(line);

            public async Task<JsonObject> RequestAsync(string method, JsonObject? parameters = null)
            {
                var id = Interlocked.Increment(ref _nextId);
                var reply = _output.For(id);
                var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
                if (parameters != null) message["params"] = parameters;
                Send(message.ToJsonString());
                if (await Task.WhenAny(reply, Task.Delay(Wait)) != reply) throw new TimeoutException(method + "에 " + Wait.TotalSeconds + "초 안에 답이 없다.");
                return await reply;
            }

            public async Task<(string Text, bool IsError)> CallAsync(string tool, JsonObject? arguments = null)
            {
                var reply = await RequestAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments ?? new JsonObject() });
                var result = reply["result"] ?? throw new InvalidOperationException(tool + ": " + reply.ToJsonString());
                var content = (JsonArray)result["content"]!;
                Assert.Single(content);
                Assert.Equal("text", (string?)content[0]!["type"]);
                return ((string)content[0]!["text"]!, (bool)result["isError"]!);
            }

            public async ValueTask DisposeAsync()
            {
                _input.Complete();
                if (await Task.WhenAny(_server, Task.Delay(Wait)) != _server)
                {
                    _stop.Cancel();
                    throw new TimeoutException("입력을 닫았는데 서버가 끝나지 않는다.");
                }

                Assert.Equal(HeadlessExitCode.Ok, await _server);
                Assert.All(_output.Lines, l => Assert.DoesNotContain('\n', l));
                _stop.Dispose();
            }
        }

        private sealed class LineQueue : TextReader
        {
            private readonly BlockingCollection<string> _lines = new BlockingCollection<string>();

            public void Add(string line) => _lines.Add(line);

            public void Complete() => _lines.CompleteAdding();

            public override string? ReadLine() => _lines.TryTake(out var line, Timeout.Infinite) ? line : null;

            public override Task<string?> ReadLineAsync() => Task.Run(ReadLine);
        }

        private sealed class Replies : TextWriter
        {
            private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> _waiting = new ConcurrentDictionary<int, TaskCompletionSource<JsonObject>>();

            public ConcurrentQueue<string> Lines { get; } = new ConcurrentQueue<string>();

            public ConcurrentQueue<JsonObject> Unmatched { get; } = new ConcurrentQueue<JsonObject>();

            public override Encoding Encoding => Encoding.UTF8;

            public Task<JsonObject> For(int id) => _waiting.GetOrAdd(id, _ => new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

            public override void WriteLine(string? value)
            {
                Lines.Enqueue(value ?? string.Empty);
                var message = (JsonObject)JsonNode.Parse(value!)!;
                if (message["id"] is JsonValue id && id.TryGetValue<int>(out var number))
                    _waiting.GetOrAdd(number, _ => new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(message);
                else
                    Unmatched.Enqueue(message);
            }

            public override Task WriteLineAsync(string? value)
            {
                WriteLine(value);
                return Task.CompletedTask;
            }
        }
    }
}
