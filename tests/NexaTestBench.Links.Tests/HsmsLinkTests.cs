using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using NexaGEM.Abstractions;
using NexaGEM.SecsCore;
using NexaGEM.SecsCore.Hsms;
using NexaGEM.SecsCore.SecsII;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    public sealed class HsmsLinkTests
    {
        [Fact]
        public async Task The_dialling_side_keeps_trying_until_the_peer_listens()
        {
            int port = Lab.FreePort();
            await using var tc = new Watched(Lab.Setup(Lab.Pair, "dial", "hsms", port));
            await Lab.UntilAsync(() => tc.Now is { State: ConnectionState.Waiting, Reason: not null }, "첫 실패");
            Assert.EndsWith("0.2초마다 다시 접속합니다.", tc.Now!.Reason);

            await using var cim = new Watched(Lab.Setup(Lab.Pair, "wait", "hsms", port));
            await tc.Until(ConnectionState.Connected, 20);
            await cim.Until(ConnectionState.Connected);
            Assert.Single(tc.Notes);
        }

        [Fact]
        public async Task Both_roles_exchange_messages_and_answers()
        {
            int port = Lab.FreePort();
            await using var cim = new Watched(Lab.Setup(Lab.Pair, "wait", "hsms", port));
            await Task.Delay(200);
            await using var tc = new Watched(Lab.Setup(Lab.Pair, "dial", "hsms", port));
            await cim.Until(ConnectionState.Connected);
            await tc.Until(ConnectionState.Connected);
            await Task.Delay(200);
            Assert.Empty(cim.Received);
            Assert.Empty(tc.Received);

            Task sending = cim.SendAsync(new HsmsMessage(new SecsMessage(6, 11, true, Item.L(Item.U4(1), Item.A("GLS-0001")))));
            await Lab.UntilAsync(() => tc.Received.Count == 1, "보고");
            var report = Assert.IsType<HsmsMessage>(tc.Received.Single());
            Assert.True(report.NeedsAnswer);
            Assert.StartsWith("S6F11 W ", report.Summary);
            Assert.Contains("GLS-0001", report.Summary);
            Assert.False(sending.IsCompleted);
            await tc.SendAsync(new HsmsMessage(report.Message.CreateReply(Item.B(0))));
            await sending;
            Assert.Equal("S6F12", Assert.IsType<HsmsMessage>(Assert.Single(cim.Received)).Message.ToSxFy());
        }

        [Fact]
        public async Task The_peer_that_asks_first_is_answered_as_the_standard_says()
        {
            int port = Lab.FreePort();
            await using var tc = new Watched(Lab.Setup(Lab.Pair, "dial", "hsms", port));
            await using SecsConnection cim = Equipment(port, session: 7);
            await cim.ConnectAsync();
            SecsMessage answer = (await cim.SendAsync(new SecsMessage(1, 13, true, Item.L(Item.A("IDX-A2E"), Item.A("1.0.0")))))!;
            Assert.Equal("S1F14", answer.ToSxFy());
            Assert.Equal(Item.L(Item.B(0), Item.L()), answer.Root);
            await tc.Until(ConnectionState.Connected);
            Assert.Equal("S1F2", (await cim.SendAsync(new SecsMessage(1, 1, true)))!.ToSxFy());
            Assert.Empty(tc.Received);
            Assert.DoesNotContain(tc.Notes, note => note.Contains("세션 번호"));
        }

        [Fact]
        public async Task A_refusal_and_a_wrong_session_are_reported()
        {
            int port = Lab.FreePort();
            await using var tc = new Watched(Lab.Setup(Lab.Pair, "dial", "hsms", port));
            await using SecsConnection cim = Equipment(port, session: 9);
            await cim.ConnectAsync();
            await cim.SendAsync(new SecsMessage(9, 13, false, Item.A("x")));
            SecsMessage asked = await FirstAsync(cim);
            Assert.Equal("S1F13 W", asked.ToSxFy());
            await cim.SendAsync(asked.CreateReply(Item.L(Item.B(1), Item.L())));
            await Lab.UntilAsync(() => tc.Now?.Reason?.Contains("COMMACK 1") == true, "거절");
            Assert.Contains(tc.Notes, note => note.StartsWith("B가 세션 번호 9로 보냈습니다. 테스터의 설정은 7입니다.", StringComparison.Ordinal));
            Assert.DoesNotContain(tc.States, status => status.State == ConnectionState.Connected);
        }

        /// <summary>연결을 맺는 답에 제 세션 번호를 넣는 상대는 규격과 다르다. 그 답은 버려지므로 세션 번호도 보라고 알린다.</summary>
        [Fact]
        public async Task A_peer_that_answers_select_with_another_session_says_to_check_the_session()
        {
            int port = Lab.FreePort();
            await using var tc = new Watched(Lab.Setup(Lab.Pair, "dial", "hsms", port));
            await using SecsConnection cim = Equipment(port, session: 9, control: 9);
            await cim.ConnectAsync();
            await Lab.UntilAsync(() => tc.Now?.Reason?.Contains("세션 번호가 같은지 확인하세요.") == true, "선택 실패");
        }

        [Fact]
        public async Task A_lost_connection_is_reported_and_made_again()
        {
            int port = Lab.FreePort();
            await using var tc = new Watched(Lab.Setup(Lab.Pair, "dial", "hsms", port));
            await using (var first = new Watched(Lab.Setup(Lab.Pair, "wait", "hsms", port))) await tc.Until(ConnectionState.Connected, 20);
            await tc.Until(ConnectionState.Waiting);
            Assert.Contains("HSMS 연결이 끊겼습니다", tc.Now!.Reason);
            await Assert.ThrowsAsync<InvalidOperationException>(() => tc.SendAsync(new HsmsMessage(new SecsMessage(1, 1, true))));
            await using var second = new Watched(Lab.Setup(Lab.Pair, "wait", "hsms", port));
            await tc.Until(ConnectionState.Connected, 20);
        }

        [Fact]
        public async Task A_tcp_port_that_is_not_hsms_is_reported()
        {
            using var listener = new TestListener(IPAddress.Loopback, 0);
            listener.Start();
            await using var tc = new Watched(Lab.Setup(Lab.Pair, "dial", "hsms", ((IPEndPoint)listener.LocalEndpoint).Port));
            await Lab.UntilAsync(() => tc.Now?.Reason?.Contains("선택(Select)이 끝나지 않았습니다(T6)") == true, "선택 실패");
        }

        /// <summary>답하지 않는 상대와의 연결도 닫혀야 한다. 이 칸의 이름이 바뀐 NexaGEM으로 올리면 여기서 드러난다.</summary>
        [Fact]
        public void The_socket_of_the_library_can_be_closed() => Assert.Equal(typeof(Socket), HsmsLink.TransportSocket?.FieldType);

        [Fact]
        public async Task A_port_in_use_is_reported()
        {
            using var listener = new TestListener(IPAddress.Loopback, 0);
            listener.Start();
            await using var cim = new Watched(Lab.Setup(Lab.Pair, "wait", "hsms", ((IPEndPoint)listener.LocalEndpoint).Port));
            await cim.Until(ConnectionState.Failed);
            Assert.Contains("다른 프로그램이 쓰고 있습니다", cim.Now!.Reason);
        }

        [Fact]
        public async Task Closing_while_waiting_frees_the_port()
        {
            int port = Lab.FreePort();
            for (int round = 0; round < 3; round++)
            {
                await using var cim = new Watched(Lab.Setup(Lab.Pair, "wait", "hsms", port));
                await Task.Delay(100);
                Assert.DoesNotContain(cim.States, status => status.State == ConnectionState.Failed);
            }

            using var probe = new TestListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            probe.Start();
        }

        /// <param name="control">연결을 맺을 때 답하는 세션 번호. 규격은 0xFFFF다.</param>
        private static SecsConnection Equipment(int port, ushort session, ushort control = 0xFFFF) => new(
            new HsmsTransport(Options.Create(new HsmsOptions { Mode = ConnectionMode.Passive, Endpoint = $"127.0.0.1:{port}", SessionId = control })),
            new SecsIICodec(), SystemTimeProvider.Instance, new SecsConnectionOptions { SessionId = session, T3 = TimeSpan.FromSeconds(5) });

        private static async Task<SecsMessage> FirstAsync(SecsConnection connection)
        {
            await foreach (SecsMessage message in connection.ReceiveAsync()) return message;
            throw new InvalidOperationException("연결이 끝났습니다.");
        }
    }
}
