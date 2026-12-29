using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NexaEmulator.Logs;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaEmulator.Workflows;
using NexaFramework.Workflow.Runtime;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>로그 읽기, 로그에서 워크플로우 만들기, 새로 쓴 값만 기다리기, 콘솔 --workflow-from-log.</summary>
    public class WorkflowFromLogTests
    {
        private static TagCatalog Catalog(bool io = false) =>
            TagCatalog.Load(TestSupport.Sample("EQ01_PLC_MAP.xml"), io ? TestSupport.Sample("IOConfig.json") : null, io ? "EQ01_PLC" : null);

        private static WorkflowFromLog Build(string text, bool writerIsEquipment = false) =>
            WorkflowFromLog.Build(WorkflowFromLog.Resolve(PlcLog.Detect(text).Entries, Catalog(), writerIsEquipment).Steps, "log-1", "로그 재현 1");

        private static string Shape(WorkflowModel model) => string.Join(" | ", model.Nodes.Select(n => n.TypeId + " " + n.Summary()));

        // ── 읽기

        [Theory]
        [InlineData("[INFO] (SEND-EQ) [Driver: MAIN01    , Tag: LOT_START_REQ      = 1,LOT-1,24     , Address: D1234]", PlcLogDirection.Sent, "MAIN01", "LOT_START_REQ", "1,LOT-1,24", null)]
        [InlineData("2026-12-29 10:00:00.1234\tINFO\tPLC\t(RECV-EQ) Driver:X, Tag:Y = V", PlcLogDirection.Received, "X", "Y", "V", "2026-12-29 10:00:00.1234")]
        [InlineData("(RECV-EQ) [Driver: A, Tag: Y = , Address: D1]", PlcLogDirection.Received, "A", "Y", "", null)]
        [InlineData("10:00:01 SEND LOT_START_REQ.REQ = 1", PlcLogDirection.Sent, "", "LOT_START_REQ.REQ", "1", "10:00:01")]
        [InlineData("Tag: IN_OUT = RECV", PlcLogDirection.Unknown, "", "IN_OUT", "RECV", null)]
        public void Common_lines_are_read_without_a_format_file(string line, PlcLogDirection direction, string device, string tag, string value, string? time)
        {
            var entry = Assert.Single(PlcLog.Detect(line).Entries);
            Assert.Equal((direction, device, tag, value, time), (entry.Direction, entry.Device, entry.Tag, entry.Value, entry.Time));
        }

        [Fact]
        public void The_format_that_reads_most_is_chosen()
        {
            var problems = new List<string>();
            var formats = PlcLogFormat.LoadAll(new[] { TestSupport.Sample("log-formats") }, problems);
            Assert.Empty(problems);
            var log = PlcLog.Detect("[10:00:01.200] W EQ01_PLC LOT_START_REQ/REQ -> 1\n[10:00:01.500] R EQ01_PLC LOT_START_REPLY/REPLY -> 1", formats);
            Assert.Equal("예제 PLC 로그", log.Format.Name);
            Assert.Equal(new[] { "EQ01_PLC" }, log.Devices);
            Assert.Equal(new[] { "REQ", "REPLY" }, log.Entries.Select(e => e.Item));

            Assert.Same(PlcLogFormat.Client, PlcLog.Detect(File.ReadAllText(TestSupport.Sample("client-example.log")), formats).Format);
            Assert.Throws<FormatException>(() => PlcLogFormat.Parse("{ \"name\": \"x\", \"header\": \"(?<tag>.)\" }"));
        }

        /// <summary>클라이언트의 일반 로그: 탭으로 나눈 칸의 Message에 값이 있고, 뒤에 호출 위치 칸이 이어진다.</summary>
        [Fact]
        public void The_client_log_is_recognised_in_every_shape()
        {
            const string head = "2026-12-29 10:00:0";
            var log = PlcLog.Detect("Time\tLevel\tLogger\tMessage\tException\tCallClass\n" +
                head + "1.1000\tInfo\tMain\t[INFO] (SEND-EQ) [Driver: EQ01_PLC  , Tag: LOT_START_REQ_BLOCK                           = 1,LOT-1,24           , Address: D2000]\t\tUtility\n" +
                head + "1.2000\tInfo\tMain\t[INFO] (SEND-EQ) [Driver: EQ01_PLC  , Tag: LOT_START_REQ                                 = 0                   ]\t\tUtility\n" +
                head + "1.3000\tInfo\tMain\t[INFO] (RECV-EQ) Driver:EQ01_PLC, Tag:EQ_STATUS = 1,1,1,0\t\tServer\n" +
                head + "1.4000\tInfo\tMain\t[INFO] (READ-EQ) [Driver: EQ01_PLC  , Tag: LOT_START_REPLY_BLOCK                         =                     , Address: D2100]\t\tUtility\n" +
                head + "1.5000\tError\tMain\t[INFO] (SEND-EQ) [Driver: NOPE      , DriverID not included in the Map file. Tag: X_BLOCK     = 1                    , Address: D0]\t\tUtility\n" +
                head + "1.6000\tInfo\tMain\t[INFO] (SEND-EQ) S6F11 - 123. [SystemBytes Information: TC(1)->EQ(2)]\t\tHsms\n" +
                head + "1.7000\tError\tMain\t[EXCP] LotInfo is Null. [Driver: EQ01_PLC, Tag: LOT_START_REQ, PanelID: A]\t\tUtility");
            Assert.Same(PlcLogFormat.Client, log.Format);
            Assert.Equal(new[] { ("LOT_START_REQ_BLOCK", "1,LOT-1,24"), ("LOT_START_REQ", "0"), ("EQ_STATUS", "1,1,1,0"), ("LOT_START_REPLY_BLOCK", "") }, log.Entries.Select(e => (e.Tag, e.Value)));
            Assert.Equal(new[] { PlcLogDirection.Sent, PlcLogDirection.Sent, PlcLogDirection.Received, PlcLogDirection.Received }, log.Entries.Select(e => e.Direction));
            Assert.Equal(new[] { "EQ01_PLC" }, log.Devices);
            Assert.All(log.Entries, e => Assert.StartsWith(head, e.Time));
        }

        /// <summary>클라이언트의 표준 로그: 날짜와 시각이 다른 칸이고 쉼표가 든 값은 따옴표로 묶는다. SECS 줄이 섞여 있다.</summary>
        [Fact]
        public void The_client_csv_log_is_recognised()
        {
            var log = PlcLog.Detect("Date,Time,LogType,LogCategory,ModuleID,EventID_EventTag_RCMD_Action,SF_EventValue_PickCnt,SystemByte_DataTag_PlaceCnt\n" +
                "2026-12-29,10:00:01.100,Dw,,010,LOT_START_REQ(D2000),\"1,LOT-1,24\",,,\n" +
                "2026-12-29,10:00:01.200,H2,,010,101,S6F11,55,,\n" +
                "2026-12-29,10:00:01.600,Dr,,010,LOT_START_REPLY(D2100),\"1,0\",,,\n" +
                "2026-12-29,10:00:01.900,Dr,,010,LOT_START_REQ(D2000),\"1,LOT-1,24\",,,");
            Assert.Same(PlcLogFormat.ClientCsv, log.Format);
            Assert.Equal(TimeSpan.FromMilliseconds(500), PlcLog.Between(log.Entries[0].Time, log.Entries[1].Time));

            // 쓴 값을 다시 읽은 줄은 설비가 바꾼 것이 아니다.
            var made = WorkflowFromLog.Build(WorkflowFromLog.Resolve(WorkflowFromLog.EntriesOf(log, "EQ01_PLC")!, Catalog()).Steps, "a", "a");
            Assert.Equal(new[] { "plc.wait", "delay", "plc.write" }, made.Model.Nodes.Select(n => n.TypeId));
            Assert.Equal(4, Assert.Single(made.Unchanged).Entry.Line - 1);
        }

        /// <summary>따옴표가 든 값: 클라이언트는 칸을 큰따옴표로 묶고 안의 따옴표를 두 번 적는다.</summary>
        [Theory]
        [InlineData("2026-12-29 10:00:01.1000\tInfo\tMain\t\"[INFO] (SEND-EQ) [Driver: EQ01_PLC  , Tag: LOT_START_REQ_BLOCK = 1,A \"\"B\"\",24  , Address: D2000]\"\t\tUtility")]
        [InlineData("2026-12-29 10:00:01.1000\tInfo\tMain\t\"[INFO] (RECV-EQ) Driver:EQ01_PLC, Tag:LOT_START_REQ_BLOCK = 1,A \"\"B\"\",24\"\t\tServer")]
        [InlineData("2026-12-29,10:00:01.100,Dw,,EQ01_PLC,LOT_START_REQ_BLOCK(D2000),\"1,A \"\"B\"\",24\",,,")]
        public void Doubled_quotes_in_a_quoted_column_are_one_quote(string line)
        {
            var log = PlcLog.Detect(line);
            Assert.NotSame(PlcLogFormat.Auto, log.Format);
            var entry = Assert.Single(log.Entries);
            Assert.Equal(("EQ01_PLC", "LOT_START_REQ_BLOCK", "1,A \"B\",24"), (entry.Device, entry.Tag, entry.Value));
        }

        [Fact]
        public void Reading_can_be_stopped()
        {
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var entries = PlcLog.Detect("SEND LOT_START_REQ.REQ = 1").Entries;
            Assert.ThrowsAny<OperationCanceledException>(() => PlcLog.Detect("SEND LOT_START_REQ.REQ = 1", null, stop.Token));
            Assert.ThrowsAny<OperationCanceledException>(() => WorkflowFromLog.Resolve(entries, Catalog(), false, stop.Token));
        }

        [Fact]
        public void Values_that_do_not_change_are_not_written_again()
        {
            var made = Build("10:00:01 RECV EQ_STATUS.MODE = 1\n10:00:02 READ EQ_STATUS.MODE = 1\n10:00:03 RECV EQ_STATUS.MODE = 2");
            Assert.Equal(new[] { "plc.write", "delay", "plc.write" }, made.Model.Nodes.Select(n => n.TypeId));
            Assert.Equal("2000", made.Model.Nodes[1].GetText("ms")); // 뺀 줄의 시각은 간격을 줄이지 않는다.
            Assert.Single(made.Unchanged);
        }

        [Theory]
        [InlineData("10:00:01", "10:00:01.250", 250)]
        [InlineData("23:59:59.900", "00:00:00.100", 200)]
        [InlineData("10:00:01.100", "10:00:01.050", 0)]
        [InlineData("2026-12-29 23:59:59.0000", "2026-12-30 00:00:01.0000", 2000)]
        public void Time_between_lines(string from, string to, int ms) => Assert.Equal(TimeSpan.FromMilliseconds(ms), PlcLog.Between(from, to));

        [Fact]
        public void Lines_can_be_chosen_by_time()
        {
            var entries = PlcLog.Detect(File.ReadAllText(TestSupport.Sample("client-example.log"))).Entries;
            Assert.Equal(new[] { 5, 6, 7 }, PlcLog.Select(entries, "10:00:02", "2026-12-29 10:00:03.1").Select(e => e.Line));
            Assert.Throws<ArgumentException>(() => PlcLog.Select(entries, "아침", null));
        }

        // ── 만들기

        [Fact]
        public void The_sample_log_becomes_writes_waits_and_delays()
        {
            var found = WorkflowFromLog.Resolve(PlcLog.Detect(File.ReadAllText(TestSupport.Sample("client-example.log"))).Entries, Catalog());
            Assert.Empty(found.Excluded);
            var made = WorkflowFromLog.Build(found.Steps, "log-1", "로그 재현 1");
            Assert.Equal(new[] { "plc.write", "plc.wait", "delay", "plc.write", "plc.wait", "delay", "plc.write", "delay", "plc.write" }, made.Model.Nodes.Select(n => n.TypeId));
            Assert.Equal((7, 2, 3), (made.WriteCount, made.WaitCount, made.DelayCount));
            Assert.Equal(new[] { "500", "400", "2000" }, made.Model.Nodes.Where(n => n.TypeId == "delay").Select(n => n.GetText("ms")));

            var waits = made.Model.Nodes.Where(n => n.TypeId == "plc.wait").ToList();
            Assert.All(waits, w => Assert.Equal(("LOT_START_REQ", "REQ", "30000", "written"), (w.GetText("tag"), w.GetText("item"), w.GetText("timeoutMs"), w.GetText("accept"))));
            Assert.Equal(new[] { "1", "0" }, waits.Select(w => w.GetText("value")));

            Assert.Equal(TriggerKind.Manual, made.Model.Trigger.Kind);
            Assert.Empty(made.Model.CheckTags(Catalog()));
            Assert.Empty(made.Model.Compile().Errors);
            Assert.Empty(WorkflowChecker.ShapeWarnings(made.Model, Array.Empty<string>()));
        }

        [Fact]
        public void The_writer_of_the_log_decides_who_waits()
        {
            const string log = "10:00:01 SEND LOT_START_REQ.REQ = 1\n10:00:02 RECV LOT_START_REPLY.REPLY = 1";
            Assert.Equal(new[] { "plc.wait", "delay", "plc.write" }, Build(log).Model.Nodes.Select(n => n.TypeId));
            Assert.Equal(new[] { "plc.write", "plc.wait" }, Build(log, writerIsEquipment: true).Model.Nodes.Select(n => n.TypeId));
        }

        [Fact]
        public void Close_writes_join_only_while_the_order_is_kept()
        {
            // 같은 항목을 두 번 쓰거나 다른 블록 뒤에 앞 블록으로 돌아오면 노드를 나눈다.
            var twice = Build("10:00:01.00 RECV EQ_SIGNAL.READY = 1\n10:00:01.01 RECV EQ_SIGNAL.BUSY = 1\n10:00:01.02 RECV EQ_SIGNAL.READY = 0").Model;
            Assert.Equal(2, twice.Nodes.Count);
            Assert.Equal("EQ_SIGNAL.READY = 1\nEQ_SIGNAL.BUSY = 1", twice.Nodes[0].GetText("writes"));
            Assert.Equal("0", twice.Nodes[1].GetText("value"));

            var back = Build("10:00:01.00 RECV EQ_SIGNAL.READY = 1\n10:00:01.01 RECV EQ_STATUS.MODE = 1\n10:00:01.02 RECV EQ_SIGNAL.BUSY = 1").Model;
            Assert.Equal(2, back.Nodes.Count);
        }

        [Fact]
        public void Lines_that_cannot_be_used_are_listed_with_the_reason()
        {
            var found = WorkflowFromLog.Resolve(PlcLog.Detect(
                "SEND NOPE = 1\nTag: EQ_STATUS = 1\nRECV EQ_STATUS.MODE = 많음\nRECV LOT_START_REPLY = 1,2,3\nRECV EQ_STATUS.NOPE = 1").Entries, Catalog());
            Assert.Empty(found.Steps);
            Assert.Equal(5, found.Excluded.Count);
            Assert.Equal("1번 줄 NOPE · MAP에 없는 태그", found.Excluded[0].ToString());
            Assert.EndsWith("보낸 쪽을 알 수 없음", found.Excluded[1].ToString());
            Assert.StartsWith("3번 줄 EQ_STATUS.MODE · MODE 값 '많음'", found.Excluded[2].ToString());
            Assert.EndsWith("값 3개, 블록 LOT_START_REPLY의 항목 2개", found.Excluded[3].ToString());
        }

        [Fact]
        public void Io_names_and_braces_in_values_survive()
        {
            var steps = WorkflowFromLog.Resolve(PlcLog.Detect("RECV EQ01_LOT_START_REQ = 1,A{B};C,3").Entries, Catalog(io: true)).Steps;
            var model = WorkflowFromLog.Build(steps, "a", "a").Model;
            Assert.Empty(model.CheckTags(Catalog(io: true)));
            var entry = WriteList.Parse(model.Nodes[0].GetText("writes"), null)[1];
            Assert.Equal(("LOT_START_REQ", "LOT_ID", "A{{B}};C"), (entry.Tag, entry.Item, entry.Value));
        }

        [Fact]
        public void Too_many_nodes_are_refused()
        {
            var log = string.Join("\n", Enumerable.Range(0, WorkflowFromLog.MaxNodes + 1).Select(i => "SEND LOT_START_REQ.REQ = " + i % 2));
            Assert.Contains("태그나 시간을 골라", Assert.Throws<FormatException>(() => Build(log)).Message);
        }

        [Fact]
        public void The_emulators_own_log_is_read_through_the_map()
        {
            const string head = "2026-12-29 10:00:0";
            var log = PlcLog.Detect("시각\t장치\t구분\t주소\t크기\t태그\t데이터\n" +
                head + "1.000\tEQ01_PLC\t연결\t127.0.0.1:1\t-\t#1\t-\n" +
                head + "1.100\tEQ01_PLC\t쓰기\tD2000\t×1\tLOT_START_REQ\t0001\n" +
                head + "1.600\tEQ01_PLC\t내부 쓰기\tD2100\t×2\tLOT_START_REPLY\t0001 0000\n" +
                head + "1.700\tEQ01_PLC\t쓰기\tD9000\t×1\t-\t0001");
            Assert.Same(PlcLogFormat.Comm, log.Format);

            // 이 기록은 누가 썼는지 적혀 있으므로 로그를 남긴 쪽을 바꿔도 같다.
            foreach (var equipment in new[] { false, true })
            {
                var found = WorkflowFromLog.Resolve(log.Entries, Catalog(), equipment);
                Assert.Equal(new[] { true, false }, found.Steps.Select(s => s.ByClient));
                Assert.Equal("REPLY = 1, RESULT = 0", found.Steps[1].ValuesText);
                Assert.StartsWith("5번 줄 D9000", Assert.Single(found.Excluded).ToString());
            }
        }

        [Fact]
        public void Workflows_that_write_the_same_block_by_themselves_are_named()
        {
            var made = Build("RECV LOT_START_REPLY = 1,0").Model;
            var others = WorkflowEngine.LoadFolder(TestSupport.Sample("workflows", "EQ01_PLC"), null).Select(e => e.Model).ToList();
            Assert.NotEmpty(WorkflowFromLog.WritersOfSame(made, others, Catalog()));
            Assert.Empty(WorkflowFromLog.WritersOfSame(Build("RECV PROCESS_DATA.COUNT = 1").Model, others, Catalog()));
        }

        // ── 새로 쓴 값만 기다리기

        private static async Task WithEngine(WorkflowModel model, Func<PlcDevice, McTestClient, Func<Task<RunSummary?>>, List<RunEvent>, Task> test)
        {
            var device = new PlcDevice("EQ01_PLC", IPAddress.Loopback, 0, Catalog());
            await device.StartAsync();
            var folder = Path.Combine(Path.GetTempPath(), "nexa-log-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                await using (device)
                {
                    model.Save(Path.Combine(folder, model.Id + ".workflow"));
                    using var engine = new WorkflowEngine(device, folder);
                    var events = new List<RunEvent>();
                    engine.Progress += (s, e) => { lock (events) events.Add(e); };
                    engine.Reload();
                    using var client = await McTestClient.ConnectAsync(device.LocalEndPoint!.Port);
                    await test(device, client, async () => await engine.RunAsync(engine.Workflows.Single(), "시험"), events);
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        private static bool Has(List<RunEvent> events, RunEventKind kind, string node)
        {
            lock (events) return events.Any(e => e.Kind == kind && e.NodeId == node);
        }

        private static string? Port(List<RunEvent> events, string node)
        {
            lock (events) return events.LastOrDefault(e => e.Kind == RunEventKind.NodeFinished && e.NodeId == node)?.Status;
        }

        [Fact]
        public async Task An_old_equal_value_does_not_pass_but_a_short_pulse_during_another_node_does()
        {
            var made = Build("10:00:01.0 RECV EQ_STATUS.MODE = 1\n10:00:01.5 RECV EQ_STATUS.MODE = 2\n10:00:02 SEND LOT_START_REQ.REQ = 1\n10:00:02.01 SEND LOT_START_REQ.REQ = 0\n10:00:02.02 RECV LOT_START_REPLY.REPLY = 1").Model;
            await WithEngine(made, async (device, client, run, events) =>
            {
                await client.WriteWordsAsync(McTestClient.D, 2000, 1); // 앞 회차에서 남은 값
                var running = run();
                await TestSupport.EventuallyAsync(() => Has(events, RunEventKind.NodeStarted, "delay1"), "기다리기가 시작돼야 한다");
                Assert.False(Has(events, RunEventKind.NodeFinished, "delay1"));

                // 아직 기다리는 노드가 아닌데 켜졌다 꺼진다.
                await client.WriteWordsAsync(McTestClient.D, 2000, 0);
                await client.WriteWordsAsync(McTestClient.D, 2000, 1);
                await client.WriteWordsAsync(McTestClient.D, 2000, 0);
                Assert.Equal(WorkflowRunStatus.Succeeded, (await running)!.Status);
                Assert.Equal(("matched", "matched"), (Port(events, "wait1"), Port(events, "wait2")));
                Assert.Equal("1", device.ReadItem("LOT_START_REPLY", "REPLY"));
            });
        }

        /// <summary>글자만 쓴 줄은 로그와 다른 LOT이어도 지나간다. 지운 줄은 지울 때 지나간다.</summary>
        [Fact]
        public async Task A_line_with_only_text_waits_for_any_new_text()
        {
            var made = Build("10:00:01 SEND LOT_START_REQ.LOT_ID = LOT-1\n10:00:02 SEND LOT_START_REQ.LOT_ID = \n10:00:02.01 RECV LOT_START_REPLY.REPLY = 1").Model;
            var waits = made.Nodes.Where(n => n.TypeId == "plc.wait").ToList();
            Assert.Equal(new[] { ("LOT_ID", "ne", ""), ("LOT_ID", "eq", "") }, waits.Select(w => (w.GetText("item"), w.GetText("op"), w.GetText("value"))));
            Assert.Equal("LOT_START_REQ.LOT_ID ≠ (빈 값) 새로 쓰기 (30000ms)", waits[0].Summary());
            Assert.Empty(made.CheckTags(Catalog()));
            Assert.Empty(made.Compile().Errors);

            await WithEngine(made, async (device, client, run, events) =>
            {
                var running = run();
                await TestSupport.EventuallyAsync(() => Has(events, RunEventKind.NodeStarted, "wait1"), "기다리기가 시작돼야 한다");
                var item = Catalog().FindBlock("LOT_START_REQ")!.FindItem("LOT_ID")!;
                var text = ItemCodec.Encode(item.Representation, "LOT-0002", item.Points, item.Multiplier).ToArray();
                await client.WriteWordsAsync(McTestClient.D, 2000 + item.Offset, text);
                await TestSupport.EventuallyAsync(() => Port(events, "wait1") == "matched", "다른 LOT이어도 지나가야 한다");
                Assert.False(Has(events, RunEventKind.NodeFinished, "wait2"));
                await client.WriteWordsAsync(McTestClient.D, 2000 + item.Offset, new ushort[text.Length]);
                Assert.Equal(WorkflowRunStatus.Succeeded, (await running)!.Status);
                Assert.Equal("1", device.ReadItem("LOT_START_REPLY", "REPLY"));
            });
        }

        [Fact]
        public async Task Without_a_new_client_write_the_wait_times_out()
        {
            var made = Build("SEND LOT_START_REQ.REQ = 1").Model;
            made.Nodes[0].SetText(made.Nodes[0].Type!.Properties.Single(p => p.Name == "timeoutMs"), "200");
            await WithEngine(made, async (device, client, run, events) =>
            {
                await client.WriteWordsAsync(McTestClient.D, 2000, 1);
                var running = run();
                device.WriteItem("LOT_START_REQ", "REQ", "1"); // 설비 쪽 쓰기는 세지 않는다
                await running;
                Assert.Equal("timeout", Port(events, "wait1"));

                // 기본(지금 값부터)은 그대로 지나간다.
                Assert.Equal(string.Empty, new WorkflowModel("a", "a").AddNode(EmulatorNodeTypes.Find("plc.wait")!, 0, 0).GetText("accept"));
            });
        }

        [Fact]
        public void New_writes_only_cannot_be_joined_with_other_conditions()
        {
            var model = Build("SEND LOT_START_REQ.REQ = 1").Model;
            var node = model.Nodes[0];
            var accept = node.Type!.Properties.Single(p => p.Name == "accept");
            node.SetText(node.Type.Properties.Single(p => p.Name == "also"), "EQ_STATUS.MODE = 1");
            Assert.Contains(model.CheckTags(Catalog()), p => p.Contains("accept: written"));
            node.SetText(accept, "now");
            Assert.False(node.Properties.ContainsKey("accept"));
            Assert.Throws<FormatException>(() => node.SetText(accept, "nope"));
        }

        // ── 콘솔

        private static async Task<(int Code, string Output)> Run(params string[] args)
        {
            var output = new StringWriter();
            var code = await HeadlessRunner.RunAsync(HeadlessOptions.Parse(args), output, CancellationToken.None);
            return (code, output.ToString());
        }

        [Fact]
        public async Task The_console_writes_a_new_file_and_never_overwrites()
        {
            var folder = Path.Combine(Path.GetTempPath(), "nexa-log-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var settings = Path.Combine(folder, "emulator.yaml");
                File.WriteAllText(settings, "devices:\n  - name: EQ01_PLC\n    port: 5000\n    mapFile: '" + TestSupport.Sample("EQ01_PLC_MAP.xml") + "'\n    workflowFolder: wf\n");
                var log = TestSupport.Sample("client-example.log");

                var (code, output) = await Run(settings, "--workflow-from-log", log);
                Assert.True(code == HeadlessExitCode.Ok, output);
                var first = Path.Combine(folder, "wf", "log-1.workflow");
                Assert.Empty(WorkflowModel.Load(first).CheckTags(Catalog()));
                Assert.Equal("로그 재현 1", WorkflowModel.Load(first).Name);

                (code, output) = await Run(settings, "--workflow-from-log", log, "--tags", "EQ_SIGNAL");
                Assert.Equal(HeadlessExitCode.Ok, code);
                Assert.All(WorkflowModel.Load(Path.Combine(folder, "wf", "log-2.workflow")).Nodes, n => Assert.NotEqual("plc.wait", n.TypeId));

                var before = File.ReadAllBytes(first);
                (code, output) = await Run(settings, "--workflow-from-log", log, "--out", first);
                Assert.Equal(HeadlessExitCode.Settings, code);
                Assert.Contains("덮어쓰지 않는다", output);
                Assert.Equal(before, File.ReadAllBytes(first));

                Assert.Equal(HeadlessExitCode.Settings, (await Run(settings, "--workflow-from-log", log, "--device", "NOPE")).Code);
                Assert.Equal(HeadlessExitCode.Settings, (await Run(settings, "--workflow-from-log", log, "--log-format", "NOPE")).Code);
                Assert.Equal(HeadlessExitCode.Settings, (await Run(settings, "--workflow-from-log", log, "--tags", "NOPE")).Code);

                // 모듈이 여럿인 CSV: 무엇으로 고르는지 알리고, 고른 모듈의 줄만 쓴다.
                var csv = Path.Combine(folder, "modules.csv");
                File.WriteAllText(csv, "2026-12-29,10:00:01.100,Dw,,010,LOT_START_REQ(D2000),\"1,LOT-1,24\",,,\n2026-12-29,10:00:01.200,Dr,,020,LOT_START_REPLY(D2100),\"1,0\",,,\n");
                (code, output) = await Run(settings, "--workflow-from-log", csv);
                Assert.Equal(HeadlessExitCode.Settings, code);
                Assert.Contains("--log-driver 010", output);
                (code, output) = await Run(settings, "--workflow-from-log", csv, "--log-driver", "030");
                Assert.Equal(HeadlessExitCode.Settings, code);
                Assert.Contains("010, 020", output);
                (code, output) = await Run(settings, "--workflow-from-log", csv, "--log-driver", "020");
                Assert.True(code == HeadlessExitCode.Ok, output);
                Assert.Equal("plc.write", Assert.Single(WorkflowModel.Load(Path.Combine(folder, "wf", "log-3.workflow")).Nodes).TypeId);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Theory]
        [InlineData("a.yaml|--out|b.workflow", "--out는 --workflow-from-log와 같이 쓴다.")]
        [InlineData("a.yaml|--log-driver|010", "--log-driver는 --workflow-from-log와 같이 쓴다.")]
        [InlineData("--workflow-from-log|a.log", "--workflow-from-log는 설정 파일과 같이 쓴다")]
        [InlineData("a.yaml|--workflow-from-log|a.log|--check", "--check는 --workflow-from-log와 같이 쓰지 않는다.")]
        [InlineData("a.yaml|--workflow-from-log|a.log|--log-writer|host", "--log-writer 'host'는 client나 equipment가 아니다.")]
        public void Wrong_console_options_are_refused(string args, string message) =>
            Assert.StartsWith(message, Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(args.Split('|'))).Message);
    }
}
