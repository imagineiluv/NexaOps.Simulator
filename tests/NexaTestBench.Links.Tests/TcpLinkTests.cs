using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    public sealed class TcpLinkTests
    {
        private static readonly FrameMessage Command = new(new Frame("REQ", 0, "CTL", "0000", "RGET", "C-1|P01:01"));

        [Fact]
        public async Task Both_roles_exchange_frames_and_never_send_by_themselves()
        {
            int port = Lab.FreePort();
            await using var equipment = new Watched(Lab.Setup(Lab.Pair, "wait", "frame", port));
            await Task.Delay(200);
            await using var cim = new Watched(Lab.Setup(Lab.Pair, "dial", "frame", port));
            await equipment.Until(ConnectionState.Connected);
            await cim.Until(ConnectionState.Connected);
            await Task.Delay(200);
            Assert.Empty(equipment.Received);
            Assert.Empty(cim.Received);

            await cim.SendAsync(Command);
            await Lab.UntilAsync(() => equipment.Received.Count == 1, "명령");
            Assert.Equal(Command, equipment.Received.Single());
            var answer = new FrameMessage(new Frame("REP", (byte)'0', "CTL", "0000", "RGET", "C-1|ACK 한글"));
            await equipment.SendAsync(answer);
            await Lab.UntilAsync(() => cim.Received.Count == 1, "답");
            Assert.Equal(answer, cim.Received.Single());
        }

        [Fact]
        public async Task Frames_have_the_bytes_the_indexer_uses()
        {
            int port = Lab.FreePort();
            await using var equipment = new Watched(Lab.Setup(Lab.Indexer, "all", "eqp", port));
            using TcpClient cim = await DialAsync(port);
            await equipment.Until(ConnectionState.Connected);

            byte[] sent = new byte[] { 0x3A, 0x00, 0x00, 0x00 }.Concat(Encoding.UTF8.GetBytes("REQ\0CTL\00000RGETCMD-0001|L|P01:01|ARM:L|LOT-A|GLS-0001")).ToArray();
            Assert.Equal(sent.Length, sent[0]);
            // 조금씩 나뉘어 와도 한 건으로 읽어야 한다.
            foreach (byte[] part in sent.Chunk(7))
            {
                await cim.GetStream().WriteAsync(part);
                await Task.Delay(5);
            }

            await Lab.UntilAsync(() => equipment.Received.Count == 1, "명령");
            Frame command = Assert.IsType<FrameMessage>(equipment.Received.Single()).Frame;
            Assert.Equal(new Frame("REQ", 0, "CTL", "0000", "RGET", "CMD-0001|L|P01:01|ARM:L|LOT-A|GLS-0001"), command);
            Assert.Equal(sent, command.ToBytes());

            await equipment.SendAsync(new FrameMessage(new Frame("REP", (byte)'1', "CTL", "0000", "RGET", "CMD-0001|NAK")));
            var answer = new byte[32];
            await cim.GetStream().ReadExactlyAsync(answer);
            Assert.Equal(new byte[] { 0x20, 0x00, 0x31, 0x00 }.Concat(Encoding.UTF8.GetBytes("REP\0CTL\00000RGETCMD-0001|NAK")).ToArray(), answer);
        }

        [Fact]
        public async Task The_waiting_side_takes_a_peer_that_comes_back_and_refuses_a_second_one()
        {
            int port = Lab.FreePort();
            await using var equipment = new Watched(Lab.Setup(Lab.Pair, "wait", "frame", port));
            TcpClient first = await DialAsync(port);
            await equipment.Until(ConnectionState.Connected);

            using TcpClient second = await DialAsync(port);
            await Lab.UntilAsync(() => equipment.Notes.Any(note => note.Contains("또 접속했습니다")), "두 번째 접속");
            Assert.Equal(0, await second.GetStream().ReadAsync(new byte[1]));
            Assert.Equal(ConnectionState.Connected, equipment.Now!.State);

            first.Dispose();
            // 끊고 바로 다시 접속해도 밀려나지 않아야 한다.
            using TcpClient again = await DialAsync(port);
            await Lab.UntilAsync(() => equipment.States.Count(status => status.State == ConnectionState.Connected) == 2, "다시 접속");
            Assert.Contains(equipment.States, status => status is { State: ConnectionState.Waiting, Reason: "A가 연결을 끊었습니다. 다시 접속하기를 기다립니다." });
            await again.GetStream().WriteAsync(Command.Frame.ToBytes());
            await Lab.UntilAsync(() => equipment.Received.Count == 1, "명령");
        }

        [Fact]
        public async Task The_dialling_side_says_why_it_failed_and_does_not_come_back_by_itself()
        {
            int port = Lab.FreePort();
            await using (var refused = new Watched(Lab.Setup(Lab.Pair, "dial", "frame", port)))
            {
                await refused.Until(ConnectionState.Failed);
                Assert.Contains($"127.0.0.1:{port}", refused.Now!.Reason);
            }

            using var listener = new TestListener(IPAddress.Loopback, port);
            listener.Start();
            await using var cim = new Watched(Lab.Setup(Lab.Pair, "dial", "frame", port));
            using (TcpClient equipment = await listener.AcceptTcpClientAsync()) await cim.Until(ConnectionState.Connected);
            await cim.Until(ConnectionState.Lost);
            await Assert.ThrowsAsync<InvalidOperationException>(() => cim.SendAsync(Command));
            await Task.Delay(300);
            Assert.False(listener.Pending());
        }

        [Fact]
        public async Task Bytes_that_are_not_a_frame_end_the_connection_with_a_reason()
        {
            int port = Lab.FreePort();
            await using var equipment = new Watched(Lab.Setup(Lab.Pair, "wait", "frame", port));
            using TcpClient cim = await DialAsync(port);
            await equipment.Until(ConnectionState.Connected);
            await cim.GetStream().WriteAsync(Encoding.UTF8.GetBytes("\u0001\0hello"));
            await equipment.Until(ConnectionState.Waiting);
            Assert.Contains("읽을 수 없어", equipment.Now!.Reason);
        }

        [Fact]
        public async Task A_port_in_use_is_reported_and_can_be_used_after_closing()
        {
            int port = Lab.FreePort();
            LinkSetup setup = Lab.Setup(Lab.Pair, "wait", "frame", port);
            var first = new Watched(setup);
            using TcpClient cim = await DialAsync(port);
            await first.Until(ConnectionState.Connected);

            await using (var twin = new Watched(setup))
            {
                await twin.Until(ConnectionState.Failed);
                Assert.Equal($"{port} 포트를 다른 프로그램이 쓰고 있습니다. 그 프로그램을 끄거나 포트를 바꾸세요.", twin.Now!.Reason);
            }

            await first.DisposeAsync();
            await first.DisposeAsync();
            await using var next = new Watched(setup);
            using TcpClient again = await DialAsync(port);
            await next.Until(ConnectionState.Connected);
        }

        [Fact]
        public async Task Json_messages_are_one_line_each()
        {
            int port = Lab.FreePort();
            await using var server = new Watched(Lab.Setup(Lab.Pair, "wait", "json", port));
            using TcpClient client = await DialAsync(port);
            await server.Until(ConnectionState.Connected);
            await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes("{\"id\":\"J-1\"}\r\n\n{\"id\":\"한글\"}\n"));
            await Lab.UntilAsync(() => server.Received.Count == 2, "두 건");
            Assert.Equal(new LinkMessage[] { new JsonMessage("{\"id\":\"J-1\"}"), new JsonMessage("{\"id\":\"한글\"}") }, server.Received);

            await server.SendAsync(new JsonMessage("{\n \"ok\": true\n}"));
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            Assert.Equal("{  \"ok\": true }", await reader.ReadLineAsync());
            await Assert.ThrowsAsync<ArgumentException>(() => server.SendAsync(Command));
        }

        [Fact]
        public async Task Closing_before_starting_does_not_start()
        {
            int port = Lab.FreePort();
            ILinkConnection link = LinkConnections.Open(Lab.Setup(Lab.Pair, "wait", "frame", port));
            await link.DisposeAsync();
            link.Start();
            await Task.Delay(100);
            await Assert.ThrowsAnyAsync<SocketException>(async () => { using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, port); });
        }

        /// <summary>기다리는 쪽이 준비될 때까지 다시 접속한다.</summary>
        internal static async Task<TcpClient> DialAsync(int port)
        {
            for (int attempt = 0; ; attempt++)
            {
                var client = new TcpClient();
                try
                {
                    await client.ConnectAsync(IPAddress.Loopback, port);
                    return client;
                }
                catch (SocketException) when (attempt < 20)
                {
                    client.Dispose();
                    await Task.Delay(50);
                }
            }
        }
    }
}
