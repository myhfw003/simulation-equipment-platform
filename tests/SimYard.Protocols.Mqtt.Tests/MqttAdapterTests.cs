using System.Text.Json;
using System.Linq;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt.Tests;

/// <summary>MQTT 适配器的行为测试。</summary>
public sealed class MqttAdapterTests
{
    [Fact]
    public async Task 同一组件的两个绑定都能收到变化触发的遥测()
    {
        // 排除周期上报，避免误将定时器送达当作变更路由正确。
        await using MqttServerFixture fixture = new("routes",
            [
                new() { ComponentId = "fan", DeviceId = "east" },
                new() { ComponentId = "fan", DeviceId = "west" },
            ], new MqttAdapterOptions { TelemetryIntervalSeconds = 60 });
        using IMqttClient client = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName, fixture.Credentials.Password, "routes-observer");
        Dictionary<string, TaskCompletionSource<double>> updates = fixture.Run.MqttBindings.ToDictionary(
            binding => binding.ExpandTopic(binding.TelemetryTopicTemplate, fixture.Run.RunId),
            _ => new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously));
        client.ApplicationMessageReceivedAsync += args =>
        {
            using JsonDocument payload = JsonDocument.Parse(args.ApplicationMessage.ConvertPayloadToString());
            updates[args.ApplicationMessage.Topic].TrySetResult(
                payload.RootElement.GetProperty("tags").GetProperty("speedSetpoint").GetDouble());
            return Task.CompletedTask;
        };
        MqttClientSubscribeOptionsBuilder subscription = new();
        foreach (string topic in updates.Keys)
        {
            subscription.WithTopicFilter(topic, MqttQualityOfServiceLevel.AtMostOnce);
        }

        await client.SubscribeAsync(subscription.Build());
        fixture.Run.EnqueueWrite("fan", "speedSetpoint", 45, "test");
        double[] values = await Task.WhenAll(updates.Values.Select(update => update.Task)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new double[] { 45, 45 }, values);
    }

    [Fact]
    public async Task 同设备限定键可以下发并整批生效()
    {
        await using var fixture = new MqttServerFixture();
        using var client = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName, fixture.Credentials.Password, "qualified-controller");
        TaskCompletionSource<bool> committed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Engine.TagChanged += state =>
        {
            if (state.ComponentId == "fan")
            {
                committed.TrySetResult(fixture.Engine.TryGetTagValue("fan", "run", out double run) && run == 1
                    && fixture.Engine.TryGetTagValue("fan", "speedSetpoint", out double speed) && speed == 45);
            }
        };

        await client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic($"sim/{fixture.Run.RunId}/fan/command")
            .WithPayload("""{"tags":{"fan.run":1,"fan.speedSetpoint":45}}""")
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());

        Assert.True(await committed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 正常停机与直接释放均更新离线保留状态且可重复清理(bool disposeDirectly)
    {
        await using var fixture = new MqttServerFixture();
        if (!disposeDirectly)
        {
            await fixture.Adapter.StopAsync(CancellationToken.None);
        }

        await fixture.Adapter.DisposeAsync();
        await fixture.Adapter.DisposeAsync();
        Assert.Equal(0, fixture.Adapter.DeviceCount);

        using var observer = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName, fixture.Credentials.Password, "late-observer");
        TaskCompletionSource<MqttApplicationMessage> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        observer.ApplicationMessageReceivedAsync += args =>
        {
            received.TrySetResult(args.ApplicationMessage);
            return Task.CompletedTask;
        };

        await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter($"sim/{fixture.Run.RunId}/fan/status", MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());

        MqttApplicationMessage state = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(state.Retain);
        using JsonDocument payload = JsonDocument.Parse(state.ConvertPayloadToString());
        Assert.False(payload.RootElement.GetProperty("online").GetBoolean());
    }

    [Fact]
    public async Task 遥测按采样周期发布到遥测主题()
    {
        await using var fixture = new MqttServerFixture();

        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName,
            fixture.Credentials.Password,
            "test-observer");

        client.ApplicationMessageReceivedAsync += args =>
        {
            if (args.ApplicationMessage.Topic.EndsWith("/th/telemetry", StringComparison.Ordinal))
            {
                received.TrySetResult(args.ApplicationMessage.ConvertPayloadToString());
            }

            return Task.CompletedTask;
        };

        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter($"sim/{fixture.Run.RunId}/th/telemetry", MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());

        // 走完一个采样周期（1 秒 = 10 步）。
        for (var i = 0; i < 12; i++)
        {
            fixture.Engine.Advance(1);
            await Task.Delay(20);
        }

        var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

        using var document = JsonDocument.Parse(payload);
        var tags = document.RootElement.GetProperty("tags");

        Assert.True(tags.TryGetProperty("temperature", out var temperature));
        Assert.True(temperature.GetDouble() > 0);
        Assert.True(document.RootElement.TryGetProperty("ts", out _));
    }

    [Fact]
    public async Task 点位不变时也按周期上报遥测()
    {
        await using var fixture = new MqttServerFixture(
            "run-1",
            [new MqttBinding { ComponentId = "fan", DeviceId = "fan" }]);

        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName,
            fixture.Credentials.Password,
            "test-periodic");

        client.ApplicationMessageReceivedAsync += args =>
        {
            if (args.ApplicationMessage.Topic.EndsWith("/fan/telemetry", StringComparison.Ordinal))
            {
                received.TrySetResult(args.ApplicationMessage.ConvertPayloadToString());
            }

            return Task.CompletedTask;
        };

        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter($"sim/{fixture.Run.RunId}/fan/telemetry", MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());

        // 不推进仿真、不改变任何点位，仍应在一个上报周期内收到遥测。
        var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var document = JsonDocument.Parse(payload);
        Assert.True(document.RootElement.GetProperty("tags").TryGetProperty("speedActual", out _));
    }

    [Fact]
    public async Task 命令下发后点位立即生效()
    {
        await using var fixture = new MqttServerFixture();

        using var client = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName,
            fixture.Credentials.Password,
            "test-controller");

        var command = new MqttApplicationMessageBuilder()
            .WithTopic($"sim/{fixture.Run.RunId}/fan/command")
            .WithPayload("""{"tags":{"speedSetpoint":55}}""")
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();

        await client.PublishAsync(command);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (fixture.Engine.TryGetTagValue("fan", "speedSetpoint", out var value) && value == 55)
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.True(fixture.Engine.TryGetTagValue("fan", "speedSetpoint", out var final));
        Assert.Equal(55, final);
    }

    [Fact]
    public async Task 状态主题以保留消息发布在线状态()
    {
        await using var fixture = new MqttServerFixture();

        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName,
            fixture.Credentials.Password,
            "test-status");

        client.ApplicationMessageReceivedAsync += args =>
        {
            if (args.ApplicationMessage.Topic.EndsWith("/th/status", StringComparison.Ordinal))
            {
                received.TrySetResult(args.ApplicationMessage.ConvertPayloadToString());
            }

            return Task.CompletedTask;
        };

        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter($"sim/{fixture.Run.RunId}/th/status", MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());

        var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

        using var document = JsonDocument.Parse(payload);
        Assert.True(document.RootElement.GetProperty("online").GetBoolean());
    }

    [Fact]
    public async Task 同名点位按设备隔离()
    {
        // 风机与加热器都有 run 点位，必须由收到消息的那台设备来解析。
        await using var fixture = new MqttServerFixture(
            "run-1",
            [
                new MqttBinding { ComponentId = "fan", DeviceId = "fan" },
                new MqttBinding { ComponentId = "heater", DeviceId = "heater" },
            ]);

        using var client = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName,
            fixture.Credentials.Password,
            "test-controller");

        await client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic($"sim/{fixture.Run.RunId}/heater/command")
            .WithPayload("""{"tags":{"run":1}}""")
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());

        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (fixture.Engine.TryGetTagValue("heater", "run", out var on) && on == 1)
            {
                break;
            }

            await Task.Delay(50);
        }

        Assert.True(fixture.Engine.TryGetTagValue("heater", "run", out var heaterRun));
        Assert.Equal(1, heaterRun);

        // 风机上同名的点位不受影响。
        Assert.True(fixture.Engine.TryGetTagValue("fan", "run", out var fanRun));
        Assert.Equal(0, fanRun);
    }

    [Fact]
    public async Task 无效凭据被拒绝连接()
    {
        await using var fixture = new MqttServerFixture();

        var factory = new MqttClientFactory();
        var options = factory.CreateClientOptionsBuilder()
            .WithClientId("test-bad-credentials")
            .WithTcpServer("127.0.0.1", fixture.Broker.BoundPort)
            .WithCredentials(fixture.Credentials.UserName, "wrong-password")
            .Build();

        var client = factory.CreateMqttClient();

        // MQTTnet v5 的客户端不抛异常，而是把结果码带回。
        var result = await client.ConnectAsync(options);

        Assert.Equal(MqttClientConnectResultCode.BadUserNameOrPassword, result.ResultCode);
    }

    [Fact]
    public async Task 越权订阅被拒绝()
    {
        await using var fixture = new MqttServerFixture("run-1");

        // 另一个实例的凭据
        var other = fixture.Broker.IssueCredentials("run-2");

        using var client = await fixture.ConnectClientAsync(other.UserName, other.Password, "test-other");

        var result = await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter($"sim/run-1/th/telemetry", MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());

        Assert.NotEmpty(result.Items);
        Assert.Equal(MqttClientSubscribeResultCode.NotAuthorized, result.Items.First().ResultCode);
    }

    [Fact]
    public async Task 越权发布被丢弃()
    {
        await using var fixture = new MqttServerFixture("run-1");

        var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var observer = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName,
            fixture.Credentials.Password,
            "test-observer");

        observer.ApplicationMessageReceivedAsync += args =>
        {
            received.TrySetResult(true);
            return Task.CompletedTask;
        };

        // 订阅一个没有任何设备发布的主题，避免把设备自身的遥测误判为越权消息。
        await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter($"sim/run-1/injected/#", MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());

        var other = fixture.Broker.IssueCredentials("run-2");
        using var attacker = await fixture.ConnectClientAsync(other.UserName, other.Password, "test-attacker");

        await attacker.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic($"sim/run-1/injected/telemetry")
            .WithPayload("""{"tags":{"temperature":999}}""")
            .Build());

        var delivered = await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(3)));

        Assert.NotSame(received.Task, delivered);
    }

    [Fact]
    public async Task 停止实例会断开它的MQTT会话()
    {
        await using var fixture = new MqttServerFixture("run-1");

        var other = fixture.Broker.IssueCredentials("run-2");
        using var observer = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName, fixture.Credentials.Password, "stopped-observer");
        using var bystander = await fixture.ConnectClientAsync(
            other.UserName, other.Password, "kept-bystander");

        TaskCompletionSource<bool> disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> bystanderDisconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        observer.DisconnectedAsync += _ =>
        {
            disconnected.TrySetResult(true);
            return Task.CompletedTask;
        };
        bystander.DisconnectedAsync += _ =>
        {
            bystanderDisconnected.TrySetResult(true);
            return Task.CompletedTask;
        };

        // 凭据先撤销，再断开：顺序反了的话，客户端会在断线前又被拒一次。
        fixture.Broker.RevokeCredentials("run-1");
        await fixture.Broker.DisconnectClientsAsync("run-1");

        var closed = await Task.WhenAny(disconnected.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(disconnected.Task, closed);

        // 别的实例的会话不受影响。
        Assert.False(bystanderDisconnected.Task.IsCompleted);
    }
}
