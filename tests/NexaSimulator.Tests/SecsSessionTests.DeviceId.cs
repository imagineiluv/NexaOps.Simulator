using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaGEM.Abstractions.Exceptions;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>상대의 Device ID가 다를 때 알리는지. 상대는 NexaGEM을 쓰지 않고 바이트로 흉내 낸다.</summary>
    public partial class SecsSessionTests
    {
        private static SecsSession ActiveTo(int port) => new SecsSession(new SecsSessionSettings
        {
            Role = EquipmentRole.Host, Mode = ConnectionMode.Active, Port = port, DeviceId = 3, T3 = 1, T5 = 1, T6 = 1, LinkTest = 0,
        });

        private static (TcpListener Listener, int Port) Listen()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return (listener, ((IPEndPoint)listener.LocalEndpoint).Port);
        }

        /// <summary>기다리는 쪽에 붙어 Select까지 마친 상대. 제어 메시지는 표준대로 0xFFFF로 보낸다.</summary>
        internal static async Task<TcpClient> SelectFromRawPeerAsync(int port)
        {
            var peer = await DialAsync(port);
            await WriteRawFrameAsync(peer.GetStream(), 0xFFFF, 0, 0, 1, 900, Array.Empty<byte>());
            Assert.Equal(2, (await ReadRawFrameAsync(peer.GetStream()))[5]);
            return peer;
        }

        private static ConcurrentQueue<DeviceIdDoubt> DoubtsOf(SecsSession session)
        {
            var doubts = new ConcurrentQueue<DeviceIdDoubt>();
            session.DeviceIdDoubted += doubts.Enqueue;
            return doubts;
        }

        [Fact]
        public async Task A_reply_with_another_device_id_is_discarded_with_the_reason_and_told_once()
        {
            var (listener, port) = Listen();
            var host = ActiveTo(port);
            var doubts = DoubtsOf(host);
            var received = new ConcurrentQueue<LogEntry>();
            host.Message += e =>
            {
                if (e.Direction == LogDirection.Received) received.Enqueue(e);
            };
            try
            {
                var up = Connected(host);
                host.Start();
                using var peer = await Within(listener.AcceptTcpClientAsync());
                using var wire = peer.GetStream();
                await SelectRawPeerAsync(wire);
                await Within(up);
                for (var i = 0; i < 2; i++)
                {
                    var pending = host.SendAsync(1, 1, true, null);
                    var request = await Within(ReadRawFrameAsync(wire));
                    await WriteRawFrameAsync(wire, 7, 1, 2, 0, RawSystemBytes(request), new byte[] { 1, 0 });
                    await Assert.ThrowsAsync<SecsTimeoutException>(() => Within(pending));
                }

                Assert.Equal(2, received.Count);
                Assert.All(received, e =>
                {
                    Assert.True(e.IsDiscarded);
                    Assert.Equal("Device ID가 달라 응답으로 쓰지 않음: 상대 7, 이쪽 설정 3", e.Problem);
                });
                // 기록 파일에 남겼다 읽어도 까닭이 남는다.
                var saved = Assert.Single(SecsLog.Read(received.First().ToText(), LogFormat.Auto));
                Assert.True(saved.IsDiscarded);
                Assert.Equal((ushort)7, saved.SessionId);

                var doubt = Assert.Single(doubts);
                Assert.Equal((ushort)7, doubt.Peer);
                Assert.True(doubt.CanMatch);
                Assert.Equal("Device ID 다름: 상대 7, 이쪽 설정 3", doubt.Title);
            }
            finally
            {
                await Within(host.DisposeAsync().AsTask());
                listener.Stop();
            }
        }

        [Fact]
        public async Task A_request_with_another_device_id_is_answered_but_told()
        {
            var port = FreePort();
            var equipment = Equipment(port, SmdFile.Create(), new ConcurrentQueue<LogEntry>());
            var doubts = DoubtsOf(equipment);
            try
            {
                using var peer = await Within(SelectFromRawPeerAsync(port));
                using var wire = peer.GetStream();

                // 같은 Device ID로 오면 알리지 않는다.
                await WriteRawFrameAsync(wire, 3, 0x81, 1, 0, 901, Array.Empty<byte>());
                Assert.Equal(new byte[] { 0, 3, 1, 2 }, (await Within(ReadRawFrameAsync(wire))).Take(4).ToArray());
                Assert.Empty(doubts);

                await WriteRawFrameAsync(wire, 7, 0x81, 1, 0, 902, Array.Empty<byte>());
                Assert.Equal(new byte[] { 0, 7, 1, 2 }, (await Within(ReadRawFrameAsync(wire))).Take(4).ToArray());
                Assert.Equal((ushort)7, Assert.Single(doubts).Peer);
            }
            finally
            {
                await Within(equipment.DisposeAsync().AsTask());
            }
        }

        [Fact]
        public async Task S9F1_from_the_peer_is_told_without_a_value_to_match()
        {
            var (listener, port) = Listen();
            var host = ActiveTo(port);
            var doubts = DoubtsOf(host);
            try
            {
                var up = Connected(host);
                host.Start();
                using var peer = await Within(listener.AcceptTcpClientAsync());
                using var wire = peer.GetStream();
                await SelectRawPeerAsync(wire);
                await Within(up);
                var pending = host.SendAsync(1, 1, true, null);
                var request = await Within(ReadRawFrameAsync(wire));
                await WriteRawFrameAsync(wire, 3, 9, 1, 0, 77, new byte[] { 0x21, 10 }.Concat(request.Take(10)).ToArray());
                await Assert.ThrowsAsync<SecsTimeoutException>(() => Within(pending));

                var doubt = Assert.Single(doubts);
                Assert.Null(doubt.Peer);
                Assert.False(doubt.CanMatch);
                Assert.Contains("S9F1", doubt.Title);
            }
            finally
            {
                await Within(host.DisposeAsync().AsTask());
                listener.Stop();
            }
        }

        [Theory]
        [InlineData("before-select", true)]
        [InlineData("after-select", true)]
        [InlineData("separate", true)]
        [InlineData("after-message", false)]
        public async Task A_link_that_ends_before_any_message_points_to_the_device_id_once(string when, bool expected)
        {
            var (listener, port) = Listen();
            var host = ActiveTo(port);
            var doubts = DoubtsOf(host);
            try
            {
                host.Start();
                for (var i = 0; i < 2; i++)
                {
                    using var peer = await Within(listener.AcceptTcpClientAsync());
                    using var wire = peer.GetStream();
                    if (when == "before-select")
                    {
                        await Within(ReadRawFrameAsync(wire));
                        continue;
                    }

                    await SelectRawPeerAsync(wire);
                    await TestSupport.EventuallyAsync(() => host.IsConnected, "연결되지 않았다");
                    if (when == "separate") await WriteRawFrameAsync(wire, 0xFFFF, 0, 0, 9, 5, Array.Empty<byte>());
                    if (when == "after-message")
                    {
                        var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        host.Message += _ => seen.TrySetResult(true);
                        await WriteRawFrameAsync(wire, 3, 6, 11, 0, 6, Array.Empty<byte>());
                        await Within(seen.Task);
                    }

                    if (when == "separate") await TestSupport.EventuallyAsync(() => !host.IsConnected, "끊기지 않았다");
                }

                // 세 번째 접속이 왔으면 앞의 두 번은 끝난 것이다.
                using (await Within(listener.AcceptTcpClientAsync()))
                {
                    if (!expected)
                    {
                        Assert.Empty(doubts);
                        return;
                    }

                    var doubt = Assert.Single(doubts);
                    Assert.Null(doubt.Peer);
                    Assert.Equal("연결 직후 끊김: Device ID 확인", doubt.Title);
                    Assert.Contains("(3)", doubt.Detail);
                }
            }
            finally
            {
                await Within(host.DisposeAsync().AsTask());
                listener.Stop();
            }
        }

        [Fact]
        public async Task Two_simulators_with_different_device_ids_both_point_to_the_device_id()
        {
            // 거는 쪽은 상대의 Device ID가 적힌 Select 응답을 자기 것으로 보지 않아 T6 뒤에 끊는다.
            var port = FreePort();
            var equipment = Equipment(port, SmdFile.Create(), new ConcurrentQueue<LogEntry>());
            var host = new SecsSession(new SecsSessionSettings { Role = EquipmentRole.Host, Mode = ConnectionMode.Active, Port = port, DeviceId = 5, T5 = 1, T6 = 1 });
            var atEquipment = DoubtsOf(equipment);
            var atHost = DoubtsOf(host);
            try
            {
                host.Start();
                await TestSupport.EventuallyAsync(() => !atHost.IsEmpty && !atEquipment.IsEmpty, "양쪽에 알려야 한다", 15000);
                Assert.Contains("(5)", Assert.Single(atHost).Detail);
                Assert.Contains("(3)", Assert.Single(atEquipment).Detail);
            }
            finally
            {
                await Within(host.DisposeAsync().AsTask());
                await Within(equipment.DisposeAsync().AsTask());
            }
        }

        [Fact]
        public async Task Ending_the_link_here_or_only_touching_the_port_does_not_blame_the_device_id()
        {
            var port = FreePort();
            var equipment = Equipment(port, SmdFile.Create(), new ConcurrentQueue<LogEntry>());
            var doubts = DoubtsOf(equipment);
            var ends = new ConcurrentQueue<string>();
            equipment.StateChanged += (connected, text) =>
            {
                if (!connected && text.EndsWith("다시 기다린다.")) ends.Enqueue(text);
            };
            try
            {
                // 포트가 열렸는지만 보고 끊는 프로그램
                (await Within(DialAsync(port))).Close();
                await TestSupport.EventuallyAsync(() => ends.Count == 1, "첫 접속이 끝나지 않았다");

                using var peer = await Within(SelectFromRawPeerAsync(port));
                using var wire = peer.GetStream();
                await TestSupport.EventuallyAsync(() => equipment.IsConnected, "연결되지 않았다");
                Assert.True(equipment.Drop());
                Assert.Equal(9, (await Within(ReadRawFrameAsync(wire)))[5]); // Separate.req를 받은 상대는 소켓을 닫는다.
                peer.Close();
                await TestSupport.EventuallyAsync(() => ends.Count == 2, "끊기지 않았다");
                Assert.StartsWith("연결을 끊었다.", ends.Last());
                Assert.Empty(doubts);
            }
            finally
            {
                await Within(equipment.DisposeAsync().AsTask());
            }
        }
    }
}
