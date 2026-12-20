using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using SimYard.Core;
using SimYard.Core.Components;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>共享端口（网关端口）从站：一个端口挂多个站号，按（来源 IP，站号）准入。</summary>
public sealed class ModbusGatewayTests
{
    [Fact]
    public async Task 共享端口_同一来源可访问多个获准站号_各自读到各自的实例()
    {
        await using var gateway = new GatewayFixture();
        gateway.Register(gateway.CreateInstance("a", 25.3, unitId: 1, new StubAccess(["127.0.0.1"])));
        gateway.Register(gateway.CreateInstance("b", 31.2, unitId: 2, new StubAccess(["127.0.0.1"])));
        await using ModbusTestClient client = await gateway.ConnectAsync();

        byte[] first = await client.SendAsync(1, [0x03, 0, 0, 0, 1]);
        byte[] second = await client.SendAsync(2, [0x03, 0, 0, 0, 1]);

        Assert.Equal(new byte[] { 0x03, 2, 0x00, 0xFD }, first);
        Assert.Equal(new byte[] { 0x03, 2, 0x01, 0x38 }, second);
    }

    [Fact]
    public async Task 共享端口_未注册或来源不获准的站号不回包_连接保持且下一帧正常应答()
    {
        await using var gateway = new GatewayFixture();
        gateway.Register(gateway.CreateInstance("a", 25.3, unitId: 1, new StubAccess(["127.0.0.1"])));
        StubAccess denied = new(["10.0.0.2"]);
        gateway.Register(gateway.CreateInstance("b", 31.2, unitId: 2, denied));
        await using ModbusTestClient client = await gateway.ConnectAsync();

        // 未注册的站号 3、来源不获准的站号 2：都不回任何字节，连接保持。
        await client.SendWithoutReplyAsync(3, [0x03, 0, 0, 0, 1]);
        await client.SendWithoutReplyAsync(2, [0x03, 0, 0, 0, 1]);

        Assert.Equal(new byte[] { 0x03, 2, 0x00, 0xFD }, await client.SendAsync(1, [0x03, 0, 0, 0, 1]));
    }

    [Fact]
    public async Task 共享端口_注销后站号不再应答_接入规则收到请求与关闭通知()
    {
        await using var gateway = new GatewayFixture();
        StubAccess access = new(["127.0.0.1"]);
        ModbusStation station = gateway.CreateInstance("a", 22.5, unitId: 10, access);
        gateway.Register(station);
        await using (ModbusTestClient client = await gateway.ConnectAsync())
        {
            Assert.Equal(new byte[] { 0x03, 2, 0x00, 0xE1 }, await client.SendAsync(10, [0x03, 0, 0, 0, 1]));
            Assert.Equal(1, access.Requests);
            Assert.Equal(0, access.Closed);

            gateway.Unregister(10, station.Run);
            await client.SendWithoutReplyAsync(10, [0x03, 0, 0, 0, 1]);
        }

        // 断开后接入规则收到关闭通知，计数归零。
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (access.Closed == 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.Equal(1, access.Closed);
    }

    [Fact]
    public async Task 共享端口_只读站号拒写_写开关关掉也拒写()
    {
        await using var gateway = new GatewayFixture();
        gateway.Register(gateway.CreateInstance("ro", 22.0, unitId: 1, new StubAccess(["127.0.0.1"]), writable: false));
        ModbusStation writable = gateway.CreateInstance("rw", 22.0, unitId: 2, new StubAccess(["127.0.0.1"]));
        gateway.Register(writable);
        await using ModbusTestClient client = await gateway.ConnectAsync();

        Assert.Equal(new byte[] { 0x86, 0x02 }, await client.SendAsync(1, [0x06, 0, 0, 0, 0x64]));
        Assert.Equal(new byte[] { 0x06, 0, 0, 0, 0x64 }, await client.SendAsync(2, [0x06, 0, 0, 0, 0x64]));

        writable.Run.WriteAllowed = false;
        Assert.Equal(new byte[] { 0x86, 0x02 }, await client.SendAsync(2, [0x06, 0, 0, 0, 0x32]));
    }

    [Fact]
    public async Task 共享端口_站号重复与越界被拒绝()
    {
        await using var gateway = new GatewayFixture();
        gateway.Register(gateway.CreateInstance("a", 25.3, unitId: 5, new StubAccess(["127.0.0.1"])));

        Assert.Throws<InvalidOperationException>(() =>
            gateway.Register(gateway.CreateInstance("b", 31.2, unitId: 5, new StubAccess(["127.0.0.1"]))));
        // 248 不在 1–247 内：注册直接抛，而不是占用。
        var invalid = gateway.CreateInstance("c", 22.0, unitId: 248, new StubAccess(["127.0.0.1"]));
        Assert.Throws<ArgumentOutOfRangeException>(() => gateway.Adapter.Register(invalid));
    }

    /// <summary>按来源 IP 判定的接入规则；记录请求与关闭次数。</summary>
    private sealed class StubAccess(IReadOnlyCollection<string> allowed) : IModbusStationAccess
    {
        public int Requests { get; private set; }

        public int Closed { get; private set; }

        public bool IsAllowed(string ipAddress) => allowed.Contains(ipAddress);

        public void OnRequest() => Requests++;

        public void OnClosed() => Closed++;
    }

    /// <summary>共享端口从站 + 若干独立实例。站号表由网关自己维护，注销后再查不到。</summary>
    private sealed class GatewayFixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Dictionary<int, (ModbusStation Station, RunContext Run)> _stations = [];

        public GatewayFixture()
        {
            Adapter = ModbusTcpAdapter.CreateShared(
                new ModbusTcpOptions { BoundAddress = IPAddress.Loopback },
                (remote, unitId) =>
                {
                    if (!_stations.TryGetValue(unitId, out var entry))
                    {
                        return null;
                    }

                    // 网关按来源 IP 查找：只有获准的来源才拿得到站号。
                    return entry.Station.Access.IsAllowed(remote) ? entry.Station : null;
                });
            Adapter.StartSharedAsync(0, _cts.Token).GetAwaiter().GetResult();
        }

        public ModbusTcpAdapter Adapter { get; }

        public ModbusStation CreateInstance(string id, double value, int unitId, IModbusStationAccess access, bool writable = true)
        {
            var engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            engine.Add(new PartitionDevice { Id = "dev", Temperature = value });
            var run = new RunContext
            {
                RunId = "gw-" + id,
                Engine = engine,
                ConnectionInfo = new RunConnectionInfo { Host = "127.0.0.1", Port = 0 },
                ModbusPartitions =
                [
                    new ModbusPartition
                    {
                        UnitId = unitId,
                        Writable = writable,
                        Bindings =
                        [
                            new RegisterBinding
                            {
                                ComponentId = "dev", TagName = "temperature",
                                Area = RegisterArea.HoldingRegister, StartAddress = 0,
                            },
                        ],
                    },
                ],
            };
            var station = new ModbusStation { UnitId = unitId, Run = run, Access = access };
            _stations[unitId] = (station, run);
            return station;
        }

        public void Register(ModbusStation station) => Adapter.Register(station);

        public bool Unregister(int unitId, RunContext run)
        {
            bool removed = Adapter.Unregister(unitId, run);
            if (removed && _stations.TryGetValue(unitId, out var entry) && ReferenceEquals(entry.Run, run))
            {
                _stations.Remove(unitId);
            }

            return removed;
        }

        public Task<ModbusTestClient> ConnectAsync() =>
            Task.FromResult(new ModbusTestClient("127.0.0.1", Adapter.BoundPort!.Value));

        public async ValueTask DisposeAsync()
        {
            await Adapter.DisposeAsync();
            _cts.Dispose();
        }
    }

    /// <summary>只声明一个温度点位的设备，写权限放开以便测试写入。</summary>
    private sealed class PartitionDevice : IComponent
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
