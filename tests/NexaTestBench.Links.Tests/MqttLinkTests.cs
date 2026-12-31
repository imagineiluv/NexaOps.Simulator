using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using MQTTnet.Server;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    /// <summary>이 PC 안에 띄운 중계 서버로 MQTT 연결을 시험한다. 반송 예시의 설비 검증이라 테스터는 CIM을 대신한다.</summary>
    public sealed class MqttLinkTests : IAsyncLifetime
    {
        private static readonly Profile Conveyor = Lab.Open(Path.Combine("profiles", "sample-conveyor.json"));

        private readonly int _port = Lab.FreePort();
        private MqttServer _broker = null!;

        public async Task InitializeAsync() => _broker = await Broker.StartAsync(_port);

        public async Task DisposeAsync()
        {
            await _broker.StopAsync();
            _broker.Dispose();
        }

        [Fact]
        public async Task Sends_on_the_step_topic_and_hears_everything_under_the_link_topic()
        {
            await using MqttPeer conveyor = await MqttPeer.ConnectAsync(_port, "conv/move");
            await using var tester = new Watched(Setup());
            await tester.Until(ConnectionState.Connected);

            await tester.SendAsync(new JsonMessage("{\"moveId\":\"MV-01\"}", "conv/move"));
            Assert.Equal(("conv/move", "{\"moveId\":\"MV-01\"}"), await conveyor.NextAsync());

            await conveyor.PublishAsync("conv/move/ack", "{\"moveId\":\"MV-01\",\"accepted\":true}");
            await Lab.UntilAsync(() => !tester.Received.IsEmpty, "받은 메시지");
            await Task.Delay(300);

            // 테스터가 보낸 conv/move도 구독한 토픽이라 되돌아오지만 받은 것으로 치지 않는다.
            Assert.Equal(new JsonMessage("{\"moveId\":\"MV-01\",\"accepted\":true}", "conv/move/ack"), Assert.Single(tester.Received));
            Assert.Contains("구독하는 토픽: conv/#", tester.Notes);
        }

        [Fact]
        public async Task A_message_left_on_the_broker_is_noted_and_not_judged()
        {
            await using (MqttPeer conveyor = await MqttPeer.ConnectAsync(_port))
                await conveyor.PublishAsync("conv/move/done", "{\"moveId\":\"MV-00\",\"at\":\"B2\"}", retain: true);
            await using var tester = new Watched(Setup());
            await tester.Until(ConnectionState.Connected);

            await Lab.UntilAsync(() => tester.Notes.Any(note => note.Contains("남아 있던", StringComparison.Ordinal)), "남아 있던 메시지의 기록");
            Assert.Contains("중계 서버에 남아 있던 메시지라 판정에 쓰지 않습니다. conv/move/done {\"moveId\":\"MV-00\",\"at\":\"B2\"}", tester.Notes);
            Assert.Empty(tester.Received);
        }

        [Fact]
        public async Task Losing_the_broker_waits_for_a_person_to_connect_again()
        {
            await using var tester = new Watched(Setup());
            await tester.Until(ConnectionState.Connected);

            await _broker.StopAsync();

            await tester.Until(ConnectionState.Lost);
            Assert.Equal("중계 서버와의 연결이 끊겼습니다. 중계 서버가 켜져 있는지, 네트워크를 확인하세요.", tester.Now!.Reason);
            await Assert.ThrowsAsync<InvalidOperationException>(() => tester.SendAsync(new JsonMessage("{}", "conv/move")));
        }

        [Fact]
        public async Task Without_a_broker_says_to_check_the_broker()
        {
            int nobody = Lab.FreePort();
            await using var tester = new Watched(Lab.Setup(Conveyor, "vendor", "conv", nobody));

            await tester.Until(ConnectionState.Failed);

            Assert.Equal($"127.0.0.1:{nobody}에서 접속을 받지 않습니다. 중계 서버가 실행 중인지, 포트가 맞는지 확인하세요.", tester.Now!.Reason);
        }

        [Theory]
        [InlineData("tester", "맞는 비밀번호", null)]
        [InlineData("tester", "틀린 비밀번호", "중계 서버가 로그인을 받지 않았습니다. 사용자 이름과 비밀번호, 중계 서버의 권한 설정을 확인하세요.")]
        [InlineData("", "", "중계 서버가 로그인을 요구합니다. 사용자 이름과 비밀번호를 적으세요.")]
        public async Task Logs_in_to_a_broker_that_asks_for_it(string user, string password, string? refused)
        {
            _broker.ValidatingConnectionAsync += args =>
            {
                args.ReasonCode = args.UserName == "tester" && args.Password == "맞는 비밀번호" ? MqttConnectReasonCode.Success : MqttConnectReasonCode.BadUserNameOrPassword;
                return Task.CompletedTask;
            };
            LinkSetup setup = Setup();
            setup.Set(LinkSetup.UserField, user);
            setup.Set(LinkSetup.PasswordField, password);
            await using var tester = new Watched(setup);
            await tester.Until(refused is null ? ConnectionState.Connected : ConnectionState.Failed);
            Assert.Equal(refused, tester.Now!.Reason);
            if (password.Length > 0) Assert.DoesNotContain(tester.Notes, note => note.Contains(password, StringComparison.Ordinal));
        }

        [Fact]
        public async Task Tls_to_a_port_without_it_says_to_check_the_port()
        {
            LinkSetup setup = Setup();
            setup.Set(LinkSetup.TlsField, LinkSetup.On);
            await using var tester = new Watched(setup);
            await tester.Until(ConnectionState.Failed);
            Assert.Equal($"127.0.0.1:{_port}에 TLS로 접속하지 못했습니다. TLS를 받는 포트(보통 8883)인지, 중계 서버의 TLS 설정을 확인하세요.", tester.Now!.Reason);
        }

        /// <summary>TLS를 받는 포트는 TLS가 아닌 바이트가 오면 끊는다.</summary>
        [Fact]
        public async Task A_port_that_hangs_up_on_plain_mqtt_says_to_check_tls()
        {
            using var listener = new TestListener(IPAddress.Loopback, 0);
            listener.Start();
            await using var tester = new Watched(Lab.Setup(Conveyor, "vendor", "conv", ((IPEndPoint)listener.LocalEndpoint).Port));
            using (TcpClient plain = await listener.AcceptTcpClientAsync()) await plain.GetStream().ReadAsync(new byte[256]);
            await tester.Until(ConnectionState.Failed);
            Assert.Contains("TLS를 켜야 하는 포트인지", tester.Now!.Reason);
        }

        [Fact]
        public async Task A_broker_with_tls_and_an_unknown_certificate_is_not_trusted()
        {
            int port = Lab.FreePort();
            using X509Certificate2 certificate = Unknown();
            using MqttServer broker = new MqttFactory().CreateMqttServer(new MqttServerOptionsBuilder()
                .WithoutDefaultEndpoint()
                .WithEncryptedEndpoint()
                .WithEncryptedEndpointBoundIPAddress(IPAddress.Loopback)
                .WithEncryptedEndpointBoundIPV6Address(IPAddress.None)
                .WithEncryptedEndpointPort(port)
                .WithEncryptionCertificate(certificate)
                .Build());
            await broker.StartAsync();
            LinkSetup setup = Lab.Setup(Conveyor, "vendor", "conv", port);
            setup.Set(LinkSetup.TlsField, LinkSetup.On);
            await using var tester = new Watched(setup);
            await tester.Until(ConnectionState.Failed);
            Assert.Contains("중계 서버의 인증서를 이 PC가 믿지 않습니다.", tester.Now!.Reason, StringComparison.Ordinal);
            await broker.StopAsync();
        }

        /// <summary>이 시험에서만 쓰는 인증서. 이 PC에 등록하지 않는다.</summary>
        private static X509Certificate2 Unknown()
        {
            using RSA key = RSA.Create(2048);
            var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            return new X509Certificate2(made.Export(X509ContentType.Pkcs12), (string?)null);
        }

        [Fact]
        public async Task Sends_only_json_that_has_a_topic()
        {
            await using var tester = new Watched(Setup());
            await tester.Until(ConnectionState.Connected);

            await Assert.ThrowsAsync<ArgumentException>(() => tester.SendAsync(new JsonMessage("{}")));
        }

        private LinkSetup Setup() => Lab.Setup(Conveyor, "vendor", "conv", _port);
    }

    /// <summary>이 PC 안에서만 받는 MQTT 중계 서버.</summary>
    internal static class Broker
    {
        public static async Task<MqttServer> StartAsync(int port)
        {
            MqttServer broker = new MqttFactory().CreateMqttServer(new MqttServerOptionsBuilder()
                .WithDefaultEndpoint()
                .WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
                .WithDefaultEndpointBoundIPV6Address(IPAddress.None)
                .WithDefaultEndpointPort(port)
                .Build());
            await broker.StartAsync();
            return broker;
        }
    }

    /// <summary>같은 중계 서버에 접속한 시험 대상. 받은 것을 차례로 꺼낸다.</summary>
    internal sealed class MqttPeer : IAsyncDisposable
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        private readonly IMqttClient _client = new MqttFactory().CreateMqttClient();
        private readonly Channel<(string Topic, string Text)> _heard = Channel.CreateUnbounded<(string, string)>();

        private MqttPeer()
        {
            _client.ApplicationMessageReceivedAsync += args =>
            {
                _heard.Writer.TryWrite((args.ApplicationMessage.Topic, Encoding.UTF8.GetString(args.ApplicationMessage.PayloadSegment)));
                return Task.CompletedTask;
            };
        }

        public static async Task<MqttPeer> ConnectAsync(int port, params string[] topics)
        {
            var peer = new MqttPeer();
            await peer._client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).Build());
            foreach (string topic in topics) await peer._client.SubscribeAsync(topic, MqttQualityOfServiceLevel.AtLeastOnce);
            return peer;
        }

        public Task<(string Topic, string Text)> NextAsync() => _heard.Reader.ReadAsync().AsTask().WaitAsync(Wait);

        public Task PublishAsync(string topic, string text, bool retain = false) => _client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic(topic).WithPayload(text).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).WithRetainFlag(retain).Build());

        public async ValueTask DisposeAsync()
        {
            if (_client.IsConnected) await _client.DisconnectAsync();
            _client.Dispose();
        }
    }
}
