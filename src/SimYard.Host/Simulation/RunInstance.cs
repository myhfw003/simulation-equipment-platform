using System.Net.Sockets;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;
using SimYard.Protocols.Mqtt;
using SimYard.Storage;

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

    /// <summary>正在关闭协议连接并回收资源。</summary>
    Stopping,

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
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _clients = new();
    private readonly Func<RunInstance, Task> _release;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly IServiceScopeFactory _experimentScopes;
    private bool _attemptRegistered;
    private int _connected;
    private volatile Task? _runnerTask;
    private volatile RunState _state = RunState.Created;

    internal RunInstance(
        string id,
        string name,
        string ownerId,
        RunContext context,
        MqttAdapter mqtt,
        PortPool ports,
        Func<RunInstance, Task> release,
        TimeProvider clock,
        ILogger logger,
        IServiceScopeFactory experimentScopes)
    {
        Id = id;
        Name = name;
        OwnerId = ownerId;
        Context = context;
        Mqtt = mqtt;
        _ports = ports;
        _release = release;
        _clock = clock;
        _logger = logger;
        CreatedAt = clock.GetUtcNow();
        _runner = new SimulationRunner(context.Engine, clock);
        _experimentScopes = experimentScopes;
    }

    /// <summary>实例 Id。</summary>
    public string Id { get; }

    /// <summary>实例名称。</summary>
    public string Name { get; }

    /// <summary>归属用户。资源归属校验的依据。</summary>
    public string OwnerId { get; }

    /// <summary>课堂实例的发布版本；自由练习不关联课次。</summary>
    public int? LessonId { get; internal init; }

    public string? SnapshotHash { get; internal init; }

    internal ExperimentProfile? Experiment { get; init; }

    internal bool IsExperiment => Experiment is not null;

    internal double? ExperimentSeconds => IsExperiment && _runnerTask is not null ? _runner.ElapsedSeconds : null;

    internal bool EvidenceWriteFailed { get; private set; }

    /// <summary>创建时间。</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>分配到的 Modbus TCP 端口。激活时若端口被占会换一个。</summary>
    public int Port => Context.ConnectionInfo.Port;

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

    /// <summary>激活或最后一个已准入客户端断开的时间。未激活时为 null。</summary>
    public DateTimeOffset? LastConnectionAt { get; private set; }

    /// <summary>
    /// 最近一次撤销激活的时刻。未激活过为 <c>null</c>。
    /// </summary>
    /// <remarks>
    /// 撤销后 <see cref="LastConnectionAt"/> 会被清空，课堂总览要分清
    /// 「从未激活」与「连过后又被撤销」，靠的就是这个时刻。
    /// </remarks>
    public DateTimeOffset? LastDeactivatedAt { get; private set; }

    /// <summary>当前通过准入校验的 Modbus 会话数。</summary>
    public int ConnectedClients
    {
        get
        {
            lock (_clients)
            {
                return _connected;
            }
        }
    }

    /// <summary>MQTT 适配器。</summary>
    public MqttAdapter Mqtt { get; }

    /// <summary>实例里的设备组。连接指南要靠它把站号对应到具体设备。</summary>
    public IReadOnlyList<RunDeviceGroup> DeviceGroups { get; init; } = [];

    /// <summary>组件 Id 到类型名的对照，供界面显示组件清单。</summary>
    public IReadOnlyDictionary<string, string> ComponentTypes { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>当前状态。</summary>
    public RunState State => _state;

    /// <summary>仿真时钟是否处于暂停状态。</summary>
    public bool IsPaused => _runner.IsPaused;

    /// <summary>当前倍速。1 为正常。</summary>
    public double Speed => _runner.Speed;

    /// <summary>已推进的仿真时长（秒）。</summary>
    public double ElapsedSeconds => _runner.ElapsedSeconds;

    /// <summary>暂停仿真时钟。已推进的步数保留，继续后接着走。</summary>
    public void PauseClock()
    {
        _runner.Pause();
        if (_state == RunState.Running)
        {
            _state = RunState.Paused;
        }
    }

    /// <summary>继续仿真时钟。暂停期间的挂钟时长不计入，不会突跳。</summary>
    public void ResumeClock()
    {
        _runner.Resume();
        if (_state == RunState.Paused)
        {
            _state = RunState.Running;
        }
    }

    /// <summary>单步推进。只在暂停时由界面调用；请求的步数固定。</summary>
    public void StepClock(int steps = 1) => _runner.RequestStep(steps);

    /// <summary>设置倍速。0.1~60。</summary>
    public void SetClockSpeed(double speed) => _runner.SetSpeed(speed);

    /// <summary>请求令牌只影响启动，不拥有已提交实例的生命周期。</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (State != RunState.Created)
            {
                throw new InvalidOperationException("实例已启动或停止。");
            }

            await Mqtt.StartAsync(Context, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _state = RunState.Running;
            // 诊断实验先准备 MQTT 和接线信息，首次成功激活后才开始计时。
            if (!IsExperiment)
            {
                StartClock();
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private void StartClock()
    {
        _runnerTask = _runner.RunAsync(_cts.Token, IsExperiment ? RecordEventAsync : null);
        _ = ObserveRunnerAsync(_runnerTask);
    }

    /// <summary>领取事务与关闭互斥，避免退出时漏掉刚提交的一次尝试。</summary>
    internal async Task CommitAttemptAsync(Func<Task> commit, CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (State != RunState.Running)
            {
                throw new RunConflictException("实例正在停止，无法领取。");
            }

            await commit();
            // 每次领取都在台账登记：实例停止时要据此写下结束时刻。
            // 上报观察另有限制，只对带实验类型的课次开放。
            _attemptRegistered = true;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    internal async Task<ExperimentSignal> ReportAsync(
        ExperimentLedger ledger, string kind, string tagId, CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (State != RunState.Running || !_attemptRegistered || _runnerTask is not { IsCompleted: false }
                || ExperimentSeconds is not double elapsed)
            {
                throw new ExperimentConflictException("请先激活本次实验，再上报观察。");
            }

            return await ledger.ReportAsync(Id, OwnerId, kind, tagId, elapsed, cancellationToken);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task RecordEventAsync(SimulationEvent occurrence, double elapsed)
    {
        await using AsyncServiceScope scope = _experimentScopes.CreateAsyncScope();
        ExperimentLedger ledger = scope.ServiceProvider.GetRequiredService<ExperimentLedger>();
        await ledger.AppendEventAsync(Id, occurrence.EventId,
            $"{occurrence.ComponentId}.{occurrence.TagName}", elapsed);
    }

    private async Task FinishAttemptAsync()
    {
        try
        {
            await using AsyncServiceScope scope = _experimentScopes.CreateAsyncScope();
            ExperimentLedger ledger = scope.ServiceProvider.GetRequiredService<ExperimentLedger>();
            if (_runnerTask?.IsFaulted == true || EvidenceWriteFailed)
            {
                await ledger.MarkInterruptedAsync(Id);
            }
            else
            {
                await ledger.EndAsync(Id);
            }
        }
        catch
        {
            EvidenceWriteFailed = true;
            throw;
        }
    }

    private async Task ObserveRunnerAsync(Task runner)
    {
        await runner.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (runner.IsFaulted || (runner.IsCanceled && !_cts.IsCancellationRequested))
        {
            EvidenceWriteFailed = IsExperiment;
            _logger.LogError(runner.Exception, "实例 {RunId} 推进失败，自动停止", Id);
            await StopAsync();
        }
    }

    /// <summary>激活、换端口、撤销及停止共享同一把异步锁。</summary>
    public async Task<bool> ActivateAsync(string ipAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ipAddress);
        await _lifecycle.WaitAsync();
        try
        {
            if (State != RunState.Running)
            {
                return false;
            }

            lock (_clients)
            {
                AllowedIp = ipAddress;
                LastConnectionAt = _clock.GetUtcNow();
            }

            if (Modbus is not null)
            {
                return true;
            }

            for (int attempt = 1; ; attempt++)
            {
                ModbusTcpAdapter adapter = new(new ModbusTcpOptions
                {
                    BoundAddress = _ports.BoundAddress,
                    UnitId = Context.ConnectionInfo.UnitId,
                    AuthorizeClient = Admit,
                    OnClientDisconnected = _ => Disconnected(),
                });

                try
                {
                    await adapter.StartAsync(Context, _cts.Token);
                    Modbus = adapter;
                    // 撤销激活只关监听，不回拨仿真。重连沿用这条时钟，重跑须先停止再领取。
                    if (IsExperiment && _runnerTask is null)
                    {
                        StartClock();
                    }
                    return true;
                }
                catch (SocketException exception)
                {
                    await adapter.DisposeAsync();
                    if (attempt >= 3 || !_ports.TryAllocate(out int next))
                    {
                        throw new InvalidOperationException("Modbus 端口暂时不可用，请稍后重试。", exception);
                    }

                    int previous = Port;
                    Context.ConnectionInfo.Port = next;
                    _ports.Release(previous);
                }
                catch
                {
                    await adapter.DisposeAsync();
                    throw;
                }
            }
        }
        finally
        {
            if (Modbus is null)
            {
                lock (_clients)
                {
                    AllowedIp = null;
                    LastConnectionAt = null;
                }
            }

            _lifecycle.Release();
        }
    }

    // 准入与计数不能分开，否则超时检查可能在两者之间撤销刚接入的会话。
    private bool Admit(string ipAddress)
    {
        lock (_clients)
        {
            if (!ipAddress.Equals(AllowedIp, StringComparison.Ordinal))
            {
                return false;
            }

            _connected++;
            return true;
        }
    }

    private void Disconnected()
    {
        lock (_clients)
        {
            if (--_connected == 0 && AllowedIp is not null)
            {
                LastConnectionAt = _clock.GetUtcNow();
            }
        }
    }

    /// <summary>传入截止时刻时，在锁内重新检查空闲条件。</summary>
    public async Task<bool> DeactivateAsync(DateTimeOffset? idleDeadline = null)
    {
        await _lifecycle.WaitAsync();
        try
        {
            return await CloseListenerAsync(idleDeadline);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task<bool> CloseListenerAsync(DateTimeOffset? idleDeadline)
    {
        if (Modbus is not { } adapter)
        {
            return false;
        }

        lock (_clients)
        {
            if (idleDeadline.HasValue && (_connected != 0 || LastConnectionAt > idleDeadline))
            {
                return false;
            }

            AllowedIp = null;
            LastConnectionAt = null;
            LastDeactivatedAt = _clock.GetUtcNow();
            Modbus = null;
        }

        await adapter.DisposeAsync();
        return true;
    }

    /// <summary>停止只执行一次；某个清理步骤失败不应阻止其余资源回收。</summary>
    public async Task<bool> StopAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (State == RunState.Stopped)
            {
                return false;
            }

            _state = RunState.Stopping;
            try
            {
                await CleanupAsync(_cts.CancelAsync);
                await CleanupAsync(() => CloseListenerAsync(null));
                if (_runnerTask is not null)
                {
                    await _runnerTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }

                // 推进任务退出前可能还在写最后一批事件。若提前关闭尝试，账本会拒绝这些迟到的写入。
                if (_attemptRegistered)
                {
                    await CleanupAsync(FinishAttemptAsync);
                }

                await CleanupAsync(() => Mqtt.StopAsync(CancellationToken.None));
                await CleanupAsync(() => Mqtt.DisposeAsync().AsTask());
            }
            finally
            {
                _state = RunState.Stopped;
                _cts.Dispose();
                await CleanupAsync(() => _release(this));
            }

            return true;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task CleanupAsync(Func<Task> cleanup)
    {
        try
        {
            await cleanup();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "实例 {RunId} 释放资源时发生异常", Id);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(StopAsync());
}
