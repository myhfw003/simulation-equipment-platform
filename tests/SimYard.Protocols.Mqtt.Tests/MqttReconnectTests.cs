using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;

namespace SimYard.Protocols.Mqtt.Tests;

/// <summary>设备掉线后自动重连。</summary>
public sealed class MqttReconnectTests
{
    [Fact]
    public async Task 设备在服务端重启后自动重连并恢复收命令()
    {
        await using var fixture = new MqttServerFixture();

        using (var client = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName,
            fixture.Credentials.Password,
            "test-reconnect"))
        {
            await PublishFanCommandAsync(client, fixture, 30);
            await WaitForValueAsync(fixture, 30);
        }

        // 服务端掉线再起来。
        await fixture.StopBrokerAsync();
        await Task.Delay(500);
        await fixture.StartBrokerAsync();

        // 等设备自己爬回来（退避从 1 秒起，最多 30 秒）。两个设备各一个连接。
        var deadline = DateTimeOffset.UtcNow.AddSeconds(40);
        while (DateTimeOffset.UtcNow < deadline && fixture.Broker.ConnectedClientCount < 2)
        {
            await Task.Delay(500);
        }

        Assert.True(
            fixture.Broker.ConnectedClientCount >= 2,
            $"设备应当自动重连，实际连接数 {fixture.Broker.ConnectedClientCount}");

        // 客户端重新连上（它自己不会重连），验证命令通道恢复。
        using var reconnected = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName,
            fixture.Credentials.Password,
            "test-reconnect-2");

        // TCP 接入不等于订阅已恢复；收到设备上线通知后再确认命令通道。
        TaskCompletionSource<bool> online = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reconnected.ApplicationMessageReceivedAsync += args =>
        {
            using JsonDocument status = JsonDocument.Parse(args.ApplicationMessage.ConvertPayloadToString());
            online.TrySetResult(status.RootElement.GetProperty("online").GetBoolean());
            return Task.CompletedTask;
        };
        await reconnected.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter($"sim/{fixture.Run.RunId}/fan/status", MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());
        Assert.True(await online.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        await PublishFanCommandAsync(reconnected, fixture, 45);
        await WaitForValueAsync(fixture, 45);
    }

    private static async Task PublishFanCommandAsync(
        IMqttClient client,
        MqttServerFixture fixture,
        double speed)
    {
        await client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic($"sim/{fixture.Run.RunId}/fan/command")
            .WithPayload(JsonSerializer.Serialize(new
            {
                tags = new Dictionary<string, double> { ["speedSetpoint"] = speed },
            }))
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());
    }

    private static async Task WaitForValueAsync(MqttServerFixture fixture, double expected)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (fixture.Engine.TryGetTagValue("fan", "speedSetpoint", out var value) && value == expected)
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"点位 speedSetpoint 没有变成 {expected}");
    }
}
