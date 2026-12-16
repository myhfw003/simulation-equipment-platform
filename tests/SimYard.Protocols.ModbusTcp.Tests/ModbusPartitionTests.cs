using System.Net;
using SimYard.Core;
using SimYard.Core.Components;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>
/// Modbus 接入分区的测试：一个站号一个地址空间，只读分区服务端拒写。
/// </summary>
public sealed class ModbusPartitionTests
{
    [Fact]
    public async Task 不同站号各有独立地址空间_同一个40001读到各自的设备()
    {
        await using var fixture = new PartitionFixture();
        await using var client = await fixture.ConnectAsync();

        // 站号 1 的 40001 是设备 a 的温度，站号 2 的 40001 是设备 b 的温度。
        byte[] first = await client.SendAsync(1, [0x03, 0, 0, 0, 1]);
        byte[] second = await client.SendAsync(2, [0x03, 0, 0, 0, 1]);

        Assert.Equal(new byte[] { 0x03, 2, 0x00, 0xFD }, first);
        Assert.Equal(new byte[] { 0x03, 2, 0x01, 0x2C }, second);
    }

    [Fact]
    public async Task 未知站号的帧被忽略_连接保持且下一帧正常应答()
    {
        await using var fixture = new PartitionFixture();
        await using var client = await fixture.ConnectAsync();

        // 站号 99 没有对应分区：从站应当忽略这一帧，而不是断开连接。
        // 忽略的帧没有回包，所以不能等回包——等下去只会等到超时。
        await client.SendWithoutReplyAsync(99, [0x03, 0, 0, 0, 1]);

        byte[] result = await client.SendAsync(1, [0x03, 0, 0, 0, 1]);
        Assert.Equal(new byte[] { 0x03, 2, 0x00, 0xFD }, result);
    }

    [Fact]
    public async Task 只读分区拒绝写入_值不变且返回非法数据地址()
    {
        await using var fixture = new PartitionFixture();
        await using var client = await fixture.ConnectAsync();

        // 站号 248 是共享设备分区：可写吗？不。服务端必须自己挡住。
        byte[] rejected = await client.SendAsync(248, [0x06, 0, 0, 0x00, 0x64]);
        Assert.Equal(new byte[] { 0x86, 0x02 }, rejected);

        // 值确实没变。
        byte[] readBack = await client.SendAsync(248, [0x03, 0, 0, 0, 1]);
        Assert.Equal(new byte[] { 0x03, 2, 0x00, 0xFA }, readBack);
    }

    [Fact]
    public async Task 可写分区照常接受写入()
    {
        await using var fixture = new PartitionFixture();
        await using var client = await fixture.ConnectAsync();

        byte[] accepted = await client.SendAsync(1, [0x06, 0, 0, 0x00, 0x64]);
        Assert.Equal(new byte[] { 0x06, 0, 0, 0x00, 0x64 }, accepted);

        byte[] readBack = await client.SendAsync(1, [0x03, 0, 0, 0, 1]);
        Assert.Equal(new byte[] { 0x03, 2, 0x00, 0x64 }, readBack);
    }

    [Fact]
    public async Task 没有配置分区时行为与从前一致_单一站号处理全部绑定()
    {
        await using var fixture = new PartitionFixture(withPartitions: false);
        await using var client = await fixture.ConnectAsync();

        // 旧行为：只有站号 1 有绑定，站号 2 的帧被忽略。
        byte[] first = await client.SendAsync(1, [0x03, 0, 0, 0, 2]);
        Assert.Equal(new byte[] { 0x03, 4, 0x00, 0xFD, 0x01, 0x2C }, first);

        await client.SendWithoutReplyAsync(2, [0x03, 0, 0, 0, 1]);
        byte[] again = await client.SendAsync(1, [0x03, 0, 0, 0, 1]);
        Assert.Equal(new byte[] { 0x03, 2, 0x00, 0xFD }, again);
    }

    [Fact]
    public async Task 站号重复在启动时就被拦下()
    {
        await using var fixture = new PartitionFixture();
        var duplicate = new RunContext
        {
            RunId = "dup",
            Engine = fixture.Engine,
            ConnectionInfo = new RunConnectionInfo { Host = "127.0.0.1", Port = 0 },
            ModbusPartitions =
            [
                new ModbusPartition { UnitId = 1, Bindings = [] },
                new ModbusPartition { UnitId = 1, Bindings = [] },
            ],
        };

        await using var adapter = new ModbusTcpAdapter(new ModbusTcpOptions { BoundAddress = IPAddress.Loopback });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adapter.StartAsync(duplicate, CancellationToken.None));
    }

    /// <summary>带分区的从站。三个分区：两个可写，一个只读共享。</summary>
    private sealed class PartitionFixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();

        public PartitionFixture(bool withPartitions = true)
        {
            Engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Engine.Add(new PartitionTestDevice { Id = "a", Temperature = 25.3 });
            Engine.Add(new PartitionTestDevice { Id = "b", Temperature = 30.0 });
            Engine.Add(new PartitionTestDevice { Id = "c", Temperature = 25.0 });

            RegisterBinding Binding(string componentId, int address) => new()
            {
                ComponentId = componentId,
                TagName = "temperature",
                Area = RegisterArea.HoldingRegister,
                StartAddress = checked((ushort)address),
            };

            Run = new RunContext
            {
                RunId = "partition-run",
                Engine = Engine,
                ConnectionInfo = new RunConnectionInfo { Host = "127.0.0.1", Port = 0 },
                RegisterBindings = withPartitions
                    ? []
                    : [Binding("a", 0), Binding("b", 1)],
                ModbusPartitions = withPartitions
                    ? [
                        new ModbusPartition { UnitId = 1, Bindings = [Binding("a", 0)], Writable = true },
                        new ModbusPartition { UnitId = 2, Bindings = [Binding("b", 0)], Writable = true },
                        new ModbusPartition { UnitId = 248, Bindings = [Binding("c", 0)], Writable = false },
                    ]
                    : [],
            };

            Adapter = new ModbusTcpAdapter(new ModbusTcpOptions { BoundAddress = IPAddress.Loopback });
            Adapter.StartAsync(Run, _cts.Token).GetAwaiter().GetResult();
        }

        public SimulationEngine Engine { get; }

        public ModbusTcpAdapter Adapter { get; }

        public RunContext Run { get; }

        public Task<ModbusTestClient> ConnectAsync() =>
            Task.FromResult(new ModbusTestClient("127.0.0.1", Adapter.BoundPort!.Value));

        public async ValueTask DisposeAsync()
        {
            await Adapter.DisposeAsync();
            _cts.Dispose();
        }
    }

    /// <summary>只声明一个温度点位的设备，写权限放开以便测试写入。</summary>
    private sealed class PartitionTestDevice : IComponent
    {
        private IComponentContext _context = null!;

        public string Id { get; init; } = "d";

        public double Temperature { get; init; }

        public IReadOnlyList<Port> Ports { get; } = [];

        public void Initialize(IComponentContext context)
        {
            _context = context;
            _context.DeclareTag(new Tag
            {
                Name = "temperature",
                DisplayName = "温度",
                DataType = DataType.Int16,
                Scale = 0.1,
                Unit = "℃",
                Access = TagAccess.ReadWrite,
            });
            _context.WriteTag("temperature", Temperature);
        }

        public void ComputeOutputs(double dt)
        {
        }

        public void ApplyState(double dt)
        {
        }
    }
}
