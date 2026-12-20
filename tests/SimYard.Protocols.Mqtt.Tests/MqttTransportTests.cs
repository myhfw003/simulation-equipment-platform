using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt.Tests;

/// <summary>设备侧连接方式：每个实例一条连接、服务端注入。</summary>
public sealed class MqttTransportTests
{
    private static async Task<Dictionary<string, JsonElement>> CollectTelemetryAsync(
        MqttServerFixture fixture, IMqttClient client, TaskCompletionSource<bool>[] firstMessages, int count)
    {
        Dictionary<string, JsonElement> messages = new(StringComparer.Ordinal);
        client.ApplicationMessageReceivedAsync += args =>
        {
            string topic = args.ApplicationMessage.Topic;
            using JsonDocument payload = JsonDocument.Parse(args.ApplicationMessage.ConvertPayloadToString());
            messages[topic] = payload.RootElement.Clone();
            foreach (TaskCompletionSource<bool> first in firstMessages)
            {
                first.TrySetResult(true);
            }

            return Task.CompletedTask;
        };
        MqttClientSubscribeOptionsBuilder subscription = new();
        foreach (MqttBinding binding in fixture.Run.MqttBindings)
        {
            subscription.WithTopicFilter(binding.ExpandTopic(binding.TelemetryTopicTemplate, fixture.Run.RunId),
                MqttQualityOfServiceLevel.AtMostOnce);
        }

        await client.SubscribeAsync(subscription.Build());
        return messages;
    }

    [Fact]
    public async Task 每实例一条连接_两台设备都在线且命令按主题路由()
    {
        await using MqttServerFixture fixture = new("single", options: new MqttAdapterOptions
        {
            Transport = MqttDeviceTransport.ClientSingle,
            TelemetryIntervalSeconds = 0.5,
        });

        // 设备侧只占一条连接（两台设备共用），不随设备数增长到两条。
        Assert.Equal(1, fixture.Adapter.DeviceCount);
        Assert.Equal(1, fixture.Broker.ConnectedClientCount);

        TaskCompletionSource<bool> online = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IMqttClient client = await fixture.ConnectClientAsync(
            fixture.Credentials.UserName, fixture.Credentials.Password, "single-observer");
        client.ApplicationMessageReceivedAsync += args =>
        {
            using JsonDocument document = JsonDocument.Parse(args.ApplicationMessage.ConvertPayloadToString());
            if (args.ApplicationMessage.Topic.EndsWith("/fan/status", StringComparison.Ordinal)
                && document.RootElement.GetProperty("online").GetBoolean())
            {
                online.TrySetResult(true);
            }

            return Task.CompletedTask;
        };
        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter("sim/single/th/status", MqttQualityOfServiceLevel.AtLeastOnce)
            .WithTopicFilter("sim/single/fan/status", MqttQualityOfServiceLevel.AtLeastOnce)
            .Build());
        Assert.True(await online.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        // 单连接承担了全部设备：发往风机命令主题的写入生效。
        await client.PublishStringAsync("sim/single/fan/command", "{\"tags\":{\"run\":1,\"speedSetpoint\":80}}",
            MqttQualityOfServiceLevel.AtLeastOnce);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline
            && !(fixture.Engine.TryGetTagValue("fan", "run", out double run) && run == 1
                && fixture.Engine.TryGetTagValue("fan", "speedSetpoint", out double speed) && speed == 80))
        {
            await Task.Delay(50);
        }

        Assert.True(fixture.Engine.TryGetTagValue("fan", "run", out double fanRun));
        Assert.True(fixture.Engine.TryGetTagValue("fan", "speedSetpoint", out double setpoint));
        Assert.Equal(1, fanRun);
        Assert.Equal(80, setpoint);
    }

    [Fact]
    public async Task 服务端注入_无设备连接_观察者收遥测与在线状态_命令生效_停止后发离线()
    {
        MqttBroker broker = new(new MqttBrokerOptions { Port = 0, BoundAddress = System.Net.IPAddress.Loopback });
        await broker.StartAsync();
        try
        {
            var scene = SimYard.Scenes.GreenhouseTemplate.CreateBuilder().Build(SimYard.Scenes.GreenhouseTemplate.CreateDefault());
            MqttCredentials credentials = broker.IssueCredentials("inject");
            var run = new RunContext
            {
                RunId = "inject",
                Engine = scene.Engine,
                ConnectionInfo = new RunConnectionInfo
                {
                    Host = "127.0.0.1",
                    MqttHost = "127.0.0.1",
                    MqttPort = broker.BoundPort,
                    MqttUserName = credentials.UserName,
                    MqttPassword = credentials.Password,
                    MqttTopicPrefix = credentials.TopicPrefix,
                },
                MqttBindings =
                [
                    new MqttBinding { ComponentId = "th", DeviceId = "th" },
                    new MqttBinding { ComponentId = "fan", DeviceId = "fan" },
                ],
            };
            MqttAdapter adapter = new(new MqttAdapterOptions
            {
                Transport = MqttDeviceTransport.ServerInject,
                Injector = new BrokerInjector(broker),
                TelemetryIntervalSeconds = 0.3,
            });
            await adapter.StartAsync(run, CancellationToken.None);

            // 适配器不建连接，也不登记命令接收目标时命令没有设备可收。
            Assert.Equal(0, broker.ConnectedClientCount);
            Assert.True(adapter.DeviceCount == 0);

            int commands = 0;
            broker.SetCommandSink("inject", (topic, payload) =>
            {
                if (topic != "sim/inject/fan/command")
                {
                    return false;
                }

                using JsonDocument document = JsonDocument.Parse(payload);
                run.Engine.TryWriteBatch([new TagWriteCommand("fan", "speedSetpoint", document.RootElement.GetProperty("tags").GetProperty("speedSetpoint").GetDouble(), "mqtt")]);
                Interlocked.Increment(ref commands);
                return true;
            });

            var factory = new MqttClientFactory();
            using IMqttClient observer = factory.CreateMqttClient();
            TaskCompletionSource<bool> statusOnline = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<string> telemetry = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> statusOffline = new(TaskCreationOptions.RunContinuationsAsynchronously);
            observer.ApplicationMessageReceivedAsync += args =>
            {
                string topic = args.ApplicationMessage.Topic;
                if (topic == "sim/inject/th/status")
                {
                    using JsonDocument doc = JsonDocument.Parse(args.ApplicationMessage.ConvertPayloadToString());
                    (doc.RootElement.GetProperty("online").GetBoolean() ? statusOnline : statusOffline).TrySetResult(true);
                }
                else if (topic == "sim/inject/th/telemetry")
                {
                    telemetry.TrySetResult(args.ApplicationMessage.ConvertPayloadToString());
                }

                return Task.CompletedTask;
            };
            await observer.ConnectAsync(factory.CreateClientOptionsBuilder()
                .WithClientId("inject-observer")
                .WithTcpServer("127.0.0.1", broker.BoundPort)
                .WithCredentials(credentials.UserName, credentials.Password)
                .Build());
            await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter("sim/inject/th/status", MqttQualityOfServiceLevel.AtLeastOnce)
                .WithTopicFilter("sim/inject/th/telemetry", MqttQualityOfServiceLevel.AtMostOnce)
                .Build());

            Assert.True(await statusOnline.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            string payload = await telemetry.Task;
            using (JsonDocument document = JsonDocument.Parse(payload))
            {
                Assert.True(document.RootElement.GetProperty("tags").TryGetProperty("temperature", out _));
            }

            await observer.PublishStringAsync("sim/inject/fan/command", "{\"tags\":{\"speedSetpoint\":66}}",
                MqttQualityOfServiceLevel.AtLeastOnce);
            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref commands) == 0 && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(50);
            }

            Assert.Equal(1, Volatile.Read(ref commands));
            Assert.True(run.Engine.TryGetTagValue("fan", "speedSetpoint", out double speed));
            Assert.Equal(66, speed);

            await adapter.StopAsync(CancellationToken.None);
            Assert.True(await statusOffline.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            await observer.DisconnectAsync();
            await adapter.DisposeAsync();
        }
        finally
        {
            await broker.DisposeAsync();
        }
    }

    private sealed class BrokerInjector(MqttBroker broker) : MqttServerInjector
    {
        public bool TryInject(string topic, string payload, int qos, bool retain) =>
            broker.TryInject(topic, payload, qos, retain);
    }
}
