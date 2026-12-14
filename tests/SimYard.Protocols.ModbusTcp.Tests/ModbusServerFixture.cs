using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>启动一个跑在随机端口上的 Modbus 从站，供测试连接。</summary>
internal sealed class ModbusServerFixture : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();

    public ModbusServerFixture(ModbusTcpOptions? options = null)
    {
        Engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Engine.Add(new TestDevice());

        Run = new RunContext
        {
            RunId = "test-run",
            Engine = Engine,
            ConnectionInfo = new RunConnectionInfo { Host = "127.0.0.1", Port = 0 },
            RegisterBindings =
            [
                new RegisterBinding
                {
                    ComponentId = "device", TagName = "temperature",
                    Area = RegisterArea.HoldingRegister, StartAddress = 0,
                },
                new RegisterBinding
                {
                    ComponentId = "device", TagName = "humidity",
                    Area = RegisterArea.HoldingRegister, StartAddress = 1,
                },
                new RegisterBinding
                {
                    ComponentId = "device", TagName = "fanSpeed",
                    Area = RegisterArea.HoldingRegister, StartAddress = 2,
                },
                new RegisterBinding
                {
                    ComponentId = "device", TagName = "energy",
                    Area = RegisterArea.HoldingRegister, StartAddress = 3,
                },
                new RegisterBinding
                {
                    ComponentId = "device", TagName = "fanRun",
                    Area = RegisterArea.Coil, StartAddress = 0,
                },
                new RegisterBinding
                {
                    ComponentId = "device", TagName = "pumpRun",
                    Area = RegisterArea.Coil, StartAddress = 1,
                },
            ],
        };

        Adapter = new ModbusTcpAdapter((options ?? new ModbusTcpOptions()) with
        {
            BoundAddress = System.Net.IPAddress.Loopback,
        });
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
