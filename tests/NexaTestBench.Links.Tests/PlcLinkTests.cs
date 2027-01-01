using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    public sealed class PlcLinkTests
    {
        [Fact]
        public async Task Debug_compare_and_set_is_local_to_the_virtual_plc()
        {
            int port = Lab.FreePort();
            await using var plc = new Watched(Lab.Setup(Lab.Pair,"wait","plc",port));
            await Task.Delay(200);
            await using var cim = new Watched(Lab.Setup(Lab.Pair,"dial","plc",port));
            await cim.Until(ConnectionState.Connected);
            await Lab.UntilAsync(() => cim.Levels != null,"initial");
            var local = Assert.IsType<PlcServerLink>(plc.Link);
            Assert.IsNotType<PlcServerLink>(cim.Link);
            Assert.True(local.TryDebugSet("Start",false,true));
            await Lab.UntilAsync(() => cim.Levels!["Start"],"debug set");
            Assert.False(local.TryDebugSet("Start",false,false));
            Assert.True(await local.ReadAsync("Start",default));
            Assert.True(local.TryDebugSet("Start",true,false));
            await Lab.UntilAsync(() => !cim.Levels!["Start"],"debug clear");
        }

        [Fact]
        public async Task Both_roles_share_signals()
        {
            int port = Lab.FreePort();
            await using var plc = new Watched(Lab.Setup(Lab.Pair, "wait", "plc", port));
            await Task.Delay(200);
            await using var cim = new Watched(Lab.Setup(Lab.Pair, "dial", "plc", port));
            await cim.Until(ConnectionState.Connected);
            await Lab.UntilAsync(() => cim.Levels is not null, "첫 신호");
            Assert.Equal(new Dictionary<string, bool> { ["Ready"] = true, ["Start"] = false, ["Far"] = false, ["Door"] = true }, cim.Levels);

            // 읽기만 하는 동안에는 값이 바뀌었다고 알리지 않는다.
            int told = plc.Signals.Count;
            await Task.Delay(300);
            Assert.Equal(told, plc.Signals.Count);
            Assert.Single(cim.Signals);

            await plc.SetAsync("Start", true);
            await Lab.UntilAsync(() => cim.Levels!["Start"], "PLC가 켠 신호");
            await cim.SetAsync("Far", true);
            await Lab.UntilAsync(() => plc.Levels!["Far"], "CIM이 켠 신호");
            await cim.SetAsync("Door", false);
            await Lab.UntilAsync(() => !plc.Levels!["Door"] && !cim.Levels!["Door"], "CIM이 끈 신호");
            Assert.Equal(new Dictionary<string, bool> { ["Ready"] = true, ["Start"] = true, ["Far"] = true, ["Door"] = false }, plc.Levels);
            Assert.Equal((true, false), (await cim.ReadAsync("Far"), await cim.ReadAsync("Door")));
            Assert.Equal((true, false), (await plc.ReadAsync("Far"), await plc.ReadAsync("Door")));
            // CIM은 가까운 주소를 묶어 읽는다.
            Assert.Contains(plc.Reads, names => names.SequenceEqual(new[] { "Ready", "Start" }));
            Assert.Empty(plc.Notes);
            Assert.Empty(cim.Notes);
        }

        [Fact]
        public async Task The_standard_byte_order_is_answered_as_the_manual_says()
        {
            int port = Lab.FreePort();
            await using var plc = new Watched(Lab.Setup(Lab.Pair, "wait", "plc", port));
            using TcpClient cim = await TcpLinkTests.DialAsync(port);

            // M100부터 비트 3개: ON, OFF, OFF. 앞의 비트가 위쪽 4비트에 온다.
            Assert.Equal(new byte[] { 0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x04, 0x00, 0x00, 0x00, 0x10, 0x00 },
                await AskAsync(cim, new byte[] { 0x50, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x0C, 0x00, 0x10, 0x00, 0x01, 0x04, 0x01, 0x00, 0x64, 0x00, 0x00, 0x90, 0x03, 0x00 }));
            // M100부터 한 워드: M100이 가장 낮은 비트다.
            Assert.Equal(new byte[] { 0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x04, 0x00, 0x00, 0x00, 0x01, 0x00 },
                await AskAsync(cim, new byte[] { 0x50, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x0C, 0x00, 0x10, 0x00, 0x01, 0x04, 0x00, 0x00, 0x64, 0x00, 0x00, 0x90, 0x01, 0x00 }));
            // M101을 켠다.
            Assert.Equal(new byte[] { 0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x02, 0x00, 0x00, 0x00 },
                await AskAsync(cim, new byte[] { 0x50, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x0D, 0x00, 0x10, 0x00, 0x01, 0x14, 0x01, 0x00, 0x65, 0x00, 0x00, 0x90, 0x01, 0x00, 0x10 }));
            // 답을 먼저 보내고 신호가 바뀐 것을 알리므로 기다린다.
            await Lab.UntilAsync(() => plc.Levels!["Start"], "CIM이 켠 신호");
            Assert.Empty(plc.Notes);

            // 모르는 명령(0403 무작위 읽기)에는 오류로 답하고 연결은 그대로 둔다.
            Assert.Equal(new byte[] { 0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x02, 0x00, 0x59, 0xC0 },
                await AskAsync(cim, new byte[] { 0x50, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x08, 0x00, 0x10, 0x00, 0x03, 0x04, 0x00, 0x00, 0x01, 0x00 }));
            Assert.Contains(plc.Notes, note => note.Contains("명령 0403"));
            // 프로필에 없는 주소를 읽으면 알린다. D200부터 두 워드.
            Assert.Equal(new byte[] { 0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x06, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 },
                await AskAsync(cim, new byte[] { 0x50, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x0C, 0x00, 0x10, 0x00, 0x01, 0x04, 0x00, 0x00, 0xC8, 0x00, 0x00, 0xA8, 0x02, 0x00 }));
            Assert.Contains(plc.Notes, note => note.Contains("프로필에 없는 주소 D200을"));
        }

        [Fact]
        public async Task The_swapped_byte_order_of_nexalogic_is_answered_the_same_way_and_reported()
        {
            int port = Lab.FreePort();
            await using var plc = new Watched(Lab.Setup(Lab.Indexer, "all", "plc", port));
            using TcpClient cim = await TcpLinkTests.DialAsync(port);
            byte[] request = new byte[] { 0x00, 0x50, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x0C, 0x00, 0x04, 0x00, 0x01, 0x04, 0x01, 0x00, 0x64, 0x00, 0x00, 0x90, 0x0A, 0x00 };

            // M100~M103은 ON, M104~M109는 OFF다.
            for (int time = 0; time < 2; time++)
                Assert.Equal(new byte[] { 0x00, 0xD0, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x07, 0x00, 0x00, 0x00, 0x11, 0x11, 0x00, 0x00, 0x00 }, await AskAsync(cim, request));
            await plc.SetAsync("SendAble", true);
            Assert.Equal(new byte[] { 0x11, 0x11, 0x01, 0x00, 0x00 }, (await AskAsync(cim, request)).Skip(11).ToArray());
            Assert.Contains("표준은 50 00입니다", Assert.Single(plc.Notes));
        }

        [Fact]
        public async Task A_refusing_plc_and_a_silent_one_are_reported()
        {
            using var listener = new TestListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

            await using (var cim = new Watched(Lab.Setup(Lab.Pair, "dial", "plc", port)))
            {
                using TcpClient plc = await listener.AcceptTcpClientAsync();
                await plc.GetStream().ReadExactlyAsync(new byte[21]);
                await plc.GetStream().WriteAsync(new byte[] { 0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x02, 0x00, 0x56, 0xC0 });
                await cim.Until(ConnectionState.Failed);
                Assert.Contains("M100~M101 읽기를 거절했습니다(오류 C056)", cim.Now!.Reason);
            }

            await using var other = new Watched(Lab.Setup(Lab.Pair, "dial", "plc", port));
            using TcpClient silent = await listener.AcceptTcpClientAsync();
            await other.Until(ConnectionState.Failed);
            Assert.Contains("제한 시간 안에 답하지 않아", other.Now!.Reason);
            Assert.DoesNotContain(other.States, status => status.State == ConnectionState.Connected);
        }

        [Fact]
        public async Task Several_peers_can_read_at_once()
        {
            int port = Lab.FreePort();
            await using var plc = new Watched(Lab.Setup(Lab.Pair, "wait", "plc", port));
            await Task.Delay(200);
            await using (var one = new Watched(Lab.Setup(Lab.Pair, "dial", "plc", port)))
            {
                await using var two = new Watched(Lab.Setup(Lab.Pair, "dial", "plc", port));
                await one.Until(ConnectionState.Connected);
                await two.Until(ConnectionState.Connected);
                await two.DisposeAsync();
                await Lab.UntilAsync(() => plc.Notes.Any(note => note.StartsWith("접속 하나가 끝났습니다.", StringComparison.Ordinal)), "하나가 끝남");
                Assert.Equal(ConnectionState.Connected, plc.Now!.State);
            }

            await plc.Until(ConnectionState.Waiting);
        }

        private static async Task<byte[]> AskAsync(TcpClient client, byte[] request)
        {
            await client.GetStream().WriteAsync(request);
            var head = new byte[9];
            await client.GetStream().ReadExactlyAsync(head);
            var rest = new byte[head[7] | (head[8] << 8)];
            await client.GetStream().ReadExactlyAsync(rest);
            return head.Concat(rest).ToArray();
        }
    }
}
