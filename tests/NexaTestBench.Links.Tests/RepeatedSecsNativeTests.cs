using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;
using NexaTestBench.Core;
using Xunit;
using static NexaTestBench.Shared.RepeatedSecsFixture;

namespace NexaTestBench.Links.Tests
{
    public sealed class RepeatedSecsNativeTests
    {
        private const string Native = @"<SECSMessage>
<Event><Header><MessageName>Event</MessageName><Stream>6</Stream><Function>11</Function><Direction>H&lt;-E</Direction><Wait>True</Wait></Header>
<DataItem><L Count=""2"" Fixed=""True""><U4 ItemName=""DATAID"" Count=""1"" Fixed=""True"">1</U4>
<L ItemName=""REPORTS"" Count=""2"" Fixed=""False"" Repeat=""True"">
<L Count=""2"" Fixed=""True""><U4 ItemName=""RPTID"" Count=""1"" Fixed=""True"">10</U4><A ItemName=""VALUE"" Count=""16"" Fixed=""False"">LOT-A</A></L>
<L Count=""2"" Fixed=""True""><U4 ItemName=""RPTID"" Count=""1"" Fixed=""True"">20</U4><A ItemName=""VALUE"" Count=""16"" Fixed=""False"">LOT-B</A></L>
</L></L></DataItem></Event></SECSMessage>";

        [Fact]
        public async Task Native_repeated_smd_maps_to_exact_testbench_wire_list_and_loopback_reply()
        {
            SmdItem source = SmdFile.Parse(Native).Messages.Single().Body!;
            Assert.True(source.Children[1].Repeats);
            Assert.True(NativeSecsRepeatShape.TryMap(source,64,out var mapped,out var problem),problem);
            Assert.NotNull(mapped);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Body),mapped!.Body));
            Assert.Equal("2",mapped.Rows.Single(row=>row.Name=="REPORTS.#").Value);
            string items = new JsonArray(mapped.Rows.Select(row => (JsonNode?)new JsonArray(row.Name,row.Value)).ToArray()).ToJsonString();
            ProfileReadResult read = ProfileFile.Read(Document(items,mapped.Body.ToJsonString()));
            Assert.Empty(read.Problems);
            var profile=read.Profile!;
            var definition=profile.Messages["S6F11"];
            SecsExpansion expanded=definition.Body!.Expand(profile.Scenarios.Single().Steps[0].Examples(definition).ToArray());
            Item built=SecsBody.Build(expanded.Body,field=>expanded.WireExamples.Single(row=>row.Name==field.Name).Value);
            Assert.Equal(source.ToItem(),built);
            Assert.NotNull(SecsBody.Read(expanded.Body,built,strictRepeat:true));

            int port=Lab.FreePort();
            await using var equipment=new Watched(Lab.Setup(Lab.Pair,"wait","hsms",port));
            await using var host=new Watched(Lab.Setup(Lab.Pair,"dial","hsms",port));
            await equipment.Until(ConnectionState.Connected,20);
            await host.Until(ConnectionState.Connected,20);
            Task send=equipment.SendAsync(new HsmsMessage(new SecsMessage(6,11,true,built)));
            await Lab.UntilAsync(()=>host.Received.Count==1,"repeated S6F11 received");
            SecsMessage actual=Assert.IsType<HsmsMessage>(Assert.Single(host.Received)).Message;
            Assert.Equal(built,actual.Root);
            Assert.Equal("LOT-B",actual.Root!.Items[1].Items[1].Items[1].GetString());
            await host.SendAsync(new HsmsMessage(actual.CreateReply(Item.B(0))));
            await send;
            await Lab.UntilAsync(()=>equipment.Received.Count==1,"correlated S6F12 received");
            SecsMessage answer=Assert.IsType<HsmsMessage>(Assert.Single(equipment.Received)).Message;
            Assert.Equal((byte)12,answer.Function);
            Assert.Equal(actual.SystemBytes,answer.SystemBytes);
            Assert.Equal(Item.B(0),answer.Root);
            Assert.False(answer.ReplyExpected);
        }

        [Fact]
        public void Native_repeat_exemplar_with_different_field_identity_is_rejected_instead_of_flattened()
        {
            SmdItem source=SmdFile.Parse(Native.Replace("ItemName=\"VALUE\" Count=\"16\" Fixed=\"False\">LOT-B",
                "ItemName=\"OTHER\" Count=\"16\" Fixed=\"False\">LOT-B")).Messages.Single().Body!;
            Assert.False(NativeSecsRepeatShape.TryMap(source,64,out var mapped,out var reason));
            Assert.Null(mapped);
            Assert.NotNull(reason);
        }

        [Fact]
        public void Explicit_repeat_auto_answer_keeps_count_and_transaction_identity()
        {
            JsonNode doc=JsonNode.Parse(Document("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"0\"]]"))!;
            var ack=doc["messages"]!["S6F12"]!;
            ack["body"]=JsonNode.Parse("{\"repeat\":\"ACKS\",\"min\":0,\"max\":4,\"item\":\"CODE:B\"}");
            var rows=JsonNode.Parse("[[\"ACKS.#\",\"2\"],[\"ACKS[1].CODE\",\"0\"],[\"ACKS[2].CODE\",\"1\"]]")!;
            ack["answer"]=rows.DeepClone();
            doc["scenarios"]![0]!["steps"]![1]!["items"]=rows.DeepClone();
            var read=ProfileFile.Read(doc.ToJsonString());
            Assert.Empty(read.Problems);
            // This is the actual LinkDesk configured-auto-answer path, with no live equipment.
            var method=typeof(LinkDesk).GetMethod("AnswerTo",BindingFlags.Static|BindingFlags.NonPublic)!;
            var request=new SecsMessage(6,11,true,0x12345678u,Item.L(Item.U4(1),Item.L()));
            var answer=Assert.IsType<HsmsMessage>(method.Invoke(null,new object[]{read.Profile!,new HsmsMessage(request)})).Message;
            Assert.Equal(0x12345678u,answer.SystemBytes);
            Assert.Equal((byte)12,answer.Function);
            Assert.Equal(Item.L(Item.B(0),Item.B(1)),answer.Root);
        }
    }
}
