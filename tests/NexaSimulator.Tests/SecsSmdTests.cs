using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NexaSimulator.Secs;
using NexaGEM.Abstractions;
using NexaGEM.SecsCore.SecsII.Smd;
using Xunit;

namespace NexaSimulator.Tests
{
    public class SecsSmdTests
    {
        private static string ExampleSmd => TestSupport.Sample("secs", "example.smd");

        [Fact]
        public void Saving_an_untouched_file_keeps_every_definition()
        {
            // NexaGEM의 SMD 리더로 읽어, 저장 전후의 정의가 같은지 본다(같은 XML 형식을 쓰는지도 함께 확인한다).
            var original = SmdDictionaryReader.ReadFile(ExampleSmd);
            var path = Path.GetTempFileName();
            try
            {
                SmdFile.Load(ExampleSmd).Save(path);
                var saved = SmdDictionaryReader.ReadFile(path);
                Assert.NotEmpty(original.Messages);
                Assert.Equal(original.Messages.Select(Describe), saved.Messages.Select(Describe));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Example_messages_can_all_be_sent()
        {
            var file = SmdFile.Load(ExampleSmd);
            Assert.True(file.Messages.Count >= 8, "예제 SMD의 메시지가 너무 적다");
            foreach (var message in file.Messages)
            {
                var secs = message.ToSecs();
                Assert.Equal((message.Stream, message.Function), (secs.Stream, secs.Function));
                Assert.Empty(SmdCheck.Compare(secs.Root, message.Body));
            }
        }

        [Fact]
        public void Unknown_header_fields_survive_an_edit()
        {
            var file = SmdFile.Parse(
                "<SECSMessage><!--메모--><M><Header><MessageName>M</MessageName><Stream>2</Stream><Function>41</Function>" +
                "<ItemKey>RCMD</ItemKey></Header><DataItem/></M></SECSMessage>");
            file.Messages[0].Name = "S2F41_START";
            Assert.Contains("<ItemKey>RCMD</ItemKey>", file.ToXml());
            Assert.Contains("<!--메모-->", file.ToXml());
            Assert.Contains("<S2F41_START>", file.ToXml());
        }

        [Fact]
        public void A_definition_built_by_hand_becomes_a_message()
        {
            var file = SmdFile.Create();
            var message = file.Add("S2F41_START", 2, 41, true, "H->E");
            var body = message.SetBody("L")!;
            body.Add("A").Value = "START";
            var parameters = body.Add("L");
            var pair = parameters.Add("L");
            pair.Add("A").Value = "LOTID";
            pair.Add("U2").Value = "1 2";
            pair.Duplicate();

            var expected = Item.L(Item.A("LOTID"), Item.U2(1, 2));
            Assert.Equal(Item.L(Item.A("START"), Item.L(expected, expected)), message.ToSecs().Root);
            Assert.Equal(message.ToSecs().Root, SmdFile.Parse(file.ToXml()).Messages[0].ToSecs().Root);
            Assert.Equal(2, parameters.Count);
        }

        [Fact]
        public void A_body_typed_as_text_replaces_the_tree_and_keeps_names()
        {
            var message = SmdFile.Create().Add("S6F11", 6, 11, true, "H<-E");
            var typed = SmlText.Read("<L DATAID=<U4 7> CEID=<U4 5000> <L <A \"a b\"> <B 0x01 0xFF> <BOOLEAN True False>>>");
            var body = message.SetBody(typed.Item, typed)!;

            Assert.Equal(new[] { "DATAID", "CEID", string.Empty }, body.Children.Select(c => c.Name));
            Assert.Equal(typed.Item, message.ToSecs().Root);
            // 트리에서 고친 값이 다시 글로 나온다.
            body.Children[1].Value = "5001";
            Assert.Contains("CEID=<U4 [1] 5001>", SmlText.Write(message.ToSecs().Root!, body).Replace("\r", string.Empty));
            Assert.Null(message.SetBody((Item?)null));
            Assert.Null(message.ToSecs().Root);
        }

        [Fact]
        public void Items_move_within_their_list_and_the_file_follows()
        {
            var file = SmdFile.Create();
            var body = file.Add("M", 1, 3, true, "H->E").SetBody("L")!;
            foreach (var name in new[] { "A", "B", "C" }) body.Add("U1").Name = name;

            Assert.True(body.Move(body.Children[2], -1));
            Assert.True(body.Move(body.Children[0], 1));
            Assert.False(body.Move(body.Children[0], -1));
            Assert.Equal(new[] { "C", "A", "B" }, body.Children.Select(c => c.Name));
            Assert.Equal(new[] { "C", "A", "B" }, SmdFile.Parse(file.ToXml()).Messages[0].Body!.Children.Select(c => c.Name));
        }

        [Fact]
        public void A_wrong_value_names_the_item()
        {
            var body = SmdFile.Create().Add("M", 1, 1, true, "H->E").SetBody("L")!;
            var item = body.Add("U1");
            item.Name = "ACK";
            item.Value = "300";
            Assert.Contains("ACK", Assert.Throws<SmdException>(() => body.ToItem()).Message);
        }

        [Theory]
        [InlineData("<a", "XML")]
        [InlineData("<S><M><Header><MessageName>M</MessageName><Stream>200</Stream><Function>1</Function></Header></M></S>", "Stream")]
        [InlineData("<S><M><Header><MessageName>M</MessageName><Stream>1</Stream><Function>1</Function></Header><DataItem><Q/></DataItem></M></S>", "Q")]
        public void Broken_files_say_what_is_wrong(string xml, string part) =>
            Assert.Contains(part, Assert.Throws<SmdException>(() => SmdFile.Parse(xml)).Message);

        [Theory]
        [InlineData("<U1>1</U1><U1>2</U1>", "DataItem")]
        [InlineData("<U1><U1>7</U1></U1>", "U1")]
        [InlineData("<L><A><U1>7</U1></A></L>", "A")]
        public void Ambiguous_body_xml_is_rejected_instead_of_silently_changing_the_payload(string body, string part)
        {
            var xml = "<SECSMessage><M><Header><MessageName>M</MessageName><Stream>2</Stream><Function>41</Function></Header><DataItem>" + body + "</DataItem></M></SECSMessage>";
            Assert.Contains(part, Assert.Throws<SmdException>(() => SmdFile.Parse(xml)).Message);
        }

        [Fact]
        public void Space_only_ASCII_roundtrips_without_losing_the_wire_value()
        {
            var path = Path.GetTempFileName();
            try
            {
                var file = SmdFile.Create();
                var message = file.Add("M", 2, 41, true, "H->E");
                message.SetBody(Item.A("   "))!.Fixed = true;
                file.Save(path);
                Assert.Equal(Item.A("   "), SmdFile.Load(path).Messages[0].ToSecs().Root);
                Assert.Equal(Item.A("   "), SmdFile.Parse(file.ToXml()).Messages[0].ToSecs().Root);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void Valid_nested_and_header_only_bodies_keep_their_meaning_after_formatting()
        {
            const string head = "<Header><MessageName>M</MessageName><Stream>2</Stream><Function>41</Function></Header>";
            var file = SmdFile.Parse("<SECSMessage>\n  <M>" + head + "<DataItem>\n <L Count='2' Fixed='True'>\n <A Count='3' Fixed='True'>   </A>\n <U1>7</U1>\n </L>\n</DataItem></M><Empty>" + head + "<DataItem/> </Empty></SECSMessage>");
            Assert.Equal(Item.L(Item.A("   "), Item.U1(7)), file.Messages[0].ToSecs().Root);
            Assert.Null(file.Messages[1].ToSecs().Root);
            var saved = SmdFile.Parse(file.ToXml());
            Assert.Equal(file.Messages.Select(m => m.ToSecs().Root), saved.Messages.Select(m => m.ToSecs().Root));
            var copies = SmdFile.Parse("<SECSMessage><M>" + head + "<DataItem><U1>1</U1></DataItem></M>\n<M>" + head + "\n <DataItem>\n<U1>1</U1>\n </DataItem></M></SECSMessage>");
            Assert.Single(SmdLint.Check(copies));
        }

        [Theory]
        [InlineData("<Header><MessageName>Other</MessageName><Stream>1</Stream><Function>1</Function></Header><DataItem/>", "Header")]
        [InlineData("<DataItem><U1>1</U1></DataItem><DataItem><U1>2</U1></DataItem>", "DataItem")]
        [InlineData("<DataItem><L>garbage<U1>7</U1>tail</L></DataItem>", "L")]
        [InlineData("<DataItem>garbage<U1>7</U1></DataItem>", "DataItem")]
        [InlineData("<DataItem><L><![CDATA[garbage]]><U1>7</U1></L></DataItem>", "L")]
        public void Duplicate_or_mixed_content_body_containers_are_rejected(string remainder, string part)
        {
            const string head = "<Header><MessageName>M</MessageName><Stream>2</Stream><Function>41</Function></Header>";
            Assert.Contains(part, Assert.Throws<SmdException>(() => SmdFile.Parse("<SECSMessage><M>" + head + remainder + "</M></SECSMessage>")).Message);
        }

        [Theory]
        [InlineData("default")]
        [InlineData("preserve")]
        public void Explicit_xml_space_preserves_scalar_data_and_allows_list_indentation(string mode)
        {
            const string head = "<Header><MessageName>M</MessageName><Stream>2</Stream><Function>41</Function></Header>";
            var file = SmdFile.Parse("<SECSMessage><M>" + head + "<DataItem xml:space='preserve'>\n <L>  <A xml:space='" + mode + "'>   </A>  </L>\n </DataItem></M><HeaderOnly>" + head + "</HeaderOnly></SECSMessage>");
            Assert.Equal(Item.L(Item.A("   ")), file.Messages[0].ToSecs().Root);
            Assert.Null(file.Messages[1].ToSecs().Root);
            Assert.Equal(Item.L(Item.A("   ")), SmdFile.Parse(file.ToXml()).Messages[0].ToSecs().Root);
        }

        [Theory]
        [InlineData("<MessageName>Other</MessageName>", "MessageName")]
        [InlineData("<Stream>1</Stream>", "Stream")]
        [InlineData("<Function>1</Function>", "Function")]
        [InlineData("<Description>Other</Description>", "Description")]
        [InlineData("<Direction>H&lt;-E</Direction>", "Direction")]
        [InlineData("<Wait>False</Wait>", "Wait")]
        [InlineData("<AutoReply>False</AutoReply>", "AutoReply")]
        [InlineData("<NoLogging>False</NoLogging>", "NoLogging")]
        [InlineData("<ReplyDelay>99</ReplyDelay>", "ReplyDelay")]
        public void Known_singleton_header_fields_cannot_be_duplicated(string extra, string field)
        {
            const string head = "<MessageName>M</MessageName><Stream>2</Stream><Function>41</Function><Description PairName='A'>Main</Description><Direction>H-&gt;E</Direction><Wait>True</Wait><AutoReply>True</AutoReply><NoLogging>True</NoLogging><ReplyDelay>1</ReplyDelay>";
            Assert.Contains(field, Assert.Throws<SmdException>(() => SmdFile.Parse("<SECSMessage><M><Header>" + head + extra + "</Header></M></SECSMessage>")).Message);
        }

        [Theory]
        [InlineData("<MessageName><V>M</V></MessageName><Stream>2</Stream><Function>41</Function>", "MessageName")]
        [InlineData("<MessageName>M</MessageName><Stream><V>2</V></Stream><Function>41</Function>", "Stream")]
        [InlineData("<MessageName>M</MessageName><Stream>2</Stream><Function><V>41</V></Function>", "Function")]
        [InlineData("<MessageName>M</MessageName><Stream>2</Stream><Function>41</Function><Description><V>text</V></Description>", "Description")]
        [InlineData("<MessageName>M</MessageName><Stream>2</Stream><Function>41</Function><Direction><V>H-&gt;E</V></Direction>", "Direction")]
        [InlineData("<MessageName>M</MessageName><Stream>2</Stream><Function>41</Function><Wait><V>True</V></Wait>", "Wait")]
        [InlineData("<MessageName>M</MessageName><Stream>2</Stream><Function>41</Function><AutoReply><V>True</V></AutoReply>", "AutoReply")]
        [InlineData("<MessageName>M</MessageName><Stream>2</Stream><Function>41</Function><NoLogging><V>True</V></NoLogging>", "NoLogging")]
        [InlineData("<MessageName>M</MessageName><Stream>2</Stream><Function>41</Function><ReplyDelay><V>2</V></ReplyDelay>", "ReplyDelay")]
        public void Known_header_values_must_not_contain_nested_elements(string header, string field)
        {
            Assert.Contains(field, Assert.Throws<SmdException>(() => SmdFile.Parse("<SECSMessage><M><Header>" + header + "</Header></M></SECSMessage>")).Message);
        }

        [Fact]
        public void Unknown_repeated_header_metadata_is_retained_and_optional_fields_may_be_absent()
        {
            const string unknown = "<VendorData><V>foo</V></VendorData><VendorData>bar</VendorData>";
            var file = SmdFile.Parse("<SECSMessage><M><Header><MessageName>M</MessageName><Stream>2</Stream><Function>41</Function>" + unknown + "</Header></M></SECSMessage>");
            Assert.False(file.Messages[0].AutoReply);
            Assert.Equal(0, file.Messages[0].ReplyDelayMs);
            Assert.Contains("<V>foo</V>", file.ToXml());
            Assert.Contains("<VendorData>bar</VendorData>", file.ToXml());
            Assert.False(SmdFile.Parse(file.ToXml()).Messages[0].AutoReply);
        }
        [Fact]
        public void Check_reports_format_length_and_count()
        {
            var body = SmdFile.Create().Add("M", 6, 11, true, "H<-E").SetBody("L")!;
            body.Fixed = true;
            body.Add("U4").Name = "CEID";
            Assert.Empty(SmdCheck.Compare(Item.L(Item.U4(1)), body));
            Assert.Contains("U2", Assert.Single(SmdCheck.Compare(Item.L(Item.U2(1)), body)));
            Assert.Contains("CEID", Assert.Single(SmdCheck.Compare(Item.L(Item.U4(1, 2)), body)));
            Assert.Contains("2개", Assert.Single(SmdCheck.Compare(Item.L(Item.U4(1), Item.U4(1)), body)));
            body.Fixed = false;
            Assert.Empty(SmdCheck.Compare(Item.L(Item.U4(1), Item.U4(1)), body));
        }

        /// <summary>로그에 방향이 없을 때 보낸 쪽. SMD가 표준보다 먼저고, 본문이 맞는 정의가 있으면 그것만 본다.</summary>
        [Fact]
        public void Sender_is_guessed_from_the_smd_then_from_the_standard()
        {
            var smd = SmdFile.Create();
            EquipmentRole? Guess(byte stream, byte function, Item? body = null) => SmdCheck.GuessSender(smd, stream, function, body).Sender;

            Assert.Equal(EquipmentRole.Host, Guess(2, 41));
            Assert.Equal(EquipmentRole.Equipment, Guess(2, 42));
            Assert.Equal(EquipmentRole.Equipment, Guess(6, 11));
            Assert.Equal(EquipmentRole.Host, Guess(6, 12));
            Assert.Equal(EquipmentRole.Equipment, Guess(9, 7));
            Assert.Null(Guess(1, 1)); // 양쪽 모두 보낸다.
            Assert.Null(Guess(1, 2));
            Assert.Null(Guess(99, 1));
            Assert.Null(Guess(6, 0));

            Assert.Null(Guess(1, 13));
            Assert.Equal(EquipmentRole.Host, Guess(1, 13, Item.L()));
            Assert.Equal(EquipmentRole.Equipment, Guess(1, 13, Item.L(Item.A("M"), Item.A("1"))));

            smd.Add("FROM_HOST", 6, 11, true, "H->E").SetBody("U4");
            Assert.Equal((EquipmentRole.Host, true), SmdCheck.GuessSender(smd, 6, 11));
            Assert.Equal(EquipmentRole.Equipment, Guess(6, 12));
            smd.Add("FROM_EQUIPMENT", 6, 11, true, "H<-E").SetBody("A");
            Assert.Null(Guess(6, 11));
            Assert.Equal(EquipmentRole.Host, Guess(6, 11, Item.U4(1)));
            Assert.Equal(EquipmentRole.Equipment, Guess(6, 11, Item.A("")));
        }

        [Fact]
        public void Lint_finds_counts_that_do_not_match_the_items()
        {
            // 보기 파일에는 고칠 곳이 없다.
            Assert.DoesNotContain(SmdLint.Check(SmdFile.Load(ExampleSmd)), p => !p.IsNote);

            const string Head = "<Header><MessageName>{0}</MessageName><Stream>{1}</Stream><Function>{2}</Function><Direction>{3}</Direction><Wait>{4}</Wait></Header>";
            string Message(string name, int stream, int function, string direction, bool wait, string body) =>
                "<" + name + ">" + string.Format(Head, name, stream, function, direction.Replace("<", "&lt;").Replace(">", "&gt;"), wait) +
                "<DataItem>" + body + "</DataItem></" + name + ">";

            var file = SmdFile.Parse("<SECSMessage>" +
                // 리스트는 3개라고 적혀 있는데 항목이 2개, 글자는 최대 4인데 6글자, 수는 고정 2개인데 1개.
                Message("Event", 6, 11, "H<-E", true,
                    "<L ItemName='' Count='3' Fixed='True'>" +
                    "<A ItemName='LOTID' Count='4' Fixed='False'>LOT001</A>" +
                    "<U4 ItemName='CEID' Count='2' Fixed='True'>7</U4></L>") +
                // 응답인데 W, 모르는 방향, 수가 아닌 값.
                Message("Ack", 6, 12, "sideways", true, "<B ItemName='ACKC6' Count='1' Fixed='True'>zero</B>") +
                // 가변 리스트: 항목 하나가 되풀이되면 개수를 보지 않는다. 둘이면 꼭 같아야 하는 것으로 본다고 알린다.
                Message("Lots", 6, 3, "H<-E", false,
                    "<L ItemName='' Count='2' Fixed='True'>" +
                    "<L ItemName='REPEAT' Count='5' Fixed='False'><A ItemName='LOT' Count='10' Fixed='False'>A</A></L>" +
                    "<L ItemName='PAIR' Count='2' Fixed='False'><U1 ItemName='A' Count='1' Fixed='True'>1</U1><U1 ItemName='B' Count='1' Fixed='True'>{seq}</U1></L></L>") +
                Message("Ask", 1, 3, "H->E", true, string.Empty) +
                "</SECSMessage>");

            var found = SmdLint.Check(file);
            string[] Of(string name, bool notes) => found.Where(p => p.Message.Name == name && p.IsNote == notes).Select(p => p.Text).ToArray();

            var problems = Of("Event", false);
            Assert.Equal(3, problems.Length);
            Assert.Contains("개수는 3로 적혀 있는데 항목은 2개", problems[0]);
            Assert.Contains("LOTID", problems[1]);
            Assert.Contains("글자가 6개인데 개수는 최대 4", problems[1]);
            Assert.Contains("CEID", problems[2]);
            Assert.Contains("수가 1개인데 개수는 고정 2", problems[2]);
            Assert.Empty(Of("Event", true)); // S6F12 정의가 있고 W도 켜져 있다.

            var ack = Of("Ack", false);
            Assert.Equal(3, ack.Length);
            Assert.Contains("sideways", ack[0]);
            Assert.Contains("W", ack[1]);
            Assert.Contains("ACKC6", ack[2]);

            Assert.Empty(Of("Lots", false));
            Assert.Contains("PAIR", Assert.Single(Of("Lots", true)));
            Assert.Contains("S1F4", Assert.Single(Of("Ask", true)));
            Assert.Contains("S6F11 Event", found[0].ToString());

            // 고치면 사라진다.
            var body = file.Messages[0].Body!;
            body.Children[0].Count = 6;
            body.Children[1].Value = "7 8";
            body.Add("U1").Value = "1";
            Assert.DoesNotContain(SmdLint.Check(file), p => p.Message.Name == "Event");
        }

        /// <summary>같은 메시지 이름이 그룹, 방향, 번호, 본문만 다르게 되풀이되는 SMD가 있다. 정의 전체가 똑같은 사본만 한 번 알린다.</summary>
        [Fact]
        public void Lint_reports_only_exact_copies_not_repeated_names()
        {
            string Message(string group, string name, int function, string direction, string body, string description = "") =>
                "<" + name + "><Header><MessageName>" + name + "</MessageName><Description PairName=\"" + group + "\">" + description + "</Description>" +
                "<Stream>2</Stream><Function>" + function + "</Function><Direction>" + direction.Replace("<", "&lt;").Replace(">", "&gt;") + "</Direction>" +
                "<Wait>False</Wait></Header><DataItem>" + body + "</DataItem></" + name + ">";
            const string Start = "<A Count='5' Fixed='True' ItemName='RCMD'>START</A>";
            var messages = new[]
            {
                Message("LOADER", "Command", 41, "H->E", Start),
                Message("UNLOADER", "Command", 41, "H->E", Start),           // 그룹만 다르다
                Message("LOADER", "Command", 41, "H<-E", Start),             // 방향만 다르다
                Message("LOADER", "Command", 49, "H->E", Start),             // 번호만 다르다
                Message("LOADER", "Command", 41, "H->E", Start, "재시작"),    // 설명만 다르다
                Message("LOADER", "Command", 41, "H->E", Start.Replace("START", "ABORT")), // 본문만 다르다
            };
            var file = SmdFile.Parse("<SECSMessage>" + string.Concat(messages) + "</SECSMessage>");
            Assert.Equal(new[] { "LOADER", "UNLOADER" }, file.Messages.Take(2).Select(m => m.Group));
            Assert.Empty(SmdLint.Check(file));

            // 사본은 고칠 곳이 아니라 알아 둘 것이고, 몇 개든 첫 것에 한 번만 적는다.
            file = SmdFile.Parse("<SECSMessage>" + string.Concat(messages) + "\n" + messages[1] + messages[1] + "</SECSMessage>");
            var copy = Assert.Single(SmdLint.Check(file));
            Assert.True(copy.IsNote);
            Assert.Same(file.Messages[1], copy.Message);
            Assert.Contains("똑같은 메시지 3개", copy.Text);

            // 설명을 고쳐도 그룹은 남는다.
            file.Messages[0].Description = "시작";
            Assert.Equal("LOADER", SmdFile.Parse(file.ToXml()).Messages[0].Group);
            Assert.Equal(string.Empty, SmdFile.Create().Add("New", 1, 1, true, "H->E").Group);
        }

        [Fact]
        public void Text_with_a_count_that_does_not_match_is_read_and_reported()
        {
            var notes = new List<string>();
            var read = SmlText.Read("<L [4] CEID=<U4 [1] 7> <L,2 <A [5] 'LOT01'> <A,3 \"AB\"> <B [2] 0x01>> <U2 [1..3] 1 2 3 4>>", notes);

            // 내용은 적힌 대로 읽는다.
            Assert.Equal(Item.L(Item.U4(7), Item.L(Item.A("LOT01"), Item.A("AB"), Item.B(1)), Item.U2(1, 2, 3, 4)), read.Item);
            Assert.Equal(5, notes.Count);
            Assert.Equal("L/L[2]: 개수 표기는 2인데 항목은 3개.", notes[2]);
            Assert.Equal("L/L[2]/A[2]: 개수 표기는 3인데 글자는 2개.", notes[0]);
            Assert.Equal("L/L[2]/B[3]: 개수 표기는 2인데 값은 1개.", notes[1]);
            Assert.Equal("L/U2[3]: 개수 표기는 1..3인데 값은 4개.", notes[3]);
            Assert.Equal("L: 개수 표기는 4인데 항목은 3개.", notes[4]);

            // 맞는 표기, 바이트 수로 적은 표기, 범위 표기, 길이 바이트 수를 붙인 표기, 한글, 값인 쉼표는 짚지 않는다.
            foreach (var text in new[]
            {
                "<L [2] <A [5] 'START'> <L,1 <A,2 \"OK\">>>",
                "<L [3/1] <U4 [4] 1> <U2 [2] 7> <F8 [8] 1.5>>",
                "<L [0..n] <A [1..20] 'x'>>",
                "<L [1] <A [4] '한글'>>",
                "<U4,7>",
                "<L <U4 1> <A>>",
            })
            {
                notes.Clear();
                SmlText.Read(text, notes);
                Assert.True(notes.Count == 0, text + " → " + string.Join(" / ", notes));
            }

            // 적을 곳을 주지 않으면 전처럼 읽기만 한다.
            Assert.Equal(Item.L(Item.U4(1)), SmlText.Read("<L [5] <U4 1>>").Item);
        }

        [Fact]
        public void Check_compares_values_only_when_asked()
        {
            var body = SmdFile.Create().Add("M", 2, 42, false, "H<-E").SetBody("L")!;
            body.Fixed = true;
            var ack = body.Add("B");
            ack.Name = "HCACK";
            ack.Value = "0";
            var time = body.Add("A");
            time.Value = "{now}";
            time.Count = null;
            body.Add("U4").Value = string.Empty;
            var list = body.Add("L");
            list.Fixed = false;
            var lot = list.Add("A");
            lot.Value = "LOT001";
            lot.Count = null;

            var same = Item.L(Item.B(0), Item.A("20261224100000"), Item.U4(7), Item.L(Item.A("x"), Item.A("y")));
            var nak = Item.L(Item.B(3), Item.A("20261224100000"), Item.U4(7), Item.L(Item.A("x")));
            Assert.Empty(SmdCheck.Compare(nak, body));
            Assert.Empty(SmdCheck.Compare(same, body, values: true)); // 자리표시, 빈 값, 되풀이되는 리스트 안의 값은 보지 않는다.
            var difference = Assert.Single(SmdCheck.Compare(nak, body, values: true));
            Assert.Contains("HCACK", difference);
            Assert.Contains("정의는 0", difference);

            // 같은 SxFy의 정의가 여럿이면 값까지 맞는 것을 고른다.
            var file = SmdFile.Create();
            foreach (var name in new[] { "Start", "Stop" })
            {
                var command = file.Add(name, 2, 41, true, "H->E").SetBody("A")!;
                command.Value = name.ToUpperInvariant();
                command.Count = null;
            }

            Assert.Equal("Stop", SmdCheck.Find(file, 2, 41, Item.A("STOP"), EquipmentRole.Host, values: true).Definition!.Name);
            Assert.Equal("Start", SmdCheck.Find(file, 2, 41, Item.A("STOP"), EquipmentRole.Host).Definition!.Name);
        }

        [Fact]
        public void Placeholders_become_the_time_and_a_growing_number_when_sent()
        {
            var message = SmdFile.Create().Add("S6F11", 6, 11, true, "H<-E");
            var body = message.SetBody("L")!;
            var id = body.Add("U4");
            id.Value = "{seq}";
            var text = body.Add("A");
            text.Value = "LOT{seq}-{seq} {now:yyyy} {other} {now}";
            var plain = body.Add("A");
            plain.Value = "{json: 1}";
            Assert.True(id.HasPlaceholder);
            Assert.True(text.HasPlaceholder);
            Assert.False(plain.HasPlaceholder);
            Assert.False(body.HasPlaceholder);

            // 미리 보기는 번호를 넘기지 않는다. 보낼 때마다 1씩 늘고, 한 값 안에서는 같은 번호를 쓴다.
            var preview = uint.Parse(SmlText.ValueOf(id.ToItem()));
            Assert.True(uint.Parse(SmlText.ValueOf(id.ToItem())) >= preview); // 다른 시험이 그사이 보냈을 수 있다.
            var first = message.ToSecs().Root!;
            var second = message.ToSecs().Root!;
            var number = uint.Parse(SmlText.ValueOf(first.Items[1]).Substring(3).Split('-')[0]);
            Assert.True(number >= preview);
            Assert.StartsWith("LOT" + number + "-" + number + " " + DateTime.Now.Year + " {other} " + DateTime.Now.Year, SmlText.ValueOf(first.Items[1]));
            Assert.Equal(14, SmlText.ValueOf(first.Items[1]).Split(' ').Last().Length);
            Assert.Equal("{json: 1}", SmlText.ValueOf(first.Items[2]));
            Assert.True(uint.Parse(SmlText.ValueOf(second.Items[0])) > uint.Parse(SmlText.ValueOf(first.Items[0])));

            // 숫자 자리에 숫자가 아닌 자리표시를 쓰면 어느 항목인지 알린다.
            id.Value = "{now:HH:mm}";
            Assert.Contains("U4", Assert.Throws<SmdException>(() => id.ToItem()).Message);
            Assert.NotEqual("{seq}", SmdValues.Resolve("{seq}", sending: false));
            Assert.Equal("{now:\\}", SmdValues.Resolve("{now:\\}", sending: false)); // 시각 형식이 아니면 그대로 둔다.
        }

        [Fact]
        public void Text_view_keeps_placeholders_that_were_not_edited()
        {
            var message = SmdFile.Create().Add("S6F11", 6, 11, true, "H<-E");
            var body = message.SetBody("L")!;
            body.Add("U4").Value = "{seq}";
            body.Add("A").Value = "{now:yyyy}";
            body.Add("A").Value = "{now:yyyy}";
            var shown = body.ToItem();
            var read = SmlText.Read("<L <U4 " + SmlText.ValueOf(shown.Items[0]) + "> <A \"" + SmlText.ValueOf(shown.Items[1]) + "\"> <A \"edited\">>");
            var after = message.SetBody(read.Item, read)!;
            SmdValues.KeepPlaceholders(body, shown, after);
            Assert.Equal("{seq}", after.Children[0].Value);
            Assert.Equal("{now:yyyy}", after.Children[1].Value);
            Assert.Equal("edited", after.Children[2].Value);
        }

        [Fact]
        public void Reply_delay_of_a_message_is_kept_in_its_header()
        {
            var file = SmdFile.Create();
            var request = file.Add("S2F41", 2, 41, true, "H->E");
            Assert.Equal(0, request.ReplyDelayMs);
            Assert.DoesNotContain("ReplyDelay", file.ToXml());
            request.ReplyDelayMs = 250;
            Assert.Contains("<ReplyDelay>250</ReplyDelay>", file.ToXml());
            Assert.Equal(250, SmdFile.Parse(file.ToXml()).Messages[0].ReplyDelayMs);
            var asked = new SecsMessage(2, 41, true, null);
            Assert.Equal(TimeSpan.FromMilliseconds(250), ReplyFinder.DelayFor(file, asked, EquipmentRole.Equipment));
            Assert.Equal(TimeSpan.Zero, ReplyFinder.DelayFor(file, asked, EquipmentRole.Host)); // 호스트가 받을 요청이 아니다.
            Assert.Equal(TimeSpan.Zero, ReplyFinder.DelayFor(file, new SecsMessage(1, 1, true, null), EquipmentRole.Equipment));
            request.ReplyDelayMs = 0;
            Assert.DoesNotContain("ReplyDelay", file.ToXml());
            Assert.Throws<SmdException>(() => request.ReplyDelayMs = -1);
            Assert.Throws<SmdException>(() => request.ReplyDelayMs = SmdMessage.MaxReplyDelayMs + 1);
        }

        [Fact]
        public void Every_standard_message_goes_into_a_file_and_back()
        {
            var file = SmdFile.Create();
            foreach (var preset in SecsPresets.All) preset.AddTo(file);

            var read = SmdFile.Parse(file.ToXml());
            Assert.Equal(SecsPresets.All.Count, read.Messages.Count);
            Assert.Equal(SecsPresets.All.Select(p => p.Name), read.Messages.Select(m => m.Name));
            foreach (var pair in SecsPresets.All.Zip(read.Messages, (preset, message) => (preset, message)))
            {
                Assert.Equal((pair.preset.Stream, pair.preset.Function, pair.preset.Wait, pair.preset.Direction),
                    (pair.message.Stream, pair.message.Function, pair.message.Wait, pair.message.Direction));
                Assert.Equal(pair.preset.Body is null ? null : SmlText.Read(pair.preset.Body).Item, pair.message.ToSecs().Root);
                // 요청은 홀수, 답은 짝수이고 답에는 W가 없다.
                Assert.Equal(pair.preset.Wait, pair.message.IsPrimary);
            }

            // 요청마다 답이 바로 뒤에 있다.
            // 이름으로 고르는 종류: 겹치지 않고, 요청에는 답이 있다.
            Assert.Equal(SecsKinds.All.Count, SecsKinds.All.Select(k => k.SxFy).Distinct().Count());
            Assert.All(SecsPresets.All, p => Assert.Equal(p.Description, SecsKinds.Find(p.Stream, p.Function)!.Name));
            foreach (var kind in SecsKinds.All)
            {
                Assert.StartsWith(kind.SxFy + "_", kind.Key);
                Assert.Contains(kind.Direction, SmdMessage.Directions);
                if (kind.Wait) Assert.False(SecsKinds.Find(kind.Stream, (byte)(kind.Function + 1))!.Wait);
            }

            foreach (var request in SecsPresets.All.Where(p => p.Wait))
                Assert.NotNull(SecsPresets.Find(request.Stream, (byte)(request.Function + 1)));
            // 두 번 넣으면 이름이 겹치지 않게 붙는다.
            Assert.Equal("S1F1_AreYouThere_2", SecsPresets.All[0].AddTo(file).Name);
        }

        [Fact]
        public void Kind_names_drop_the_sender_when_the_direction_is_the_other_way()
        {
            var kind = SecsKinds.Find(1, 13)!;
            Assert.Equal("통신 시작 요청(장비가 보냄)", kind.NameFor("H<-E"));
            Assert.Equal("통신 시작 요청", kind.NameFor("H->E"));
            Assert.Equal("원격 명령(옛 방식)", SecsKinds.Find(2, 21)!.NameFor("H<-E"));

            // 로그로 만든 정의의 설명도 그렇다. 건수도 센다.
            var made = SmdFromLog.Build(SecsLog.Read("RECV S1F13 W\nRECV S1F13 W\n"), EquipmentRole.Equipment);
            var message = Assert.Single(made.File.Messages);
            Assert.Equal("통신 시작 요청", message.Description);
            Assert.Equal(2, made.CountOf(message));
        }

        [Theory]
        [InlineData("S5F1", "S5F1")]                    // 번호를 다 적으면 그 번호로 시작하는 것
        [InlineData("6/11", "S6F11")]
        [InlineData("s5f1 알람 알림", "S5F1")]             // 고른 뒤의 글 그대로
        [InlineData("알람 알림", "S5F1,S5F2")]            // 낱말이 모두 든 것
        [InlineData("terminaldisplaymulti", "S10F5,S10F6")]
        [InlineData("s7 삭제", "S7F17,S7F18")]
        [InlineData("없는것", "")]
        public void Kinds_are_found_by_name_and_number(string text, string expected) =>
            Assert.Equal(expected, string.Join(",", SecsKinds.Search(text).Select(k => k.SxFy)));

        [Theory]
        [InlineData("S6F11", true, 6, 11)]
        [InlineData(" s99f0 ", true, 99, 0)]
        [InlineData("S6F11 이벤트", true, 6, 11)]
        [InlineData("S128F1", false, 0, 0)]
        [InlineData("S1F256", false, 0, 0)]
        [InlineData("S6F11x", false, 0, 0)]
        [InlineData("알람", false, 0, 0)]
        [InlineData("", false, 0, 0)]
        public void Kind_notation_is_read_from_the_front(string text, bool ok, int stream, int function)
        {
            Assert.Equal(ok, SecsKinds.TryParse(text, out var s, out var f));
            if (ok) Assert.Equal((stream, function), (s, f));
        }

        private static string Describe(SmdMessageDefinition m) =>
            m.Name + "|" + m.ToSxFy() + "|" + m.Direction + "|" + m.WaitReply + "|" + m.AutoReply + "|" + Tree(m.Body);

        private static string Tree(SmdItemTemplate? t) =>
            t is null
                ? "-"
                : t.Format + ":" + t.Name + ":" + t.Count + ":" + t.IsFixed + ":" + t.DefaultText.Trim() + "(" + string.Join(",", t.Children.Select(Tree)) + ")";
    }
}
