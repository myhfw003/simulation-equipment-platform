using System.Net.Sockets;
using Modbus;
using Modbus.Device;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>
/// 与第三方 .NET 客户端（NModbus）的互操作测试。
/// </summary>
/// <remarks>
/// 目的是验证从站对独立实现的兼容性，而不只是自测框架里自洽。
/// NModbus4 只作为测试依赖引入，不进入产品代码。
/// </remarks>
public sealed class NModbusInteropTests
{
    [Fact]
    public async Task 读保持寄存器_返回工程值对应的原始值()
    {
        await using var fixture = new ModbusServerFixture();
        using var client = Connect(fixture);
        var master = ModbusIpMaster.CreateIp(client);

        var registers = master.ReadHoldingRegisters(1, 0, 2);

        Assert.Equal(253, registers[0]);
        Assert.Equal(601, registers[1]);
    }

    [Fact]
    public async Task 写线圈并读回()
    {
        await using var fixture = new ModbusServerFixture();
        using var client = Connect(fixture);
        var master = ModbusIpMaster.CreateIp(client);

        master.WriteSingleCoil(1, 0, true);

        var coils = master.ReadCoils(1, 0, 1);

        Assert.True(coils[0]);
    }

    [Fact]
    public async Task 写寄存器并读回()
    {
        await using var fixture = new ModbusServerFixture();
        using var client = Connect(fixture);
        var master = ModbusIpMaster.CreateIp(client);

        master.WriteSingleRegister(1, 2, 55);

        var registers = master.ReadHoldingRegisters(1, 2, 1);

        Assert.Equal(55, registers[0]);
    }

    [Fact]
    public async Task 写多个寄存器并读回()
    {
        await using var fixture = new ModbusServerFixture();
        using var client = Connect(fixture);
        var master = ModbusIpMaster.CreateIp(client);

        // 写 32 位累计量的两个字（40004~40005）
        master.WriteMultipleRegisters(1, 3, [0x1111, 0x2222]);

        var registers = master.ReadHoldingRegisters(1, 3, 2);

        Assert.Equal(0x1111, registers[0]);
        Assert.Equal(0x2222, registers[1]);
    }

    [Fact]
    public async Task 写多个线圈并读回()
    {
        await using var fixture = new ModbusServerFixture();
        using var client = Connect(fixture);
        var master = ModbusIpMaster.CreateIp(client);

        master.WriteMultipleCoils(1, 0, [true, false]);

        var coils = master.ReadCoils(1, 0, 2);

        Assert.True(coils[0]);
        Assert.False(coils[1]);

        // 写入确实生效：风机已启动
        Assert.True(fixture.Engine.TryGetTagValue("device", "fanRun", out var run) && run == 1);
    }

    [Fact]
    public async Task 读未映射地址_返回异常02()
    {
        await using var fixture = new ModbusServerFixture();
        using var client = Connect(fixture);
        var master = ModbusIpMaster.CreateIp(client);

        var exception = Assert.Throws<SlaveException>(() => master.ReadHoldingRegisters(1, 100, 1));

        Assert.Equal(2, exception.SlaveExceptionCode);
    }

    [Fact]
    public async Task 读输入寄存器_未映射时返回异常02()
    {
        await using var fixture = new ModbusServerFixture();
        using var client = Connect(fixture);
        var master = ModbusIpMaster.CreateIp(client);

        var exception = Assert.Throws<SlaveException>(() => master.ReadInputRegisters(1, 0, 1));

        Assert.Equal(2, exception.SlaveExceptionCode);
    }

    private static TcpClient Connect(ModbusServerFixture fixture)
    {
        var client = new TcpClient();
        client.Connect("127.0.0.1", fixture.Adapter.BoundPort!.Value);
        return client;
    }
}
