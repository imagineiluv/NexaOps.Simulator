using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using MQTTnet.Server;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    /// <summary>이 PC 안에 띄운 중계 서버로 반송 예시를 끝까지 시험한다. 테스터는 CIM을 대신하고, 반송 설비는 시험이 흉내 낸다.</summary>
    public sealed class MqttRunTests
    {
        [Fact]
        public async Task The_conveyor_example_passes_through_a_real_broker()
        {
            int port = MirrorTests.FreePort();
            MqttServer broker = new MqttFactory().CreateMqttServer(new MqttServerOptionsBuilder()
                .WithDefaultEndpoint()
                .WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
                .WithDefaultEndpointBoundIPV6Address(IPAddress.None)
                .WithDefaultEndpointPort(port)
                .Build());
            await broker.StartAsync();
            try
            {
                using IMqttClient conveyor = await ConveyorAsync(port);
                Profile profile = ProfileFile.Read(File.ReadAllText(Path.Combine("profiles", "sample-conveyor.json"))).Profile!;
                TestMode vendor = profile.Modes.Single(mode => mode.Id == "vendor");
                var pump = new Pump();
                var desk = new LinkDesk(new LinkChanges(Path.Combine(Path.GetTempPath(), $"mqtt-{Guid.NewGuid():N}.json")), action => pump.Post(_ => action(), null));
                RunRecord record = pump.Run(async () =>
                {
                    foreach (LinkItem item in desk.ItemsOf(profile, vendor)) item.Setup.Set(LinkSetup.PortField, port.ToString());
                    RunRecord done = await new ScenarioRun(desk, new ScenarioPlan(profile, vendor, profile.Scenarios.Single(scenario => scenario.Id == "E01"))) { IsConfirmed = true }.RunAsync();
                    await desk.DisposeAsync();
                    return done;
                });

                Assert.True(record.Verdict == RunVerdict.Pass, string.Join('\n', record.Steps.Select(step => $"{step.Index} {step.Result} {step.Mark} {step.Why} {string.Join(' ', step.Checks)}")
                    .Concat(desk.LogOf(profile).Select(entry => $"{entry.Who} {entry.Text}"))));
                // 테스터가 보낸 반송 지시도 구독한 토픽이라 되돌아오지만, 남은 메시지로 세지 않는다.
                Assert.Empty(record.Others);
                Assert.Equal("B2", record.Of(4)!.Checks.Single(check => check.Name == "at").Actual);
            }
            finally
            {
                await broker.StopAsync();
                broker.Dispose();
            }
        }

        /// <summary>반송 지시를 받으면 수락하고 도착을 알리는 반송 설비.</summary>
        private static async Task<IMqttClient> ConveyorAsync(int port)
        {
            IMqttClient conveyor = new MqttFactory().CreateMqttClient();
            conveyor.ApplicationMessageReceivedAsync += args =>
            {
                JsonNode move = JsonNode.Parse(Encoding.UTF8.GetString(args.ApplicationMessage.PayloadSegment))!;
                string id = move["moveId"]!.GetValue<string>(), to = move["to"]!.GetValue<string>();
                _ = Task.Run(async () =>
                {
                    await PublishAsync(conveyor, "conv/move/ack", $@"{{""moveId"":""{id}"",""accepted"":true}}");
                    await PublishAsync(conveyor, "conv/move/done", $@"{{""moveId"":""{id}"",""at"":""{to}""}}");
                });
                return Task.CompletedTask;
            };
            await conveyor.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).Build());
            await conveyor.SubscribeAsync("conv/move", MqttQualityOfServiceLevel.AtLeastOnce);
            return conveyor;
        }

        private static Task PublishAsync(IMqttClient client, string topic, string text) => client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic(topic).WithPayload(text).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build());
    }
}
