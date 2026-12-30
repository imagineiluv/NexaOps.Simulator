using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using MQTTnet.Adapter;
using MQTTnet.Client;
using Nexa.Components.Messaging.Mqtt;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>시험 대상과 같은 중계 서버(MQTT 브로커)에 접속해 JSON 메시지를 토픽으로 주고받는다. NexaFramework의 MqttMessagingComponent를 쓴다.</summary>
    /// <remarks>
    /// <para>연결에 토픽이 있으면 그 아래(<c>토픽/#</c>)를 모두 구독한다. 그래야 시험 대상이 다른 토픽으로 보낸 것도 기록과 판정 화면에 보인다.
    /// 연결에 토픽이 없으면 이 연결로 오가는 메시지의 토픽만 구독한다.</para>
    /// <para>구독한 토픽으로 테스터가 보낸 것은 중계 서버가 되돌려 준다. 테스터가 보낸 지 얼마 안 된 같은 토픽, 같은 내용은 받은 것으로 치지 않는다.
    /// 중계 서버에 남아 있던(retained) 메시지는 지난 일이므로 판정에 쓰지 않고 기록에만 남긴다.</para>
    /// <para>끊기면 다시 접속하지 않는다. 사람이 모르는 사이에 시험이 이어지지 않게 사람이 다시 연결한다.</para>
    /// </remarks>
    internal sealed class MqttLink : LinkConnection, IMessageLink
    {
        public MqttLink(LinkSetup setup)
            : base(setup)
        {
            _via = setup.Link.Via ?? "중계 서버";
            _filters = FiltersOf(setup);
            _login = setup.User.Length > 0 ? (setup.User, setup.Password) : null;
            _tls = setup.UsesTls;
        }

        /// <summary>보낸 것이 되돌아오기를 기다리는 시간. 이보다 늦게 온 같은 메시지는 상대가 보낸 것으로 본다.</summary>
        private static readonly TimeSpan EchoWithin = TimeSpan.FromSeconds(10);

        /// <summary>테스터가 보낸 것. 테스터가 둘 이상의 연결로 같은 중계 서버에 접속하면 다른 연결이 보낸 것도 되돌아오므로 연결끼리 함께 쓴다.</summary>
        private static readonly List<(string Address, string Topic, string Text, long Stamp)> Sent = new();

        private readonly string _via;
        private readonly IReadOnlyList<string> _filters;
        private readonly (string User, string Password)? _login;
        private readonly bool _tls;
        private volatile IMqttMessaging? _session;

        public event Action<LinkMessage>? Received;

        public async Task SendAsync(LinkMessage message, CancellationToken cancellationToken)
        {
            if (message is not JsonMessage { Topic: string topic } json) throw new ArgumentException("이 연결로 보낼 수 없는 형식입니다.", nameof(message));
            IMqttMessaging session = _session ?? throw new InvalidOperationException("연결되어 있지 않습니다.");
            lock (Sent) Sent.Add((Address, topic, json.Text, Environment.TickCount64));
            TimeSpan limit = Seconds(LinkOptionNames.Answer, 3);
            using var within = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            within.CancelAfter(limit);
            try
            {
                await session.PublishAsync(topic, json.Text, within.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"{Korean.Josa(_via, "이", "가")} {limit.TotalSeconds:0.#}초 안에 받았다고 답하지 않았습니다.");
            }
            catch (MqttMessagingComponentException error) when (error.Code == MqttMessagingErrorCode.PublishFailed)
            {
                throw new InvalidOperationException($"{_via}에 보내지 못했습니다. {Korean.Josa(_via, "과", "와")}의 연결과 {topic} 토픽에 보낼 권한을 확인하세요.", error);
            }
            catch (MqttMessagingComponentException error)
            {
                throw new InvalidOperationException("연결되어 있지 않습니다.", error);
            }
        }

        protected override async Task RunAsync(CancellationToken stop)
        {
            await using IMqttMessaging mqtt = MqttMessagingComponent.Create(new MqttMessagingComponentOptions
            {
                // MQTT 3.1.1에서 중계 서버가 반드시 받아야 하는 형식(영문자와 숫자 23자 이내)으로 만든다.
                Broker = Host, Port = Port, ClientId = $"NexaTester{Guid.NewGuid():N}"[..23],
                UserName = _login?.User, Password = _login?.Password, UseTls = _tls,
            });
            var lost = new TaskCompletionSource<MqttMessagingComponentException>(TaskCreationOptions.RunContinuationsAsynchronously);
            mqtt.ConnectionLost += (_, args) => lost.TrySetResult(args.Error);
            if (await OpenAsync(mqtt, stop).ConfigureAwait(false) is string failed)
            {
                Report(ConnectionState.Failed, failed);
                return;
            }

            _session = mqtt;
            Report(ConnectionState.Connected);
            try
            {
                await lost.Task.WaitAsync(stop).ConfigureAwait(false);
            }
            finally
            {
                _session = null;
            }

            ReportEnd($"{Korean.Josa(_via, "과", "와")}의 연결이 끊겼습니다. {Korean.Josa(_via, "이", "가")} 켜져 있는지, 네트워크를 확인하세요.");
        }

        /// <summary>접속하고 구독한다. 하지 못하면 까닭과 확인할 것을 돌려준다.</summary>
        private async Task<string?> OpenAsync(IMqttMessaging mqtt, CancellationToken stop)
        {
            TimeSpan limit = Seconds(LinkOptionNames.Connect, 5);
            using var within = CancellationTokenSource.CreateLinkedTokenSource(stop);
            within.CancelAfter(limit);
            string? filter = null;
            try
            {
                await mqtt.ConnectAsync(within.Token).ConfigureAwait(false);
                foreach (string each in _filters)
                {
                    filter = each;
                    await mqtt.SubscribeAsync(each, HearAsync, within.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                return $"{Address}에서 {limit.TotalSeconds:0.#}초 안에 답이 없습니다. {Korean.Josa(_via, "이", "가")} 켜져 있는지, 주소와 포트가 맞는지 확인하세요.";
            }
            catch (MqttMessagingComponentException error)
            {
                return error.Code switch
                {
                    MqttMessagingErrorCode.SubscribeFailed => $"{Korean.Josa(_via, "이", "가")} {filter} 구독을 받지 않았습니다. {_via}의 권한 설정을 확인하세요.",
                    _ when SocketErrorOf(error) is SocketError.ConnectionRefused => $"{Address}에서 접속을 받지 않습니다. {Korean.Josa(_via, "이", "가")} 실행 중인지, 포트가 맞는지 확인하세요.",
                    _ when Inner<MqttConnectingFailedException>(error)?.ResultCode is MqttClientConnectResultCode.BadUserNameOrPassword or MqttClientConnectResultCode.NotAuthorized =>
                        _login is null ? $"{Korean.Josa(_via, "이", "가")} 로그인을 요구합니다. 사용자 이름과 비밀번호를 적으세요."
                        : $"{Korean.Josa(_via, "이", "가")} 로그인을 받지 않았습니다. 사용자 이름과 비밀번호, {_via}의 권한 설정을 확인하세요.",
                    _ when _tls && Inner<AuthenticationException>(error) is AuthenticationException refused && refused.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase) =>
                        $"{_via}의 인증서를 이 PC가 믿지 않습니다. 인증서를 발급한 곳이 Windows에 등록되어 있는지, 적은 주소가 인증서의 이름과 같은지, 기한이 지나지 않았는지 확인하세요.",
                    _ when SocketErrorOf(error) is not (null or SocketError.ConnectionReset or SocketError.ConnectionAborted) => ReasonToFail(error),
                    _ when _tls => $"{Address}에 TLS로 접속하지 못했습니다. TLS를 받는 포트(보통 8883)인지, {_via}의 TLS 설정을 확인하세요.",
                    _ => $"{Korean.Josa(_via, "이", "가")} 접속을 받지 않았습니다. MQTT를 쓰는 포트인지, TLS를 켜야 하는 포트인지, {_via}의 접속 허용 설정을 확인하세요.",
                };
            }

            if (_filters.Count > 0) Note($"구독하는 토픽: {string.Join(", ", _filters)}");
            return null;
        }

        private static T? Inner<T>(Exception? error) where T : Exception
        {
            for (; error is not null; error = error.InnerException)
                if (error is T found) return found;
            return null;
        }

        private Task HearAsync(MqttMessage message)
        {
            if (message.Retained) Note($"{_via}에 남아 있던 메시지라 판정에 쓰지 않습니다. {message.Topic} {message.Payload}");
            else if (!IsMine(message)) Received?.Invoke(new JsonMessage(message.Payload, message.Topic));
            return Task.CompletedTask;
        }

        /// <summary>테스터가 보낸 것이 되돌아왔는지 본다.</summary>
        private bool IsMine(MqttMessage message)
        {
            long now = Environment.TickCount64;
            lock (Sent)
            {
                Sent.RemoveAll(sent => now - sent.Stamp > EchoWithin.TotalMilliseconds);
                return Sent.Any(sent => sent.Address == Address && sent.Topic == message.Topic && sent.Text == message.Payload);
            }
        }

        private static IReadOnlyList<string> FiltersOf(LinkSetup setup) => setup.Link.Topic is string topic
            ? new[] { $"{topic}/#" }
            : setup.Profile.Scenarios.SelectMany(scenario => scenario.Steps)
                .Where(step => step.Message is not null && ScenarioPlan.LinksOf(setup.Profile, setup.Mode, step).Contains(setup.Link))
                .Select(step => setup.Profile.Messages[step.Message!].Topic!)
                .Distinct().ToArray();
    }
}
