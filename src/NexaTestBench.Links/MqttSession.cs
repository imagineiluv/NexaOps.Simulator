using System;
using System.Linq;
using System.Net.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Exceptions;
using MQTTnet.Protocol;

namespace NexaTestBench.Links
{
    internal enum MqttLoss
    {
        /// <summary>접속하지 못했다.</summary>
        NotOpened,

        /// <summary>중계 서버가 구독을 받지 않았다.</summary>
        SubscribeRefused,

        /// <summary>중계 서버가 메시지를 받지 않았다.</summary>
        PublishRefused,

        /// <summary>연결되어 있지 않다.</summary>
        NotConnected,
    }

    internal sealed class MqttLossException : Exception
    {
        public MqttLossException(MqttLoss loss, string message, Exception? inner = null)
            : base(message, inner)
        {
            Loss = loss;
        }

        public MqttLoss Loss { get; }
    }

    /// <summary>중계 서버(MQTT 브로커)와의 연결 하나. MQTTnet을 감싸 실패의 종류를 나누고, 취소를 시간 초과와 구별한다.</summary>
    /// <remarks>MQTT 3.1.1, 새 세션, QoS 1로 주고받는다. 끊겨도 다시 접속하지 않는다.</remarks>
    internal sealed class MqttSession : IDisposable
    {
        private static readonly TimeSpan GoodbyeLimit = TimeSpan.FromSeconds(1);

        private readonly IMqttClient _client = new MqttFactory().CreateMqttClient();
        private readonly MqttClientOptions _options;
        private volatile bool _disposed;

        public MqttSession(string host, int port, (string User, string Password)? login, bool tls)
        {
            // MQTT 3.1.1에서 중계 서버가 반드시 받아야 하는 형식(영문자와 숫자 23자 이내)으로 만든다.
            var options = new MqttClientOptionsBuilder().WithTcpServer(host, port).WithClientId($"NexaTester{Guid.NewGuid():N}".Substring(0, 23)).WithCleanSession();
            if (login is { } account) options.WithCredentials(account.User, account.Password);
            if (tls) options.WithTlsOptions(each => each.UseTls().WithCertificateValidationHandler(args =>
            {
                CertificateRefused = args.SslPolicyErrors != SslPolicyErrors.None;
                return !CertificateRefused;
            }));
            _options = options.Build();
            _client.ApplicationMessageReceivedAsync += HearAsync;
            _client.DisconnectedAsync += LoseAsync;
        }

        /// <summary>이 PC가 중계 서버의 인증서를 믿지 않아 접속을 그만뒀다. 오류 글은 Windows의 언어를 따라 달라지므로 여기서 직접 본다.</summary>
        public bool CertificateRefused { get; private set; }

        /// <summary>메시지가 왔다. 내용은 UTF-8 글이다. 남아 있던(retained) 메시지인지 함께 알린다.</summary>
        public event Action<string, string, bool>? Received;

        /// <summary>접속된 뒤에 끊겼다. 접속하지 못한 것과 스스로 끊은 것은 알리지 않는다.</summary>
        public event Action? Lost;

        public Task ConnectAsync(CancellationToken stop) =>
            GuardAsync(async () => await _client.ConnectAsync(_options, stop).ConfigureAwait(false), MqttLoss.NotOpened, "중계 서버에 접속하지 못했습니다.", stop);

        public Task SubscribeAsync(string filter, CancellationToken stop) => GuardAsync(async () =>
        {
            MqttClientSubscribeResult result = await _client.SubscribeAsync(
                new MqttClientSubscribeOptionsBuilder().WithTopicFilter(filter, MqttQualityOfServiceLevel.AtLeastOnce).Build(), stop).ConfigureAwait(false);
            if (result.Items.Any(item => item.ResultCode > MqttClientSubscribeResultCode.GrantedQoS2)) throw new MqttLossException(MqttLoss.SubscribeRefused, "중계 서버가 구독을 받지 않았습니다.");
        }, MqttLoss.SubscribeRefused, "중계 서버가 구독을 받지 않았습니다.", stop);

        public Task PublishAsync(string topic, string text, CancellationToken stop) => GuardAsync(async () =>
        {
            if (_disposed || !_client.IsConnected) throw new MqttLossException(MqttLoss.NotConnected, "연결되어 있지 않습니다.");
            MqttClientPublishResult result = await _client.PublishAsync(
                new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(text).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build(), stop).ConfigureAwait(false);
            if (!result.IsSuccess) throw new MqttLossException(MqttLoss.PublishRefused, "중계 서버가 메시지를 받지 않았습니다.");
        }, MqttLoss.PublishRefused, "중계 서버가 메시지를 받지 않았습니다.", stop);

        /// <summary>끊는다고 알리고 닫는다. 답하지 않는 중계 서버 때문에 오래 기다리지 않는다.</summary>
        public async Task CloseAsync()
        {
            if (_disposed) return;
            _disposed = true;
            _client.ApplicationMessageReceivedAsync -= HearAsync;
            _client.DisconnectedAsync -= LoseAsync;
            try
            {
                using var limit = new CancellationTokenSource(GoodbyeLimit);
                if (_client.IsConnected) await _client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), limit.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is MqttCommunicationException or OperationCanceledException or ObjectDisposedException)
            {
                // 이미 끊겼거나 답이 없다. 어느 쪽이든 아래에서 소켓을 닫는다.
            }

            _client.Dispose();
        }

        public void Dispose()
        {
            _disposed = true;
            _client.Dispose();
        }

        private static async Task GuardAsync(Func<Task> work, MqttLoss loss, string message, CancellationToken stop)
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (MqttCommunicationException error)
            {
                // MQTTnet은 취소도 시간 초과로 알린다.
                stop.ThrowIfCancellationRequested();
                throw new MqttLossException(loss, message, error);
            }
        }

        private Task HearAsync(MqttApplicationMessageReceivedEventArgs args)
        {
            ArraySegment<byte> payload = args.ApplicationMessage.PayloadSegment;
            Received?.Invoke(args.ApplicationMessage.Topic, payload.Array is null ? string.Empty : Encoding.UTF8.GetString(payload.Array, payload.Offset, payload.Count), args.ApplicationMessage.Retain);
            return Task.CompletedTask;
        }

        private Task LoseAsync(MqttClientDisconnectedEventArgs args)
        {
            if (!_disposed && args.ClientWasConnected) Lost?.Invoke();
            return Task.CompletedTask;
        }
    }
}
