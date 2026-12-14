using SimYard.Core;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>字节序与数据类型的编解码测试。</summary>
public sealed class RegisterCodecTests
{
    [Theory]
    [InlineData(ByteOrder.ABCD, 0x0102, 0x0304)]
    [InlineData(ByteOrder.BADC, 0x0201, 0x0403)]
    [InlineData(ByteOrder.CDAB, 0x0304, 0x0102)]
    [InlineData(ByteOrder.DCBA, 0x0403, 0x0201)]
    public void 四种字节序的编码结果符合约定(ByteOrder order, ushort high, ushort low)
    {
        var words = RegisterCodec.EncodeWords(DataType.Int32, 0x01020304, order);

        Assert.Equal([high, low], words);
    }

    [Theory]
    [InlineData(ByteOrder.ABCD)]
    [InlineData(ByteOrder.BADC)]
    [InlineData(ByteOrder.CDAB)]
    [InlineData(ByteOrder.DCBA)]
    public void 编码与解码互为逆运算(ByteOrder order)
    {
        var words = RegisterCodec.EncodeWords(DataType.Int32, 0x01020304, order);

        Assert.Equal(0x01020304, RegisterCodec.DecodeWords(DataType.Int32, words, order));
    }

    [Fact]
    public void 浮点数按IEEE754大端编码()
    {
        var words = RegisterCodec.EncodeWords(DataType.Float32, 25.5f, ByteOrder.ABCD);

        Assert.Equal(0x41CC, words[0]);
        Assert.Equal(0x0000, words[1]);
    }

    [Fact]
    public void 双精度占四个字()
    {
        Assert.Equal(4, RegisterCodec.WordCount(DataType.Float64));
        Assert.Equal(2, RegisterCodec.WordCount(DataType.Float32));
        Assert.Equal(2, RegisterCodec.WordCount(DataType.Int32));
        Assert.Equal(1, RegisterCodec.WordCount(DataType.Int16));
        Assert.Equal(1, RegisterCodec.WordCount(DataType.Bool));
    }

    [Fact]
    public void 工程值与原始值按量程换算()
    {
        var tag = new Tag { Name = "temperature", DataType = DataType.Int16, Scale = 0.1 };

        Assert.Equal(253, Math.Round(TagValueConverter.ToRaw(tag, 25.3)));
        Assert.Equal(25.3, TagValueConverter.ToEngineering(tag, 253), 6);
    }

    [Fact]
    public void 绑定显示地址按地址基准换算()
    {
        var oneBased = new RegisterBinding
        {
            ComponentId = "device",
            TagName = "temperature",
            Area = RegisterArea.HoldingRegister,
            StartAddress = 0,
            AddressBase = 1,
        };

        var zeroBased = oneBased with { AddressBase = 0 };

        Assert.Equal(40001, oneBased.DisplayAddress);
        Assert.Equal(40000, zeroBased.DisplayAddress);
    }
}
