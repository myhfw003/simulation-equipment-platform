using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using Modbus.Device;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Host.Simulation;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;
using SimYard.Protocols.Mqtt;
using SimYard.Scenes;

namespace SimYard.Host.IntegrationTests;

/// <summary>仅使用本测试创建的回环从站和 Broker，不启动 Web 宿主或数据库。</summary>
public sealed class WiringSheetTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task 同一份学生程序按两版接线单读取三支探头且两协议对应同一逻辑点()
    {
        Dictionary<string, double> first = await ReadLessonAsync(false);
        Dictionary<string, double> second = await ReadLessonAsync(true);

        Assert.Equal(3, first.Count);
        Assert.Equal(3, second.Count);
        Assert.NotEqual(first["th2.temperature"], first["th3.temperature"]);
        foreach ((string id, double value) in first)
        {
            Assert.Equal(value, second[id]);
        }
    }

    private static async Task<Dictionary<string, double>> ReadLessonAsync(bool swap)
    {
        SceneTemplate template = GreenhouseTemplate.CreateTeachingLesson(swapProbeAddresses: swap);
        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(template);
        scene.Engine.Advance(50); // 两个协议读取同一静止的有效采样窗口，消除接入时差。
        await using MqttBroker broker = new(new MqttBrokerOptions { BoundAddress = IPAddress.Loopback, Port = 0 });
        await broker.StartAsync();
        string runId = swap ? "lesson-b" : "lesson-a";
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
        await server.StartAsync(context, CancellationToken.None);
        await using MqttAdapter adapter = new();
        await adapter.StartAsync(context, CancellationToken.None);

        WiringSheet sheet = WiringSheet.From(context, 42, "synthetic-snapshot");
        string json = JsonSerializer.Serialize(sheet, WebJson);
        WiringSheet exported = JsonSerializer.Deserialize<WiringSheet>(json, WebJson)!;
        Assert.Equal(7, exported.Rows.Count);
        Assert.Equal(7, exported.Rows.Select(row => row.PointId).Distinct().Count());
        List<Dictionary<string, string>> csv = ParseCsv(sheet.ToCsv());
        Assert.Equal(exported.Rows.Select(row => row.PointId), csv.Select(row => row["pointId"]));
        foreach ((WiringPoint row, Dictionary<string, string> cells) in exported.Rows.Zip(csv))
        {
            ModbusMapping register = Assert.Single(row.Modbus);
            MqttMapping topic = Assert.Single(row.Mqtt);
            Assert.Equal(register.Offset.ToString(CultureInfo.InvariantCulture), cells["offset"]);
            Assert.Equal(register.DisplayAddress.ToString(CultureInfo.InvariantCulture), cells["displayAddress"]);
            Assert.Equal(register.Scale.ToString(CultureInfo.InvariantCulture), cells["scale"]);
            Assert.Equal(topic.TelemetryTopic, cells["telemetryTopic"]);
            Assert.Equal(topic.CommandTopic ?? string.Empty, cells["commandTopic"]);
            Assert.Equal(topic.Field, cells["field"]);
        }

        Assert.Equal(swap ? 40006 : 40005, exported.Rows.Single(r => r.PointId == "th2.temperature").Modbus.Single().DisplayAddress);
        Assert.Equal(swap ? 40005 : 40006, exported.Rows.Single(r => r.PointId == "th3.temperature").Modbus.Single().DisplayAddress);

        using TcpClient socket = new();
        await socket.ConnectAsync(IPAddress.Loopback, server.BoundPort!.Value);
        using ModbusIpMaster master = ModbusIpMaster.CreateIp(socket);
        MqttClientFactory factory = new();
        using IMqttClient observer = factory.CreateMqttClient();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        await observer.ConnectAsync(factory.CreateClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", broker.BoundPort)
            .WithClientId("lesson-observer")
            .WithCredentials(credentials.UserName, credentials.Password)
            .Build(), timeout.Token);

        Dictionary<string, double> readings = [];
        foreach (WiringPoint row in exported.Rows.Where(row => row.TagName == "temperature"))
        {
            ModbusMapping register = Assert.Single(row.Modbus);
            MqttMapping topic = Assert.Single(row.Mqtt);
            Assert.Equal("Int16", row.DataType);
            Assert.Equal("℃", row.Unit);
            Assert.Equal("HoldingRegister", register.Area);
            Assert.Equal(register.Offset + 40001, register.DisplayAddress);
            Assert.False(register.Writable);
            Assert.Null(topic.CommandTopic);
            ushort[] words = master.ReadHoldingRegisters((byte)register.UnitId, (ushort)register.Offset, (ushort)register.WordCount);
            double value = (short)Assert.Single(words) * register.Scale + register.ValueOffset;
            TaskCompletionSource<double> next = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task Receive(MqttApplicationMessageReceivedEventArgs args)
            {
                if (args.ApplicationMessage.Topic == topic.TelemetryTopic)
                {
                    using JsonDocument payload = JsonDocument.Parse(args.ApplicationMessage.ConvertPayloadToString());
                    next.TrySetResult(payload.RootElement.GetProperty("tags").GetProperty(topic.Field).GetDouble());
                }

                return Task.CompletedTask;
            }

            observer.ApplicationMessageReceivedAsync += Receive;
            await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter(topic.TelemetryTopic, MqttQualityOfServiceLevel.AtMostOnce).Build(), timeout.Token);
            double reported = await next.Task.WaitAsync(timeout.Token);
            observer.ApplicationMessageReceivedAsync -= Receive;
            Assert.True(context.Engine.TryGetTagValue(row.DeviceId, row.TagName, out double expected));
            Assert.Equal(Math.Round(expected, 4), reported);
            Assert.InRange(Math.Abs(reported - value), 0, register.Scale / 2 + 0.00005);
            readings.Add(row.PointId, value);
        }

        return readings;
    }

    [Fact]
    public void 多重映射按点位排序且不输出凭据或组合出额外绑定()
    {
        SceneTemplate template = GreenhouseTemplate.CreateTeachingLesson();
        template.Bindings.Add(new() { Component = "th", Tag = "temperature", Area = "input", Address = 23, Base = 0 });
        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(template);
        MqttBinding binding = new()
        {
            ComponentId = "th", DeviceId = "north",
            TelemetryTopicTemplate = "sim/{run}/bus/{device}/sample",
        };
        MqttBinding[] mqtt = [binding, binding with { DeviceId = "east" }, new() { ComponentId = "fan", DeviceId = "fan" }];
        WiringSheet Build(bool reverse) => WiringSheet.From(new RunContext
        {
            RunId = "export",
            Engine = scene.Engine,
            RegisterBindings = reverse ? scene.RegisterBindings.Reverse().ToArray() : scene.RegisterBindings,
            MqttBindings = reverse ? mqtt.Reverse().ToArray() : mqtt,
            ConnectionInfo = new RunConnectionInfo
            {
                UnitId = 7, MqttUserName = "synthetic-user-marker", MqttPassword = "synthetic-private-marker",
            },
        }, 18, "lesson-v1");

        WiringSheet sheet = Build(false);
        string json = JsonSerializer.Serialize(sheet, WebJson);
        byte[] csv = sheet.ToCsv();
        Assert.Equal(json, JsonSerializer.Serialize(Build(true), WebJson));
        Assert.Equal(csv, Build(true).ToCsv());
        Assert.Contains("\"snapshotHash\":\"lesson-v1\"", json);
        Assert.Contains("\"lessonId\":18", json);
        foreach (string output in new[] { json, Encoding.UTF8.GetString(csv) })
        {
            Assert.DoesNotContain("synthetic-", output);
            Assert.DoesNotContain("password", output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("token", output, StringComparison.OrdinalIgnoreCase);
        }

        WiringPoint th = sheet.Rows.Single(row => row.PointId == "th.temperature");
        Assert.Equal(2, th.Modbus.Count);
        Assert.Equal(30023, th.Modbus[0].DisplayAddress);
        Assert.Equal(23, th.Modbus[0].Offset);
        Assert.Equal(7, th.Modbus[0].UnitId);
        Assert.Equal("sim/export/bus/east/sample", th.Mqtt[0].TelemetryTopic);
        Assert.Equal("temperature", th.Mqtt[0].Field);
        Assert.Equal(2, ParseCsv(csv).Count(row => row["pointId"] == th.PointId));
        WiringPoint fan = sheet.Rows.Single(row => row.PointId == "fan.run");
        Assert.True(Assert.Single(fan.Modbus).Writable);
        Assert.Equal("sim/export/fan/command", Assert.Single(fan.Mqtt).CommandTopic);
        Assert.Empty(sheet.Rows.Single(row => row.DeviceId == "th2").Mqtt);
    }

    [Fact]
    public void 未绑定的点位保留逻辑标识且不补造协议地址()
    {
        SceneTemplate template = GreenhouseTemplate.CreateTeachingLesson();
        template.Bindings.Clear();
        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(template);
        WiringSheet sheet = WiringSheet.From(new RunContext
        {
            RunId = "offline", Engine = scene.Engine,
            RegisterBindings = scene.RegisterBindings, ConnectionInfo = new RunConnectionInfo(),
        });

        Assert.Equal(7, sheet.Rows.Count);
        Assert.All(sheet.Rows, row => { Assert.Empty(row.Modbus); Assert.Empty(row.Mqtt); });
        List<Dictionary<string, string>> csv = ParseCsv(sheet.ToCsv());
        Assert.Equal(sheet.Rows.Count, csv.Count);
        Assert.All(csv, row =>
        {
            Assert.Equal(row["deviceId"] + "." + row["tagName"], row["pointId"]);
            Assert.Empty(row["offset"]);
            Assert.Empty(row["telemetryTopic"]);
        });
    }

    [Fact]
    public void 表格保留中文逗号引号和换行且文本保护不影响负数和小数()
    {
        WiringPoint row = new("west", "west.temperature", "temperature", "西侧,\"风口\"\r\n探头", "℃",
            "Int16", "Read", [new(1, "HoldingRegister", 40001, 1, 0, 1, "ABCD", 0.1, -2.5, false)], []);
        WiringSheet sheet = new(1, "export", null, null, [row, row with { DisplayName = " -1 层西侧" }]);
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            byte[] csv = sheet.ToCsv();
            Assert.True(csv.AsSpan().StartsWith(Encoding.UTF8.Preamble));
            List<Dictionary<string, string>> parsed = ParseCsv(csv);
            Assert.Equal(row.DisplayName, parsed[0]["displayName"]);
            Assert.Equal("0.1", parsed[0]["scale"]);
            Assert.Equal("-2.5", parsed[0]["valueOffset"]);
            Assert.Equal("' -1 层西侧", parsed[1]["displayName"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static List<Dictionary<string, string>> ParseCsv(byte[] csv)
    {
        using TextFieldParser parser = new(new MemoryStream(csv), Encoding.UTF8) { TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        string[] names = parser.ReadFields()!;
        List<Dictionary<string, string>> result = [];
        while (!parser.EndOfData)
        {
            string[] fields = parser.ReadFields()!;
            Assert.Equal(names.Length, fields.Length);
            result.Add(names.Zip(fields).ToDictionary(pair => pair.First, pair => pair.Second));
        }

        return result;
    }
}
