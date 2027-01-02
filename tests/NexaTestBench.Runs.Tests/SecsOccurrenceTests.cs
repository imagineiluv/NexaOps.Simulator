using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;
using ConnectionState = NexaTestBench.Links.ConnectionState;

namespace NexaTestBench.Runs.Tests
{
    /// <summary>Only synthetic raw HSMS peers on literal loopback. The product's real HsmsLink/GEM engine runs unchanged in the test.</summary>
    public sealed class SecsOccurrenceTests
    {
        private static string Fixture(int port, bool outgoing=false, double receiveLimit=1, double replyGap=.6, bool reconnect=false)
        {
            var steps=new JsonArray();
            for(int i=0;i<2;i++)
            {
                double time=i*replyGap;
                if(reconnect&&i==1)
                {
                    steps.Add(new JsonObject{["t"]=time+.05,["at"]="tc",["label"]="Disconnect",["see"]=new JsonObject{["closed"]="tc"},["text"]="Synthetic close",["expect"]="Closed"});
                    time+=.25;
                    steps.Add(new JsonObject{["t"]=time,["from"]="tc",["to"]="client",["both"]=true,["label"]="Reconnect",["see"]=new JsonObject{["open"]="tc"},["text"]="Reopen loopback",["expect"]="Connected",["limit"]="5초"});
                }
                string from=outgoing?"tc":"client",to=outgoing?"client":"tc";
                steps.Add(new JsonObject{["t"]=time,["from"]=from,["to"]=to,["link"]="tc",["msg"]="S6F11",
                    ["items"]=new JsonArray(new JsonArray("LOT_ID","LOT001")),["text"]="Synthetic report",["expect"]="LOT001",["limit"]=receiveLimit.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture)+"초"});
                steps.Add(new JsonObject{["t"]=time+replyGap,["from"]=to,["to"]=from,["link"]="tc",["msg"]="S6F12",["reply"]=true,
                    ["items"]=new JsonArray(new JsonArray("ACKC6","0")),["text"]="Synthetic acknowledgement",["expect"]="ACK 0",["limit"]=receiveLimit.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture)+"초"});
            }
            var profile=new JsonObject
            {
                ["schema"]=ProfileFile.Schema,["id"]="secs-occurrence",["name"]="Synthetic occurrence",
                ["participants"]=new JsonArray(new JsonObject{["id"]="client",["name"]="Synthetic equipment"},new JsonObject{["id"]="tc",["name"]="TestBench"}),
                ["modes"]=new JsonArray(new JsonObject{["id"]="client",["name"]="Synthetic client",["target"]=new JsonArray("client"),["hide"]=new JsonArray(),["caution"]=false}),
                ["links"]=new JsonArray(new JsonObject{["id"]="tc",["name"]="TC",["kind"]="hsms",["client"]="client",["server"]="tc",["address"]=$"127.0.0.1:{port}",["options"]=new JsonArray(new JsonArray("T3","3","초"),new JsonArray(LinkOptionNames.SecsRole,"host"))}),
                ["signals"]=new JsonObject(),
                ["messages"]=new JsonObject{["S6F11"]=new JsonObject{["kind"]="secs",["title"]="Report",["body"]="LOT_ID:A"},["S6F12"]=new JsonObject{["kind"]="secs",["title"]="Ack",["body"]="ACKC6:B"}},
                ["scenarios"]=new JsonArray(new JsonObject{["id"]="REPEAT",["name"]="Two distinct occurrences",["goal"]="Exact SystemBytes",["steps"]=steps})
            };
            return profile.ToJsonString();
        }

        [Fact]
        public void Accepted_primary_not_later_same_code_is_the_only_reply_target()
        {
            var before=System.Threading.SynchronizationContext.Current;
            var stage=new Stage("indexer.json","client","REPEAT",_=>Fixture(1)).Connected().Start();
            try
            {
                stage.Tc.Secs(new SecsMessage(6,11,true,41u,Item.A("LOT001")));
                stage.Drain();
                stage.Pass(.1);
                stage.Tc.Secs(new SecsMessage(6,11,true,42u,Item.A("LOT001")));
                stage.Drain();
                stage.Pass(.6);
                // The second primary arrived too early and must not steal the first response.
                Assert.Equal(41u,Assert.IsType<HsmsMessage>(Assert.Single(stage.Tc.Sent)).Message.SystemBytes);
                Assert.Equal(RunVerdict.Fail,stage.End().Verdict);
            }
            finally{stage.Run.Stop();stage.Drain();System.Threading.SynchronizationContext.SetSynchronizationContext(before);}
        }

        [Fact]
        public void Same_code_secondary_with_old_operation_identity_cannot_pass_second_expected_reply()
        {
            var before=System.Threading.SynchronizationContext.Current;
            var stage=new Stage("indexer.json","client","REPEAT",_=>Fixture(1,outgoing:true,receiveLimit:.5,replyGap:.1)).Connected().Start();
            try
            {
                var first=Assert.IsType<HsmsMessage>(Assert.Single(stage.Tc.Sent));
                Assert.NotNull(first.OperationId);
                stage.Tc.Inject(new HsmsMessage(new SecsMessage(6,12,false,99u,Item.B(0))){SessionEpoch=stage.Tc.TestEpoch,OperationId=Guid.NewGuid()});
                stage.Drain();
                Assert.Null(stage.Run.Record.Of(1)); // A same-code reply tagged to another operation is not accepted.
                stage.Tc.Inject(new HsmsMessage(new SecsMessage(6,12,false,41u,Item.B(0))){SessionEpoch=stage.Tc.TestEpoch,OperationId=first.OperationId});
                stage.Drain();stage.Pass(.2);
                var second=Assert.IsType<HsmsMessage>(stage.Tc.Sent[1]);
                Assert.NotNull(second.OperationId);
                Assert.NotEqual(first.OperationId,second.OperationId);
                stage.Tc.Inject(new HsmsMessage(new SecsMessage(6,12,false,41u,Item.B(0))){SessionEpoch=stage.Tc.TestEpoch,OperationId=first.OperationId});
                stage.Pass(.7);
                Assert.Equal(RunVerdict.Fail,stage.End().Verdict);
                Assert.Equal(2,stage.Tc.Sent.Count);
            }
            finally{stage.Run.Stop();stage.Drain();System.Threading.SynchronizationContext.SetSynchronizationContext(before);}
        }

        [Fact]
        public void Metadata_ring_is_bounded_reports_cursor_gap_and_rejects_cross_run_reads()
        {
            var scope=new SecsObservationScope(Guid.NewGuid(),"synthetic",new string('a',64),"", "client", "REPEAT");
            var journal=new SecsObservationJournal(scope,capacity:3);
            var epoch=Guid.NewGuid();
            SecsObservationSnapshot? frozen=null;
            for(int i=1;i<=6;i++)
            {
                journal.Append(SecsObservationPhase.EligibleReceived,"tc",null,epoch,null,6,11,true,0,(uint)i,new DateTimeOffset(1970,1,1,0,0,0,TimeSpan.Zero),i);
                if(i==2)frozen=journal.Read(scope,0);
            }
            Assert.NotNull(frozen);Assert.Equal(2,frozen!.Events.Count);
            var latest=journal.Read(scope,0);Assert.True(latest.Gap);Assert.Equal(6,latest.Cursor);
            Assert.Equal(new long[]{4,5,6},latest.Events.Select(e=>e.Sequence));
            Assert.False(journal.Read(scope,3).Gap);Assert.Empty(journal.Read(scope,6).Events);
            Assert.Throws<ArgumentException>(()=>journal.Read(scope with{ScenarioId="other"},0));
            Assert.Throws<ArgumentException>(()=>journal.Read(scope,-1));
            journal.Complete();journal.Append(SecsObservationPhase.Duplicate,"tc",null,epoch,null,6,11,true,0,7,new DateTimeOffset(1970,1,1,0,0,0,TimeSpan.Zero),7);
            Assert.True(journal.Read(scope,6).Completed);Assert.Empty(journal.Read(scope,6).Events);
        }

        [Fact]
        public void Native_debug_observation_preserves_read_only_scope_and_exact_occurrences()
        {
            Execute(false, async (wire,scenario,run,received,sent)=>{
                var scope=Assert.IsType<SecsObservationScope>(scenario.SecsObservationScope);
                var initial=scenario.ReadSecsObservation(scope,0);
                Assert.Empty(initial.Events);
                await Report(wire,41);
                Assert.Equal(41u,await ReadAck(wire));
                var frozen=scenario.ReadSecsObservation(scope,0);
                var first=Assert.Single(frozen.Events.Where(e=>e.Phase==SecsObservationPhase.Accepted));
                Assert.Equal(41u,first.SystemBytes); Assert.NotNull(first.SessionEpoch);
                Assert.Equal(0,first.StepIndex); Assert.Equal("tc",first.LinkId);
                await Report(wire,42);
                Assert.Equal(42u,await ReadAck(wire));
                Assert.Equal(RunVerdict.Pass,(await run).Verdict);
                var delta=scenario.ReadSecsObservation(scope,frozen.Cursor);
                var next=Assert.Single(delta.Events.Where(e=>e.Phase==SecsObservationPhase.Accepted));
                Assert.Equal(42u,next.SystemBytes);Assert.Equal(first.SessionEpoch,next.SessionEpoch);Assert.Equal(2,next.StepIndex);
                Assert.Single(frozen.Events.Where(e=>e.Phase==SecsObservationPhase.Accepted));
                Assert.True(delta.Completed);Assert.False(delta.Gap);
                Assert.Throws<ArgumentException>(()=>scenario.ReadSecsObservation(scope with{RunId=Guid.NewGuid()},0));
                Assert.Throws<ArgumentException>(()=>scenario.ReadSecsObservation(scope with{ProfileRevision=new string('a',64)},0));
                Assert.Throws<ArgumentException>(()=>scenario.ReadSecsObservation(scope,delta.Cursor+1));
                var json=System.Text.Json.JsonSerializer.Serialize(scenario.ReadSecsObservation(scope,0));
                Assert.DoesNotContain("LOT001",json);Assert.DoesNotContain("127.0.0.1",json);
                Assert.Equal(2,sent.Count(x=>x.Function==12));
            },observeMetadata:true);
        }

        [Fact]
        public void Native_debug_observation_marks_duplicate_without_reaccepting_or_resending()
        {
            Execute(false, async (wire,scenario,run,received,sent)=>{
                await Report(wire,41); Assert.Equal(41u,await ReadAck(wire));
                await Report(wire,41);
                Assert.Equal(RunVerdict.Fail,(await run).Verdict);
                var scope=scenario.SecsObservationScope!;
                var report=scenario.ReadSecsObservation(scope,0);
                Assert.Single(report.Events.Where(e=>e.Phase==SecsObservationPhase.Accepted));
                Assert.Contains(report.Events,e=>e.Phase==SecsObservationPhase.Duplicate && e.SystemBytes==41);
                Assert.Single(sent.Where(x=>x.Function==12));
            },receiveLimit:.5,replyGap:.15,observeMetadata:true);
        }

        [Fact]
        public void Native_debug_observation_is_disabled_by_default()
        {
            Execute(false, async (wire,scenario,run,received,sent)=>{
                Assert.Null(scenario.SecsObservationScope);
                await Report(wire,41);Assert.Equal(41u,await ReadAck(wire));
                await Report(wire,42);Assert.Equal(42u,await ReadAck(wire));
                Assert.Equal(RunVerdict.Pass,(await run).Verdict);
                Assert.Null(scenario.SecsObservationScope);
            });
        }

        [Fact]
        public void Native_sequential_same_code_remains_two_distinct_acknowledged_occurrences()
        {
            Execute(false, async (wire,scenario,run,received,sent)=>{
                await Report(wire,41);
                Assert.Equal(41u,await ReadAck(wire));
                await Report(wire,42);
                Assert.Equal(42u,await ReadAck(wire));
                var record=await run;
                Assert.Equal(RunVerdict.Pass,record.Verdict);
                Assert.Equal(4,record.Steps.Count());
                Assert.Equal(new uint[]{41,42},sent.Where(x=>x.Function==12).Select(x=>x.SystemBytes));
            });
        }

        [Fact]
        public void Native_early_same_code_does_not_steal_reply_and_cannot_pass_second_occurrence()
        {
            Execute(false, async (wire,scenario,run,received,sent)=>{
                await Report(wire,41);
                await Until(()=>received.Count(x=>x.Function==11)==1);
                await Report(wire,42);
                await Until(()=>received.Count(x=>x.Function==11)==2);
                Assert.Equal(41u,await ReadAck(wire));
                var record=await run;
                Assert.Equal(RunVerdict.Fail,record.Verdict);
                Assert.Equal(41u,Assert.Single(sent.Where(x=>x.Function==12)).SystemBytes);
            }, replyGap:1.0);
        }

        [Fact]
        public void Native_duplicate_primary_after_ack_does_not_satisfy_next_occurrence_or_resend_ack()
        {
            Execute(false, async (wire,scenario,run,received,sent)=>{
                await Report(wire,41);
                Assert.Equal(41u,await ReadAck(wire));
                await Report(wire,41);
                var record=await run;
                Assert.Equal(RunVerdict.Fail,record.Verdict);
                Assert.Single(sent.Where(x=>x.Function==12));
            }, receiveLimit:.5,replyGap:.15);
        }

        [Fact]
        public void Native_old_secondary_does_not_complete_next_outgoing_transaction()
        {
            Execute(true, async (wire,scenario,run,received,sent)=>{
                var first=await ReadFrame(wire);
                Assert.Equal((byte)11,first[3]);
                Assert.True((first[2]&0x80)!=0,"Outgoing primary must request a reply.");
                await Ack(wire,Number(first),Device(first));
                await Until(()=>scenario.Position>=2||run.IsCompleted);
                Assert.False(run.IsCompleted,Explain(scenario));
                var second=await ReadFrame(wire);
                Assert.Equal((byte)11,second[3]);
                Assert.NotEqual(Number(first),Number(second));
                await Ack(wire,Number(first),Device(first)); // Duplicate old acknowledgement, not the transaction now outstanding.
                var record=await run;
                Assert.Equal(RunVerdict.Fail,record.Verdict);
                Assert.Equal(2,sent.Count(x=>x.Function==11));
            },receiveLimit:.5,replyGap:.15);
        }

        [Fact]
        public void Native_late_valid_secondary_does_not_turn_timeout_into_pass_or_retry()
        {
            Execute(true, async (wire,scenario,run,received,sent)=>{
                var first=await ReadFrame(wire);
                Assert.Equal((byte)11,first[3]);
                // Wait until the actual bounded observation fails, not an arbitrary test delay.
                await Until(()=>run.IsCompleted || scenario.IsListeningOn);
                Assert.False(run.IsCompleted,Explain(scenario));
                Assert.True((first[2]&0x80)!=0,"Outgoing primary must request a reply.");
                await Ack(wire,Number(first),Device(first));
                var record=await run;
                Assert.Equal(RunVerdict.Fail,record.Verdict);
                Assert.Single(sent.Where(x=>x.Function==11));
                Assert.True(record.Of(1)!.Late);
            },receiveLimit:.5,replyGap:.1);
        }


        [Fact]
        public void Native_new_session_can_reuse_an_old_systembytes_after_explicit_reconnect()
        {
            int port=MirrorTests.FreePort();
            var read=ProfileFile.Read(Fixture(port,receiveLimit:2,replyGap:.2,reconnect:true));
            Assert.True(read.Profile is not null,string.Join("\n",read.Problems));
            var profile=read.Profile!;
            var directory=TestBcl.TempFolder("secs-epoch-");
            var pump=new Pump();
            try
            {
                pump.Run(async ()=>{
                    await using var desk=new LinkDesk(new LinkChanges(Path.Combine(directory.FullName,"links.json")),callback=>pump.Post(_=>callback(),null));
                    var item=Assert.Single(desk.ItemsOf(profile,profile.Modes[0]));
                    var sent=new List<SecsMessage>();
                    desk.Passed+=traffic=>{if(traffic is MessagePassed {Sent:true,Message:HsmsMessage message})sent.Add(message.Message);};
                    desk.Connect(item);
                    using var first=await Handshake(port,item);
                    var scenario=new ScenarioRun(desk,new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios[0])){IsConfirmed=true};
                    var run=scenario.RunAsync();
                    try
                    {
                        await Until(()=>scenario.Position==0);
                        await Report(first.GetStream(),41);
                        Assert.Equal(41u,await ReadAck(first.GetStream()));
                        await Until(()=>scenario.Position==3||run.IsCompleted);
                        Assert.False(run.IsCompleted);
                        first.Close();
                        using var second=await Handshake(port,item);
                        await Until(()=>scenario.Position==4||run.IsCompleted);
                        Assert.False(run.IsCompleted);
                        await Report(second.GetStream(),41);
                        Assert.Equal(41u,await ReadAck(second.GetStream()));
                        Assert.Equal(RunVerdict.Pass,(await run).Verdict);
                        Assert.Equal(new uint[]{41,41},sent.Where(x=>x.Function==12).Select(x=>x.SystemBytes));
                    }
                    finally{scenario.Stop();await run;}
                    return true;
                });
            }
            finally{directory.Delete(true);}
        }

        private static void Execute(bool outgoing,Func<NetworkStream,ScenarioRun,Task<RunRecord>,List<SecsMessage>,List<SecsMessage>,Task> test,double receiveLimit=1,double replyGap=.6,bool observeMetadata=false)
        {
            int port=MirrorTests.FreePort();
            var parsed=ProfileFile.Read(Fixture(port,outgoing,receiveLimit,replyGap));
            Assert.True(parsed.Profile is not null,string.Join("\n",parsed.Problems));
            var profile=parsed.Profile!;
            var directory=TestBcl.TempFolder("secs-occurrence-");
            var pump=new Pump();
            try
            {
                pump.Run(async ()=>{
                    await using var desk=new LinkDesk(new LinkChanges(Path.Combine(directory.FullName,"links.json")),callback=>pump.Post(_=>callback(),null));
                    var item=Assert.Single(desk.ItemsOf(profile,profile.Modes[0]));
                    var received=new List<SecsMessage>();var sent=new List<SecsMessage>();
                    desk.Passed+=traffic=>{if(traffic is MessagePassed { Message:HsmsMessage message } passed)(passed.Sent?sent:received).Add(message.Message);};
                    desk.Connect(item);
                    using var peer=await Handshake(port,item);
                    using var wire=peer.GetStream();

                    var scenario=new ScenarioRun(desk,new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios[0])){IsConfirmed=true,ObserveSecsMetadata=observeMetadata};
                    var run=scenario.RunAsync();
                    try
                    {
                        // Incoming-first cases must arm the observation. Outgoing-first cases advance immediately; the raw socket itself is the dispatch barrier.
                        if(!outgoing)await Until(()=>scenario.Position==0||run.IsCompleted);
                        await test(wire,scenario,run,received,sent);
                    }
                    finally
                    {
                        scenario.Stop();
                        await run;
                    }
                    return true;
                });
            }
            finally{directory.Delete(true);}
        }

        private static Task Report(NetworkStream wire,uint number)
            =>WriteFrame(wire,0,0x86,11,0,number,new byte[]{0x41,6}.Concat(Encoding.ASCII.GetBytes("LOT001")).ToArray());
        private static Task Ack(NetworkStream wire,uint number,ushort device)
            =>WriteFrame(wire,device,6,12,0,number,new byte[]{0x21,1,0});
        private static ushort Device(byte[] frame)=>(ushort)((frame[0]<<8)|frame[1]);
        private static string Explain(ScenarioRun scenario)=>string.Join("\n",scenario.Record.Steps.Select(s=> $"{s.Index}: {s.Result} {s.Mark} {s.Why}"));
        private static async Task<uint> ReadAck(NetworkStream wire)
        {
            var frame=await ReadFrame(wire);
            Assert.Equal((byte)6,frame[2]);
            Assert.Equal((byte)12,frame[3]);
            Assert.Equal((byte)0,frame[5]);
            Assert.Equal(new byte[]{0x21,1,0},frame.Skip(10).ToArray());
            return Number(frame);
        }
        private static uint Number(byte[] frame)=>((uint)frame[6]<<24)|((uint)frame[7]<<16)|((uint)frame[8]<<8)|frame[9];
        private static async Task<TcpClient> Handshake(int port,LinkItem item)
        {
            var peer=await Dial(port);
            try
            {
                var wire=peer.GetStream();
                await WriteFrame(wire,0xffff,0,0,1,900,Array.Empty<byte>());
                Assert.Equal((byte)2,(await ReadFrame(wire))[5]);
                await WriteFrame(wire,0,0x81,13,0,901,new byte[]{1,0});
                Assert.Equal((byte)14,(await ReadFrame(wire))[3]);
                await Until(()=>item.Status.State==ConnectionState.Connected);
                return peer;
            }
            catch{peer.Dispose();throw;}
        }

        private static async Task<TcpClient> Dial(int port)
        {
            var until=DateTime.UtcNow.AddSeconds(8);
            while(DateTime.UtcNow<until)
            {
                var client=new TcpClient();
                try{await client.ConnectAsync(IPAddress.Loopback,port);return client;}
                catch(SocketException){client.Close();await Task.Delay(20);}
            }
            throw new TimeoutException("Synthetic loopback listener not ready.");
        }
        private static async Task Until(Func<bool> predicate)
        {
            var until=DateTime.UtcNow.AddSeconds(10);
            while(!predicate())
            {
                if(DateTime.UtcNow>=until)throw new TimeoutException("Expected synthetic HSMS event not observed.");
                await Task.Delay(10);
            }
        }
        private static async Task<byte[]> ReadFrame(NetworkStream wire)
        {
            byte[] length=await ReadBytes(wire,4);
            uint size=((uint)length[0]<<24)|((uint)length[1]<<16)|((uint)length[2]<<8)|length[3];
            Assert.InRange(size,10u,4096u);
            return await ReadBytes(wire,(int)size);
        }
        private static async Task<byte[]> ReadBytes(NetworkStream wire,int count)
        {
            byte[] bytes=new byte[count];int offset=0;
            while(offset<count)
            {
                Task<int> read=wire.ReadAsync(bytes,offset,count-offset);
                if(await Task.WhenAny(read,Task.Delay(10000))!=read)throw new TimeoutException("Synthetic raw HSMS receive timeout.");
                int n=await read;if(n==0)throw new EndOfStreamException("Synthetic peer disconnected.");offset+=n;
            }
            return bytes;
        }
        private static Task WriteFrame(NetworkStream wire,ushort device,byte stream,byte function,byte stype,uint number,byte[] body)
        {
            uint size=(uint)(10+body.Length);var frame=new byte[4+size];
            frame[0]=(byte)(size>>24);frame[1]=(byte)(size>>16);frame[2]=(byte)(size>>8);frame[3]=(byte)size;
            frame[4]=(byte)(device>>8);frame[5]=(byte)device;frame[6]=stream;frame[7]=function;frame[9]=stype;
            frame[10]=(byte)(number>>24);frame[11]=(byte)(number>>16);frame[12]=(byte)(number>>8);frame[13]=(byte)number;
            Array.Copy(body,0,frame,14,body.Length);return wire.WriteAsync(frame,0,frame.Length);
        }
    }
}
