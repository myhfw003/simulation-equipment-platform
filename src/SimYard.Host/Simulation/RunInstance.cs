using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;
using SimYard.Protocols.Mqtt;

namespace SimYard.Host.Simulation;

/// <summary>运行实例的状态。</summary>
public enum RunState
{
    /// <summary>已创建，尚未启动。</summary>
    Created,

    /// <summary>运行中。</summary>
    Running,

    /// <summary>已暂停。</summary>
    Paused,

    /// <summary>已停止。终态。</summary>
    Stopped,
}

/// <summary>
/// 一个运行实例：一份场景、一套协议接入、一条仿真推进线程。
/// </summary>
public sealed class RunInstance : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly SimulationRunner _runner;
    private Task? _runnerTask;

    internal RunInstance(
        string id,
        string name,
        string ownerId,
        RunContext context,
        ModbusTcpAdapter modbus,
        MqttAdapter mqtt,
        int port)
    {
        Id = id;
        Name = name;
        OwnerId = ownerId;
        Context = context;
        Modbus = modbus;
        Mqtt = mqtt;
        Port = port;
        CreatedAt = DateTimeOffset.UtcNow;
        _runner = new SimulationRunner(context.Engine);
    }

    /// <summary>实例 Id。</summary>
    public string Id { get; }

    /// <summary>实例名称。</summary>
    public string Name { get; }

    /// <summary>归属用户。资源归属校验的依据。</summary>
    public string OwnerId { get; }

    /// <summary>创建时间。</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>分配到的 Modbus TCP 端口。</summary>
    public int Port { get; }

    /// <summary>协议层的运行句柄。</summary>
    public RunContext Context { get; }

    /// <summary>仿真内核。</summary>
    public SimulationEngine Engine => Context.Engine;

    /// <summary>Modbus 从站。</summary>
    public ModbusTcpAdapter Modbus { get; }

    /// <summary>MQTT 适配器。</summary>
    public MqttAdapter Mqtt { get; }

    /// <summary>当前状态。</summary>
    public RunState State { get; private set; } = RunState.Created;

    /// <summary>启动仿真推进与协议接入。</summary>
    public async Task StartAsync()
    {
        if (State != RunState.Created)
        {
            return;
        }

        await Modbus.StartAsync(Context, _cts.Token);
        await Mqtt.StartAsync(Context, _cts.Token);
        _runnerTask = Task.Run(() => _runner.RunAsync(_cts.Token), CancellationToken.None);
        State = RunState.Running;
    }

    /// <summary>停止实例，释放端口与 MQTT 凭据由管理器负责。</summary>
    public async Task StopAsync()
    {
        if (State == RunState.Stopped)
        {
            return;
        }

        await _cts.CancelAsync();
        await Modbus.StopAsync(CancellationToken.None);
        await Mqtt.StopAsync(CancellationToken.None);

        if (_runnerTask is not null)
        {
            try
            {
                await _runnerTask;
            }
            catch (OperationCanceledException)
            {
                // 正常退出。
            }
        }

        State = RunState.Stopped;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await Modbus.DisposeAsync();
        await Mqtt.DisposeAsync();
        _cts.Dispose();
    }
}
