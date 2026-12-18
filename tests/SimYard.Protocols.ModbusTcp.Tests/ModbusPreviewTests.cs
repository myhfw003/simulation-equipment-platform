using System.Buffers.Binary;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>Modbus 读取预览：帧与真从站一致，解码与编码对称。</summary>
public sealed class ModbusPreviewTests
{
    private static RunContext Context()
    {
        var engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        engine.Add(new TestDevice());
        return new RunContext
        {
            RunId = "preview-run",
            Engine = engine,
            ConnectionInfo = new RunConnectionInfo { Host = "127.0.0.1", Port = 502, UnitId = 1 },
            RegisterBindings =
            [
                new RegisterBinding { ComponentId = "device", TagName = "temperature", Area = RegisterArea.HoldingRegister, StartAddress = 0 },
                new RegisterBinding { ComponentId = "device", TagName = "humidity", Area = RegisterArea.HoldingRegister, StartAddress = 1 },
                new RegisterBinding { ComponentId = "device", TagName = "fanSpeed", Area = RegisterArea.HoldingRegister, StartAddress = 2 },
                new RegisterBinding { ComponentId = "device", TagName = "energy", Area = RegisterArea.HoldingRegister, StartAddress = 3 },
                new RegisterBinding { ComponentId = "device", TagName = "fanRun", Area = RegisterArea.Coil, StartAddress = 0 },
                new RegisterBinding { ComponentId = "device", TagName = "pumpRun", Area = RegisterArea.Coil, StartAddress = 1 },
            ],
        };
    }

    [Fact]
    public async Task 预览帧与真从站返回的字节一致()
    {
        RunContext context = Context();
        await using ModbusServerFixture fixture = new();
        await using ModbusTestClient client = await fixture.ConnectAsync();

        ModbusPreviewResult preview = ModbusPreview.Read(context, RegisterArea.HoldingRegister, 0, 4);

        // 真从站：客户端发出同样的请求 PDU，读回响应 PDU。
        byte[] live = await client.SendAsync(1, [0x03, 0, 0, 0, 4]);
        byte[] fromPreview = Convert.FromHexString(preview.TransactionResponseHex)[7..];
        Assert.Equal(live, fromPreview);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    public void 预览解码出的原始值与工程值互相对得上(int start, int count)
    {
        RunContext context = Context();
        ModbusPreviewResult preview = ModbusPreview.Read(context, RegisterArea.HoldingRegister, start, count);
        Assert.True(preview.Ok);
        Assert.Equal(count, preview.Words.Length);

        foreach (ModbusPreviewValue value in preview.Values)
        {
            // 工程值 = 原始值 × 倍率，倍率由点位定义给（温湿度 0.1，累计量 1）。
            Assert.True(value.Value == value.RawValue * 0.1 || value.Value == value.RawValue,
                $"{value.TagName}: raw={value.RawValue} value={value.Value}");
        }

        // 从 0 读的包含温度：25.3 → 原始值 253。
        if (start == 0)
        {
            ModbusPreviewValue temperature = preview.Values.Single(value => value.TagName == "temperature");
            Assert.Equal(253, temperature.RawValue);
            Assert.Equal(25.3, temperature.Value, 3);
        }
    }

    [Fact]
    public void 预览按协议报非法数据地址并给出异常响应帧()
    {
        RunContext context = Context();
        // 温湿度只占 0–1，从 0 读 4 个，地址 2 已被 fanSpeed 占着——换成从 4 读。
        ModbusPreviewResult preview = ModbusPreview.Read(context, RegisterArea.HoldingRegister, 4, 2);
        Assert.False(preview.Ok);
        Assert.Contains("非法数据地址", preview.Error, StringComparison.Ordinal);
        Assert.EndsWith("8302", preview.TransactionResponseHex, StringComparison.Ordinal);
        Assert.Empty(preview.Words);
    }

    [Fact]
    public void 读线圈返回按位打包的数据()
    {
        RunContext context = Context();
        ModbusPreviewResult preview = ModbusPreview.Read(context, RegisterArea.Coil, 0, 2);
        Assert.True(preview.Ok);
        Assert.Equal(1, preview.FunctionCode);
        Assert.Equal([0, 0], preview.Words);
        // 响应 PDU：01 01 00。
        Assert.EndsWith("010100", preview.TransactionResponseHex, StringComparison.Ordinal);
    }

    [Fact]
    public void 站号不在分区里就报没有绑定()
    {
        RunContext baseContext = Context();
        RunContext context = new()
        {
            RunId = baseContext.RunId,
            Engine = baseContext.Engine,
            ConnectionInfo = baseContext.ConnectionInfo,
            RegisterBindings = baseContext.RegisterBindings,
            ModbusPartitions = [new ModbusPartition { UnitId = 1, Writable = true, Bindings = baseContext.RegisterBindings }],
        };

        ModbusPreviewResult existing = ModbusPreview.Read(context, RegisterArea.HoldingRegister, 0, 2);
        Assert.True(existing.Ok);

        ModbusPreviewResult missing = ModbusPreview.Read(context, RegisterArea.HoldingRegister, 0, 2, unitId: 9);
        Assert.False(missing.Ok);
    }
}
