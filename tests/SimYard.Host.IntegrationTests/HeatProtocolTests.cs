using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Modbus.Device;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Host.Simulation;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;
using SimYard.Protocols.Mqtt;
using SimYard.Scenes;

namespace SimYard.Host.IntegrationTests;

/// <summary>以接线单接入测试自建的回环从站和 Broker，仿真手动步进，两个客户端始终保持连接。</summary>
public sealed class HeatProtocolTests
{
    [Fact]
    public async Task 温感停测时双协议保留最后读数且能区分预热坏质量和恢复()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        CancellationToken token = timeout.Token;
        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(GreenhouseTemplate.CreateHeatLesson());
        await using MqttBroker broker = new(new MqttBrokerOptions { BoundAddress = IPAddress.Loopback, Port = 0 });
        await broker.StartAsync(token);
        const string runId = "heat-protocol";
        MqttCredentials credentials = broker.IssueCredentials(runId);
        RunContext context = new()
        {
            RunId = runId,
            Engine = scene.Engine,
            RegisterBindings = scene.RegisterBindings,
            MqttBindings = scene.Engine.Snapshot().Select(state => state.ComponentId).Distinct()
                .Select(id => new MqttBinding { ComponentId = id, DeviceId = id }).ToArray(),
            ConnectionInfo = new RunConnectionInfo
            {
                Host = "127.0.0.1", Port = 0, MqttHost = "127.0.0.1", MqttPort = broker.BoundPort,
                MqttUserName = credentials.UserName, MqttPassword = credentials.Password,
                MqttTopicPrefix = credentials.TopicPrefix,
            },
        };
        await using ModbusTcpAdapter server = new(new ModbusTcpOptions { BoundAddress = IPAddress.Loopback });
        await server.StartAsync(context, token);
        await using MqttAdapter adapter = new();
        await adapter.StartAsync(context, token);

        WiringSheet sheet = WiringSheet.From(context);
        WiringPoint sensor = sheet.Rows.Single(row => row.PointId == "th2.temperature");
        WiringPoint code = sheet.Rows.Single(row => row.PointId == "th2.quality");
        ModbusMapping temperature = Assert.Single(sensor.Modbus);
        ModbusMapping quality = Assert.Single(code.Modbus);
        MqttMapping telemetry = Assert.Single(sensor.Mqtt);
        MqttMapping flag = Assert.Single(code.Mqtt);
        Assert.Equal(("UInt16", "Read", "HoldingRegister", 40007, 6, 1d, 0d),
            (code.DataType, code.Access, quality.Area, quality.DisplayAddress, quality.Offset, quality.Scale, quality.ValueOffset));
        Assert.False(quality.Writable);
        Assert.Null(flag.CommandTopic);
        Assert.Equal(4, temperature.Offset);
        Assert.Equal(temperature.UnitId, quality.UnitId);
        Assert.Equal(telemetry.TelemetryTopic, flag.TelemetryTopic);
        Assert.Equal("quality", flag.Field);

        using TcpClient socket = new();
        await socket.ConnectAsync(IPAddress.Loopback, server.BoundPort!.Value, token);
        using ModbusIpMaster master = ModbusIpMaster.CreateIp(socket);
        master.Transport.ReadTimeout = 3000;
        master.Transport.Retries = 0;
        MqttClientFactory factory = new();
        using IMqttClient observer = factory.CreateMqttClient();
        Channel<string> samples = Channel.CreateUnbounded<string>();
        TaskCompletionSource<bool> online = new(TaskCreationOptions.RunContinuationsAsynchronously);
        observer.ApplicationMessageReceivedAsync += args =>
        {
            MqttApplicationMessage message = args.ApplicationMessage;
            if (message.Topic == telemetry.TelemetryTopic)
            {
                samples.Writer.TryWrite(message.ConvertPayloadToString());
            }
            else if (message.Retain)
            {
                using JsonDocument status = JsonDocument.Parse(message.ConvertPayloadToString());
                online.TrySetResult(status.RootElement.GetProperty("online").GetBoolean());
            }

            return Task.CompletedTask;
        };
        await observer.ConnectAsync(factory.CreateClientOptionsBuilder().WithTcpServer("127.0.0.1", broker.BoundPort)
            .WithClientId("heat-observer").WithCredentials(credentials.UserName, credentials.Password).Build(), token);
        await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(telemetry.TelemetryTopic, MqttQualityOfServiceLevel.AtMostOnce).Build(), token);

        async Task<TagState> CheckAsync(int step, int expectedCode, TagQuality expectedQuality)
        {
            scene.Engine.Advance(step - (int)scene.Engine.StepCount);
            TagState state = scene.Engine.Snapshot(sensor.DeviceId).Single(s => s.TagName == sensor.TagName);
            Assert.Equal(expectedQuality, state.Quality);
            // 40005~40007 同一帧，读数和质量不可来自不同步。
            ushort[] words = master.ReadHoldingRegisters((byte)temperature.UnitId, (ushort)temperature.Offset,
                (ushort)(quality.Offset - temperature.Offset + 1));
            Assert.Equal(expectedCode, words[^1]);
            double reading = (short)words[0] * temperature.Scale + temperature.ValueOffset;
            Assert.InRange(Math.Abs(reading - state.Value), 0, temperature.Scale / 2 + 1e-9);

            // 加速步进期间可能已有上一采样在途，等待当前冻结窗口的遥测，不把发布时间当作采样时间。
            while (true)
            {
                using JsonDocument payload = JsonDocument.Parse(await samples.Reader.ReadAsync(token));
                JsonElement root = payload.RootElement;
                JsonElement tags = root.GetProperty("tags");
                double reported = tags.GetProperty(telemetry.Field).GetDouble();
                if (tags.GetProperty(flag.Field).GetInt32() != expectedCode || reported != Math.Round(state.Value, 4))
                {
                    continue;
                }

                string? label = root.TryGetProperty("quality", out JsonElement map)
                    && map.TryGetProperty(telemetry.Field, out JsonElement item) ? item.GetString() : null;
                Assert.Equal(expectedQuality == TagQuality.Good ? null : expectedQuality.ToString().ToLowerInvariant(), label);
                Assert.InRange(Math.Abs(reported - reading), 0, temperature.Scale / 2 + 0.00005);
                return state;
            }
        }

        await CheckAsync(0, 2, TagQuality.Uncertain);
        TagState last = await CheckAsync(449, 0, TagQuality.Good);
        TagState stale = await CheckAsync(450, 1, TagQuality.Bad);
        Assert.Equal(last with { Quality = TagQuality.Bad }, stale);
        // 采样失效不等于 MQTT 断线，晚订阅者仍应看到在线保留消息。
        MqttBinding binding = context.MqttBindings.Single(b => b.DeviceId == telemetry.DeviceId);
        await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(binding.ExpandTopic(binding.StatusTopicTemplate, runId), MqttQualityOfServiceLevel.AtLeastOnce)
            .Build(), token);
        Assert.True(await online.Task.WaitAsync(token));
        Assert.Equal(stale, await CheckAsync(649, 1, TagQuality.Bad));
        TagState recovered = await CheckAsync(650, 0, TagQuality.Good);
        Assert.True(recovered.Timestamp > last.Timestamp);
    }
}
