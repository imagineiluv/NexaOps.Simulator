using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaGEM.Abstractions.Exceptions;
using NexaOps.Common;
using NexaOps.Common.Mcp;
using NexaSimulator.Configuration;
using NexaSimulator.Runtime;
using NexaSimulator.Scenarios;
using NexaSimulator.Secs;
using NexaSimulator.Testing;
using static NexaOps.Common.Mcp.McpArguments;

namespace NexaSimulator.Mcp
{
    /// <summary>
    /// <c>NexaSimulator.Console.exe 설정.yaml --mcp</c>: 설정 파일 하나를 두고 에이전트가 부르는 도구를 stdio MCP로 내놓는다.
    /// 설정 파일은 아직 없어도 된다(에이전트가 쓰는 법을 보고 만든다).
    /// </summary>
    public static class SimulatorMcpServer
    {
        /// <param name="log">사람이 볼 줄(stderr). stdout에는 프로토콜만 쓴다.</param>
        public static async Task<int> RunAsync(string settingsPath, TextReader input, TextWriter output, TextWriter log, CancellationToken stop)
        {
            if (settingsPath is null) throw new ArgumentNullException(nameof(settingsPath));
            var path = Path.GetFullPath(settingsPath);
            var lines = new ConsoleLines(TextWriter.Synchronized(log ?? throw new ArgumentNullException(nameof(log))));
            lines.Write(null, null, SimulatorProduct.Line + " · MCP(stdio) · 설정 " + path);
            EventHandler<AppLogEventArgs> onLog = (s, e) => lines.Write(null, "오류", e.Source + ": " + e.Message);
            AppLog.Logged += onLog;
            try
            {
                await using var tools = new SimulatorTools(path);
                await McpServer.RunAsync(input, output, SimulatorProduct.Name, BuildInfo.Version, SimulatorTools.Overview, tools.All, stop).ConfigureAwait(false);
            }
            finally
            {
                AppLog.Logged -= onLog;
            }

            lines.Write(null, null, "끝.");
            return HeadlessExitCode.Ok;
        }
    }

    /// <summary>
    /// MCP 도구. 작성 도구(연결 목록, 메시지 찾기, 쓰는 법, 검사)는 부를 때마다 설정·SMD·시나리오를 새로 읽으므로 에이전트가 고친 파일을 바로 본다.
    /// 실행 도구는 이 프로세스 안에 연결을 띄워 다룬다. 파일은 쓰지 않는다(에이전트가 제 도구로 써야 diff와 되돌리기가 남는다).
    /// </summary>
    internal sealed class SimulatorTools : IAsyncDisposable
    {
        /// <summary>띄운 연결의 기록을 몇 줄까지 두는지.</summary>
        internal const int LogCapacity = 5000;

        /// <summary>상대를 같이 띄웠을 때 붙기를 기다리는 시간.</summary>
        private static readonly TimeSpan PartnerWait = TimeSpan.FromSeconds(15);

        /// <summary>목록에서 메시지마다 보일 항목 이름의 수.</summary>
        private const int BriefItems = 8;

        /// <summary>서버 설명(initialize의 instructions)과 sim_guide part: all의 맨 앞: 무엇인지와 일하는 순서.</summary>
        public const string Overview =
            "NexaSimulator: SECS/GEM 시뮬레이터. 장비나 호스트를 대신해 HSMS로 붙어, SMD(메시지 정의)대로 답하고 시나리오대로 메시지를 주고받는다.\n" +
            "\n" +
            "일하는 순서\n" +
            "1. sim_links: 연결(맡은 쪽, 주소), SMD 파일, 시나리오 폴더(새 파일을 둘 곳)를 본다.\n" +
            "2. sim_messages: 쓸 메시지의 이름과 항목을 SMD에서 찾는다. 없는 이름은 쓰지 않는다.\n" +
            "3. 시나리오(이름.scenario.yaml)나 기대 파일(이름.expect.yaml)을 직접 쓴다. 이 서버는 파일을 쓰지 않는다. 쓰는 법은 sim_guide.\n" +
            "4. sim_check: 이름, 답, 바꿀 값이 맞을 때까지 검사한다.\n" +
            "5. sim_expect: 기대 시험으로 주고받는 순서를 확인한다. 붙은 클라이언트가 없어도 상대를 같이 띄워 시험한다.\n" +
            "필요하면 sim_start로 띄워 두고 sim_send·sim_run·sim_log로 살펴본다.\n" +
            "이 PC 밖의 상대에게는 접속하거나 보내지 않는다. 실제 설비일 수 있어 사람이 콘솔이나 화면에서 확인하고 한다. 거절되면 주소를 바꿔 다시 하지 말고 사람에게 알린다.";

        public const string ScenarioGuide =
            "시나리오(YAML, 연결의 scenarioFolder에 이름.scenario.yaml. 파일 하나에 시나리오 하나)\n" +
            "name: LOT 진행\n" +
            "start: received                    # manual(기본, 직접) | connected(붙으면. 다시 붙을 때는 보내지 않는다) | received(첫 단계의 메시지를 받을 때마다) | every 10s\n" +
            "steps:\n" +
            "  - receive: S2F41_Start           # 상대가 보낼 때까지 기다린다. within 기본 3s, 0이면 제한 없이\n" +
            "    answer: S2F42_HostCommandAck   # 자동 응답 대신 보낼 답\n" +
            "    set: { HCACK: 4 }              # 보낼 값만 바꾼다(항목 이름: 값)\n" +
            "  - delay: 500ms\n" +
            "  - send: S6F11_LotStarted\n" +
            "    set: { LOTID: \"{received:S2F41_Start/LOTID}\" }   # 앞에서 받은 값\n" +
            "    reply: S6F12                   # 답이 이것이어야 한다(SxFy 또는 SMD의 이름)\n" +
            "  - if: \"{received:S2F41_Start/LOTID} == LOT001\"      # == != > >= < <=. 아닐 때 할 단계는 !=로 하나 더\n" +
            "    steps:\n" +
            "      - send: S5F1_AlarmReport\n" +
            "  - repeat: 3                      # 0이면 멈출 때까지\n" +
            "    steps:\n" +
            "      - send: S6F11_LotEnded\n" +
            "        set: { LOTID: \"LOT{n:000}\" }                  # {n} 되풀이 번호, {now} 지금 시각, {seq} 보낼 때마다 느는 번호\n" +
            "      - delay: 200ms\n" +
            "- 한 단계에 wait, send, receive, repeat, if 가운데 하나만 적는다. delay는 혼자(쉬기) 또는 그 단계를 하기 전에 쉬는 시간으로 적는다.\n" +
            "- send·receive·answer·reply의 이름과 set의 항목 이름은 SMD에 있는 것만 쓴다(sim_messages로 찾는다). send는 이 연결이 맡은 쪽이 보내는 메시지다.\n" +
            "- S2F41의 CPNAME·CPVAL처럼 이름과 값이 짝인 것은 그 이름으로 적는다(LOTID: CPNAME이 LOTID인 짝의 값).\n" +
            "- 한 단계가 실패하면 시나리오는 거기서 끝난다.\n";

        public const string ExpectGuide =
            "기대 파일(YAML, sim_expect로 돌린다. 설정 파일과 같은 폴더에 이름.expect.yaml)\n" +
            "name: 시작 명령을 받으면 LOT 시작을 알린다\n" +
            "timeout: 60s\n" +
            "secs:                              # 차례로 한다. 하나가 실패하면 멈춘다\n" +
            "  - wait: connected                # 상대가 붙을 때까지. within 기본 30s\n" +
            "  - link: EQ01-partner             # 상대(클라이언트 쪽)가 보낸다: 연결 이름 뒤에 -partner\n" +
            "    send: S2F41_Start\n" +
            "    set: { LOTID: LOT001 }\n" +
            "    reply: S2F42_HostCommandAck    # 답이 이 정의와 맞는지\n" +
            "  - link: EQ01-partner\n" +
            "    receive: S6F11_LotStarted      # 시나리오가 보낸 이벤트를 상대가 받았는지\n" +
            "    within: 5s\n" +
            "- 단계의 말은 시나리오와 같다(wait, send, receive, answer, set, delay, repeat, if).\n" +
            "- link를 적지 않으면 설정의 연결이다(연결이 여럿이면 적는다).\n" +
            "- reply는 형식만 본다. values: true를 같이 적으면 정의에 적힌 값과도 맞아야 한다.\n" +
            "- 상대(-partner)는 클라이언트 없이 시험할 때만 있다: sim_expect의 partner(기본 true), 콘솔의 --partner. 실제 클라이언트가 할 일은 link 없이 receive로 기다린다.\n";

        public const string SettingsGuide =
            "설정 파일(YAML. 이름은 보통 simulator.yaml. 상대 경로는 이 파일의 폴더 기준)\n" +
            "secs:\n" +
            "  - name: EQ01\n" +
            "    role: equipment                # equipment(장비) | host(호스트). 시험할 프로그램의 반대쪽\n" +
            "    mode: passive                  # passive(포트를 열고 기다린다) | active(접속한다). 시험할 프로그램과 반대로\n" +
            "    address: 127.0.0.1             # passive면 받을 주소, active면 접속할 곳\n" +
            "    port: 5000\n" +
            "    deviceId: 0                    # 시험할 프로그램과 같게\n" +
            "    smdFile: equipment.smd         # 메시지 정의. 받은 요청에 여기 적힌 응답으로 답한다\n" +
            "    autoReply: all                 # all | marked(자동 응답을 켠 메시지만) | off\n" +
            "    scenarioFolder: scenarios      # *.scenario.yaml을 둘 폴더. 시나리오가 없으면 이 줄을 뺀다\n" +
            "- 더 적을 수 있는 것: t3 t5 t6 t7 t8(초), linkTest(초, 0이면 안 보냄), sendS1F13: true(붙자마자 보낸다), enabled: false.\n";

        public const string SmdGuide =
            "SMD(메시지 정의, XML 파일 .smd)\n" +
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<SECSMessage>\n" +
            "  <S6F11_LotStarted>\n" +
            "    <Header>\n" +
            "      <MessageName>S6F11_LotStarted</MessageName>\n" +
            "      <Description>LOT 시작 이벤트</Description>\n" +
            "      <Stream>6</Stream>\n" +
            "      <Function>11</Function>\n" +
            "      <Direction>H&lt;-E</Direction>\n" +
            "      <Wait>True</Wait>\n" +
            "      <AutoReply>False</AutoReply>\n" +
            "      <NoLogging>False</NoLogging>\n" +
            "    </Header>\n" +
            "    <DataItem>\n" +
            "      <L ItemName=\"\" Count=\"2\" Fixed=\"True\">\n" +
            "        <U4 ItemName=\"CEID\" Count=\"1\" Fixed=\"True\">5000</U4>\n" +
            "        <A ItemName=\"LOTID\" Count=\"16\" Fixed=\"False\">LOT001</A>\n" +
            "      </L>\n" +
            "    </DataItem>\n" +
            "  </S6F11_LotStarted>\n" +
            "</SECSMessage>\n" +
            "- Direction: H->E(호스트가 보낸다), H<-E(장비가 보낸다), H<->E(양쪽). XML에는 H&lt;-E처럼 적는다. 요청은 홀수 Function에 Wait True, 응답은 짝수 Function에 Wait False.\n" +
            "- 받은 요청에는 같은 Stream, Function+1인 정의로 답한다. 본문이 없으면 <DataItem />.\n" +
            "- 형식: L A B BOOLEAN U1 U2 U4 U8 I1 I2 I4 I8 F4 F8 J. 값이 여럿이면 빈칸으로 나누고, B는 0x00처럼 적는다.\n" +
            "- Count는 길이(리스트는 항목 수). Fixed True면 꼭 그만큼, False면 그만큼까지. Fixed False인 리스트에 항목이 하나면 되풀이되는 리스트다.\n" +
            "- 값에 {now}, {now:yyMMddHHmmss}, {seq}를 쓰면 보낼 때 바뀐다.\n" +
            "- SECS 로그가 있으면 손으로 쓰지 말고 만든다: NexaSimulator.Console.exe --smd-from-log 로그 --out 파일.smd\n";

        private const string PartnerHelp =
            "클라이언트 대신 붙을 상대(연결 이름-partner)를 같이 띄워 빈 포트에서 붙인다. 화면이나 실제 클라이언트의 연결과 섞이지 않는다.";

        private readonly string _settingsPath;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private volatile Session? _session;

        public SimulatorTools(string settingsPath)
        {
            _settingsPath = Path.GetFullPath(settingsPath);
            All = new[]
            {
                new McpTool("sim_links", "연결과 시나리오 목록",
                    "설정 파일의 SECS 연결을 보인다: 맡은 쪽(장비·호스트), 접속 방식과 주소, SMD 파일, 시나리오 폴더(새 .scenario.yaml을 둘 곳)와 그 안의 시나리오(이름·시작하는 때·오류), 지금 띄운 상태.",
                    Schema(), true, LinksAsync),
                new McpTool("sim_messages", "SMD에서 메시지 찾기",
                    "SMD에서 메시지 정의를 찾는다. 시나리오나 sim_send에 쓸 이름과 항목 이름을 알아낼 때 쓴다. 이름, S6F11 같은 번호, 설명, 항목 이름의 일부로 찾고, 하나만 맞으면 본문과 바꿀 수 있는 항목까지 보인다.",
                    Schema(P("query", "string", "찾을 낱말(예: S6F11, lot start, LOTID). 비우면 전부."), P("link", "string", "연결 이름. 연결이 하나면 비운다."),
                        P("max", "integer", "보일 개수(1~200). 기본 50.")), true, MessagesAsync),
                new McpTool("sim_guide", "쓰는 법",
                    "파일 쓰는 법을 보인다. 쓰기 전에 부른다: 시나리오(.scenario.yaml)는 {\"part\": \"scenario\"}, 기대 파일(.expect.yaml)은 {\"part\": \"expect\"}, 설정 파일은 {\"part\": \"settings\"}, 메시지 정의(.smd)는 {\"part\": \"smd\"}.",
                    Schema(P("part", "string", "scenario(기본) | expect | settings | smd | all.", false, new[] { "scenario", "expect", "settings", "smd", "all" })), true, GuideAsync),
                new McpTool("sim_check", "설정·SMD·시나리오 검사",
                    "띄우지 않고 설정, SMD, 모든 시나리오를 검사한다(콘솔 --check와 같다): 없는 파일, 겹치는 포트, SMD의 개수·값, 시나리오의 메시지 이름·답·바꿀 값. 파일을 고친 뒤 부른다.",
                    Schema(P("strict", "boolean", "경고도 실패로 친다. 기본 false.")), true, CheckAsync),
                new McpTool("sim_expect", "기대 시험",
                    "기대 파일(YAML)의 단계를 차례로 하고 통과·실패와 까닭을 보인다(콘솔 --expect). 연결을 새로 띄우고, 붙은 클라이언트가 없어도 되게 상대를 같이 띄운다. 실제 클라이언트와 시험하려면 partner: false.",
                    Schema(P("file", "string", "기대 파일 경로(상대면 지금 폴더, 없으면 설정 폴더). * ?를 쓰면 맞는 파일 모두(예: *.expect.yaml).", true),
                        P("partner", "boolean", PartnerHelp + " 기본 true."),
                        P("seconds", "number", "길어도 이만큼만 본다(기대 파일의 timeout보다 짧을 때)."),
                        P("verbose", "boolean", "오간 메시지의 본문까지 적는다(실패 까닭을 찾을 때). 기본 false.")), false, ExpectAsync, true),
                new McpTool("sim_start", "연결 띄우기",
                    "설정의 연결을 띄워 둔다(자동 응답과 저절로 시작하는 시나리오가 돈다). 기본은 설정의 포트로 클라이언트를 기다린다. partner: true면 상대를 같이 띄운다. 띄운 뒤 sim_send·sim_run·sim_log를 쓰고, 다 보면 sim_stop.",
                    Schema(P("partner", "boolean", PartnerHelp + " 기본 false.")), false, StartAsync, true),
                new McpTool("sim_stop", "연결 닫기", "sim_start로 띄운 연결을 닫는다.", Schema(), false, StopAsync),
                new McpTool("sim_send", "메시지 보내기",
                    "띄운 연결로 메시지를 보내고, 요청이면 답을 기다려 보인다. message에 SMD의 이름을 준다. 상대가 보내는 메시지는 link에 상대 이름(예: EQ01-partner)을 준다.",
                    Schema(P("message", "string", "SMD의 메시지 이름(예: S6F11_LotStarted)."),
                        P("set", "object", "바꿀 값. 항목 이름과 값(예: {\"LOTID\": \"LOT001\"})."),
                        P("link", "string", "보낼 연결. 비우면 설정의 연결(하나일 때)."),
                        P("body", "string", "정의의 본문 대신 보낼 글(예: <L [2] <A 'LOT'> <U4 1>>). 빈 글이면 본문 없이."),
                        P("stream", "integer", "message 없이 보낼 때의 Stream."), P("function", "integer", "message 없이 보낼 때의 Function."),
                        P("wait", "boolean", "답을 기다릴지. 비우면 정의를 따르고, 정의가 없으면 요청(홀수 Function)일 때 기다린다.")), false, SendAsync, true),
                new McpTool("sim_run", "시나리오 실행",
                    "띄운 연결에서 시나리오 하나를 지금 돌리고, 끝날 때까지 기다려 결과와 그동안의 기록을 보인다. 받기(receive)로 시작하는 시나리오는 돌리지 말고 sim_send로 상대가 그 메시지를 보내게 한다(저절로 시작한다).",
                    Schema(P("scenario", "string", "시나리오 이름(또는 확장자를 뺀 파일 이름).", true), P("link", "string", "연결 이름. 비우면 그 시나리오가 있는 연결."),
                        P("seconds", "number", "길어도 이만큼만 돌린다. 기본 60.")), false, RunScenarioAsync, true),
                new McpTool("sim_log", "오간 메시지와 진행 기록",
                    "sim_start로 띄운 연결의 기록: 연결·끊김, 오간 메시지와 본문, 정의와 다른 점, 시나리오의 시작·단계·실패. since를 주면 그 뒤를 앞에서부터, 없으면 가장 최근 것을 보인다.",
                    Schema(P("since", "integer", "이 번호 뒤의 줄부터(앞의 결과 끝에 적힌 번호)."), P("max", "integer", "보일 줄 수(1~1000). 기본 100."),
                        P("link", "string", "이 연결의 줄만.")), true, LogAsync),
            };
        }

        public IReadOnlyList<McpTool> All { get; }

        public async ValueTask DisposeAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopOwnedAsync().ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        // ── 작성 도구 ──

        private Task<McpToolResult> LinksAsync(JsonObject args, CancellationToken cancel)
        {
            var settings = LoadSettings();
            var text = new StringBuilder();
            text.AppendLine("설정 " + _settingsPath + " (아래 경로는 이 폴더 기준)");
            text.AppendLine(StateText());
            var running = _session is { } session && !session.Run.IsCompleted ? session.Host.Secs : Array.Empty<SecsRuntime>();
            foreach (var link in settings.Secs)
            {
                var active = link.Listens ? "passive로 " + Endpoint(link) + "에서 기다린다" : "active로 " + Endpoint(link) + "에 접속한다";
                text.AppendLine("연결 " + link.Name.Trim() + ": " + (link.IsHost ? "호스트(host)" : "장비(equipment)") + ", " + active +
                                ", Device ID " + link.DeviceId.ToString(CultureInfo.InvariantCulture) + ", 자동 응답 " + link.AutoReply.Trim() + (link.Enabled ? string.Empty : " (꺼져 있다: enabled false)"));
                SmdFile? smd = null;
                if (settings.Resolve(link.SmdFile) is not string smdPath)
                {
                    text.AppendLine("  SMD 없음(smdFile을 적지 않았다. S1F1과 S1F13에만 답한다)");
                    smd = SmdFile.Create();
                }
                else
                {
                    try
                    {
                        smd = SmdFile.Load(smdPath);
                        text.AppendLine("  SMD " + Shown(smdPath) + " (메시지 " + smd.Messages.Count + "개. sim_messages로 찾는다)");
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SmdException || ex is System.Xml.XmlException)
                    {
                        text.AppendLine("  SMD " + Shown(smdPath) + " (읽지 못했다: " + ex.Message + ")");
                    }
                }

                if (settings.Resolve(link.ScenarioFolder) is not string folder)
                {
                    text.AppendLine("  시나리오 폴더 없음(쓰려면 설정에 scenarioFolder: scenarios를 적는다)");
                }
                else if (!Directory.Exists(folder))
                {
                    text.AppendLine("  시나리오 폴더 " + Shown(folder) + " (아직 없다. 만들고 이름.scenario.yaml을 두면 된다)");
                }
                else
                {
                    var files = Scenarios(folder);
                    text.AppendLine("  시나리오 폴더 " + Shown(folder) + " (시나리오 " + files.Count + "개)");
                    foreach (var file in files)
                    {
                        if (file.Scenario is not { } scenario)
                        {
                            text.AppendLine("    " + Path.GetFileName(file.Path) + " (읽지 못했다. sim_check)");
                            continue;
                        }

                        var problems = smd is null ? 0 : scenario.Problems(smd).Count;
                        text.AppendLine("    " + scenario.DisplayName + " (" + Path.GetFileName(file.Path) + ") · 시작 " + (string.IsNullOrWhiteSpace(scenario.Start) ? "manual" : scenario.Start!.Trim()) +
                                        (scenario.Enabled ? string.Empty : ", 꺼짐") + (problems > 0 ? " (고칠 곳 " + problems + "개. sim_check)" : string.Empty));
                    }
                }

                foreach (var runtime in running.Where(r => string.Equals(r.Name, link.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                    text.AppendLine("  지금: " + Now(runtime));
            }

            foreach (var partner in running.Where(r => r.Settings.IsPartner)) text.AppendLine("상대 " + partner.Name + ": " + Now(partner));
            return Done(text);
        }

        private static string Now(SecsRuntime runtime) => runtime.Link is not { } link
            ? "띄우지 못했다: " + runtime.Error
            : (link.IsConnected ? "붙어 있다" : "붙지 않았다") + "(" + Endpoint(runtime.Settings) + ", " + link.StateText + ") · 보냄 " + link.SentCount + ", 받음 " + link.ReceivedCount + ", 정의와 다름 " + link.DifferentCount;

        private static string Endpoint(SecsLinkSettings link) => (link.Address ?? string.Empty).Trim() + ":" + link.Port.ToString(CultureInfo.InvariantCulture);

        private static IReadOnlyList<ScenarioFile> Scenarios(string folder)
        {
            try
            {
                return ScenarioFile.LoadFolder(folder);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return Array.Empty<ScenarioFile>();
            }
        }

        private Task<McpToolResult> MessagesAsync(JsonObject args, CancellationToken cancel)
        {
            var settings = LoadSettings();
            var link = PickLink(settings, Str(args, "link"));
            var smd = LoadSmd(settings, link);
            var query = (Str(args, "query") ?? string.Empty).Trim();
            var max = Number(args, "max", 50, 1, 200);
            var found = Search(smd, query);
            var text = new StringBuilder();
            if (found.Count == 0)
            {
                text.AppendLine("SMD(" + Shown(settings.Resolve(link.SmdFile)!) + ")에 '" + query + "'에 맞는 메시지가 없다. 낱말을 줄이거나 비우고 부르면 전부 보인다. 없는 메시지는 쓰지 말고, 필요하면 SMD에 정의를 더한다(sim_guide {\"part\": \"smd\"}).");
                return Done(text);
            }

            var exact = found.Where(m => string.Equals(m.Name, query, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 1) found = exact;
            if (found.Count == 1)
            {
                Detail(text, smd, found[0]);
                return Done(text);
            }

            text.AppendLine("연결 " + link.Name.Trim() + "의 SMD에서 " + (query.Length == 0 ? "메시지 " : "'" + query + "': ") + found.Count + "개(이름, 보내는 쪽, 항목). 하나만 자세히 보려면 그 이름으로 다시 찾는다:");
            foreach (var message in found.Take(max))
            {
                var items = ItemNames(message);
                text.AppendLine(Title(message) + (items.Count == 0 ? string.Empty : "  항목: " + string.Join(", ", items.Take(BriefItems)) + (items.Count > BriefItems ? " …" : string.Empty)));
            }

            if (found.Count > max) text.AppendLine("… " + (found.Count - max) + "개 더 있다(max를 늘리거나 낱말을 더한다).");
            return Done(text);
        }

        /// <summary>띄어 쓴 낱말이 모두 이름, 번호, 설명, 그룹, 항목 이름 가운데 어딘가에 있는 메시지. 번호 하나(S6F1)는 그 번호만 찾는다(S6F11은 빼고).</summary>
        private static IReadOnlyList<SmdMessage> Search(SmdFile smd, string query)
        {
            if (query.Length == 0) return smd.Messages.ToList();
            if (SecsStep.TrySxFy(query, out var stream, out var function))
                return smd.Messages.Where(m => m.Stream == stream && m.Function == function).ToList();
            var words = query.Split(new[] { ' ', ',', '_' }, StringSplitOptions.RemoveEmptyEntries);
            return smd.Messages.Where(message =>
            {
                var where = string.Join("\n", new[] { message.Name, message.SxFy, message.Description, message.Group }.Concat(ItemNames(message)));
                return words.All(w => where.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            }).ToList();
        }

        /// <summary>찾기와 목록에 쓰는 항목 이름. 이름과 값이 짝인 것(CPNAME·CPVAL)은 짝의 이름(LOTID)으로.</summary>
        private static IReadOnlyList<string> ItemNames(SmdMessage message)
        {
            var pairs = StepValues.Pairs(message).ToList();
            var paired = new HashSet<SmdItem>(pairs.SelectMany(p => new[] { p.Head, p.Value }));
            return StepValues.Leaves(message).Where(i => !paired.Contains(i)).Select(i => i.Name).Concat(pairs.Select(p => p.Head.Value.Trim())).Where(n => n.Length > 0).Distinct().ToList();
        }

        private static string Title(SmdMessage message) =>
            message.Name + "  " + message.SxFyW + "  " + (message.Direction == "H->E" ? "호스트가 보낸다" : message.Direction == "H<-E" ? "장비가 보낸다" : "양쪽이 보낸다") +
            (message.Description.Trim().Length > 0 ? "  " + message.Description.Trim() : string.Empty);

        private static void Detail(StringBuilder text, SmdFile smd, SmdMessage message)
        {
            text.AppendLine(Title(message));
            try
            {
                text.AppendLine(message.Body?.ToItem() is { } item ? "본문:\n" + SmlText.Write(item, message.Body) : "본문 없음");
            }
            catch (Exception ex) when (ex is FormatException || ex is OverflowException || ex is ArgumentException || ex is InvalidOperationException)
            {
                text.AppendLine("본문을 만들지 못했다: " + ex.Message);
            }

            var keys = ReceivedValues.Choices(message).Select(c => c.Key).ToList();
            if (keys.Count > 0) text.AppendLine("set에 적는 항목 이름: " + string.Join(", ", keys));
            if (!message.IsPrimary) return;
            var replies = smd.Messages.Where(m => m.Stream == message.Stream && m.Function == message.Function + 1).Select(m => m.Name).ToList();
            text.AppendLine(replies.Count > 0 ? "답: " + string.Join(", ", replies) : "답 정의가 SMD에 없다(S" + message.Stream + "F" + (message.Function + 1) + ").");
        }

        private Task<McpToolResult> GuideAsync(JsonObject args, CancellationToken cancel)
        {
            var part = (Str(args, "part") ?? string.Empty).Trim().ToLowerInvariant();
            return Task.FromResult(new McpToolResult((part switch
            {
                "" => ScenarioGuide,
                "scenario" => ScenarioGuide,
                "scenarios" => ScenarioGuide,
                "expect" => ExpectGuideHere(),
                "settings" => SettingsGuide,
                "smd" => SmdGuide,
                "all" => Overview + "\n\n" + SettingsGuide + "\n" + SmdGuide + "\n" + ScenarioGuide + "\n" + ExpectGuideHere(),
                _ => throw new ArgumentException("part는 scenario, expect, settings, smd, all 가운데 하나다: '" + part + "'."),
            }).TrimEnd()));
        }

        /// <summary>예의 연결 이름(EQ01)을 이 설정의 첫 연결 이름으로 바꾼다. 모델은 예를 그대로 베낀다.</summary>
        private string ExpectGuideHere()
        {
            try
            {
                var link = LoadSettings().Secs.FirstOrDefault(s => s.Enabled);
                return link is null ? ExpectGuide : ExpectGuide.Replace("EQ01" + PartnerLinks.Suffix, link.Name.Trim() + PartnerLinks.Suffix);
            }
            catch (InvalidDataException)
            {
                return ExpectGuide; // 설정을 못 읽어도 쓰는 법은 보인다.
            }
        }

        private async Task<McpToolResult> CheckAsync(JsonObject args, CancellationToken cancel)
        {
            LoadSettings(); // 아직 없으면 쓰는 법을 알려 준다.
            var output = new StringWriter();
            var code = await HeadlessRunner.RunAsync(new HeadlessOptions { SettingsPath = _settingsPath, CheckOnly = true, Strict = Flag(args, "strict", false) }, output, cancel).ConfigureAwait(false);
            return new McpToolResult(ConsoleLines.WithoutTimes(output.ToString()) + "\n" + HeadlessExitCode.Describe(code));
        }

        // ── 실행 도구 ──

        private async Task<McpToolResult> ExpectAsync(JsonObject args, CancellationToken cancel)
        {
            LoadSettings();
            var file = FindFile(Need(args, "file", "lot.expect.yaml"));
            var partner = Flag(args, "partner", true);
            var verbose = Flag(args, "verbose", false);
            var seconds = Seconds(args, "seconds");
            await _gate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                // 상대를 같이 띄우면 빈 포트를 쓰므로 띄워 둔 것과 부딪치지 않는다. 설정의 포트로 띄울 때만 먼저 닫는다.
                var closed = !partner && _session is { Partner: false } && await StopOwnedAsync().ConfigureAwait(false);
                var output = new StringWriter();
                var options = new HeadlessOptions { SettingsPath = _settingsPath, ExpectPath = file, Duration = seconds, Partner = partner, AgentLog = verbose, NoRemote = true };
                var code = await HeadlessRunner.RunAsync(options, output, cancel).ConfigureAwait(false);
                var text = new StringBuilder();
                if (closed) text.AppendLine("sim_start로 띄워 둔 연결을 닫고 새로 띄워 봤다(다시 보려면 sim_start).");
                text.AppendLine(HeadlessExitCode.Describe(code) + " · 기대 파일 " + file);
                text.AppendLine(ConsoleLines.WithoutTimes(output.ToString()).Replace("(Ctrl+C로 멈춘다)", string.Empty));
                // 모양이 틀린 파일이면 쓰는 법을 같이 준다. 작은 모델은 오류 글만 보고 없는 말을 지어낸다.
                if (code == HeadlessExitCode.Settings && File.Exists(file) && Unreadable(file)) text.AppendLine().AppendLine(ExpectGuideHere());
                if (code == HeadlessExitCode.ExpectationFailed && !verbose) text.AppendLine("오간 메시지의 본문까지 보려면 verbose: true.");
                return new McpToolResult(text.ToString().TrimEnd(), code == HeadlessExitCode.Usage || code == HeadlessExitCode.Settings);
            }
            finally
            {
                _gate.Release();
            }
        }

        private static bool Unreadable(string expectFile)
        {
            try
            {
                ExpectationFile.Load(expectFile);
                return false;
            }
            catch (InvalidDataException)
            {
                return true;
            }
        }

        private async Task<McpToolResult> StartAsync(JsonObject args, CancellationToken cancel)
        {
            LoadSettings();
            var partner = Flag(args, "partner", false);
            await _gate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                if (_session is { } running)
                {
                    if (!running.Run.IsCompleted) return new McpToolResult("이미 띄워 두었다. " + StateText() + " 다시 띄우려면 sim_stop 뒤에 부른다.");
                    await StopOwnedAsync().ConfigureAwait(false); // 스스로 끝난 것을 치운다.
                }

                var log = new LineLog(LogCapacity);
                var started = new TaskCompletionSource<SimulatorHost>(TaskCreationOptions.RunContinuationsAsynchronously);
                // 원격 제어는 켜지 않는다. 이 도구들이 연결을 바로 다루고, 같은 설정을 콘솔로 띄워 둔 쪽과 포트가 부딪치지 않는다.
                var options = new HeadlessOptions { SettingsPath = _settingsPath, Partner = partner, AgentLog = true, NoRemote = true, Started = h => started.TrySetResult(h) };
                var stop = new CancellationTokenSource();
                var startedAt = DateTime.UtcNow;
                var run = Task.Run(() => HeadlessRunner.RunAsync(options, log, stop.Token));
                Task first;
                using (cancel.Register(() => stop.Cancel()))
                    first = await Task.WhenAny(started.Task, run).ConfigureAwait(false);
                if (first == run)
                {
                    var code = await run.ConfigureAwait(false);
                    stop.Dispose();
                    return new McpToolResult(ConsoleLines.WithoutTimes(log.Since(0)) + "\n" + HeadlessExitCode.Describe(code), true);
                }

                var host = await started.Task.ConfigureAwait(false);
                _session = new Session(host, log, stop, run, partner, startedAt);
                if (partner) await ConnectedAsync(host.Secs.Where(s => s.Settings.IsPartner && s.Link != null).Select(s => s.Link!), PartnerWait, cancel).ConfigureAwait(false);
                else await Task.Delay(200, cancel).ConfigureAwait(false); // 포트를 열지 못한 것까지 보고 답한다.

                var mine = host.Secs.Where(s => !s.Settings.IsPartner).ToList();
                var text = new StringBuilder(ConsoleLines.WithoutTimes(log.Since(0)));
                text.AppendLine();
                foreach (var runtime in host.Secs) text.AppendLine(runtime.Name + ": " + Now(runtime));
                text.AppendLine(partner
                    ? "상대를 같이 띄웠다. 상대가 보내는 메시지는 sim_send의 link에 " + string.Join(", ", host.Secs.Where(s => s.Settings.IsPartner).Select(s => s.Name)) + "를 준다."
                    : mine.Any(s => s.Link is { IsConnected: false })
                        ? "클라이언트가 붙기를 기다린다. 클라이언트 없이 해 보거나 포트를 다른 프로그램(화면 등)이 쓰고 있으면 sim_stop 뒤에 sim_start partner: true."
                        : "붙었다.");
                text.Append("sim_send·sim_run·sim_log를 쓰고 다 보면 sim_stop.");
                return new McpToolResult(text.ToString());
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<McpToolResult> StopAsync(JsonObject args, CancellationToken cancel)
        {
            await _gate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                return new McpToolResult(await StopOwnedAsync().ConfigureAwait(false) ? "닫았다." : "띄운 연결이 없다.");
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<McpToolResult> SendAsync(JsonObject args, CancellationToken cancel)
        {
            var session = Require();
            var link = PickLink(session.Host, Str(args, "link"));
            var name = Str(args, "message")?.Trim();
            byte stream;
            byte function;
            bool wait;
            Item? body = null;
            if (!string.IsNullOrEmpty(name))
            {
                var definition = Definition(link, name!);
                stream = definition.Stream;
                function = definition.Function;
                wait = definition.Wait;
                name = definition.Name;
                if (args["body"] is null)
                {
                    try
                    {
                        body = StepValues.Apply(definition, Values(args["set"]), 1).Body?.ToItem(sending: true);
                    }
                    catch (Exception ex) when (ex is SmdException || ex is FormatException || ex is OverflowException || ex is ArgumentException || ex is InvalidOperationException)
                    {
                        throw new ArgumentException("메시지 " + definition.Name + "의 본문을 만들지 못했다: " + ex.Message, ex);
                    }
                }
            }
            else
            {
                if (args["stream"] is null || args["function"] is null) throw new ArgumentException("message에 SMD의 메시지 이름을 적는다(예: S6F11_LotStarted). 정의 없이 보내려면 stream과 function을 적는다.");
                if (args["set"] != null) throw new ArgumentException("set은 message와 같이 쓴다. 정의 없이 보낼 때는 body에 본문을 적는다.");
                name = null;
                stream = (byte)Number(args, "stream", 0, 0, 127);
                function = (byte)Number(args, "function", 0, 0, 255);
                wait = (function & 1) == 1;
            }

            wait = Flag(args, "wait", wait);
            if (Str(args, "body") is { } bodyText)
            {
                if (args["set"] != null) throw new ArgumentException("set과 body는 같이 쓰지 않는다(set은 정의의 본문에서 값만 바꾼다).");
                try
                {
                    body = bodyText.Trim().Length == 0 ? null : SmlText.Read(bodyText).Item;
                }
                catch (Exception ex) when (ex is FormatException || ex is OverflowException)
                {
                    throw new ArgumentException("body를 읽지 못했다: " + ex.Message, ex);
                }
            }

            var title = "S" + stream + "F" + function + (wait ? " W" : string.Empty) + (name is null ? string.Empty : " " + name);
            SecsMessage? reply;
            try
            {
                reply = await link.SendAsync(stream, function, wait, body, name).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidOperationException(link.Name + ": " + ex.Message + (link.IsConnected ? string.Empty : " 클라이언트를 붙이거나 sim_stop 뒤에 sim_start partner: true로 상대를 같이 띄운다."), ex);
            }
            catch (SecsTimeoutException ex)
            {
                return new McpToolResult(link.Name + ": " + title + "의 답을 받지 못했다. " + SecsSession.Explain(ex), true);
            }
            catch (Exception ex) when (ex is SecsException || ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            {
                return new McpToolResult(link.Name + ": " + title + "를 보내지 못했다. " + SecsSession.Explain(ex), true);
            }

            var text = new StringBuilder(link.Name + ": 보냈다 " + title);
            text.AppendLine();
            if (body != null) text.AppendLine(SmlText.Write(body));
            if (reply is null) text.AppendLine(wait ? "답이 없다." : "답을 기다리지 않는 메시지다.");
            else text.AppendLine("답 S" + reply.Stream + "F" + reply.Function + (reply.Root is null ? " (본문 없음)" : "\n" + SmlText.Write(reply.Root)));
            text.Append(StaleNote(session));
            return new McpToolResult(text.ToString().TrimEnd());
        }

        /// <summary>SMD의 이름으로 찾는다. 이름 대신 번호(S6F11)를 주면 그 연결이 보내는 정의가 하나일 때 그것을 쓴다.</summary>
        private static SmdMessage Definition(SecsLink link, string name)
        {
            if (link.Find(name) is { } definition) return definition;
            if (SecsStep.TrySxFy(name, out var stream, out var function))
            {
                var same = link.Smd.Messages.Where(m => m.Stream == stream && m.Function == function).ToList();
                var mine = same.Where(m => m.IsSentBy(link.Role)).ToList();
                if (mine.Count == 1) return mine[0];
                if (same.Count > 0) throw new ArgumentException(name + "의 정의가 여럿이거나 이쪽이 보내는 것이 아니다. 이름으로 적는다: " + string.Join(", ", same.Select(m => m.Name)) + ".");
            }

            var near = Search(link.Smd, name).Take(10).Select(m => m.Name).ToList();
            throw new ArgumentException("연결 " + link.Name + "의 SMD에 메시지 '" + name + "'가 없다." + (near.Count > 0 ? " 비슷한 것: " + string.Join(", ", near) + "." : " sim_messages로 찾는다."));
        }

        /// <summary>set: 객체, 또는 객체를 적은 글(작은 모델이 그렇게 보낸다).</summary>
        private static IReadOnlyDictionary<string, string>? Values(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var text))
            {
                try
                {
                    node = JsonNode.Parse(text);
                }
                catch (JsonException)
                {
                    node = null;
                }

                if (!(node is JsonObject)) throw new ArgumentException("set은 항목 이름과 값의 객체다(예: {\"LOTID\": \"LOT001\"}).");
            }

            if (node is null) return null;
            if (!(node is JsonObject values)) throw new ArgumentException("set은 항목 이름과 값의 객체다(예: {\"LOTID\": \"LOT001\"}).");
            return values.ToDictionary(p => p.Key, p => p.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : p.Value?.ToJsonString() ?? string.Empty);
        }

        private async Task<McpToolResult> RunScenarioAsync(JsonObject args, CancellationToken cancel)
        {
            var session = Require();
            var name = Need(args, "scenario", "LOT 진행");
            var only = Str(args, "link");
            var limit = Seconds(args, "seconds") ?? TimeSpan.FromSeconds(60);
            var links = string.IsNullOrWhiteSpace(only)
                ? session.Host.Secs.Where(s => s.Link != null && !s.Settings.IsPartner).Select(s => s.Link!).ToList()
                : new List<SecsLink> { PickLink(session.Host, only) };
            bool Same(string text) => string.Equals(text, name, StringComparison.OrdinalIgnoreCase);
            var all = links.SelectMany(l => l.Scenarios.Scenarios.Select(s => (Link: l, Scenario: s))).ToList();
            var found = all.Where(x => Same(x.Scenario.DisplayName)).ToList();
            if (found.Count == 0) found = all.Where(x => x.Scenario.Path != null && (Same(Scenario.NameOf(x.Scenario.Path)) || Same(Path.GetFileName(x.Scenario.Path)))).ToList();
            if (found.Count == 0)
                throw new ArgumentException("시나리오 '" + name + "'가 없다. " + (all.Count == 0 ? "띄운 연결에 시나리오가 없다(설정의 scenarioFolder)." : "있는 시나리오: " + string.Join(", ", all.Select(x => x.Scenario.DisplayName).Distinct()) + ".") + StaleNote(session));
            if (found.Count > 1) throw new ArgumentException("시나리오 '" + name + "'가 여러 연결에 있다. link를 적는다: " + string.Join(", ", found.Select(x => x.Link.Name)) + ".");

            var (link, scenario) = found[0];
            if (!link.IsConnected)
                throw new InvalidOperationException(link.Name + "에 붙은 상대가 없다. 클라이언트를 붙이거나 sim_stop 뒤에 sim_start partner: true로 상대를 같이 띄운다.");
            var mark = session.Log.Last;
            var run = link.Scenarios.Start(scenario, "sim_run") ?? throw new InvalidOperationException("시나리오 " + scenario.DisplayName + "가 아직 돌고 있다. 끝난 뒤에 부른다(sim_log로 본다).");
            using (var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                timer.CancelAfter(limit);
                using (timer.Token.Register(() => run.Stop(cancel.IsCancellationRequested ? "취소했다." : DurationText.Format(limit) + " 안에 끝나지 않아 멈췄다.")))
                    await run.Completion.ConfigureAwait(false);
            }

            var text = new StringBuilder("시나리오 " + scenario.DisplayName + ": " + (run.State == ScenarioRunState.Done
                ? "끝까지 했다(" + run.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "초)"
                : (run.State == ScenarioRunState.Failed ? "실패: " : "멈췄다: ") + run.Problem));
            text.AppendLine();
            text.AppendLine(ConsoleLines.WithoutTimes(session.Log.Since(mark)));
            text.Append(StaleNote(session));
            return new McpToolResult(text.ToString().TrimEnd(), run.State != ScenarioRunState.Done);
        }

        private Task<McpToolResult> LogAsync(JsonObject args, CancellationToken cancel)
        {
            var session = _session ?? throw new InvalidOperationException(NotStarted);
            var since = args["since"] is null ? (long?)null : Number(args, "since", 0, 0, int.MaxValue);
            var page = session.Log.Read(since, Number(args, "max", 100, 1, 1000), Str(args, "link"));
            var text = new StringBuilder();
            if (page.Dropped) text.AppendLine("(since 뒤의 앞줄 몇은 이미 지웠다. 최근 " + LogCapacity + "줄만 둔다.)");
            if (page.Earlier) text.AppendLine("(앞의 줄은 뺐다. since로 처음부터 읽는다.)");
            foreach (var line in page.Lines) text.AppendLine(line);
            if (page.Lines.Count == 0) text.AppendLine(since is null ? "기록이 없다." : "since 뒤로 새 줄이 없다.");
            text.Append("다음 since: " + page.Next.ToString(CultureInfo.InvariantCulture) + (page.More ? " (더 있다)" : string.Empty));
            return Done(text);
        }

        // ── 실행 상태 ──

        private const string NotStarted = "연결을 띄우지 않았다. sim_start를 먼저 부른다(기대 시험만 할 때는 sim_expect).";

        /// <summary>sim_start가 띄운 것.</summary>
        private sealed class Session
        {
            public Session(SimulatorHost host, LineLog log, CancellationTokenSource stop, Task<int> run, bool partner, DateTime startedAt)
            {
                Host = host;
                Log = log;
                Stop = stop;
                Run = run;
                Partner = partner;
                StartedAt = startedAt;
            }

            public SimulatorHost Host { get; }

            public LineLog Log { get; }

            public CancellationTokenSource Stop { get; }

            /// <summary>띄운 실행(<see cref="HeadlessRunner.RunAsync"/>). 끝나면 종료 코드.</summary>
            public Task<int> Run { get; }

            public bool Partner { get; }

            /// <summary>파일을 읽기 바로 앞(UTC). 이보다 나중에 고친 파일은 띄운 연결에 들어 있지 않다.</summary>
            public DateTime StartedAt { get; }
        }

        private Session Require()
        {
            var session = _session ?? throw new InvalidOperationException(NotStarted);
            if (session.Run.IsCompleted) throw new InvalidOperationException("띄운 연결이 끝났다. sim_log로 까닭을 보고 sim_start로 다시 띄운다.");
            return session;
        }

        /// <summary>띄운 것을 닫는다. 띄운 것이 없었으면 false. <see cref="_gate"/> 안에서 부른다.</summary>
        private async Task<bool> StopOwnedAsync()
        {
            if (!(_session is { } session)) return false;
            _session = null;
            session.Stop.Cancel();
            try
            {
                await session.Run.ConfigureAwait(false);
            }
            finally
            {
                session.Stop.Dispose();
            }

            return true;
        }

        private string StateText()
        {
            if (!(_session is { } session)) return "실행: 띄우지 않았다(sim_start로 띄워 두거나, sim_expect가 시험하는 동안만 띄운다).";
            if (session.Run.IsCompleted) return "실행: 띄운 연결이 끝났다(sim_log로 까닭을 본다).";
            return session.Partner ? "실행: 상대를 같이 띄워 빈 포트에서 붙였다." : "실행: 설정의 포트로 띄워 두었다.";
        }

        /// <summary>띄운 뒤에 고친 설정·SMD·시나리오가 있으면 알린다. 띄운 연결은 띄울 때 읽은 것으로 돈다.</summary>
        private string StaleNote(Session session)
        {
            var settings = session.Host.Settings;
            var files = new List<string> { _settingsPath };
            foreach (var link in settings.Secs.Where(s => !s.IsPartner))
            {
                if (settings.Resolve(link.SmdFile) is { } smd) files.Add(smd);
                if (settings.Resolve(link.ScenarioFolder) is { } folder && Directory.Exists(folder)) files.AddRange(Directory.GetFiles(folder, "*" + Scenario.Extension));
            }

            var changed = files.Distinct(StringComparer.OrdinalIgnoreCase).Where(f => File.Exists(f) && File.GetLastWriteTimeUtc(f) > session.StartedAt).Select(Shown).ToList();
            return changed.Count == 0 ? string.Empty : "\n띄운 뒤에 바뀐 파일이 있다: " + string.Join(", ", changed) + ". 바뀐 내용으로 보려면 sim_stop, sim_start로 다시 띄운다.";
        }

        private static async Task ConnectedAsync(IEnumerable<SecsLink> links, TimeSpan limit, CancellationToken cancel)
        {
            var waiting = links.ToList();
            var until = DateTime.UtcNow + limit;
            while (waiting.Any(l => !l.IsReady) && DateTime.UtcNow < until) await Task.Delay(50, cancel).ConfigureAwait(false);
        }

        // ── 도움 ──

        private SimulatorSettings LoadSettings()
        {
            if (!File.Exists(_settingsPath))
                throw new InvalidDataException("설정 파일이 아직 없다: " + _settingsPath + ". 먼저 이 파일을 쓴다. 쓰는 법은 sim_guide {\"part\": \"settings\"}, 메시지 정의는 sim_guide {\"part\": \"smd\"}.");
            try
            {
                return SimulatorSettings.Load(_settingsPath);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                throw new InvalidDataException("설정을 읽지 못했다(" + _settingsPath + "): " + ex.Message, ex);
            }
        }

        private SmdFile LoadSmd(SimulatorSettings settings, SecsLinkSettings link)
        {
            var path = settings.Resolve(link.SmdFile) ?? throw new InvalidDataException("연결 " + link.Name.Trim() + "에 smdFile이 없다. 설정에 적고 SMD를 만든다(sim_guide {\"part\": \"smd\"}).");
            try
            {
                return SmdFile.Load(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SmdException || ex is System.Xml.XmlException)
            {
                throw new InvalidDataException("SMD를 읽지 못했다(" + path + "): " + ex.Message, ex);
            }
        }

        private static SecsLinkSettings PickLink(SimulatorSettings settings, string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                if (settings.Secs.Count == 1) return settings.Secs[0];
                throw new ArgumentException(settings.Secs.Count == 0 ? "설정에 SECS 연결(secs:)이 없다." : "연결이 여럿이다. link를 적는다: " + string.Join(", ", settings.Secs.Select(s => s.Name.Trim())) + ".");
            }

            // 상대는 같은 SMD를 쓴다.
            var wanted = name!.Trim();
            if (wanted.EndsWith(PartnerLinks.Suffix, StringComparison.OrdinalIgnoreCase)) wanted = wanted.Substring(0, wanted.Length - PartnerLinks.Suffix.Length);
            return settings.Secs.FirstOrDefault(s => string.Equals(s.Name.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                   ?? throw new ArgumentException("연결 '" + name + "'가 없다. 있는 연결: " + string.Join(", ", settings.Secs.Select(s => s.Name.Trim())) + ".");
        }

        private static SecsLink PickLink(SimulatorHost host, string? name)
        {
            SecsRuntime runtime;
            if (string.IsNullOrWhiteSpace(name))
            {
                var mine = host.Secs.Where(s => s.Settings.Enabled && !s.Settings.IsPartner).ToList();
                if (mine.Count != 1) throw new ArgumentException("연결이 여럿이다. link를 적는다: " + string.Join(", ", host.Secs.Select(s => s.Name)) + ".");
                runtime = mine[0];
            }
            else
            {
                runtime = host.Secs.FirstOrDefault(s => string.Equals(s.Name, name!.Trim(), StringComparison.OrdinalIgnoreCase))
                          ?? throw new ArgumentException("띄운 연결에 '" + name + "'가 없다. 있는 연결: " + string.Join(", ", host.Secs.Select(s => s.Name)) + "." +
                                                         (name!.Trim().EndsWith(PartnerLinks.Suffix, StringComparison.OrdinalIgnoreCase) ? " 상대는 sim_start partner: true로 띄웠을 때만 있다." : string.Empty));
            }

            return runtime.Link ?? throw new InvalidOperationException("연결 " + runtime.Name + "를 띄우지 못했다: " + runtime.Error);
        }

        /// <summary>설정 파일 폴더 안이면 그 폴더 기준 경로, 밖이면 전체 경로.</summary>
        private string Shown(string path)
        {
            var folder = Path.GetDirectoryName(_settingsPath)!.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            return full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && full.Length > folder.Length ? full.Substring(folder.Length) : full;
        }

        /// <summary>상대 경로는 지금 폴더(에이전트의 작업 폴더)에서, 없으면 설정 파일 폴더에서 찾는다.</summary>
        private string FindFile(string path)
        {
            if (Path.IsPathRooted(path)) return ExpectationPaths.FullPath(path);
            var fromCurrent = ExpectationPaths.FullPath(path);
            if (Found(fromCurrent)) return fromCurrent;
            var fromSettings = ExpectationPaths.FullPath(Path.Combine(Path.GetDirectoryName(_settingsPath)!, path));
            return Found(fromSettings) ? fromSettings : fromCurrent;

            // *.expect.yaml 같은 꼴이면 맞는 파일이 하나라도 있는 쪽.
            static bool Found(string full)
            {
                if (!ExpectationPaths.IsPattern(full)) return File.Exists(full);
                try
                {
                    return ExpectationPaths.Resolve(full).Count > 0;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }

        private static Task<McpToolResult> Done(StringBuilder text) => Task.FromResult(new McpToolResult(text.ToString().TrimEnd()));
    }
}
