using System.Buffers.Binary;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>Modbus TCP 从站的协议行为测试。</summary>
public sealed class ModbusTcpAdapterTests
{
    [Fact]
    public async Task 批量写线圈在首个通知前已整批生效且响应不回显写入数据()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();
        List<bool> committed = [];
        fixture.Engine.TagChanged += _ =>
        {
            committed.Add(fixture.Engine.TryGetTagValue("device", "fanRun", out double fan) && fan == 1
                && fixture.Engine.TryGetTagValue("device", "pumpRun", out double pump) && pump == 1);
        };

        byte[] result = await client.SendAsync(1, [0x0F, 0, 0, 0, 2, 1, 3]);

        Assert.Equal(new byte[] { 0x0F, 0, 0, 0, 2 }, result);
        Assert.Equal(new[] { true, true }, committed);
    }

    [Fact]
    public async Task 批量写保持寄存器响应仅含地址和数量且多字读回一致()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        byte[] result = await client.SendAsync(1, [0x10, 0, 2, 0, 3, 6, 0, 45, 1, 2, 3, 4]);

        Assert.Equal(new byte[] { 0x10, 0, 2, 0, 3 }, result);
        byte[] readBack = await client.SendAsync(1, [0x03, 0, 2, 0, 3]);
        Assert.Equal(new byte[] { 0x03, 6, 0, 45, 1, 2, 3, 4 }, readBack);
    }

    [Fact]
    public async Task 正常连接活动只计一次且停止时收到配对断开事件()
    {
        List<string> events = [];
        await using var fixture = new ModbusServerFixture(new ModbusTcpOptions
        {
            AuthorizeClient = _ => { events.Add("准入"); return true; },
            OnClientConnected = _ => events.Add("接入"),
            OnClientDisconnected = _ => events.Add("断开"),
        });
        await using var client = await fixture.ConnectAsync();
        await client.SendAsync(1, [0x03, 0, 0, 0, 2]);
        await client.SendAsync(1, [0x03, 0, 0, 0, 2]);
        await fixture.Adapter.StopAsync(CancellationToken.None);

        Assert.Equal(new[] { "准入", "接入", "断开" }, events);
    }

    [Fact]
    public async Task 读保持寄存器返回工程值换算后的原始值()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        // 地址 0 起读 2 个寄存器：温度 25.3℃（×0.1 → 253）、湿度 60.1%RH（×0.1 → 601）
        var pdu = await client.SendAsync(1, [0x03, 0x00, 0x00, 0x00, 0x02]);

        Assert.Equal(0x03, pdu[0]);
        Assert.Equal(4, pdu[1]);
        Assert.Equal(253, BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(2)));
        Assert.Equal(601, BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(4)));
    }

    [Fact]
    public async Task 输入寄存器区未映射点位时返回非法地址()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        var pdu = await client.SendAsync(1, [0x04, 0x00, 0x00, 0x00, 0x01]);

        // 输入寄存器区没有映射任何点位，应返回非法数据地址。
        Assert.Equal(0x84, pdu[0]);
        Assert.Equal(0x02, pdu[1]);
    }

    [Fact]
    public async Task 写单个线圈后立即读回是新值()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        var pdu = await client.SendAsync(1, [0x05, 0x00, 0x00, 0xFF, 0x00]);

        Assert.Equal(0x05, pdu[0]);

        // 写响应即表示已写入：紧接着读回就是新值（Modbus 语义）。
        Assert.True(fixture.Engine.TryGetTagValue("device", "fanRun", out var value));
        Assert.Equal(1, value);
    }

    [Fact]
    public async Task 读线圈反映写入后的状态()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        await client.SendAsync(1, [0x05, 0x00, 0x00, 0xFF, 0x00]);
        fixture.Engine.Advance(1);

        var pdu = await client.SendAsync(1, [0x01, 0x00, 0x00, 0x00, 0x01]);

        Assert.Equal(0x01, pdu[0]);
        Assert.Equal(1, pdu[1]);
        Assert.Equal(0x01, pdu[2]);
    }

    [Fact]
    public async Task 部分写入多寄存器点位时保留另一个字()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        // 先把 32 位累计量设成 0x01020304。
        fixture.Engine.EnqueueWrite(new Core.Engine.TagWriteCommand("device", "energy", 0x01020304, "test"));
        fixture.Engine.Advance(1);

        // 只写低字（地址 4），高字（地址 3）应保持不变。
        var pdu = await client.SendAsync(1, [0x06, 0x00, 0x04, 0x11, 0x11]);

        Assert.Equal(0x06, pdu[0]);

        fixture.Engine.Advance(1);

        Assert.True(fixture.Engine.TryGetTagValue("device", "energy", out var value));
        Assert.Equal(0x01021111, (int)value);
    }

    [Fact]
    public async Task 写开关关掉时拒写_读照常()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        // 只读工位：写开关关着。
        fixture.Run.WriteAllowed = false;

        var pdu = await client.SendAsync(1, [0x05, 0x00, 0x00, 0xFF, 0x00]);

        // 写线圈 + 异常位；错误码 0x02 是非法数据地址，与只读分区的口径一致。
        Assert.Equal(0x85, pdu[0]);
        Assert.Equal(0x02, pdu[1]);

        // 只读工位也要能看数据：读照常。
        var read = await client.SendAsync(1, [0x03, 0x00, 0x00, 0x00, 0x02]);
        Assert.Equal(0x03, read[0]);
    }

    [Fact]
    public async Task 非法功能码返回异常01()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        var pdu = await client.SendAsync(1, [0x7F, 0x00]);

        Assert.Equal(0xFF, pdu[0]);
        Assert.Equal(0x01, pdu[1]);
    }

    [Fact]
    public async Task 非法地址返回异常02()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        var pdu = await client.SendAsync(1, [0x03, 0x00, 0x64, 0x00, 0x01]);

        Assert.Equal(0x83, pdu[0]);
        Assert.Equal(0x02, pdu[1]);
    }

    [Fact]
    public async Task 写线圈值非法返回异常03()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        var pdu = await client.SendAsync(1, [0x05, 0x00, 0x00, 0x12, 0x34]);

        Assert.Equal(0x85, pdu[0]);
        Assert.Equal(0x03, pdu[1]);
    }

    [Fact]
    public async Task 单元号不匹配时不响应()
    {
        await using var fixture = new ModbusServerFixture();
        await using var client = await fixture.ConnectAsync();

        await Assert.ThrowsAnyAsync<Exception>(
            () => client.SendAsync(2, [0x03, 0x00, 0x00, 0x00, 0x01], timeoutMilliseconds: 500));
    }

    [Fact]
    public async Task 来源IP不在名单内的连接被断开()
    {
        // 平台用这层限制做「激活绑定 IP」：不在名单里的来源连上也没用。
        await using var fixture = new ModbusServerFixture(
            new ModbusTcpOptions { AuthorizeClient = ip => ip == "10.99.99.99" });

        await using var client = await fixture.ConnectAsync();

        // 连接能建立，但请求得不到任何响应——服务端直接断开了。
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await client.SendAsync(1, [0x03, 0x00, 0x00, 0x00, 0x01]);
        });
    }

    [Fact]
    public async Task 来源IP在名单内的连接正常应答()
    {
        await using var fixture = new ModbusServerFixture(
            new ModbusTcpOptions { AuthorizeClient = ip => ip == "127.0.0.1" });

        await using var client = await fixture.ConnectAsync();

        var pdu = await client.SendAsync(1, [0x03, 0x00, 0x00, 0x00, 0x01]);

        Assert.Equal(0x03, pdu[0]);
    }
}
