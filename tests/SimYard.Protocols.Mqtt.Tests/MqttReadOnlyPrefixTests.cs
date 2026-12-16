using MQTTnet;
using MQTTnet.Protocol;

namespace SimYard.Protocols.Mqtt.Tests;

/// <summary>只读主题前缀的测试：服务端直接拒发，不依赖设备端不订阅。</summary>
public sealed class MqttReadOnlyPrefixTests
{
    [Fact]
    public async Task 只读前缀下的发布被拒_其它主题照常送达()
    {
        await using var fixture = new MqttServerFixture(
            "run-ro", null, null, ["sim/run-ro/g248/dev/command"]);

        using IMqttClient observer = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName, fixture.Credentials.Password, "ro-observer");

        List<string> received = [];
        observer.ApplicationMessageReceivedAsync += args =>
        {
            received.Add(args.ApplicationMessage.Topic);
            return Task.CompletedTask;
        };

        await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter("sim/run-ro/g248/dev/command", MqttQualityOfServiceLevel.AtMostOnce)
            .WithTopicFilter("sim/run-ro/g1/dev/command", MqttQualityOfServiceLevel.AtMostOnce)
            .Build());

        // 只读前缀：服务端拒发，订阅方收不到。
        await observer.PublishAsync(Message("sim/run-ro/g248/dev/command"));
        // 普通前缀：照常送达。
        await observer.PublishAsync(Message("sim/run-ro/g1/dev/command"));

        // 订阅到的是自己发的那条；只读主题那条被 Broker 拦下了。
        await Task.Delay(500);
        Assert.DoesNotContain("sim/run-ro/g248/dev/command", received);
        Assert.Contains("sim/run-ro/g1/dev/command", received);
    }

    [Fact]
    public async Task 只读前缀下的遥测与状态照常发布()
    {
        await using var fixture = new MqttServerFixture(
            "run-ro2", null, null, ["sim/run-ro2/g248/dev/command"]);

        using IMqttClient observer = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName, fixture.Credentials.Password, "ro2-observer");

        List<string> received = [];
        observer.ApplicationMessageReceivedAsync += args =>
        {
            received.Add(args.ApplicationMessage.Topic);
            return Task.CompletedTask;
        };

        await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter("sim/run-ro2/g248/dev/telemetry", MqttQualityOfServiceLevel.AtMostOnce)
            .WithTopicFilter("sim/run-ro2/g248/dev/status", MqttQualityOfServiceLevel.AtMostOnce)
            .Build());

        await observer.PublishAsync(Message("sim/run-ro2/g248/dev/telemetry"));
        await observer.PublishAsync(Message("sim/run-ro2/g248/dev/status"));

        await Task.Delay(500);
        Assert.Contains("sim/run-ro2/g248/dev/telemetry", received);
        Assert.Contains("sim/run-ro2/g248/dev/status", received);
    }

    private static MqttApplicationMessage Message(string topic) =>
        new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload("{\"tags\":{\"x\":1}}").Build();
}
