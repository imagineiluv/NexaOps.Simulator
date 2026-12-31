using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaGEM.Abstractions.Exceptions;
using NexaSimulator.Secs;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    public sealed class NativeSecsReuseTests
    {
        private const string NativeAssembly = "NexaSimulator.Core";

        [Theory]
        [InlineData("A", "abc", SecsFormat.ASCII, "abc")]
        [InlineData("A4", "ab", SecsFormat.ASCII, "ab  ")]
        [InlineData("A", "", SecsFormat.ASCII, "")]
        [InlineData("B", "255", SecsFormat.Binary, "255")]
        [InlineData("BOOLEAN", "true", SecsFormat.Boolean, "true")]
        [InlineData("BOOLEAN", "false", SecsFormat.Boolean, "false")]
        [InlineData("U1", "255", SecsFormat.U1, "255")]
        [InlineData("U2", "65535", SecsFormat.U2, "65535")]
        [InlineData("U4", "4294967295", SecsFormat.U4, "4294967295")]
        [InlineData("U8", "18446744073709551615", SecsFormat.U8, "18446744073709551615")]
        [InlineData("I1", "-128", SecsFormat.I1, "-128")]
        [InlineData("I2", "-32768", SecsFormat.I2, "-32768")]
        [InlineData("I4", "-2147483648", SecsFormat.I4, "-2147483648")]
        [InlineData("I8", "-9223372036854775808", SecsFormat.I8, "-9223372036854775808")]
        [InlineData("F4", "-1.25", SecsFormat.F4, "-1.25")]
        [InlineData("F8", "123456.125", SecsFormat.F8, "123456.125")]
        public void Existing_testbench_scalar_body_matches_actual_native_sml_wire_item(string type, string value, SecsFormat format, string nativeValue)
        {
            var native = NativeType("SmlText");
            var expected = (Item)native.GetMethod("Build", new[]{typeof(SecsFormat),typeof(string)})!.Invoke(null,new object?[]{format,nativeValue})!;
            SecsShape shape = Shape(JsonSerializer.Serialize("VALUE:"+type));
            Item built = SecsBody.Build(shape,_=>value);
            Assert.Equal(expected,built);
            Assert.Equal(format,built.Format);
            Assert.True(SecsBody.IsSame(shape,built,value));
            Assert.Equal(type.StartsWith("A")?"A":type,SecsBody.TypeOf(built));
        }

        [Fact]
        public void Nested_and_empty_lists_preserve_exact_shape_and_type_mismatch_remains_false()
        {
            Assert.NotNull(NativeType("SmdFile"));
            SecsShape shape=Shape("[\"A:A4\",[],[\"B:B\",\"U:U2\"]]");
            Item built=SecsBody.Build(shape,s=>s.Name switch {"A"=>"a","B"=>"0","U"=>"65535",_=>throw new InvalidOperationException()});
            Assert.Equal(Item.L(Item.A("a   "),Item.L(),Item.L(Item.B(0),Item.U2(65535))),built);
            Assert.NotNull(SecsBody.Read(shape,built));
            Assert.Null(SecsBody.Read(shape,Item.L(Item.A("a"),Item.L())));
            Assert.False(SecsBody.IsSame(Shape("\"X:U2\""),Item.I2(1),"1"));
            Assert.False(SecsBody.IsSame(Shape("\"X:U2\""),Item.U2(1,1),"1"));
            Assert.Throws<InvalidOperationException>(()=>SecsBody.Build(Shape("\"X:U1\""),_=>"256"));
        }

        [Fact]
        public void Shared_default_reply_preserves_system_bytes_and_testbench_identity()
        {
            var finder=NativeType("ReplyFinder");
            var method=finder.GetMethod("DefaultReply", new[]{typeof(SecsMessage),typeof(EquipmentRole),typeof(string),typeof(string)});
            Assert.NotNull(method);
            var primary=new SecsMessage(1,13,true,0x12345678u,Item.L());
            var response=(SecsMessage)method.Invoke(null,new object?[]{primary,EquipmentRole.Equipment,"TESTER","0.1"})!;
            Assert.Equal("S1F14",response.ToSxFy());
            Assert.Equal(primary.SystemBytes,response.SystemBytes);
            Assert.False(response.ReplyExpected);
            Assert.Equal(Item.L(Item.B(0),Item.L(Item.A("TESTER"),Item.A("0.1"))),response.Root);
            var host=(SecsMessage)method.Invoke(null,new object?[]{new SecsMessage(1,1,true,7u,Item.L()),EquipmentRole.Host,"TESTER","0.1"})!;
            Assert.Equal(Item.L(),host.Root);
            Assert.Null(method.Invoke(null,new object?[]{new SecsMessage(2,41,true),EquipmentRole.Host,"TESTER","0.1"}));
        }

        [Fact]
        public async Task Withheld_answer_is_t3_not_success_and_closed_link_does_not_send()
        {
            int port=Lab.FreePort();
            LinkSetup passive=Lab.Setup(Lab.Pair,"wait","hsms",port),active=Lab.Setup(Lab.Pair,"dial","hsms",port);
            await using var equipment=new Watched(passive);
            await using var host=new Watched(active);
            await equipment.Until(ConnectionState.Connected,20);
            await host.Until(ConnectionState.Connected,20);
            Task sending=host.SendAsync(new HsmsMessage(new SecsMessage(2,41,true,Item.L(Item.A("DEMO_ONLY")))));
            await Lab.UntilAsync(()=>equipment.Received.Count==1,"primary received");
            var request=Assert.IsType<HsmsMessage>(Assert.Single(equipment.Received)).Message;
            Assert.True(request.ReplyExpected);
            var timeout=await Assert.ThrowsAsync<SecsTimeoutException>(()=>sending);
            Assert.Equal("T3",timeout.TimerName);
            await equipment.DisposeAsync();
            await host.Until(ConnectionState.Waiting);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>host.SendAsync(new HsmsMessage(new SecsMessage(2,41,true))));
        }

        [Fact]
        public async Task Actual_native_smd_reply_body_and_out_of_order_transactions_remain_correlated_on_loopback()
        {
            const string smd = @"<SECSMessage>
  <Request><Header><MessageName>Request</MessageName><Stream>2</Stream><Function>41</Function><Direction>H-&gt;E</Direction><Wait>True</Wait><AutoReply>True</AutoReply></Header><DataItem><A ItemName=""RCMD"" Count=""16"" Fixed=""False"">DEMO</A></DataItem></Request>
  <Answer><Header><MessageName>Answer</MessageName><Stream>2</Stream><Function>42</Function><Direction>H&lt;-E</Direction><Wait>False</Wait></Header><DataItem><L Count=""2"" Fixed=""True""><B ItemName=""HCACK"" Count=""1"" Fixed=""True"">0x00</B><L Count=""0"" Fixed=""True""/></L></DataItem></Answer>
</SECSMessage>";
            SmdFile file=SmdFile.Parse(smd);
            Assert.Equal(2,file.Messages.Count);
            Assert.Equal(Item.L(Item.B(0),Item.L()),file.Messages[1].Body!.ToItem());
            var example=new SecsMessage(2,41,true,91u,Item.A("DEMO"));
            Assert.Null(ReplyFinder.Find(file,example,EquipmentRole.Equipment,AutoReplyMode.Off));
            Assert.Null(ReplyFinder.Find(file,example,EquipmentRole.Host,AutoReplyMode.Marked));
            var sample=ReplyFinder.Find(file,example,EquipmentRole.Equipment,AutoReplyMode.Marked)!;
            Assert.Equal(91u,sample.SystemBytes);
            Assert.Equal(Item.L(Item.B(0),Item.L()),sample.Root);
            int port=Lab.FreePort();
            await using var equipment=new Watched(Lab.Setup(Lab.Pair,"wait","hsms",port));
            await using var host=new Watched(Lab.Setup(Lab.Pair,"dial","hsms",port));
            await equipment.Until(ConnectionState.Connected,20);
            await host.Until(ConnectionState.Connected,20);
            Guid firstOperation=Guid.NewGuid(),secondOperation=Guid.NewGuid();
            Task first=host.SendAsync(new HsmsMessage(new SecsMessage(2,41,true,Item.A("DEMO1"))){OperationId=firstOperation});
            Task second=host.SendAsync(new HsmsMessage(new SecsMessage(2,41,true,Item.A("DEMO2"))){OperationId=secondOperation});
            await Lab.UntilAsync(()=>equipment.Received.Count==2,"two primary requests");
            var requests = equipment.Received.OfType<HsmsMessage>().Select(m=>m.Message).ToDictionary(m=>m.Root!.GetString());
            Assert.False(first.IsCompleted); Assert.False(second.IsCompleted); // TestBench did not auto-apply native reply policy.
            await equipment.SendAsync(new HsmsMessage(ReplyFinder.Find(file,requests["DEMO2"],EquipmentRole.Equipment)!));
            await second; Assert.False(first.IsCompleted);
            await equipment.SendAsync(new HsmsMessage(ReplyFinder.Find(file,requests["DEMO1"],EquipmentRole.Equipment)!));
            await first;
            await Lab.UntilAsync(()=>host.Received.Count==2,"two correlated replies");
            Assert.Equal(new[]{requests["DEMO2"].SystemBytes,requests["DEMO1"].SystemBytes},host.Received.OfType<HsmsMessage>().Select(m=>m.Message.SystemBytes));
            Assert.All(host.Received.OfType<HsmsMessage>(),m=>Assert.Equal(Item.L(Item.B(0),Item.L()),m.Message.Root));
            Assert.Equal(new Guid?[]{secondOperation,firstOperation},host.Received.OfType<HsmsMessage>().Select(m=>m.OperationId));
            Assert.NotNull(Assert.Single(host.Received.OfType<HsmsMessage>().Select(m=>m.SessionEpoch).Distinct()));
        }

        [Fact]
        public async Task Native_old_session_secondary_is_rejected_before_send_after_reconnect()
        {
            int port=Lab.FreePort();
            await using var equipment=new Watched(Lab.Setup(Lab.Pair,"wait","hsms",port));
            var firstHost=new Watched(Lab.Setup(Lab.Pair,"dial","hsms",port));
            HsmsMessage old;
            Task pending;
            try
            {
                await equipment.Until(ConnectionState.Connected,20);
                await firstHost.Until(ConnectionState.Connected,20);
                pending=firstHost.SendAsync(new HsmsMessage(new SecsMessage(6,11,true,Item.A("OLD"))){OperationId=Guid.NewGuid()});
                await Lab.UntilAsync(()=>equipment.Received.OfType<HsmsMessage>().Any(m=>m.Message.Function==11),"old request");
                old=equipment.Received.OfType<HsmsMessage>().Single(m=>m.Message.Function==11);
                Assert.NotNull(old.SessionEpoch);
            }
            finally{await firstHost.DisposeAsync();}
            Assert.Same(pending,await Task.WhenAny(pending,Task.Delay(5000)));
            await Assert.ThrowsAnyAsync<Exception>(()=>pending);
            await equipment.Until(ConnectionState.Waiting,20);
            await using var secondHost=new Watched(Lab.Setup(Lab.Pair,"dial","hsms",port));
            await secondHost.Until(ConnectionState.Connected,20);
            await equipment.Until(ConnectionState.Connected,20);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>equipment.SendAsync(new HsmsMessage(old.Message.CreateReply(Item.B(0))){SessionEpoch=old.SessionEpoch}));
            Guid currentOperation=Guid.NewGuid();
            Task current=secondHost.SendAsync(new HsmsMessage(new SecsMessage(6,11,true,Item.A("NEW"))){OperationId=currentOperation});
            await Lab.UntilAsync(()=>equipment.Received.OfType<HsmsMessage>().Count(m=>m.Message.Function==11)==2,"new request");
            var newQuestion=equipment.Received.OfType<HsmsMessage>().Last(m=>m.Message.Function==11);
            Assert.NotEqual(old.SessionEpoch,newQuestion.SessionEpoch);
            await equipment.SendAsync(new HsmsMessage(newQuestion.Message.CreateReply(Item.B(0))){SessionEpoch=newQuestion.SessionEpoch});
            await current;
            var reply=Assert.Single(secondHost.Received.OfType<HsmsMessage>(),m=>m.Message.Function==12);
            Assert.Equal(currentOperation,reply.OperationId);
            Assert.Equal(newQuestion.Message.SystemBytes,reply.Message.SystemBytes);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Native_simulator_crossed_tcp_and_gem_roles_exchange_correct_identity(bool nativeEquipment)
        {
            int port=Lab.FreePort();
            var role=nativeEquipment?EquipmentRole.Equipment:EquipmentRole.Host;
            await using var native=new SecsSession(new SecsSessionSettings{Role=role,Mode=nativeEquipment?ConnectionMode.Active:ConnectionMode.Passive,
                Address="127.0.0.1",Port=port,DeviceId=7,T3=5,T5=1,LinkTest=0,SendS1F13=true})
            {ReplyPicker=request=>Task.FromResult(ReplyFinder.DefaultReply(request,role))};
            var draft=ProfileDraft.Read(Lab.Pair.Written)!;
            var link=draft.Root["links"]!.AsArray().Single(n=>(string?)n!["id"]=="hsms")!;
            link["options"]!.AsArray().Add(new System.Text.Json.Nodes.JsonArray(LinkOptionNames.SecsRole,nativeEquipment?"host":"equipment"));
            var profile=ProfileFile.Read(draft.Written).Profile!;
            Assert.NotNull(profile);
            native.Start();
            await using var tb=new Watched(Lab.Setup(profile,nativeEquipment?"wait":"dial","hsms",port));
            await tb.Until(ConnectionState.Connected,20);
            await Lab.UntilAsync(()=>native.IsConnected,"native selected",20);
            var answer=await native.SendAsync(1,13,true,ReplyFinder.Identity(role));
            Assert.NotNull(answer);Assert.Equal((byte)14,answer!.Function);
            Assert.Equal(0,answer.Root!.Items[0].RawData.Span[0]);
            Assert.Equal(nativeEquipment?0:2,answer.Root.Items[1].Count);
        }

        private static Type NativeType(string name)
        {
            Type? type=Type.GetType($"NexaSimulator.Secs.{name}, {NativeAssembly}",throwOnError:false);
            Assert.NotNull(type);
            return type;
        }

        private static SecsShape Shape(string literal)
        {
            using var parsed=JsonDocument.Parse(literal);
            return (SecsShape)typeof(SecsShape).GetMethod("Read",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,new object?[] { parsed.RootElement })!;
        }
    }
}
