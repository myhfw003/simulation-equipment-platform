using System.Linq;
using MQTTnet;
using MQTTnet.Exceptions;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace SimYard.Protocols.Mqtt.Tests;

/// <summary>不同 MQTT 协议版本的行为。</summary>
public sealed class MqttProtocolVersionTests
{
    [Fact]
    public async Task MQTT311客户端能连上并收到遥测()
    {
        await using var fixture = new MqttServerFixture();

        var factory = new MqttClientFactory();
        var options = factory.CreateClientOptionsBuilder()
            .WithClientId("v311-observer")
            .WithTcpServer("127.0.0.1", fixture.Broker.BoundPort)
            .WithCredentials(fixture.Credentials.UserName, fixture.Credentials.Password)
            .WithProtocolVersion(MqttProtocolVersion.V311)
            .Build();

        using var client = factory.CreateMqttClient();
        var connected = await client.ConnectAsync(options);
        Assert.Equal(MqttClientConnectResultCode.Success, connected.ResultCode);

        var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ApplicationMessageReceivedAsync += args =>
        {
            if (args.ApplicationMessage.Topic.EndsWith("/th/telemetry", StringComparison.Ordinal))
            {
                received.TrySetResult(true);
            }

            return Task.CompletedTask;
        };

        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter($"sim/{fixture.Run.RunId}/th/telemetry", MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());

        for (var i = 0; i < 12; i++)
        {
            fixture.Engine.Advance(1);
            await Task.Delay(20);
        }

        var delivered = await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(received.Task, delivered);
    }

    [Fact]
    public async Task MQTT311客户端越权订阅被拒绝()
    {
        await using var fixture = new MqttServerFixture("run-1");
        var other = fixture.Broker.IssueCredentials("run-2");

        var factory = new MqttClientFactory();
        var options = factory.CreateClientOptionsBuilder()
            .WithClientId("v311-attacker")
            .WithTcpServer("127.0.0.1", fixture.Broker.BoundPort)
            .WithCredentials(other.UserName, other.Password)
            .WithProtocolVersion(MqttProtocolVersion.V311)
            .Build();

        using var client = factory.CreateMqttClient();
        await client.ConnectAsync(options);

        // 3.1.1 没有订阅失败原因码，服务端的做法是直接断开连接，
        // 客户端要么抛「已断开」，要么拿到的订阅码不是 Granted。
        try
        {
            var result = await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter($"sim/run-1/th/telemetry", MqttQualityOfServiceLevel.AtLeastOnce)
                .Build());

            Assert.NotEmpty(result.Items);
            Assert.NotEqual(MqttClientSubscribeResultCode.GrantedQoS1, result.Items.First().ResultCode);
        }
        catch (MqttClientDisconnectedException)
        {
            // 连接被服务端断开，正是预期行为。
        }
    }
}
