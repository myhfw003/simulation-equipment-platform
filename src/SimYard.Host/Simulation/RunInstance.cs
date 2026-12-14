using System.Net.Sockets;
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
    private readonly PortPool _ports;
    private Task? _runnerTask;

    internal RunInstance(
        string id,
        string name,
        string ownerId,
        RunContext context,
        MqttAdapter mqtt,
        PortPool ports,
        int port)
    {
        Id = id;
        Name = name;
        OwnerId = ownerId;
        Context = context;
        Mqtt = mqtt;
        _ports = ports;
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

    /// <summary>分配到的 Modbus TCP 端口。激活时若端口被占会换一个。</summary>
    public int Port { get; private set; }

    /// <summary>协议层的运行句柄。</summary>
    public RunContext Context { get; }

    /// <summary>仿真内核。</summary>
    public SimulationEngine Engine => Context.Engine;

    /// <summary>Modbus 从站。未激活时为 null——端口分配了但不监听。</summary>
    public ModbusTcpAdapter? Modbus { get; private set; }

    /// <summary>允许连接的来源 IP。未激活时为 null。</summary>
    public string? AllowedIp { get; private set; }

    /// <summary>Modbus 端口是否已激活（正在监听）。</summary>
    public bool IsActivated => Modbus is not null;

    /// <summary>最后一次有客户端连上的时间。未激活时为 null。</summary>
    public DateTimeOffset? LastConnectionAt { get; private set; }

    /// <summary>MQTT 适配器。</summary>
    public MqttAdapter Mqtt { get; }

    /// <summary>当前状态。</summary>
    public RunState State { get; private set; } = RunState.Created;

    /// <summary>启动仿真推进与 MQTT 接入。Modbus 端口此时不监听。</summary>
    public async Task StartAsync()
    {
        if (State != RunState.Created)
        {
            return;
        }

        await Mqtt.StartAsync(Context, _cts.Token);
        _runnerTask = Task.Run(() => _runner.RunAsync(_cts.Token), CancellationToken.None);
        State = RunState.Running;
    }

    /// <summary>
    /// 激活 Modbus 连接：开始监听，并只接受来自指定 IP 的连接。
    /// </summary>
    /// <remarks>
    /// 端口在创建时就分配好了，但默认不监听——这样扫描端口池看不到任何东西。
    /// 学生在 Web 上点「激活连接」时才会打开端口。
    /// </remarks>
    public async Task ActivateAsync(string ipAddress)
    {
        if (State == RunState.Stopped)
        {
            return;
        }

        AllowedIp = ipAddress;

        if (Modbus is not null)
        {
            // 已激活：只更新绑定 IP。
            LastConnectionAt = DateTimeOffset.UtcNow;
            return;
        }

        // 端口在实例创建时就分配好了，但那之后可能被别人占走。
        // 真绑不上就换一个，最多试三次。
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var adapter = new ModbusTcpAdapter(new ModbusTcpOptions
            {
                UnitId = Context.ConnectionInfo.UnitId,
                AuthorizeClient = AuthorizeClient,
                OnClientConnected = _ => LastConnectionAt = DateTimeOffset.UtcNow,
            });

            try
            {
                await adapter.StartAsync(Context, _cts.Token);
            }
            catch (SocketException)
            {
                await adapter.DisposeAsync();

                if (!_ports.TryAllocate(out var next))
                {
                    throw;
                }

                _ports.Release(Context.ConnectionInfo.Port);
                Context.ConnectionInfo.Port = next;
                Port = next;
                continue;
            }

            Modbus = adapter;
            LastConnectionAt = DateTimeOffset.UtcNow;
            return;
        }

        throw new InvalidOperationException($"实例 {Id} 的 Modbus 端口连续三次绑定失败。");
    }

    /// <summary>撤销激活：停止监听，端口重新变得不可见。</summary>
    public async Task DeactivateAsync()
    {
        AllowedIp = null;

        if (Modbus is null)
        {
            return;
        }

        await Modbus.StopAsync(CancellationToken.None);
        await Modbus.DisposeAsync();
        Modbus = null;
        LastConnectionAt = null;
    }

    private bool AuthorizeClient(string ipAddress) =>
        AllowedIp is null || ipAddress.Equals(AllowedIp, StringComparison.Ordinal);

    /// <summary>停止实例，释放端口与 MQTT 凭据由管理器负责。</summary>
    public async Task StopAsync()
    {
        if (State == RunState.Stopped)
        {
            return;
        }

        await _cts.CancelAsync();
        await DeactivateAsync();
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
        await Mqtt.DisposeAsync();
        _cts.Dispose();
    }
}
