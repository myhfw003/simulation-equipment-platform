using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>协议调试：Modbus 读取预览与 MQTT 遥测样例。</summary>
public sealed class ProtocolDebugTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public ProtocolDebugTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 预览读保持寄存器_帧长与功能码正确且能解码出点位()
    {
        string owner = await _factory.ImportStudentAsync("读帧预览的同学");
        using HttpClient user = await _factory.LoginAsync(owner, "student123");
        RunDetail run = await _factory.CreateRunAsync(user, "预览用实例", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ]);

        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/runs/{run.Id}/debug/modbus-read",
            new ModbusPreviewRequest("holding", 0, 2));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        ModbusPreviewDto? preview = await response.Content.ReadFromJsonAsync<ModbusPreviewDto>();
        Assert.NotNull(preview);

        Assert.True(preview.Ok);
        Assert.Equal(3, preview.FunctionCode);
        // 站号由网关分配（1–247），以 connection-info 为准。
        ConnectionInfoDto info = (await user.GetFromJsonAsync<ConnectionInfoDto>($"/api/runs/{run.Id}/connection-info"))!;
        Assert.Equal(info.UnitId, preview.UnitId);
        Assert.InRange(info.UnitId, 1, 247);
        Assert.Equal(0, preview.StartAddress);
        Assert.Equal(2, preview.Quantity);
        Assert.Equal(2, preview.Words.Count);

        // 请求帧：MBAP 头 7 字节 + PDU 5 字节 = 12 字节 = 24 个十六进制字符。
        Assert.Equal(24, preview.Tx.Length);
        Assert.StartsWith("000100000006", preview.Tx, StringComparison.Ordinal);
        Assert.EndsWith("0300000002", preview.Tx, StringComparison.Ordinal);
        // 响应帧：MBAP 头 7 字节 + PDU 2 + 4 字节 = 13 字节 = 26 个十六进制字符。
        Assert.Equal(26, preview.Rx.Length);
        Assert.Contains("03" + "04", preview.Rx, StringComparison.Ordinal);

        // 温湿度两个点位都解出来了。
        Assert.Equal(2, preview.Values.Count);
        ModbusPreviewValueDto temperature = preview.Values.Single(value => value.TagName == "temperature");
        ModbusPreviewValueDto humidity = preview.Values.Single(value => value.TagName == "humidity");
        Assert.Equal(40001, temperature.DisplayAddress);
        Assert.Equal(40002, humidity.DisplayAddress);
        Assert.Equal("Int16", temperature.DataType);
        Assert.Equal("UInt16", humidity.DataType);
        // 工程值 = 原始值 × 0.1。
        Assert.Equal(temperature.RawValue * 0.1, temperature.Value, 6);
    }

    [Fact]
    public async Task 预览读线圈_返回01帧并按位取()
    {
        string owner = await _factory.ImportStudentAsync("线圈预览的同学");
        using HttpClient user = await _factory.LoginAsync(owner, "student123");
        RunDetail run = await _factory.CreateRunAsync(user, "线圈预览实例", [
            new SceneDeviceItemDto("Fan", 1),
        ]);

        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/runs/{run.Id}/debug/modbus-read",
            new ModbusPreviewRequest("coil", 0, 1));
        ModbusPreviewDto? preview = await response.Content.ReadFromJsonAsync<ModbusPreviewDto>();
        Assert.NotNull(preview);
        Assert.True(preview.Ok);
        Assert.Equal(1, preview.FunctionCode);
        int unit = preview.UnitId;
        Assert.InRange(unit, 1, 247);
        // 请求：事务号 0001、长度 0006、站号、功能码 01、起始 0000、数量 0001。
        Assert.Equal($"000100000006{unit:X2}0100000001", preview.Tx);
        // 响应：事务号 0001、长度 0004、站号、功能码 01、字节数 01、数据字节 0x00（风机 run 初始为 0）。
        Assert.Equal($"000100000004{unit:X2}010100", preview.Rx);
        Assert.Single(preview.Values);
        Assert.Equal("run", preview.Values[0].TagName);
    }

    [Fact]
    public async Task 读到没有映射的地址按协议报非法数据地址()
    {
        string owner = await _factory.ImportStudentAsync("越界预览的同学");
        using HttpClient user = await _factory.LoginAsync(owner, "student123");
        RunDetail run = await _factory.CreateRunAsync(user, "越界预览实例", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ]);

        // 温湿度只占 0–1 两个地址。从 0 读 4 个，第三个地址没映射。
        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/runs/{run.Id}/debug/modbus-read",
            new ModbusPreviewRequest("holding", 0, 4));
        ModbusPreviewDto? preview = await response.Content.ReadFromJsonAsync<ModbusPreviewDto>();
        Assert.NotNull(preview);
        Assert.False(preview.Ok);
        Assert.Contains("非法数据地址", preview.Error, StringComparison.Ordinal);
        // 异常响应帧：功能码 | 0x80，异常码 02（非法数据地址）。
        Assert.EndsWith("8302", preview.Rx, StringComparison.Ordinal);
        Assert.Empty(preview.Words);
    }

    [Fact]
    public async Task 预览要求登录且只能看自己的实例()
    {
        string ownerName = await _factory.ImportStudentAsync("预览实例的主人");
        using HttpClient owner = await _factory.LoginAsync(ownerName, "student123");
        RunDetail run = await _factory.CreateRunAsync(owner, "私有实例", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ]);

        string other = await _factory.ImportStudentAsync("看不了的人");
        using HttpClient stranger = await _factory.LoginAsync(other, "student123");

        using HttpResponseMessage denied = await stranger.PostAsJsonAsync(
            $"/api/runs/{run.Id}/debug/modbus-read",
            new ModbusPreviewRequest("holding", 0, 2));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task 预览读到的就是当前值_写入后预览跟着变()
    {
        string owner = await _factory.ImportStudentAsync("预览写读的同学");
        using HttpClient user = await _factory.LoginAsync(owner, "student123");
        RunDetail run = await _factory.CreateRunAsync(user, "读写预览实例", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
            new SceneDeviceItemDto("Fan", 1),
        ]);

        // 清单顺序：温湿度占 40001–40002，风机占 40003–40004。先读一次。
        using HttpResponseMessage before = await user.PostAsJsonAsync(
            $"/api/runs/{run.Id}/debug/modbus-read",
            new ModbusPreviewRequest("holding", 0, 4));
        ModbusPreviewDto? first = await before.Content.ReadFromJsonAsync<ModbusPreviewDto>();
        Assert.NotNull(first);
        Assert.True(first.Ok);
        ModbusPreviewValueDto setpoint = first.Values.Single(value => value.TagName == "speedSetpoint");
        Assert.Equal(40003, setpoint.DisplayAddress);

        // 写风机转速 42，再读：预览看到的已经是 42。
        using HttpResponseMessage write = await user.PostAsJsonAsync(
            $"/api/runs/{run.Id}/tags/fan/speedSetpoint/write", new { value = 42 });
        Assert.Equal(HttpStatusCode.OK, write.StatusCode);

        using HttpResponseMessage after = await user.PostAsJsonAsync(
            $"/api/runs/{run.Id}/debug/modbus-read",
            new ModbusPreviewRequest("holding", 2, 2));
        ModbusPreviewDto? second = await after.Content.ReadFromJsonAsync<ModbusPreviewDto>();
        Assert.NotNull(second);
        Assert.True(second.Ok);
        ModbusPreviewValueDto updated = second.Values.Single(value => value.TagName == "speedSetpoint");
        Assert.Equal(42, updated.RawValue);
        Assert.Equal(42, updated.Value);
    }

    [Fact]
    public async Task MQTT样例给出主题与当前载荷()
    {
        string owner = await _factory.ImportStudentAsync("MQTT样例的同学");
        using HttpClient user = await _factory.LoginAsync(owner, "student123");
        RunDetail run = await _factory.CreateRunAsync(user, "MQTT 样例实例", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ]);

        using HttpResponseMessage response = await user.GetAsync(
            $"/api/runs/{run.Id}/debug/mqtt-sample?device=th");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        MqttSampleDto? sample = await response.Content.ReadFromJsonAsync<MqttSampleDto>();
        Assert.NotNull(sample);

        Assert.Equal("th", sample.ComponentId);
        ConnectionInfoDto info = (await user.GetFromJsonAsync<ConnectionInfoDto>($"/api/runs/{run.Id}/connection-info"))!;
        Assert.Equal(info.UnitId, sample.GroupId);
        Assert.True(sample.Writable);
        Assert.Contains("th", sample.TelemetryTopic, StringComparison.Ordinal);
        Assert.Contains("telemetry", sample.TelemetryTopic, StringComparison.Ordinal);
        Assert.Equal(1, sample.Writable ? 1 : 0);
        Assert.NotNull(sample.CommandTopic);
        Assert.Contains("status", sample.StatusTopic, StringComparison.Ordinal);

    }

    [Fact]
    public async Task MQTT样例对不存在的设备返回NotFound()
    {
        string owner = await _factory.ImportStudentAsync("无此设备的同学");
        using HttpClient user = await _factory.LoginAsync(owner, "student123");
        RunDetail run = await _factory.CreateRunAsync(user, "无此设备实例", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ]);

        using HttpResponseMessage response = await user.GetAsync($"/api/runs/{run.Id}/debug/mqtt-sample?device=nope");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
