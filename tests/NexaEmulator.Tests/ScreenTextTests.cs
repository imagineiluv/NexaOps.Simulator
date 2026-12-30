using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NexaEmulator.Configuration;
using NexaEmulator.Desktop;
using NexaEmulator.Desktop.ViewModels;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaEmulator.Workflows;
using NexaOps.Common;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>화면에 보이는 글: 진행 표의 결과, 빈 통신 표, 설정 이름.</summary>
    public class ScreenTextTests
    {
        private static RunRow Row(RunEventKind kind, string? status, string message = "") =>
            new RunRow(new RunEvent(1, "EQ01_PLC", "wf", "LOT 시작", kind, "write1", status, message, DateTimeOffset.Now));

        [Theory]
        [InlineData(RunEventKind.RunFinished, "Succeeded", "성공", "success")]
        [InlineData(RunEventKind.RunFinished, "Faulted", "실패", "danger")]
        [InlineData(RunEventKind.RunFinished, "Canceled", "취소", "danger")]
        [InlineData(RunEventKind.NodeFinished, "out", "완료", "success")]
        [InlineData(RunEventKind.NodeFinished, "false", "거짓", "success")]
        [InlineData(RunEventKind.NodeFinished, "matched", "조건 맞음", "success")]
        [InlineData(RunEventKind.NodeFinished, "timeout", "시간 초과", "warning")]
        [InlineData(RunEventKind.NodeFinished, "실패", "실패", "danger")]
        [InlineData(RunEventKind.Notice, "예약", "예약", "accent")]
        [InlineData(RunEventKind.RunStarted, null, "", "accent")]
        public void Results_are_shown_in_korean(RunEventKind kind, string? status, string expected, string tone)
        {
            var row = Row(kind, status);
            Assert.Equal((expected, tone), (row.StatusText, row.Tone));
        }

        /// <summary>노드마다 나가는 포트가 표에 영어로 남지 않는다. 새 노드를 더할 때 빠뜨리지 않게 모두 본다.</summary>
        [Fact]
        public void Every_node_port_has_a_name()
        {
            foreach (var type in EmulatorNodeTypes.All)
            {
                Assert.Equal(type.DisplayName, Row(RunEventKind.NodeStarted, null, type.TypeId).Message);
                foreach (var port in type.OutputPorts)
                {
                    Assert.NotEqual(port, Row(RunEventKind.NodeFinished, port).StatusText);
                    Assert.NotEqual(port, PortRow.Describe(port));
                }
            }
        }

        /// <summary>노드 설명과 속성 이름은 화면의 다른 글처럼 명사형으로 끝난다("…한다."가 아니다).</summary>
        [Fact]
        public void Node_texts_end_like_the_rest_of_the_screen()
        {
            foreach (var type in EmulatorNodeTypes.All)
            {
                Assert.DoesNotMatch(PlainEnding, type.Description);
                foreach (var property in type.Properties) Assert.DoesNotMatch(PlainEnding, property.DisplayName);
            }
        }

        [Fact]
        public void Settings_findings_end_like_the_rest_of_the_screen()
        {
            var settings = new EmulatorSettings { Remote = new RemoteSettings { Enabled = true, Port = 5001 } };
            Assert.All(SettingsChecker.Check(settings), f => Assert.DoesNotMatch(PlainEnding, f.Message));
            settings.Devices.Add(new DeviceSettings { Name = "A", ListenAddress = "0.0.0.0", Port = 5001 });
            settings.Devices.Add(new DeviceSettings { Name = "a", ListenAddress = "127.0.0.1", Port = 5001, MapFile = "nope.xml", IoDriverName = "X" });
            settings.Devices.Add(new DeviceSettings { Name = " ", ListenAddress = "pc01", Port = 70000, MapFile = "nope.xml", IoConfigFile = "nope.json", Enabled = false });
            settings.Devices.Add(new DeviceSettings { Name = "B", Port = 0, MapFile = "nope.xml", WorkflowFolder = "nope-folder" });
            var findings = SettingsChecker.Check(settings);
            Assert.True(findings.Count >= 14, string.Join("\n", findings));
            Assert.All(findings, f => Assert.DoesNotMatch(PlainEnding, f.Message));
        }

        /// <summary>
        /// 창의 표와 알림에 그대로 보이는 로직 쪽 글도 명사형으로 끝낸다. 콘솔 명령(그 도움말과 확인 질문 포함), 원격 제어, MCP의 글은 화면에 나오지 않아 뺀다.
        /// </summary>
        [Fact]
        public void 화면의_글은_명사형으로_끝난다()
        {
            var ending = new Regex("(니다|세요|까요|(?<!마|보)다)(?=[.:!?(]|$)", RegexOptions.Multiline);
            var consoleOnly = new[]
            {
                "ClientTarget.cs", "HeadlessRunner.cs", "HeadlessService.cs", "RemoteControlServer.cs", "McBench.cs", "CommLogReplay.cs", "WorkflowLogCommand.cs",
            };
            var core = Path.Combine(TestSupport.RepoRoot(), "src", "NexaEmulator.Core");
            var files = new[] { "Configuration", "Logs", "Runtime", "Tags", "Testing", "Workflows" }.SelectMany(d => Directory.GetFiles(Path.Combine(core, d), "*.cs"))
                .Where(f => !consoleOnly.Contains(Path.GetFileName(f))).ToList();
            Assert.True(files.Count > 40, "본 파일 " + files.Count + "개");
            var spoken = files.SelectMany(f => File.ReadAllLines(f).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .SelectMany(line => Regex.Matches(line, "\"((?:[^\"\\\\]|\\\\.)*)\"").Cast<Match>())
                .Select(m => m.Groups[1].Value.Replace("\\n", "\n")).Where(text => ending.IsMatch(text)).Select(text => Path.GetFileName(f) + ": " + text)).ToList();
            Assert.True(spoken.Count == 0, string.Join("\n", spoken));
        }

        private const string PlainEnding = @"다([.)(:]|$)";

        [Fact]
        public void Only_a_node_start_turns_a_type_into_a_name()
        {
            Assert.Equal("my.node", Row(RunEventKind.NodeStarted, null, "my.node").Message);
            Assert.Equal("plc.write", Row(RunEventKind.NodeFinished, "out", "plc.write").Message);
        }

        [Fact]
        public async Task Empty_comm_table_tells_where_to_connect()
        {
            var catalog = TagCatalog.Load(TestSupport.Sample("EQ01_PLC_MAP.xml"), null, null);
            await using var local = new PlcDevice("LOADER", IPAddress.Loopback, 0, catalog);
            await using var any = new PlcDevice("MAIN", IPAddress.Any, 0, catalog);
            var devices = new[] { local, any };
            Assert.StartsWith("접속을 받는 장치 없음.", CommRow.DescribeEmpty(devices));

            await any.StartAsync();
            var text = CommRow.DescribeEmpty(devices);
            Assert.EndsWith("\nMAIN  이 PC의 IP:" + any.LocalEndPoint!.Port, text);
            Assert.DoesNotContain("LOADER", text);

            await local.StartAsync();
            text = CommRow.DescribeEmpty(devices);
            Assert.Contains("\nLOADER  127.0.0.1:" + local.LocalEndPoint!.Port + "\n", text);
            Assert.Contains("0.0.0.0", text);

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, local.LocalEndPoint.Port);
            await TestSupport.EventuallyAsync(() => local.ConnectedClientCount == 1, "클라이언트가 붙지 않았다");
            Assert.StartsWith("아직 기록 없음. 클라이언트가 값을 쓰면", CommRow.DescribeEmpty(devices));
        }

        [Theory]
        [InlineData(@"C:\work\samples\scenario\emulator.yaml", @"scenario\emulator.yaml")]
        [InlineData(@"C:\emulator.yaml", "emulator.yaml")]
        [InlineData("emulator.yaml", "emulator.yaml")]
        public void Settings_name_keeps_the_folder(string path, string expected) => Assert.Equal(expected, SettingsWindow.ShortName(path));
    }
}
