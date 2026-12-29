using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Runtime;
using NexaSimulator.Secs;
using NexaGEM.Abstractions;
using NexaGEM.SecsCore.Diagnostics;
using Xunit;

namespace NexaSimulator.Tests
{
    public class SecsLogTests
    {
        private static readonly Item Everything = Item.L(
            Item.A("a \"b\" C:\\new\r\n>"), Item.J("j"), Item.B(0, 255), Item.Boolean(true, false),
            Item.U1(1), Item.U2(2, 3), Item.U4(4), Item.U8(ulong.MaxValue), Item.I1(-1), Item.I2(-2), Item.I4(-3), Item.I8(long.MinValue),
            Item.F4(1.5f), Item.F8(0.1), Item.L(), Item.A(string.Empty), Item.U4(), Item.A("S1F1 W"));

        private static LogEntry Line(string? time, LogDirection direction, byte stream, byte function, bool wait, uint? systemBytes) =>
            new LogEntry(time, direction, stream, function, wait, systemBytes);

        [Fact]
        public void Requests_and_replies_are_paired_by_system_bytes()
        {
            var entries = new[]
            {
                Line("2026-12-24 10:00:00.000", LogDirection.Sent, 1, 13, true, 1),      // 0: 답이 늦게 온다
                Line("2026-12-24 10:00:00.010", LogDirection.Sent, 1, 13, true, 2),      // 1
                Line("2026-12-24 10:00:00.022", LogDirection.Received, 1, 14, false, 2), // 2: 1의 답
                Line("2026-12-24 10:00:01.500", LogDirection.Received, 1, 14, false, 1), // 3: 0의 답
                Line("2026-12-24 10:00:02.000", LogDirection.Received, 2, 41, true, 1),  // 4: 상대가 같은 번호를 쓴다
                Line("2026-12-24 10:00:02.000", LogDirection.Sent, 6, 11, true, 9),      // 5: 답이 없다
                Line("2026-12-24 10:00:02.005", LogDirection.Sent, 2, 0, false, 1),      // 6: 4를 중단
                Line("2026-12-24 10:00:03.000", LogDirection.Received, 6, 12, false, 77),// 7: 요청이 없다
                Line("2026-12-24 10:00:04.000", LogDirection.Sent, 6, 11, false, 10),    // 8: 답을 바라지 않는다
                Line("2026-12-24 10:00:05.000", LogDirection.Sent, 5, 1, true, 11),      // 9
                Line("2026-12-24 10:00:05.001", LogDirection.Sent, 5, 2, false, 11),     // 10: 같은 쪽이 보낸 것은 답이 아니다
            };
            var pairs = SecsPairs.Find(entries);
            Assert.Equal(
                new[]
                {
                    "Request 3 1.50 s", "Request 2 12 ms", "Reply 1 12 ms", "Reply 0 1.50 s", "Request 6 5 ms", "NoReply -1 답 없음", "Reply 4 5 ms",
                    "NoRequest -1 요청 없음", "None -1 ", "NoReply -1 답 없음", "NoRequest -1 요청 없음",
                },
                pairs.Select(p => p.Kind + " " + p.Partner + " " + p.Text));
        }

        [Fact]
        public void Ambiguous_requests_are_not_assigned_by_order()
        {
            var entries = new[]
            {
                Line("10:00:00", LogDirection.Unknown, 6, 11, false, null), // W를 적지 않는 로그
                Line("10:00:00", LogDirection.Unknown, 6, 11, false, null),
                Line("10:00:01", LogDirection.Unknown, 6, 12, false, null),
                Line(null, LogDirection.Unknown, 6, 12, false, null),
                Line("10:00:09", LogDirection.Unknown, 6, 12, false, null),
            };
            var pairs = SecsPairs.Find(entries);
            Assert.All(pairs, p => Assert.Equal(PairKind.Uncertain, p.Kind));
            var single = SecsPairs.Find(new[] { entries[0], entries[2] });
            Assert.Equal(PairKind.InferredRequest, single[0].Kind);
            Assert.Equal(PairKind.InferredReply, single[1].Kind);
            Assert.Empty(SecsPairs.Find(new LogEntry[0]));
        }

        [Fact]
        public void S9_uses_the_original_header_even_when_the_outer_number_differs()
        {
            var entries = SecsLog.Read("10:00:00 SEND S6F11 W SB=0x05 CONN=a\n" +
                "10:00:01 RECV S9F7 SB=0x08 CONN=a\n<B [10] 0x00 0x01 0x86 0x0B 0x00 0x00 0x00 0x00 0x00 0x05>\n" +
                "10:00:02 RECV S9F7 SB=0x05 CONN=a\n<B [1] 0x05>");
            var pairs = SecsPairs.Find(entries);
            Assert.Equal((PairKind.ErrorRequest, 1), (pairs[0].Kind, pairs[0].Partner));
            Assert.Equal((PairKind.ErrorReply, 0), (pairs[1].Kind, pairs[1].Partner));
            Assert.Equal(PairKind.UnmatchedError, pairs[2].Kind);
            Assert.Equal("a", SecsLog.Read(entries[1].ToText()).Single().ConnectionId);
        }

        [Fact]
        public void Reconnect_and_interleaved_connections_isolate_identical_numbers()
        {
            var entries = SecsLog.Read("10:00:00 SEND S6F11 W SB=5\n10:00:01 DISCONNECTED\n10:00:02 CONNECTED\n" +
                "10:00:03 RECV S6F12 SB=5\n10:00:04 SEND S6F11 W SB=5 CONN=A\n10:00:05 SEND S6F11 W SB=5 CONN=B\n" +
                "10:00:06 DISCONNECTED CONN=B\n10:00:07 RECV S6F12 SB=5 CONN=A\n10:00:08 RECV S6F12 SB=5 CONN=B");
            var pairs = SecsPairs.Find(entries);
            Assert.Equal(new[] { PairKind.Disconnected, PairKind.NoRequest, PairKind.Request, PairKind.Disconnected, PairKind.Reply, PairKind.NoRequest },
                pairs.Select(p => p.Kind));
            Assert.Equal(4, pairs[2].Partner);
        }

        [Theory]
        [InlineData("2026-12-24 23:59:59.900", "2026-12-25 00:00:00.100", "200 ms")]
        [InlineData("23:59:59.900", "00:00:00.100", "200 ms")] // 날짜 없는 로그가 자정을 넘겼다
        [InlineData("221530123", "221530200", "77 ms")]
        [InlineData("[20261224 221530]", "[20261224 221542]", "짝 있음")] // 읽지 못하는 모양
        [InlineData("20261224221530123", "20261224221542623", "12.5 s")]
        [InlineData("2026/12/24T10:00:00,5", "2026/12/24T10:00:00,75", "250 ms")]
        [InlineData("2026-12-24 10:00:01.000", "2026-12-24 10:00:00.000", "짝 있음")] // 시각이 거꾸로다
        [InlineData("2026-12-24 10:00:01.000", "10:00:02.000", "짝 있음")] // 한쪽만 날짜가 있다
        [InlineData("25:00:00", "25:00:01", "짝 있음")]
        [InlineData("999999999", "999999999", "짝 있음")]
        public void Reply_time_is_read_from_the_usual_time_texts(string from, string to, string expected)
        {
            var pairs = SecsPairs.Find(new[] { Line(from, LogDirection.Sent, 1, 1, true, 5), Line(to, LogDirection.Received, 1, 2, false, 5) });
            Assert.Equal(expected, pairs[0].Text);
            Assert.Equal(expected, pairs[1].Text);
        }

        [Fact]
        public void Own_log_reads_back_the_same()
        {
            var entry = new LogEntry("2026-12-23 22:00:01.005", LogDirection.Received, 6, 11, true, 0xAB12, NamedItem.From(Everything));
            var read = SecsLog.Read(entry.ToText() + entry.ToText());
            Assert.Equal(2, read.Count);
            Assert.All(read, r =>
            {
                Assert.Null(r.Problem);
                Assert.Equal((entry.Time, entry.Direction, entry.SxFy, entry.SystemBytes), (r.Time, r.Direction, r.SxFy, r.SystemBytes));
                Assert.Equal(Everything, r.Body!.Item);
            });
        }

        /// <summary>표에 보이는 시각: 붙여 쓴 것만 끊어 보이고 그 밖에는 적힌 대로다. 로그에 없는 밀리초를 지어내지 않는다.</summary>
        [Theory]
        [InlineData("221530123", "22:15:30.123", "22:15:30.123")]
        [InlineData("221530", "22:15:30", "22:15:30")]
        [InlineData("20261224221530", "2026-12-24 22:15:30", "22:15:30")]
        [InlineData("20261224221530123", "2026-12-24 22:15:30.123", "22:15:30.123")]
        [InlineData("2026-12-24 22:15:30.123", "2026-12-24 22:15:30.123", "22:15:30.123")]
        [InlineData("[20261224 221530]", "[20261224 221530]", "[20261224 221530]")]
        [InlineData("12345", "12345", "12345")]
        [InlineData(null, "", "")]
        public void A_packed_time_is_shown_readably(string? time, string text, string shortText)
        {
            var row = new SecsLogRow(Line(time, LogDirection.Sent, 1, 1, true, 5), null, EquipmentRole.Equipment);
            Assert.Equal((text, shortText), (row.TimeText, row.ShortTime));
        }

        /// <summary>비교 결과마다 색이 다르고, 비교하지 않은 줄은 칸이 빈다. 방향은 화살표로도 보인다.</summary>
        [Fact]
        public void A_row_tells_its_check_by_colour_and_its_direction_by_an_arrow()
        {
            var smd = SmdFile.Create();
            smd.Add("S1F1_AreYouThere", 1, 1, true, "H<->E");
            SecsLogRow Row(LogEntry entry, SmdFile? file = null) => new SecsLogRow(entry, file, EquipmentRole.Equipment);

            var same = Row(Line("10:00:00", LogDirection.Sent, 1, 1, true, 1), smd);
            var different = Row(new LogEntry("10:00:00", LogDirection.Sent, 1, 1, true, 1, NamedItem.From(Item.L(Item.U4(1)))), smd);
            var unknown = Row(Line("10:00:00", LogDirection.Received, 7, 1, true, 2), smd);
            var unreadable = Row(new LogEntry("10:00:00", LogDirection.Received, 1, 2, false, 1, null, "본문을 해석하지 못함"), smd);
            var unchecked_ = Row(Line("10:00:00", LogDirection.Unknown, 1, 1, true, 1));

            Assert.Equal(new[] { SecsCheck.Same, SecsCheck.Different, SecsCheck.Unknown, SecsCheck.Unreadable, SecsCheck.None },
                new[] { same.Check, different.Check, unknown.Check, unreadable.Check, unchecked_.Check });
            Assert.Equal(new[] { "success", "warning", "muted", "danger", "" },
                new[] { same.CheckTone, different.CheckTone, unknown.CheckTone, unreadable.CheckTone, unchecked_.CheckTone });
            Assert.NotEqual(same.DirectionGlyph, unknown.DirectionGlyph);
            Assert.All(new[] { same, unknown }, row => Assert.Single(row.DirectionGlyph));
            Assert.Equal(string.Empty, unchecked_.DirectionGlyph);
        }

        [Fact]
        public void Writer_ends_only_recorded_connections() => WithFolder(folder =>
        {
            using var writer = new SecsLogWriter(folder);
            writer.EndConnection("silent");
            var path = writer.PathFor(DateTime.Today);
            Assert.False(File.Exists(path));
            writer.Write(SecsLog.Read("10:00:00 SEND S6F11 W SB=5 CONN=cell7").Single());
            writer.EndConnection("cell7");
            Assert.Equal(PairKind.Disconnected, SecsPairs.Find(SecsLog.Open(path).Entries).Single().Kind);
        });

        [Fact]
        public void The_log_file_writer_makes_a_file_the_viewer_reads() => WithFolder(folder =>
        {
            var names = SmdFile.Create().Add("S6F11", 6, 11, true, "H<-E").SetBody("L")!;
            names.Add("U4").Name = "CEID";
            var sent = new LogEntry("2026-12-23 22:00:01.005", LogDirection.Sent, 6, 11, true, 7, NamedItem.From(Item.L(Item.U4(5000))));
            var broken = new LogEntry("2026-12-23 22:00:01.010", LogDirection.Received, 6, 12, false, 7, null, "본문을 해석하지 못함: FF");
            string path;
            using (var writer = new SecsLogWriter(folder))
            {
                writer.Write(sent, names);
                writer.Write(broken);
                path = writer.PathFor(DateTime.Today);
            }

            // 닫았다 다시 열어도 같은 파일에 이어 적는다.
            using (var writer = new SecsLogWriter(folder)) writer.Write(sent);

            var read = SecsLog.Open(path).Entries;
            Assert.Equal(new[] { "S6F11 W", "S6F12", "S6F11 W" }, read.Select(r => r.SxFy));
            Assert.Equal(new[] { LogDirection.Sent, LogDirection.Received, LogDirection.Sent }, read.Select(r => r.Direction));
            Assert.Equal("CEID", read[0].Body!.Children[0].Name);
            Assert.Equal(Item.L(Item.U4(5000)), read[2].Body!.Item);
            Assert.Null(read[1].Body);
            Assert.Equal(broken.Problem, read[1].Problem);
        });

        [Fact]
        public void The_log_file_writer_deletes_only_its_own_old_files() => WithFolder(folder =>
        {
            var entry = new LogEntry("2026-12-24 09:00:00.000", LogDirection.Sent, 1, 1, true, 1, null);
            string Old(int daysAgo) => Path.Combine(folder, "secs-" + DateTime.Today.AddDays(-daysAgo).ToString("yyyyMMdd") + ".log");
            var others = new[] { Path.Combine(folder, "comm-20200101.log"), Path.Combine(folder, "secs-notes.log"), Path.Combine(folder, "secs-20200101.txt") };
            foreach (var path in others.Concat(new[] { Old(30), Old(15), Old(14), Old(1) })) File.WriteAllText(path, "x");

            // 0이면 지우지 않는다.
            using (var writer = new SecsLogWriter(folder, 0)) writer.Write(entry);
            Assert.True(File.Exists(Old(30)));

            // 14일보다 오래된 secs- 파일만 지운다.
            using (var writer = new SecsLogWriter(folder)) writer.Write(entry);
            Assert.False(File.Exists(Old(30)));
            Assert.False(File.Exists(Old(15)));
            Assert.True(File.Exists(Old(14)));
            Assert.True(File.Exists(Old(1)));
            Assert.All(others, path => Assert.True(File.Exists(path), path));
        });

        [Fact]
        public void The_log_file_writer_tells_once_when_it_cannot_write() => WithFolder(folder =>
        {
            // 폴더 자리에 파일이 있으면 만들 수 없다.
            var blocked = Path.Combine(folder, "blocked");
            File.WriteAllText(blocked, "x");
            var told = 0;
            using var writer = new SecsLogWriter(blocked);
            writer.Failed += _ => told++;
            var entry = new LogEntry(null, LogDirection.Sent, 1, 1, true, 1);
            writer.Write(entry);
            writer.Write(entry);
            Assert.NotNull(writer.Failure);
            Assert.Equal(1, told);
        });

        [Fact]
        public void Reads_the_NexaGEM_trace_file() => WithFile(path =>
        {
            var body = Item.L(Item.A("x"), Item.U4(7));
            using (var logger = new FileSecsMessageLogger(path))
            {
                logger.LogSent(new SecsMessage(1, 13, true, 5u, body), 30, body.ToString());
                logger.LogReceived(new SecsMessage(1, 14, false, 5u), 10, string.Empty);
            }

            var read = SecsLog.Open(path).Entries;
            Assert.Equal(2, read.Count);
            Assert.Equal((LogDirection.Sent, true, 5u), (read[0].Direction, read[0].Wait, read[0].SystemBytes!.Value));
            Assert.Equal(body, read[0].Body!.Item);
            Assert.Equal((LogDirection.Received, "S1F14"), (read[1].Direction, read[1].SxFy));
            Assert.Null(read[1].Body);

        });

        [Fact]
        public void Joins_the_separate_body_line_of_the_NexaGEM_logger()
        {
            var read = SecsLog.Read(Lines(
                "2026-12-11 09:01:29.100 [DBG] NexaGEM.SecsCore.SecsConnection: 수신 S6F11 W SB=0x00000003",
                "2026-12-11 09:01:29.101 [TRC] NexaGEM.SecsCore.SecsConnection: 수신 S6F11 W 본문 SB=0x00000003 <L[2] DATAID=<U4[1] 1> CEID=<U4[1] 5000>>",
                "2026-12-11 09:01:29.102 [DBG] NexaGEM.SecsCore.SecsConnection: 송신 S6F12 SB=0x00000003 (13B)"));
            Assert.Equal(2, read.Count);
            Assert.Equal(new[] { "DATAID", "CEID" }, read[0].Body!.Children.Select(c => c.Name));
            Assert.Equal(LogDirection.Sent, read[1].Direction);
        }

        [Fact]
        public void Reads_multi_line_sml_and_survives_a_cut_body()
        {
            var read = SecsLog.Read(Lines(
                "10:00:00 RECV S2F41 W",
                "  <L [2]",
                "    <A [5] 'START'> /* RCMD */",
                "    <L,1",
                "      <A,2 \"OK\">",
                "    >",
                "  >.",
                "10:00:01 S2F42 [OUT]",
                "10:00:02 RECV S6F11 W <L [2] <A \"cut",
                "10:00:03 RECV S1F1 W"));
            Assert.Equal(new[] { "S2F41 W", "S2F42", "S6F11 W", "S1F1 W" }, read.Select(r => r.SxFy));
            Assert.Equal(Item.L(Item.A("START"), Item.L(Item.A("OK"))), read[0].Body!.Item);
            Assert.Equal(LogDirection.Sent, read[1].Direction);
            Assert.NotNull(read[2].Problem);
        }

        [Fact]
        public void A_count_in_the_log_that_does_not_match_the_body_is_noted()
        {
            var read = SecsLog.Read(Lines(
                "10:00:00 RECV S6F11 W",
                "  <L [3]",
                "    <U4 [1] 7>",
                "    <A [6] 'LOT01'>",
                "  >.",
                "10:00:01 SEND S6F12 <B [1] 0x00>"));
            Assert.Equal(Item.L(Item.U4(7), Item.A("LOT01")), read[0].Body!.Item);
            Assert.Null(read[0].Problem);
            Assert.Equal(
                new[] { "L/A[2]: 개수 표기는 6인데 글자는 5개.", "L: 개수 표기는 3인데 항목은 2개." },
                read[0].Notes);
            Assert.Empty(read[1].Notes);
        }

        [Fact]
        public void Reads_a_code_page_949_log() => WithFile(path =>
        {
            File.WriteAllBytes(path, Encoding.GetEncoding(949).GetBytes("10:00:00 송신 S1F1 W"));
            Assert.Equal(LogDirection.Sent, Assert.Single(SecsLog.Open(path).Entries).Direction);
        });

        [Fact]
        public void A_format_file_adds_a_vendor_log()
        {
            var log = File.ReadAllText(TestSupport.Sample("secs", "example-vendor.log"));
            var vendor = LogFormat.Parse(File.ReadAllText(TestSupport.Sample("secs", "log-formats", "example-vendor.json")));
            Assert.Empty(SecsLog.Detect(log).Entries);

            var file = SecsLog.Detect(log, new[] { vendor });
            Assert.Same(vendor, file.Format);
            Assert.Equal(
                new[] { (LogDirection.Sent, "S6F11 W", 258u), (LogDirection.Received, "S6F12", 258u) },
                file.Entries.Take(2).Select(e => (e.Direction, e.SxFy, e.SystemBytes!.Value)));
            Assert.Equal(Item.L(Item.U4(1), Item.U4(5000), Item.L()), file.Entries[0].Body!.Item);
            Assert.All(file.Entries, e => Assert.Null(e.Problem));

            // 업체 형식이 있어도 다른 로그는 자동 형식으로 읽는다.
            Assert.Same(LogFormat.Auto, SecsLog.Detect("10:00:00 SEND S1F1 W", new[] { vendor }).Format);
        }

        [Fact]
        public void The_format_folder_skips_a_broken_file_and_says_why() => WithFolder(folder =>
        {
            File.Copy(TestSupport.Sample("secs", "log-formats", "example-vendor.json"), Path.Combine(folder, "a.json"));
            File.WriteAllText(Path.Combine(folder, "b.json"), "{ \"name\": \"x\", \"header\": \"(\" }");
            var problems = new System.Collections.Generic.List<string>();
            var formats = LogFormat.LoadFolder(folder, problems);
            Assert.Single(formats);
            Assert.StartsWith("b.json:", Assert.Single(problems));
            Assert.Empty(LogFormat.LoadFolder(Path.Combine(folder, "none"), problems));
        });

        [Theory]
        [InlineData("{ \"name\": \"x\", \"header\": \"S(?<s>1)\" }")]
        [InlineData("{ \"name\": \"x\", \"header\": \"(\" }")]
        [InlineData("{ \"name\": \"x\" }")]
        [InlineData("[]")]
        [InlineData("{ \"name\": 1, \"header\": \"S(?<s>1)F(?<f>1)\" }")]
        public void A_broken_format_file_is_refused(string json) => Assert.Throws<FormatException>(() => LogFormat.Parse(json));

        [Fact]
        public void Smd_from_log_merges_the_same_shape_and_splits_others()
        {
            var log = SecsLog.Read(Lines(
                "10:00:00 SEND S6F11 W <L <U4 1> <L <A \"AB\">>>",
                "10:00:01 SEND S6F11 W <L <U4 2> <L <A \"ABCD\"> <A \"X\">>>",
                "10:00:02 SEND S6F11 W <L <A \"other\">>",
                "10:00:03 RECV S6F12 <B 0x00>"));
            var result = SmdFromLog.Build(log, EquipmentRole.Equipment);
            Assert.Equal(new[] { "S6F11", "S6F11_2", "S6F12" }, result.File.Messages.Select(m => m.Name));
            Assert.Equal(new[] { "H<-E", "H<-E", "H->E" }, result.File.Messages.Select(m => m.Direction));
            var list = result.File.Messages[0].Body!.Children[1];
            Assert.False(list.Fixed);
            var element = Assert.Single(list.Children); // 처음 본 메시지의 항목 수
            Assert.Equal((4, false), (element.Count!.Value, element.Fixed));
            Assert.True(result.File.Messages[0].Wait);
            Assert.Equal(4, result.Used);
            Assert.Contains(result.Notes, n => n.Contains("S6F11"));

            // 만든 정의로 원래 로그를 검사하면 모두 맞아야 한다.
            foreach (var entry in log)
            {
                var (definition, differences) = SmdCheck.Find(result.File, entry.Stream, entry.Function, entry.Body?.Item, null);
                Assert.NotNull(definition);
                Assert.Empty(differences);
            }
        }

        /// <summary>가변 리스트라도 처음 본 메시지의 항목을 모두 적는다. 만든 정의를 그대로 보내면 로그와 같아야 한다.</summary>
        [Fact]
        public void Smd_from_log_sends_the_first_message_as_it_was()
        {
            var log = SecsLog.Read(Lines(
                "10:00:00 SEND S6F1 <L <U4 1> <L <L <A \"X\"> <L <U1 1> <U1 2>>> <L <A \"YY\"> <L>>>>",
                "10:00:01 SEND S6F1 <L <U4 2> <L <L <A \"LONG\"> <L <U1 3>>>>>",
                "10:00:02 SEND S7F20 <L>",
                "10:00:03 SEND S7F20 <L <A \"R1\"> <A \"R2\">>",
                "10:00:04 SEND S7F20 <L <A \"R3\">>"));
            var made = SmdFromLog.Build(log, EquipmentRole.Equipment).File;
            Assert.Equal(new[] { "S6F1", "S7F20" }, made.Messages.Select(m => m.Name));

            // 파일로 갔다가 돌아와도 같다.
            foreach (var file in new[] { made, SmdFile.Parse(made.ToXml()) })
            {
                Assert.True(file.Messages[0].Body!.Children[1].Repeats);
                Assert.Equal(Item.L(Item.U4(1), Item.L(Item.L(Item.A("X"), Item.L(Item.U1(1), Item.U1(2))), Item.L(Item.A("YY"), Item.L()))), file.Messages[0].Body!.ToItem());
                Assert.Equal(Item.L(Item.A("R1"), Item.A("R2")), file.Messages[1].Body!.ToItem());
                foreach (var entry in log)
                    Assert.Empty(SmdCheck.Find(file, entry.Stream, entry.Function, entry.Body!.Item, null).Differences);
                Assert.NotEmpty(SmdCheck.Compare(Item.L(Item.U4(1)), file.Messages[1].Body)); // 되풀이되는 항목의 모양은 본다.
                Assert.DoesNotContain(SmdLint.Check(file), p => p.Text.Contains("항목"));
            }
        }

        /// <summary>시각과 방향을 적은 줄 다음에 SML 머리가 또 나오는 로그. 두 줄은 한 건이다.</summary>
        [Fact]
        public void A_sml_header_after_the_log_line_is_the_same_message()
        {
            var read = SecsLog.Read(Lines(
                "2026-12-25 20:33:05.066 # seq=4 sys=564511B5 dir=Out S6F11W EventReport",
                "'S6F11'W",
                "    <L [1] ",
                "        <U4 [1] 7>",
                "    >",
                ".",
                "",
                "2026-12-25 20:33:05.070 # seq=5 sys=564511B5 dir=In S6F12 ",
                "'S6F12'",
                "    <B [1] 0x00>",
                ".",
                "2026-12-25 20:34:33.451 # seq=7 sys=00000003 dir=Out S1F1W ",
                "'S1F1'W",
                "."));
            Assert.Equal(new[] { "S6F11 W", "S6F12", "S1F1 W" }, read.Select(r => r.SxFy));
            Assert.Equal(new[] { LogDirection.Sent, LogDirection.Received, LogDirection.Sent }, read.Select(r => r.Direction));
            Assert.Equal(new uint?[] { 0x564511B5, 0x564511B5, 3 }, read.Select(r => r.SystemBytes));
            Assert.Equal(Item.L(Item.U4(7)), read[0].Body!.Item);
            Assert.NotNull(read[1].Body);

            // 아무것도 적지 않은 줄끼리는 저마다 한 건이고, 시각이 있는 줄도 그렇다.
            Assert.Equal(2, SecsLog.Read(Lines("S1F1 W", "S1F1 W")).Count);
            Assert.Equal(2, SecsLog.Read(Lines("10:00:00 SEND S1F1 W", "10:00:01 SEND S1F1 W")).Count);
        }

        [Fact]
        public void Smd_from_log_takes_names_from_a_reference()
        {
            var names = SmdFile.Create();
            var body = names.Add("AlarmReport", 5, 1, true, "H<-E").SetBody("L")!;
            body.Add("B").Name = "ALCD";
            body.Add("U4").Name = "ALID";
            var made = SmdFromLog.Build(SecsLog.Read("SEND S5F1 W <L <B 1> <U4 9>>"), EquipmentRole.Equipment, names).File.Messages[0];
            Assert.Equal("AlarmReport", made.Name);
            Assert.Equal(new[] { "ALCD", "ALID" }, made.Body!.Children.Select(c => c.Name));
        }

        [Fact]
        public void Smd_from_log_leaves_out_what_it_could_not_read()
        {
            var result = SmdFromLog.Build(SecsLog.Read(Lines("10:00:00 RECV S6F11 W <L <A \"cut", "10:00:01 S1F1 W")), EquipmentRole.Host);
            Assert.Equal(1, result.Used);
            Assert.Equal("S1F1", Assert.Single(result.File.Messages).Name);
            Assert.Equal("H<->E", result.File.Messages[0].Direction);
            Assert.Contains(result.Notes, n => n.Contains("S6F11"));
        }

        [Fact]
        public void Recovery_log_preserves_decode_error_and_valid_header_only()
        {
            var input = SecsLog.Read(Lines("RECV S2F41 W SB=1 <L <A \"cut", "SEND S1F1 W SB=2"));
            Assert.NotNull(input[0].Problem);
            var reopened = SecsLog.Read(string.Concat(input.Select(x => x.ToText())));
            Assert.Equal(input[0].Problem, reopened[0].Problem);
            Assert.Null(reopened[0].Body);
            Assert.Null(reopened[1].Problem);
            Assert.Null(reopened[1].Body);
        }

        [Fact]
        public void Recovery_split_body_matches_system_bytes_even_when_interleaved()
        {
            var input = SecsLog.Read(Lines(
                "SEND S6F11 W SB=1 CONN=A",
                "SEND S6F11 W SB=2 CONN=A",
                "SEND S6F11 W 본문 SB=1 CONN=A <U4 111>",
                "SEND S6F11 W 본문 SB=2 CONN=A <U4 222>"));
            Assert.Equal(2, input.Count);
            Assert.Equal(Item.U4(111), input[0].Body!.Item);
            Assert.Equal(Item.U4(222), input[1].Body!.Item);
        }

        [Fact]
        public void Recovery_roundtrip_preserves_connection_boundaries()
        {
            var input = SecsLog.Read(Lines("SEND S6F11 W SB=5 CONN=A",
                "DISCONNECTED CONN=A", "CONNECTED CONN=A", "RECV S6F12 SB=5 CONN=A <B 0>"));
            var reopened = SecsLog.Read(string.Concat(input.Select(x => x.ToText())));
            Assert.Equal(new[] { PairKind.Disconnected, PairKind.NoRequest }, SecsPairs.Find(reopened).Select(x => x.Kind));
        }

        [Fact]
        public void Recovery_restarts_with_pending_receipt_and_late_response_updates_original_id() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "replay.json");
            using var first = new ReplayLedger(path);
            var id = Guid.NewGuid();
            first.Begin(id, "endpoint", SecsLog.Read("SEND S6F11 W <U4 1>").Single());
            first.MarkAttempt(id, SecsLog.Read("SEND S6F11 W SB=0x777 CONN=old <U4 1>").Single());
            first.MarkWritten(id);
            Assert.Throws<InvalidOperationException>(() => new ReplayLedger(path).Reconcile(id, "still active"));
            first.Dispose();
            var restarted = new ReplayLedger(path);
            Assert.Equal(id, restarted.Pending("endpoint")!.Id);
            Assert.Throws<InvalidOperationException>(() => restarted.Begin(Guid.NewGuid(), "endpoint", SecsLog.Read("SEND S6F11 W").Single()));
            Assert.Null(restarted.ObserveReply(SecsLog.Read("RECV S6F12 SB=0x777 CONN=new <B 0>").Single()));
            Assert.Equal(id, restarted.Pending("endpoint")!.Id);
            Assert.False(restarted.ObserveReply(SecsLog.Read("RECV S6F12 SB=0x777 CONN=old <L <B 0>>").Single())?.Resolved ?? false);
            Assert.Equal(id, restarted.Pending("endpoint")!.Id);
            var receipt = restarted.ObserveReply(SecsLog.Read("RECV S6F12 SB=0x777 CONN=old <B 1>").Single());
            Assert.Equal(id, receipt!.Id);
            Assert.Equal("Rejected", receipt.State);
            Assert.Null(restarted.Pending("endpoint"));
        });

        [Fact]
        public void Recovery_crash_before_observation_never_resends_and_requires_reconciliation() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "replay.json");
            var id = Guid.NewGuid();
            using (var crashed = new ReplayLedger(path)) crashed.Begin(id, "endpoint", SecsLog.Read("SEND S1F1 W").Single());
            var restarted = new ReplayLedger(path);
            Assert.Equal(id, restarted.Pending("endpoint")!.Id);
            restarted.Reconcile(id, "Operator checked prior request");
            Assert.Null(new ReplayLedger(path).Pending("endpoint"));
        });

        [Fact]
        public void Recovery_count_warning_survives_export_and_import()
        {
            var input = SecsLog.Read("SEND S6F11 W SB=1 <L [2] <U4 1>>").Single();
            Assert.NotEmpty(input.Notes);
            var reopened = SecsLog.Read(input.ToText()).Single();
            Assert.Equal(input.Notes, reopened.Notes);
        }

        [Fact]
        public void Recovery_bare_ambiguous_header_is_not_silently_merged()
        {
            var input = SecsLog.Read("10:00:00 SEND S1F1 W SB=1\nS1F1 W");
            Assert.Equal(2, input.Count);
        }

        [Fact]
        public void Recovery_wire_attempt_is_distinct_from_local_write_and_legacy()
        {
            var input = SecsLog.Read(Lines(
                "SEND S6F11 W SB=1 CONN=cell SID=3 WIRE=Attempted",
                "SEND S6F11 W SB=2 CONN=cell SID=3 WIRE=Attempted",
                "WRITE-COMPLETE CONN=cell SID=3 SB=0x2 STREAM=6 FUNCTION=11",
                "SEND S1F1 W SB=3 CONN=cell SID=3"));
            Assert.Contains("WIRE=Attempted", input[0].ToText());
            Assert.Contains("WIRE=LocalWriteCompleted", input[1].ToText());
            Assert.DoesNotContain("WIRE=LocalWriteCompleted", input[2].ToText());
        }

        [Fact]
        public void Recovery_split_body_without_system_bytes_stays_unresolved()
        {
            var entries = SecsLog.Read(Lines("SEND S6F11 W SB=1 CONN=A", "SEND S6F11 W SB=2 CONN=A",
                "SEND S6F11 W 본문 CONN=A <U4 9>", "SEND S1F1 W SB=3 CONN=A"));
            Assert.All(entries.Take(3), e => Assert.NotNull(e.Problem));
            Assert.Null(entries.Last().Problem);
            Assert.Null(entries.Last().Body);
            Assert.All(SecsLog.Read(string.Concat(entries.Take(3).Select(e => e.ToText()))), e => Assert.NotNull(e.Problem));
        }

        [Fact]
        public void Recovery_hcack4_requires_reconciliation_before_same_endpoint_replay() => WithFolder(folder =>
        {
            using var ledger = new ReplayLedger(Path.Combine(folder, "receipts.json"));
            var id = Guid.NewGuid();
            ledger.Begin(id, "endpoint", SecsLog.Read("SEND S2F41 W <L <A 'START'> <L>>").Single());
            ledger.MarkAttempt(id, SecsLog.Read("SEND S2F41 W SB=5 CONN=A SID=0 <L <A 'START'> <L>>").Single());
            ledger.MarkWritten(id);
            var accepted = ledger.ObserveReply(SecsLog.Read("RECV S2F42 SB=5 CONN=A SID=0 <L <B 4> <L>>").Single());
            Assert.Equal("AcceptedPending", accepted!.State);
            Assert.NotNull(ledger.Pending("endpoint"));
            Assert.Equal(id, ledger.Pending("endpoint")!.Id);
            ledger.EndOperation(id);
            Assert.Throws<InvalidOperationException>(() => ledger.Begin(Guid.NewGuid(), "endpoint", SecsLog.Read("SEND S2F41 W").Single()));
            ledger.Reconcile(id, "Operator verified actual completion");
            Assert.Null(ledger.Pending("endpoint"));
        });

        [Fact]
        public void Recovery_initialized_ledger_missing_snapshot_fails_closed() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "receipts.json");
            using (var first = new ReplayLedger(path))
                first.Begin(Guid.NewGuid(), "endpoint", SecsLog.Read("SEND S1F1 W").Single());
            File.Delete(path);
            using var restarted = new ReplayLedger(path);
            Assert.Throws<IOException>(() => restarted.Pending("endpoint"));
            Assert.Throws<IOException>(() => restarted.Begin(Guid.NewGuid(), "endpoint", SecsLog.Read("SEND S1F1 W").Single()));
            Assert.False(File.Exists(path));
        });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Commercial_truncated_existing_marker_never_blesses_missing_or_stale_snapshot(bool restoreStale) => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "receipts.json");
            using (var ledger = new ReplayLedger(path))
            {
                Assert.Null(ledger.PendingAny());
                var id = Guid.NewGuid();
                ledger.Begin(id, "synthetic", SecsLog.Read("SEND S6F11 W").Single());
                ledger.MarkAttempt(id, SecsLog.Read("SEND S6F11 W SB=1 CONN=A SID=0").Single());
                ledger.EndOperation(id);
            }
            if (restoreStale) File.WriteAllText(path, "[]");
            else File.Delete(path);
            File.WriteAllBytes(path + ".lock", Array.Empty<byte>());
            using var reopened = new ReplayLedger(path);
            Assert.Throws<IOException>(() => reopened.PendingAny());
            Assert.Throws<IOException>(() => reopened.Begin(Guid.NewGuid(), "synthetic", SecsLog.Read("SEND S1F1 W").Single()));
        });

        [Fact]
        public void Recovery_endpoint_alias_cannot_bypass_unresolved_receipt() => WithFolder(folder =>
        {
            using var ledger = new ReplayLedger(Path.Combine(folder, "receipts.json"));
            var id = Guid.NewGuid();
            ledger.Begin(id, "127.0.0.1:5000", SecsLog.Read("SEND S1F1 W").Single());
            ledger.EndOperation(id);
            Assert.Throws<InvalidOperationException>(() =>
                ledger.Begin(Guid.NewGuid(), "localhost:05000", SecsLog.Read("SEND S1F1 W").Single()));
        });

        [Fact]
        public void Recovery_s9_contradictory_mhead_wait_bit_cannot_release_custody() => WithFolder(folder =>
        {
            using var ledger = new ReplayLedger(Path.Combine(folder, "receipts.json"));
            var id = Guid.NewGuid();
            ledger.Begin(id, "endpoint", SecsLog.Read("SEND S6F11 W <U4 1>").Single());
            ledger.MarkAttempt(id, SecsLog.Read("SEND S6F11 W SB=5 CONN=A SID=0 <U4 1>").Single());
            ledger.MarkWritten(id);
            var wrong = SecsLog.Read("RECV S9F7 SB=999 CONN=A SID=0 <B 0x00 0x00 0x06 0x0B 0x00 0x00 0x00 0x00 0x00 0x05>").Single();
            Assert.Null(ledger.ObserveReply(wrong));
            Assert.NotNull(ledger.Pending("endpoint"));
            var valid = SecsLog.Read("RECV S9F7 SB=999 CONN=A SID=0 <B 0x00 0x00 0x86 0x0B 0x00 0x00 0x00 0x00 0x00 0x05>").Single();
            Assert.Equal("ErrorReply", ledger.ObserveReply(valid)!.State);
        });

        private static (Guid[] Resolved, Guid Pending) SeedReplayHistory(string path, int count)
        {
            var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
            var pending = Guid.NewGuid();
            string Row(Guid id, string state, bool written) =>
                "{\"Id\":\"" + id + "\",\"Endpoint\":\"synthetic\",\"CreatedUtc\":\"2026-01-01T00:00:00Z\",\"Stream\":6,\"Function\":11,\"Wait\":true,\"WireWritten\":" +
                (written ? "true" : "false") + ",\"State\":\"" + state + "\"}";
            File.WriteAllText(path, "[" + string.Join(",", ids.Select(id => Row(id, "Acknowledged", true)).Concat(new[] { Row(pending, "Unknown", false) })) + "]");
            return (ids, pending);
        }

        [Fact]
        public void Commercial_rotation_preserves_all_history_and_unresolved_receipt_after_reopen() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "receipts.json");
            var seeded = SeedReplayHistory(path, 700);
            var before = new FileInfo(path).Length;
            using (var ledger = new ReplayLedger(path, stage =>
            {
                if (stage == "archive-published") throw new IOException("Synthetic stop after archive publication.");
            }))
                Assert.Throws<IOException>(() => ledger.MarkUnknown(seeded.Pending, "still unresolved"));
            // Archive and manifest were flushed. The older active snapshot remains; exact duplicates are safe.
            using var reopened = new ReplayLedger(path);
            Assert.Equal(seeded.Pending, reopened.PendingAny()!.Id);
            Assert.Equal(701, reopened.ReadHistory().Select(r => r.Id).Distinct().Count());
            reopened.MarkUnknown(seeded.Pending, "reopened");
            Assert.True(new FileInfo(path).Length < before);
            Assert.Equal(seeded.Pending, reopened.PendingAny()!.Id);
            Assert.All(seeded.Resolved, id => Assert.Equal(id, reopened.Find(id)!.Id));
            var summary = reopened.Summary();
            Assert.Equal(701, summary.Active + summary.Archived);
            Assert.Equal(1, summary.Unresolved);
            Assert.True(summary.Active <= 257);
            Assert.Equal(701, reopened.ReadHistory().Select(r => r.Id).Distinct().Count());
            reopened.Reconcile(seeded.Pending, "synthetic confirmed");
            Assert.Throws<InvalidOperationException>(() =>
                reopened.Begin(seeded.Resolved[0], "synthetic", SecsLog.Read("SEND S1F1 W").Single()));
        });

        [Fact]
        public void Commercial_interruption_after_active_trim_reopens_exact_new_pair() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "receipts.json");
            var seeded = SeedReplayHistory(path, 700);
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"State\":\"Unknown\"", "\"State\":\"AcceptedPending\""));
            using (var ledger = new ReplayLedger(path, stage =>
            {
                if (stage == "snapshot-published") throw new IOException("Synthetic stop after active snapshot publication.");
            }))
                Assert.Throws<IOException>(() => ledger.MarkUnknown(seeded.Pending, "still pending"));
            using var reopened = new ReplayLedger(path);
            Assert.Equal(seeded.Pending, reopened.PendingAny()!.Id);
            Assert.Equal("AcceptedPending", reopened.PendingAny()!.State);
            Assert.Equal(701, reopened.ReadHistory().Select(r => r.Id).Distinct().Count());
            Assert.Equal(1, reopened.Summary().Unresolved);
            Assert.Throws<InvalidOperationException>(() => reopened.Begin(Guid.NewGuid(), "alias", SecsLog.Read("SEND S1F1 W").Single()));
        });

        [Fact]
        public void Commercial_missing_initialized_archive_manifest_fails_closed() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "receipts.json");
            var seeded = SeedReplayHistory(path, 700);
            using (var ledger = new ReplayLedger(path)) ledger.MarkUnknown(seeded.Pending, "still unresolved");
            var manifest = path + ".archives.json";
            Assert.True(File.Exists(manifest));
            File.Delete(manifest);
            using var reopened = new ReplayLedger(path);
            Assert.Throws<IOException>(() => reopened.PendingAny());
            Assert.Throws<IOException>(() => reopened.Begin(Guid.NewGuid(), "synthetic", SecsLog.Read("SEND S1F1 W").Single()));
        });

        [Fact]
        public void Commercial_conflicting_archive_duplicate_never_silently_wins() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "receipts.json");
            var seeded = SeedReplayHistory(path, 700);
            var original = File.ReadAllText(path);
            using (var first = new ReplayLedger(path)) first.MarkUnknown(seeded.Pending, "pending");
            File.WriteAllText(path, original.Replace("\"State\":\"Acknowledged\"", "\"State\":\"Rejected\""));
            using var reopened = new ReplayLedger(path);
            Assert.Throws<IOException>(() => reopened.PendingAny());
        });

        [Fact]
        public void Commercial_corrupt_archive_and_manifest_fail_closed_even_on_warm_index() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "receipts.json");
            var seeded = SeedReplayHistory(path, 700);
            using var ledger = new ReplayLedger(path);
            ledger.MarkUnknown(seeded.Pending, "pending");
            Assert.NotNull(ledger.PendingAny());
            var manifestPath = path + ".archives.json";
            var original = File.ReadAllText(manifestPath);
            File.WriteAllText(manifestPath, original.Replace("\"Count\":256", "\"Count\":255"));
            Assert.Throws<IOException>(() => ledger.PendingAny());
            File.WriteAllText(manifestPath, original);
            var segment = Directory.GetFiles(path + ".archive", "*.json").First();
            File.AppendAllText(segment, "corrupt");
            Assert.Throws<IOException>(() => ledger.ReadHistory());
            Assert.Throws<IOException>(() => ledger.PendingAny());
        });

        [Fact]
        public void Commercial_rotation_keeps_accepted_pending_in_active_custody() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "receipts.json");
            var seeded = SeedReplayHistory(path, 700);
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"State\":\"Unknown\"", "\"State\":\"AcceptedPending\""));
            using var ledger = new ReplayLedger(path);
            ledger.MarkUnknown(seeded.Pending, "completion not verified");
            Assert.Equal("AcceptedPending", ledger.PendingAny()!.State);
            Assert.Equal(seeded.Pending, ledger.PendingAny()!.Id);
            Assert.Equal(1, ledger.Summary().Unresolved);
            Assert.Throws<InvalidOperationException>(() =>
                ledger.Begin(Guid.NewGuid(), "other-alias", SecsLog.Read("SEND S1F1 W").Single()));
        });

        [Fact]
        public void Commercial_stale_snapshot_cannot_erase_newer_pending_operation()
        {
            WithFolder(folder =>
            {
                var path = Path.Combine(folder, "receipts.json");
                string old;
                using (var ledger = new ReplayLedger(path))
                {
                    var completed = Guid.NewGuid();
                    ledger.Begin(completed, "synthetic", SecsLog.Read("SEND S1F1").Single());
                    ledger.MarkAttempt(completed, SecsLog.Read("SEND S1F1 SB=1 CONN=A SID=0").Single());
                    ledger.MarkWritten(completed);
                    ledger.EndOperation(completed);
                    old = File.ReadAllText(path);
                    var pending = Guid.NewGuid();
                    ledger.Begin(pending, "synthetic", SecsLog.Read("SEND S2F41 W").Single());
                    ledger.MarkUnknown(pending, "no result");
                }
                // A stale saved snapshot alone cannot silently roll back newer custody.
                File.WriteAllText(path, old);
                using var reopened = new ReplayLedger(path);
                Assert.Throws<IOException>(() => reopened.PendingAny());
                Assert.Throws<IOException>(() => reopened.Begin(Guid.NewGuid(), "synthetic", SecsLog.Read("SEND S1F1 W").Single()));
            });
        }

        [Fact]
        public void Commercial_stale_archive_manifest_is_not_silently_accepted() => WithFolder(folder =>
        {
            var path = Path.Combine(folder, "receipts.json");
            var seeded = SeedReplayHistory(path, 700);
            using (var ledger = new ReplayLedger(path)) ledger.MarkUnknown(seeded.Pending, "pending");
            var manifestPath = path + ".archives.json";
            var old = File.ReadAllText(manifestPath);
            // Remove one valid segment from the manifest alone: still valid JSON, but not current evidence.
            var at = old.LastIndexOf(",{", StringComparison.Ordinal);
            Assert.True(at > 0);
            File.WriteAllText(manifestPath, old.Substring(0, at) + "]");
            using var reopened = new ReplayLedger(path);
            Assert.Throws<IOException>(() => reopened.PendingAny());
        });

        [Fact]
        public void Commercial_large_split_and_write_index_keeps_exact_identity_and_ambiguity()
        {
            var text = new StringBuilder();
            const int count = 2000;
            for (int i = 0; i < count; i++)
                text.Append("SEND S6F11 W SB=").Append(i.ToString("X")).Append(" CONN=synthetic SID=0 WIRE=Attempted\n");
            for (int i = count - 1; i >= 0; i--)
            {
                text.Append("SEND S6F11 W 본문 SB=").Append(i.ToString("X")).Append(" CONN=synthetic SID=0 <U4 ").Append(i).Append(">\n");
                text.Append("WRITE-COMPLETE CONN=synthetic SID=0 SB=0x").Append(i.ToString("X")).Append(" STREAM=6 FUNCTION=11\n");
            }
            text.Append("SEND S6F11 W SB=FFF CONN=synthetic SID=0\nSEND S6F11 W SB=FFF CONN=synthetic SID=1\nSEND S6F11 W 본문 SB=FFF CONN=synthetic SID=0 <U4 3>\n");
            var entries = SecsLog.Read(text.ToString());
            Assert.Equal(count + 3, entries.Count);
            for (int i = 0; i < count; i++)
            {
                Assert.Equal(Item.U4((uint)i), entries[i].Body!.Item);
                Assert.Equal(WireObservation.LocalWriteCompleted, entries[i].WireState);
                Assert.Null(entries[i].Problem);
            }
            Assert.All(entries.Skip(count), entry => Assert.NotNull(entry.Problem));
        }

        /// <summary>시각·방향, SxFy, 본문을 줄을 나누어 적고 리스트를 &lt;/L&gt;로 닫는 로그.</summary>
        internal const string TaggedLog =
            "[2026-12-28 10:15:44.400] [Info] [TC -> EQP]\nMessage Send\n(S10F3W) (SB = 6)\n<S10F3 Name=Terminal Display, Single>\n" +
            "<L 2>\n<A 1 [TID] '1' />\n<A 9 [TEXT] 'S1F1 W ok' />\n</L>\n</S10F3>\n" +
            "[2026-12-28 10:15:44.431] [Info] [EQP -> TC]\nMessage Receive\n(S10F4) (SB = 6)\n<S10F4 Name=Terminal Display, Single Acknowledge>\n<B 1 [ACKC10] '0' />\n</S10F4>\n" +
            "\n10:15:45.000] [Info] [TC -> EQP]\nMessage Send\n(S2F41W) (SB = 7)\n<S2F41 Name=OPCALL>\n<L 2>\n<A 6 [RCMD] 'OPCALL' />\n<L 3 [PARAMS]>\n" +
            "<L 2>\n<A 5 [EQPID] 'EQPID' />\n<A 5 [EQPIDVALUE] 'EQ-01' />\n</L> <L 2>\n<A 8 [SUBEQPID] 'SUBEQPID' />\n<A 0 [SUBEQPIDVALUE] '' />\n</L>\n" +
            "<L 2>\n<A 5 [COUNT] 'COUNT' />\n<U4 2 [COUNTVALUE]\n'10 20' />\n</L>\n</L>\n</L>\n</S2F41>\n" +
            "[2026-12-28 10:15:45.020] [Info] [EQP -> TC]\nMessage Receive\n(S1F1W) (SB = 1)\n<S1F1 Name=Are You There>\n</S1F1>\n";

        [Fact]
        public void Time_and_direction_above_the_message_line_and_lists_with_closing_tags_are_read()
        {
            var log = SecsLog.Read(TaggedLog);
            Assert.All(log, e => Assert.True(e.Problem is null && e.Notes.Count == 0, e.SxFy + ": " + e.Problem + string.Join(", ", e.Notes)));
            Assert.Equal(
                new[]
                {
                    "2026-12-28 10:15:44.400 보냄 S10F3 W 6 Terminal Display, Single", "2026-12-28 10:15:44.431 받음 S10F4 6 Terminal Display, Single Acknowledge",
                    "10:15:45.000 보냄 S2F41 W 7 OPCALL", "2026-12-28 10:15:45.020 받음 S1F1 W 1 Are You There",
                },
                log.Select(e => e.Time + " " + e.DirectionText + " " + e.SxFy + " " + e.SystemBytes + " " + e.Name));

            Assert.Equal(Item.L(Item.A("1"), Item.A("S1F1 W ok")), log[0].Body!.Item);
            Assert.Equal(new[] { "TID", "TEXT" }, log[0].Body!.Children.Select(c => c.Name));
            Assert.Equal((Item.B(0), "ACKC10"), (log[1].Body!.Item, log[1].Body!.Name));
            Assert.Equal(
                Item.L(Item.A("OPCALL"), Item.L(
                    Item.L(Item.A("EQPID"), Item.A("EQ-01")), Item.L(Item.A("SUBEQPID"), Item.A(string.Empty)), Item.L(Item.A("COUNT"), Item.U4(10, 20)))),
                log[2].Body!.Item);
            Assert.Equal("PARAMS", log[2].Body!.Children[1].Name);
            Assert.Null(log[3].Body);

            // 요청과 답이 SystemBytes로 짝지어진다.
            Assert.Equal(1, SecsPairs.Find(log)[0].Partner);
        }

        [Fact]
        public void Message_names_in_the_log_become_definition_names()
        {
            string Command(string name) => "10:00:00 SEND\n(S2F41W) (SB=1)\n<S2F41 Name=" + name + ">\n<L 2>\n<A 5 [RCMD] '" + name + "' />\n<L 0>\n</L>\n</L>\n</S2F41>\n";
            var log = SecsLog.Read(TaggedLog + Command("START") + Command("PAUSE") + Command("START"));
            var made = SmdFromLog.Build(log, EquipmentRole.Host);
            Assert.Empty(made.Notes);
            Assert.Equal(new[] { "S1F1", "S2F41_OPCALL", "S2F41_START", "S2F41_PAUSE", "S10F3", "S10F4" }, made.File.Messages.Select(m => m.Name));
            Assert.Equal(new[] { "H<-E", "H->E", "H->E", "H->E", "H->E", "H<-E" }, made.File.Messages.Select(m => m.Direction));
            Assert.Equal(2, made.CountOf(made.File.Messages[2]));
            Assert.Equal("EQPIDVALUE", made.File.Messages[1].Body!.Children[1].Children[0].Children[1].Name);

            // 열어 둔 SMD에서는 이름까지 맞는 정의를 고르고, 구조만 같은 다른 명령의 이름은 가져오지 않는다.
            var smd = SmdFile.Create();
            foreach (var name in new[] { "S2F41_Stop", "S2F41_Start" })
            {
                var message = smd.AddCopy(made.File.Messages[2], name);
                message.Description = name + " 설명";
            }

            var again = SmdFromLog.Build(log, EquipmentRole.Host, smd).File.Messages.Where(m => m.Function == 41).ToList();
            Assert.Equal(new[] { "S2F41_OPCALL", "S2F41_Start", "S2F41_PAUSE" }, again.Select(m => m.Name));
            Assert.Equal("S2F41_Start 설명", again[1].Description);
            Assert.Equal(again[0].Description, again[2].Description);
        }

        [Fact]
        public void A_time_line_belongs_only_to_the_next_message_without_its_own_time()
        {
            string Summary(string text) => string.Join(" | ", SecsLog.Read(text).Select(e => (e.Time + " " + e.DirectionText + " " + e.SxFy).Replace("  ", " ").Trim()));
            Assert.Equal("10:00:00 보냄 S1F1 W | S1F2", Summary("10:00:00 SEND\nS1F1 W\nS1F2\n"));
            Assert.Equal("10:00:01 S1F1 W | 10:00:02 받음 S1F2", Summary("10:00:00 SEND queue\n10:00:01 S1F1 W\n10:00:02 RECV S1F2\n"));
            Assert.Equal("S1F1 W", Summary("10:00:00 SEND\n1\n2\n3\n4\n5\nS1F1 W\n"));
            Assert.Equal("S1F1 W", Summary("SEND\nS1F1 W\n"));
            Assert.Equal("10:00:00 보냄 S6F11 W", Summary("10:00:00 SEND\nS6F11\n'S6F11'W\n<L>\n"));
        }

        /// <summary>글자가 깨진 본문은 그럴듯한 틀린 값으로 읽지 않는다.</summary>
        [Theory]
        [InlineData("<L 1>\n‹A 1 [TID] '1' />\n</L>")]
        [InlineData("<L 2>\n<A 3 [ID] 'ABC' |>\n<A 1 [TID] '1' />\n</L>")]
        [InlineData("<L 2>\n<A 0 [ID] \" /\n<A 1 [TID] '1' />\n</L>")]
        [InlineData("<L 1>\n<A 1 [TID] '1' />\n")]
        [InlineData("<L 1>\n<U4 1 [CEID] 'X' />\n</L>")]
        public void A_damaged_tagged_body_is_reported(string body) => Assert.Contains("본문을 읽지 못함", Assert.Single(SecsLog.Read("SEND S10F3 W\n" + body + "\n")).Problem);

        [Fact]
        public void Values_that_only_look_like_counts_and_labels_are_kept()
        {
            string Value(string text) => SmlText.WriteLine(SmlText.Read(text).Item);
            Assert.Equal("<A [8] \"12 [abc]\">", Value("<A 12 [abc]>"));
            Assert.Equal("<U4 [3] 1 2 3>", Value("<U4 1 2 3>"));
            Assert.Equal("<L [2] <L [0]> <A [1] \"Y\">>", Value("<L 2 [2] <L 0> <A 'Y'>>"));
            Assert.Equal("<L [2] <L [0]> <L [1] <A [1] \"Y\">>>", Value("<L><L></L><L><A [] 'Y' /></L></L>"));

            // 따옴표가 하나만 남은 값은 적힌 개수와 달라 알린다.
            var notes = new List<string>();
            Assert.Equal("EQ-01'", SmlText.Read("<L 1>\n<A 5 [EQPID] EQ-01' >\n</L>", notes).Children[0].Item.GetString());
            Assert.Contains("EQPID: 개수 표기는 5인데 글자는 6개", Assert.Single(notes));
        }

        private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

        private static void WithFile(Action<string> test)
        {
            var path = Path.GetTempFileName();
            try
            {
                test(path);
            }
            finally
            {
                File.Delete(path);
            }
        }

        /// <summary>창 없이 로그로 SMD를 만든다(--smd-from-log). 만든 SMD로 그 로그를 비교하면 모두 맞고, 있는 파일은 덮어쓰지 않는다.</summary>
        [Fact]
        public void The_console_makes_an_smd_from_a_log() => WithFolder(folder =>
        {
            var log = Path.Combine(folder, "vendor.log");
            File.Copy(TestSupport.Sample("secs", "example-vendor.log"), log);
            var formats = TestSupport.Sample("secs", "log-formats");
            (int Code, string Text) Run(params string[] args)
            {
                var output = new StringWriter();
                var code = HeadlessRunner.RunAsync(HeadlessOptions.Parse(args), output, CancellationToken.None).GetAwaiter().GetResult();
                return (code, output.ToString());
            }

            var made = Run("--smd-from-log", log, "--formats", formats);
            var smdPath = Path.Combine(folder, "vendor.smd");
            Assert.Equal(HeadlessExitCode.Ok, made.Code);
            Assert.Contains("형식 예제 업체, 메시지 4개", made.Text);
            Assert.Contains("정의 4개를 만들었다: " + smdPath, made.Text);
            var smd = SmdFile.Load(smdPath);
            Assert.Equal(new[] { "S2F41 H->E", "S2F42 H<-E", "S6F11 H<-E", "S6F12 H->E" }, smd.Messages.Select(m => m.SxFy + " " + m.Direction));
            var entries = SecsLog.Open(log, LogFormat.LoadFolder(formats, new List<string>())).Entries;
            Assert.All(entries, entry => Assert.Equal(SecsCheck.Same, new SecsLogRow(entry, smd, EquipmentRole.Equipment).Check));

            // 있는 파일은 덮어쓰지 않는다.
            var again = Run("--smd-from-log", log, "--formats", formats);
            Assert.Equal(HeadlessExitCode.Settings, again.Code);
            Assert.Contains("이미 있다", again.Text);

            // 다른 이름으로, 형식을 이름으로 고르고, 호스트가 남긴 로그로 읽으면 방향이 뒤집힌다.
            var other = Path.Combine(folder, "out", "host.smd");
            var host = Run("--smd-from-log", log, "--formats", formats, "--out", other, "--log-format", "예제 업체", "--log-writer", "host", "--names", smdPath);
            Assert.Equal(HeadlessExitCode.Ok, host.Code);
            Assert.Equal(new[] { "S2F41 H<-E", "S2F42 H->E", "S6F11 H->E", "S6F12 H<-E" }, SmdFile.Load(other).Messages.Select(m => m.SxFy + " " + m.Direction));

            // 없는 형식 이름은 있는 형식을 알려 준다. 메시지가 없는 파일로는 만들지 않는다.
            var unknown = Run("--smd-from-log", log, "--formats", formats, "--out", Path.Combine(folder, "x.smd"), "--log-format", "없는 형식");
            Assert.Equal(HeadlessExitCode.Settings, unknown.Code);
            Assert.Contains("있는 형식: ", unknown.Text);
            Assert.Contains("예제 업체", unknown.Text);
            var empty = Path.Combine(folder, "empty.log");
            File.WriteAllText(empty, "아무 메시지도 없는 글\n");
            var none = Run("--smd-from-log", empty, "--formats", formats);
            Assert.Equal(HeadlessExitCode.Settings, none.Code);
            Assert.Contains("메시지를 찾지 못했다", none.Text);
            Assert.False(File.Exists(Path.Combine(folder, "empty.smd")));
            Assert.Equal(HeadlessExitCode.Settings, Run("--smd-from-log", Path.Combine(folder, "missing.log")).Code);

            // 인자: 딸린 옵션은 --smd-from-log와 같이 쓰고, 설정 파일이나 다른 일과는 같이 쓰지 않는다.
            Assert.Contains("--out는 --smd-from-log와 같이 쓴다", Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "a.yaml", "--out", "b.smd" })).Message);
            Assert.Contains("설정 파일 없이", Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "a.yaml", "--smd-from-log", log })).Message);
            Assert.Contains("--check는 --smd-from-log와 같이 쓰지 않는다", Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "--smd-from-log", log, "--check" })).Message);
            Assert.Contains("equipment 또는 host", Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "--smd-from-log", log, "--log-writer", "both" })).Message);
            Assert.Contains("--smd-from-log", HeadlessOptions.Usage);
        });

        private static void WithFolder(Action<string> test)
        {
            var folder = Path.Combine(Path.GetTempPath(), "nexa-secs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                test(folder);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }
    }
}
