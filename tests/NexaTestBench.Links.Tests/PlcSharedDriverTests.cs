using NexaOps.Common.Tcp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NexaLogic.Plc.Simulator;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    public sealed class PlcSharedDriverTests
    {
        [Fact]
        public async Task TestBench_listener_uses_the_actual_Emulator_driver_memory()
        {
            int port=Lab.FreePort();
            await using var observed=new Watched(Lab.Setup(Lab.Pair,"wait","plc",port));
            var server=Assert.IsType<PlcServerLink>(observed.Link);
            McStationMemory driver=server.SharedMemory;
            Assert.Equal("0.2.0.0",driver.GetType().Assembly.GetName().Version!.ToString());
            Assert.True(driver.ReadBits(McDevice.M,100,1)[0]);
            var reads=new System.Collections.Concurrent.ConcurrentQueue<McDeviceReadEventArgs>();
            var writes=new System.Collections.Concurrent.ConcurrentQueue<McDeviceWrittenEventArgs>();
            driver.Read += (_,args)=>reads.Enqueue(args);
            driver.Written += (_,args)=>writes.Enqueue(args);
            using TcpClient client=await TcpLinkTests.DialAsync(port);
            // A host-side write into the actual driver is returned on TestBench's wire.
            driver.WriteBits(McDevice.M,101,new[]{true});
            Assert.Equal(new byte[]{0x11},Data(await Ask(client,Request(0x0401,1,0x90,100,2))));
            // A wire write is visible in exactly that same driver, not a shadow dictionary.
            Assert.Equal((ushort)0,Code(await Ask(client,Request(0x1401,0,0xA8,200,2,0xEF,0xBE,0x55,0xAA))));
            Assert.Equal(new ushort[]{0xBEEF,0xAA55},driver.ReadWords(McDevice.D,200,2));
            Assert.Equal((ushort)0,Code(await Ask(client,Request(0x1401,0,0x90,100,1,0x05,0))));
            Assert.Equal(new[]{true,false,true},driver.ReadBits(McDevice.M,100,3));
            Assert.Contains(reads, read=>read.Blocks.Any(b=>b.Device==McDevice.M && b.StartNumber==100 && b.Count==2));
            Assert.Contains(writes, write=>write.Source==McWriteSource.Client && write.Device==McDevice.D && write.StartNumber==200 && write.Count==2);
            // HandleCommand returns an empty payload for both valid and invalid
            // writes. The real client-source event is positive write evidence,
            // including no-op writes that must not change the signal UI twice.
            int oldCount=writes.Count;
            Assert.Equal((ushort)0,Code(await Ask(client,Request(0x1401,0,0xA8,200,2,0xEF,0xBE,0x55,0xAA))));
            Assert.Equal(oldCount+1,writes.Count);
        }

        [Fact]
        public async Task TestBench_client_connects_to_the_exact_native_Emulator_vendor_server()
        {
            await using var native=new MitsubishiMcSimulatorServer(IPAddress.Loopback,0);
            var memory=native.Stations.Single();
            memory.WriteBits(McDevice.M,100,new[]{true,false});
            memory.WriteBits(McDevice.X,0x1F,new[]{true});
            await native.StartAsync();
            await using var client=new Watched(Lab.Setup(Lab.Pair,"dial","plc",native.LocalEndPoint.Port));
            await client.Until(ConnectionState.Connected);
            await Lab.UntilAsync(()=>client.Levels?.GetValueOrDefault("Ready")==true,"vendor signal");
            Assert.True(await client.ReadAsync("Door"));
            await client.SetAsync("Start",true);
            Assert.True(memory.ReadBits(McDevice.M,101,1)[0]);
            memory.WriteBits(McDevice.M,400,new[]{true});
            await Lab.UntilAsync(()=>client.Levels?.GetValueOrDefault("Far")==true,"vendor poll");
        }

        [Fact]
        public async Task Explicit_SM_and_unknown_word_banks_do_not_alias_native_devices()
        {
            int port=Lab.FreePort();
            await using var plc=new Watched(Lab.Setup(Lab.Pair,"wait","plc",port));
            using TcpClient client=await TcpLinkTests.DialAsync(port);
            Assert.Equal((ushort)0,Code(await Ask(client,Request(0x1401,1,0x91,100,2,0x10))));
            Assert.Equal(new byte[]{0x10},Data(await Ask(client,Request(0x0401,1,0x91,100,2))));
            Assert.Equal(new byte[]{1,0},Data(await Ask(client,Request(0x0401,0,0x91,100,1))));
            Assert.Equal((ushort)0,Code(await Ask(client,Request(0x1401,0,0x95,100,1,0x34,0x12))));
            Assert.Equal(new byte[]{0x34,0x12},Data(await Ask(client,Request(0x0401,0,0x95,100,1))));
            Assert.Equal(new byte[]{0,0},Data(await Ask(client,Request(0x0401,0,0xA8,100,1))));
            Assert.Equal((ushort)0xC051,Code(await Ask(client,Request(0x0401,1,0x95,100,1))));
            // F/SB were TestBench word-only codes even though the native driver treats them as bits.
            Assert.Equal((ushort)0,Code(await Ask(client,Request(0x1401,0,0x93,100,1,0x78,0x56))));
            Assert.Equal(new byte[]{0x78,0x56},Data(await Ask(client,Request(0x0401,0,0x93,100,1))));
            Assert.Equal((ushort)0xC051,Code(await Ask(client,Request(0x0401,1,0x93,100,1))));
        }

        [Fact]
        public async Task Malformed_requests_keep_original_codes_and_do_not_mutate_driver_state()
        {
            int port=Lab.FreePort();
            await using var plc=new Watched(Lab.Setup(Lab.Pair,"wait","plc",port));
            using TcpClient client=await TcpLinkTests.DialAsync(port);
            var driver=Assert.IsType<PlcServerLink>(plc.Link).SharedMemory;
            var writes=new System.Collections.Concurrent.ConcurrentQueue<McDeviceWrittenEventArgs>();
            driver.Written+=(_,write)=>writes.Enqueue(write);
            Assert.Equal((ushort)0xC061,Code(await Ask(client,Request(0x1401,1,0x90,100,3,0x00))));
            Assert.Equal((ushort)0xC051,Code(await Ask(client,Request(0x1401,1,0x90,100,0))));
            Assert.Empty(writes);
            Assert.Equal((ushort)0xC051,Code(await Ask(client,Request(0x0401,1,0x90,100,0))));
            Assert.Equal((ushort)0xC059,Code(await Ask(client,Request(0x0406,0,0xA8,100,1))));
            Assert.Equal(new byte[]{0x10},Data(await Ask(client,Request(0x0401,1,0x90,100,2))));
            // Old reads ignored surplus body bytes.
            Assert.Equal(new byte[]{0x10},Data(await Ask(client,Request(0x0401,1,0x90,100,2,0xFF))));
        }

        [Fact]
        public async Task SM_profile_signal_remains_observable_through_host_write_poll_and_word_view()
        {
            // Reuse the synthetic fixture, only replace one declared signal address.
            string fixture=File.ReadAllText("pair.json").Replace("\"X1F\"","\"SM20\"");
            Profile profile=Assert.IsType<Profile>(ProfileFile.Read(fixture).Profile);
            int port=Lab.FreePort();
            await using var server=new Watched(Lab.Setup(profile,"wait","plc",port));
            using TcpClient raw=await TcpLinkTests.DialAsync(port);
            await server.Until(ConnectionState.Connected);
            await using var client=new Watched(Lab.Setup(profile,"dial","plc",port));
            await client.Until(ConnectionState.Connected);
            Assert.True(await client.ReadAsync("Door"));
            await client.SetAsync("Door",false);
            await Lab.UntilAsync(()=>server.Levels?.GetValueOrDefault("Door")==false,"SM changed");
            await server.SetAsync("Door",true);
            await Lab.UntilAsync(()=>client.Levels?.GetValueOrDefault("Door")==true,"SM poll");
            Assert.Equal(new byte[]{1,0},Data(await Ask(raw,Request(0x0401,0,0x91,20,1))));
            Assert.Contains(server.Reads, list=>list.Contains("Door"));
        }

        [Fact]
        public async Task Point_limits_and_legacy_noncanonical_nibble_mask_are_unchanged()
        {
            int port=Lab.FreePort();
            await using var server=new Watched(Lab.Setup(Lab.Pair,"wait","plc",port));
            using TcpClient raw=await TcpLinkTests.DialAsync(port);
            byte[] bits=new byte[(PlcFrame.MaximumBits+1)/2];bits[0]=0x22;bits[^1]=0xFF;
            Assert.Equal((ushort)0,Code(await Ask(raw,Request(0x1401,1,0x91,200,PlcFrame.MaximumBits,bits))));
            byte[] result=Data(await Ask(raw,Request(0x0401,1,0x91,200,PlcFrame.MaximumBits)));
            Assert.Equal(bits.Length,result.Length);
            Assert.Equal(0,result[0]);Assert.Equal(0x11,result[^1]);
            Assert.Equal((ushort)0xC051,Code(await Ask(raw,Request(0x0401,1,0x91,200,PlcFrame.MaximumBits+1))));
            var words=new byte[PlcFrame.MaximumWords*2];words[^2]=0xEF;words[^1]=0xBE;
            Assert.Equal((ushort)0,Code(await Ask(raw,Request(0x1401,0,0x95,200,PlcFrame.MaximumWords,words))));
            Assert.Equal(words,Data(await Ask(raw,Request(0x0401,0,0x95,200,PlcFrame.MaximumWords))));
            Assert.Equal((ushort)0xC051,Code(await Ask(raw,Request(0x0401,0,0x95,200,PlcFrame.MaximumWords+1))));
        }

        [Fact]
        public void Shared_codec_preserves_fragmented_and_invalid_framing()
        {
            var request=new PlcFrame.Framing(false);
            byte[] bytes=Request(0x0401,1,0x90,100,1);
            for(int n=0;n<bytes.Length;n++)
                Assert.Equal(FrameState.More,request.Find(bytes.AsSpan(0,n),out _,out _));
            byte[] two=bytes.Concat(bytes).ToArray();
            Assert.Equal(FrameState.Done,request.Find(two,out int length,out int used));
            Assert.Equal(bytes.Length,used);Assert.Equal(bytes.Length,length);
            bytes[0]=0x51;
            Assert.Equal(FrameState.Bad,request.Find(bytes,out _,out _));
            bytes[0]=0x50;bytes[7]=5;
            Assert.Equal(FrameState.Bad,request.Find(bytes,out _,out _));
        }
        [Fact]
        public async Task Two_peers_cannot_share_a_write_confirmation()
        {
            int port=Lab.FreePort();
            await using var plc=new Watched(Lab.Setup(Lab.Pair,"wait","plc",port));
            var memory=Assert.IsType<PlcServerLink>(plc.Link).SharedMemory;
            var writes=new System.Collections.Concurrent.ConcurrentQueue<McDeviceWrittenEventArgs>();
            memory.Written+=(_,write)=>writes.Enqueue(write);
            using TcpClient a=await TcpLinkTests.DialAsync(port);
            using TcpClient b=await TcpLinkTests.DialAsync(port);
            var responses=await Task.WhenAll(
                Ask(a,Request(0x1401,0,0xA8,400,1,0x12,0x34)),
                Ask(b,Request(0x1401,0,0xA8,401,1,0x56,0x78)));
            Assert.All(responses,r=>Assert.Equal((ushort)0,Code(r)));
            Assert.Equal(new ushort[]{0x3412,0x7856},memory.ReadWords(McDevice.D,400,2));
            Assert.Equal(new[]{400,401},writes.Select(w=>w.StartNumber).Order().ToArray());
        }
        [Fact]
        public async Task Typed_word_operations_use_native_server_and_preserve_masked_bits()
        {
            int port=Lab.FreePort();
            await using var observed=new Watched(Lab.Setup(Lab.Pair,"wait","plc",port));
            var server=Assert.IsType<PlcServerLink>(observed.Link);
            await using var dial=new Watched(Lab.Setup(Lab.Pair,"dial","plc",port));
            await dial.Until(ConnectionState.Connected);
            var client=Assert.IsType<PlcClientLink>(dial.Link);
            var lot=new PlcAddress((byte)McDevice.D,2001);
            var status=new PlcAddress((byte)McDevice.W,0x1000);
            var values=new ushort[]{0x4f4c,0x2d54,0x3030,0x0031,0,0,0,0,0,0};
            await client.WriteWordsAsync(lot,values,CancellationToken.None);
            Assert.Equal(values,await server.ReadWordsAsync(lot,10,CancellationToken.None));
            Assert.Equal(values,server.SharedMemory.ReadWords(McDevice.D,2001,10));
            await server.WriteWordsAsync(status,new ushort[]{0xaaa0},CancellationToken.None);
            await server.WriteMaskedWordsAsync(status,new ushort[]{1},new ushort[]{1},CancellationToken.None);
            Assert.Equal(new ushort[]{0xaaa1},await client.ReadWordsAsync(status,1,CancellationToken.None));
            await server.WriteMaskedWordsAsync(status,new ushort[]{0},new ushort[]{1},CancellationToken.None);
            Assert.Equal(new ushort[]{0xaaa0},await client.ReadWordsAsync(status,1,CancellationToken.None));
            await Assert.ThrowsAnyAsync<Exception>(()=>client.ReadWordsAsync(new PlcAddress((byte)McDevice.D,0xffffff),2,CancellationToken.None));
            await Assert.ThrowsAnyAsync<Exception>(()=>server.WriteWordsAsync(lot,Array.Empty<ushort>(),CancellationToken.None));
            Assert.True(await dial.ReadAsync("Ready"));
        }

        [Fact]
        public async Task Typed_word_client_operates_against_native_emulator_vendor_server()
        {
            await using var native=new MitsubishiMcSimulatorServer(IPAddress.Loopback,0);
            var memory=native.Stations.Single();
            await native.StartAsync();
            await using var dial=new Watched(Lab.Setup(Lab.Pair,"dial","plc",native.LocalEndPoint.Port));
            await dial.Until(ConnectionState.Connected);
            var client=Assert.IsType<PlcClientLink>(dial.Link);
            var lot=new PlcAddress((byte)McDevice.D,1023);
            var values=new ushort[]{0x4f4c,0x2d54,0x3030,0x0032,0,0,0,0,0,0};
            await client.WriteWordsAsync(lot,values,CancellationToken.None);
            Assert.Equal(values,memory.ReadWords(McDevice.D,1023,10));
            memory.WriteWords(McDevice.D,1023,new ushort[]{0x4552,0x4441,0,0,0,0,0,0,0,0});
            Assert.Equal(new ushort[]{0x4552,0x4441,0,0,0,0,0,0,0,0},
                await client.ReadWordsAsync(lot,10,CancellationToken.None));
        }
        [Fact]
        public async Task Typed_server_only_emits_acknowledged_native_writes_and_not_its_own_writes()
        {
            // The fixture uses the same raw property for links; construct the top-level catalog explicitly.
            var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText("pair.json"))!.AsObject();
            json["plcItems"]=System.Text.Json.Nodes.JsonNode.Parse(@"{""Lot"":{""address"":""D2001"",""representation"":""A"",""points"":10}}");
            Profile profile=Assert.IsType<Profile>(ProfileFile.Read(json.ToJsonString()).Profile);
            int port=Lab.FreePort();
            await using var server=new Watched(Lab.Setup(profile,"wait","plc",port));
            var typed=Assert.IsAssignableFrom<ITypedPlcLink>(server.Link);
            var observations=new System.Collections.Concurrent.ConcurrentQueue<(string Name,string Value)>();
            typed.FieldObserved+=(name,value)=>observations.Enqueue((name,value));
            using TcpClient raw=await TcpLinkTests.DialAsync(port);
            await typed.WriteFieldAsync("Lot","LOCAL",CancellationToken.None);
            Assert.Empty(observations);
            Assert.Equal((ushort)0xC061,Code(await Ask(raw,Request(0x1401,0,0xA8,2001,10,0x41,0x42))));
            Assert.Empty(observations);
            var payload=new byte[20];System.Text.Encoding.ASCII.GetBytes("LOT-001").CopyTo(payload,0);
            Assert.Equal((ushort)0,Code(await Ask(raw,Request(0x1401,0,0xA8,2001,10,payload))));
            await Lab.UntilAsync(()=>observations.Count==1,"typed positive observation");
            Assert.Equal(("Lot","LOT-001"),Assert.Single(observations));
            Assert.Equal("LOT-001",await typed.ReadFieldAsync("Lot",CancellationToken.None));
        }

        [Fact]
        public async Task Client_never_attempts_unsafe_remote_word_bit_write()
        {
            var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText("pair.json"))!.AsObject();
            json["plcItems"]=System.Text.Json.Nodes.JsonNode.Parse(@"{""Run"":{""address"":""W1000.1"",""representation"":""BIT"",""points"":1}}");
            Profile profile=Assert.IsType<Profile>(ProfileFile.Read(json.ToJsonString()).Profile);
            await using var native=new MitsubishiMcSimulatorServer(IPAddress.Loopback,0);
            var memory=native.Stations.Single();
            memory.WriteWords(McDevice.W,0x1000,new ushort[]{0xa5a5});
            int writes=0;
            memory.Written+=(_,args)=>{if(args.Source==McWriteSource.Client)Interlocked.Increment(ref writes);};
            await native.StartAsync();
            await using var peer=new Watched(Lab.Setup(profile,"dial","plc",native.LocalEndPoint.Port));
            await peer.Until(ConnectionState.Connected);
            var typed=Assert.IsAssignableFrom<ITypedPlcLink>(peer.Link);
            Assert.Equal("0",await typed.ReadFieldAsync("Run",CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>typed.WriteFieldAsync("Run","1",CancellationToken.None));
            Assert.Equal(0,writes);Assert.Equal(new ushort[]{0xa5a5},memory.ReadWords(McDevice.W,0x1000,1));
        }

        [Fact]
        public async Task Typed_client_does_not_report_initial_or_own_write_as_peer_evidence()
        {
            var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText("pair.json"))!.AsObject();
            json["plcItems"]=System.Text.Json.Nodes.JsonNode.Parse(@"{""Lot"":{""address"":""D2001"",""representation"":""A"",""points"":10}}");
            Profile profile=Assert.IsType<Profile>(ProfileFile.Read(json.ToJsonString()).Profile);
            await using var native=new MitsubishiMcSimulatorServer(IPAddress.Loopback,0);
            var memory=native.Stations.Single();
            memory.WriteWords(McDevice.D,2001,new ushort[]{0x4e49,0x5449,0,0,0,0,0,0,0,0}); // INIT
            await native.StartAsync();
            await using var peer=new Watched(Lab.Setup(profile,"dial","plc",native.LocalEndPoint.Port));
            var typed=Assert.IsAssignableFrom<ITypedPlcLink>(peer.Link);
            var observations=new System.Collections.Concurrent.ConcurrentQueue<(string Name,string Value)>();
            typed.FieldObserved+=(name,value)=>observations.Enqueue((name,value));
            await peer.Until(ConnectionState.Connected);
            Assert.Empty(observations);
            await typed.WriteFieldAsync("Lot","LOCAL",CancellationToken.None);
            Assert.Equal("LOCAL",await typed.ReadFieldAsync("Lot",CancellationToken.None));
            await Task.Delay(300);
            Assert.Empty(observations);
            memory.WriteWords(McDevice.D,2001,new ushort[]{0x4550,0x5245,0,0,0,0,0,0,0,0}); // PEER
            await Lab.UntilAsync(()=>observations.Count==1,"typed peer transition");
            Assert.Equal(("Lot","PEER"),Assert.Single(observations));
        }
        [Fact]
        public async Task Typed_client_missing_write_ack_has_unknown_outcome_and_no_resend()
        {
            var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText("pair.json"))!.AsObject();
            json["plcItems"]=System.Text.Json.Nodes.JsonNode.Parse(@"{""Lot"":{""address"":""D2001"",""representation"":""A"",""points"":10}}");
            Profile profile=Assert.IsType<Profile>(ProfileFile.Read(json.ToJsonString()).Profile);
            using var listener=new TestListener(IPAddress.Loopback,0);
            listener.Start(); int port=((IPEndPoint)listener.LocalEndpoint).Port;
            await using var observed=new Watched(Lab.Setup(profile,"dial","plc",port));
            using TcpClient raw=await listener.AcceptTcpClientAsync();
            int writes=0;
            Task serve=Task.Run(async () =>
            {
                var stream=raw.GetStream();
                while(true)
                {
                    var head=new byte[9];await stream.ReadExactlyAsync(head);
                    var body=new byte[head[7]|(head[8]<<8)];await stream.ReadExactlyAsync(body);
                    byte[] request=head.Concat(body).ToArray();
                    if((request[11]|(request[12]<<8))==PlcFrame.Write)
                    {
                        Interlocked.Increment(ref writes);raw.Close();return; // outcome deliberately unknown
                    }
                    int count=request[19]|(request[20]<<8);
                    bool bits=(request[13]|(request[14]<<8))==PlcFrame.Bits;
                    await stream.WriteAsync(PlcFrame.Answer(request,0,new byte[bits?(count+1)/2:count*2]));
                }
            });
            await observed.Until(ConnectionState.Connected);
            var typed=Assert.IsAssignableFrom<ITypedPlcLink>(observed.Link);
            await Assert.ThrowsAnyAsync<Exception>(()=>typed.WriteFieldAsync("Lot","LOT-001",CancellationToken.None));
            Assert.Same(serve,await Task.WhenAny(serve,Task.Delay(3000)));
            await serve; Assert.Equal(1,writes);
        }
        [Fact]
        public async Task Native_bit_arrays_and_masks_read_write_and_alias_evidence_are_exact()
        {
            var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText("pair.json"))!.AsObject();
            json["plcItems"]=System.Text.Json.Nodes.JsonNode.Parse(@"{""Array"":{""address"":""B1A0"",""representation"":""BIT"",""points"":3},""Alias"":{""address"":""B1A1"",""representation"":""BIT"",""points"":2,""readOnly"":true},""Cross"":{""address"":""W1000.F"",""representation"":""BIT"",""points"":3}}");
            var parsed=ProfileFile.Read(json.ToJsonString());
            Assert.True(parsed.Profile is not null,string.Join("\n",parsed.Problems));
            Profile profile=parsed.Profile!;
            int port=Lab.FreePort();
            await using var observed=new Watched(Lab.Setup(profile,"wait","plc",port));
            var server=Assert.IsType<PlcServerLink>(observed.Link);
            var serverEvents=new System.Collections.Concurrent.ConcurrentQueue<(string,string)>();
            server.FieldObserved+=(name,value)=>serverEvents.Enqueue((name,value));
            server.SharedMemory.WriteWords(McDevice.W,0x1000,new ushort[]{0x1234,0x5678});
            await using var dial=new Watched(Lab.Setup(profile,"dial","plc",port));
            var client=Assert.IsType<PlcClientLink>(dial.Link);
            var clientEvents=new System.Collections.Concurrent.ConcurrentQueue<(string,string)>();
            client.FieldObserved+=(name,value)=>clientEvents.Enqueue((name,value));
            await dial.Until(ConnectionState.Connected);
            Assert.Equal("011",await client.WriteFieldAsync("Array","011",CancellationToken.None));
            Assert.Equal("11",await client.ReadFieldAsync("Alias",CancellationToken.None));
            Assert.Equal(new[]{false,true,true},server.SharedMemory.ReadBits(McDevice.B,0x1a0,3));
            await Lab.UntilAsync(()=>serverEvents.Contains(("Array","011")) && serverEvents.Contains(("Alias","11")),"native typed bit observations");
            await Task.Delay(300);
            Assert.Empty(clientEvents);
            Assert.Equal("101",await server.WriteFieldAsync("Cross","101",CancellationToken.None));
            Assert.Equal(new ushort[]{0x9234,0x567a},server.SharedMemory.ReadWords(McDevice.W,0x1000,2));
            Assert.Equal("101",await client.ReadFieldAsync("Cross",CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>client.WriteFieldAsync("Cross","000",CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>client.WriteFieldAsync("Alias","00",CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>server.WriteFieldAsync("Alias","00",CancellationToken.None));
            Assert.Equal("011",await server.ReadFieldAsync("Array",CancellationToken.None));
            Assert.Equal("100",await server.WriteFieldAsync("Array","100",CancellationToken.None));
            await Lab.UntilAsync(()=>clientEvents.Contains(("Array","100")) && clientEvents.Contains(("Alias","00")),"native peer bit transition");
            using TcpClient raw=await TcpLinkTests.DialAsync(port);
            Assert.Equal((ushort)0xC061,Code(await Ask(raw,Request(0x1401,1,(byte)McDevice.B,0x1a0,3,0x21,0x10))));
            Assert.Equal("100",await server.ReadFieldAsync("Array",CancellationToken.None));
        }

        [Fact]
        public async Task Typed_F_and_SB_banks_use_native_bits_without_changing_untyped_compatibility()
        {
            var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText("pair.json"))!.AsObject();
            json["plcItems"]=System.Text.Json.Nodes.JsonNode.Parse(@"{""FArray"":{""address"":""F100"",""representation"":""BIT"",""points"":3},""SBArray"":{""address"":""SB1A0"",""representation"":""BIT"",""points"":3}}");
            var parsed=ProfileFile.Read(json.ToJsonString());
            Assert.True(parsed.Profile is not null,string.Join("\n",parsed.Problems));
            int port=Lab.FreePort();
            await using var observed=new Watched(Lab.Setup(parsed.Profile!,"wait","plc",port));
            var server=Assert.IsType<PlcServerLink>(observed.Link);
            await using var dial=new Watched(Lab.Setup(parsed.Profile!,"dial","plc",port));
            var client=Assert.IsType<PlcClientLink>(dial.Link);
            await dial.Until(ConnectionState.Connected);
            Assert.Equal("101",await client.WriteFieldAsync("FArray","101",CancellationToken.None));
            Assert.Equal("011",await client.WriteFieldAsync("SBArray","011",CancellationToken.None));
            Assert.Equal(new[]{true,false,true},server.SharedMemory.ReadBits(McDevice.F,100,3));
            Assert.Equal(new[]{false,true,true},server.SharedMemory.ReadBits(McDevice.SB,0x1a0,3));
        }

        [Fact]
        public void Polling_overlapping_aliases_never_mix_two_wire_snapshots()
        {
            var primary=new PlcItemDefinition("M100","BIT",PlcFrame.MaximumBits);
            var alias=new PlcItemDefinition("M101","BIT",PlcFrame.MaximumBits,readOnly:true);
            var ranges=PlcClientLink.BitBlocksOf(new[]{primary,alias}).ToArray();
            Assert.Equal(2,ranges.Length);
            Assert.Equal(PlcFrame.MaximumBits,ranges[0].Count);
            Assert.Equal(PlcFrame.MaximumBits,ranges[1].Count);
            bool[] first=Enumerable.Repeat(true,PlcFrame.MaximumBits).ToArray();
            bool[] next=new bool[PlcFrame.MaximumBits];
            var snapshots=new[]{(ranges[0].Start,Values:first),(ranges[1].Start,Values:next)};
            Assert.Equal(first,PlcClientLink.WholeField(snapshots,primary,primary.Points));
            Assert.Equal(next,PlcClientLink.WholeField(snapshots,alias,alias.Points));
        }

        [Fact]
        public async Task Typed_bit_read_rejects_noncanonical_nibbles_without_positive_evidence()
        {
            var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText("pair.json"))!.AsObject();
            json["plcItems"]=System.Text.Json.Nodes.JsonNode.Parse(@"{""Array"":{""address"":""B1A0"",""representation"":""BIT"",""points"":3}}");
            Profile profile=Assert.IsType<Profile>(ProfileFile.Read(json.ToJsonString()).Profile);
            using var listener=new TestListener(IPAddress.Loopback,0);
            listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;
            await using var observed=new Watched(Lab.Setup(profile,"dial","plc",port));
            var client=Assert.IsType<PlcClientLink>(observed.Link);
            var observations=new System.Collections.Concurrent.ConcurrentQueue<string>();
            client.FieldObserved+=(name,value)=>observations.Enqueue(value);
            using TcpClient raw=await listener.AcceptTcpClientAsync();
            int corrupt=0;
            Task serve=Task.Run(async()=>
            {
                var stream=raw.GetStream();
                try
                {
                    while(true)
                    {
                        var head=new byte[9];await stream.ReadExactlyAsync(head);
                        var body=new byte[head[7]|head[8]<<8];await stream.ReadExactlyAsync(body);
                        byte[] request=head.Concat(body).ToArray();
                        int count=request[19]|request[20]<<8;
                        byte[] response=new byte[(count+1)/2];
                        if(request[18]==(byte)McDevice.B && count==3)
                        {
                            response[0]=0x20;
                            Interlocked.Increment(ref corrupt);
                        }
                        await stream.WriteAsync(PlcFrame.Answer(request,0,response));
                    }
                }
                catch (Exception ex) when(ex is IOException || ex is SocketException || ex is ObjectDisposedException) {}
            });
            await Lab.UntilAsync(()=>Volatile.Read(ref corrupt)>0,"malformed typed bit read");
            Assert.Same(serve,await Task.WhenAny(serve,Task.Delay(3000)));
            await serve;
            Assert.Empty(observations);
        }

        private static byte[] Request(ushort cmd,ushort unit,byte device,int start,int count,params byte[] data)
            =>PlcFrame.Request(cmd,unit,new PlcAddress(device,start),count,data,TimeSpan.FromSeconds(4));
        private static ushort Code(byte[] response)=>(ushort)(response[9]|response[10]<<8);
        private static byte[] Data(byte[] response){Assert.Equal((ushort)0,Code(response));return response.Skip(11).ToArray();}
        private static async Task<byte[]> Ask(TcpClient client,byte[] request)
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.GetStream().WriteAsync(request,stop.Token);
            var head=new byte[9];
            await client.GetStream().ReadExactlyAsync(head,stop.Token);
            var rest=new byte[head[7]|head[8]<<8];
            await client.GetStream().ReadExactlyAsync(rest,stop.Token);
            return head.Concat(rest).ToArray();
        }
    }
}
