using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>
/// Modbus 适配器的占位测试。协议编解码与互操作测试在 M0 随从站实现一并补齐。
/// </summary>
public sealed class ProtocolBindingTests
{
    [Fact]
    public void 绑定默认使用1基地址与ABCD字节序()
    {
        var binding = new RegisterBinding
        {
            ComponentId = "th",
            TagName = "temperature",
            Area = RegisterArea.HoldingRegister,
            StartAddress = 0,
        };

        Assert.Equal(1, binding.AddressBase);
        Assert.Equal(ByteOrder.ABCD, binding.ByteOrder);
        Assert.Equal(RegisterArea.HoldingRegister, binding.Area);
    }
}
