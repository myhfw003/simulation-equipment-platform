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
public sealed class RunInstance : IAsyncDisposable, IModbusStationAccess
{
    private readonly CancellationTokenSource _cts = new();
    private readonly SimulationRunner _runner;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _clients = new();
    private readonly Func<RunInstance, Task> _release;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly TrustedNetworks _trusted;
    private int _connected;
    private volatile RunState _state = RunState.Created;

    internal RunInstance(
        string id,
        string name,
        string ownerId,
        RunContext context,
        MqttAdapter mqtt,
        Func<RunInstance, Task> release,
        TimeProvider clock,
        ILogger logger,
        TrustedNetworks trusted,
        SimulationScheduler scheduler,
        ModbusGateway modbus,
        int historyCapacitySeconds = RunHistory.DefaultCapacitySeconds,
        int durationMinutes = 0)
    {
        Id = id;
        DurationMinutes = durationMinutes;
        Name = name;
        OwnerId = ownerId;
        Context = context;
        Mqtt = mqtt;
        _release = release;
        _clock = clock;
        _logger = logger;
        _trusted = trusted;
        CreatedAt = clock.GetUtcNow();
        _runner = new SimulationRunner(context.Engine, clock);
        _scheduler = scheduler;
        _schedulerId = scheduler.Register(this);
        _modbus = modbus;
        // 点位键在创建时算好（组件在构建场景时已声明全部点位），帧内存值数组。
        History = new RunHistory(
            [.. context.Engine.Snapshot().Select(tag => tag.ComponentId + "." + tag.TagName)],
            Math.Max(1, historyCapacitySeconds));
    }

    private readonly ModbusGateway _modbus;

    /// <summary>激活期间挂到网关上的站号（共享端口模式）。未激活为 null。</summary>
    private IReadOnlyList<ModbusStation>? _stations;

    private readonly SimulationScheduler _scheduler;
    private readonly long _schedulerId;

    internal long SchedulerId => _schedulerId;

    /// <summary>本实例的最长运行分钟数（创建时按归属者角色确定）；0 表示不到期。</summary>
    public int DurationMinutes { get; }

    /// <summary>实例所属节点号（Cluster:NodeId；单节点为 0）。</summary>
    public int NodeId { get; init; }

    /// <summary>最近一次停止的原因（用户停止、到期或宿主关闭）。</summary>
    public string StopReason { get; private set; } = RunStopReasons.User;

    /// <summary>声明式恢复记录 Id：从场景展开、重启时要重建的实例才有值；对应用户手动停掉后置空。</summary>
    public long? DeclarationId { get; init; }

    /// <summary>所属场景 Id 与名称（重启恢复用）；不是从场景展开的实例为 null。</summary>
    public int? SourceSceneId { get; init; }

    /// <summary>所属场景名称；场景已删时为空串。</summary>
    public string SourceSceneName { get; init; } = string.Empty;

    /// <summary>实例 Id。</summary>
    public string Id { get; }

    /// <summary>实例名称。</summary>
    public string Name { get; }

    /// <summary>归属用户。资源归属校验的依据。</summary>
    public string OwnerId { get; }

    /// <summary>创建时间。</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>分配到的 Modbus TCP 端口。激活时若端口被占会换一个。</summary>
    public int Port => Context.ConnectionInfo.Port;

    /// <summary>协议层的运行句柄。</summary>
    public RunContext Context { get; }

    /// <summary>仿真内核。</summary>
    public SimulationEngine Engine => Context.Engine;

    /// <summary>激活期间挂到网关上的站号。未激活为 null——站号还没有登记到端口上。</summary>
    public IReadOnlyList<int>? ActiveUnits => _stations?.Select(station => station.UnitId).ToArray();

    /// <summary>允许连入的来源 IP。共享实例里多人各自激活，名单里会有好几个。</summary>
    public IReadOnlyList<string> AllowedIps => _allowedIps.ToArray();

    /// <summary>最近一次激活绑定的 IP，只用于界面展示。</summary>
    public string? AllowedIp => _allowedIps.Count > 0 ? _allowedIps[^1] : null;

    private readonly List<string> _allowedIps = [];

    /// <summary>是否放行受信任网段内的来源地址。</summary>
    /// <remarks>
    /// 教学场景：教师开一个实例，全班学生的程序都从各自电脑连上来，
    /// 不必每人先在自己机器上点一次激活。开关由归属者或参与者控制。
    /// </remarks>
    public bool SameSubnetAllowed
    {
        get
        {
            lock (_clients)
            {
                return _sameSubnetAllowed;
            }
        }
    }

    private bool _sameSubnetAllowed;

    /// <summary>是否已经签发过连接令牌。</summary>
    public bool HasConnectionToken
    {
        get
        {
            lock (_clients)
            {
                return _connectionTokenHash is not null;
            }
        }
    }

    /// <summary>连接令牌的签发时刻。没有令牌时为 null。</summary>
    public DateTimeOffset? ConnectionTokenCreatedAt
    {
        get
        {
            lock (_clients)
            {
                return _connectionTokenCreatedAt;
            }
        }
    }

    private string? _connectionTokenHash;
    private DateTimeOffset? _connectionTokenCreatedAt;

    /// <summary>
    /// 签发连接令牌，返回明文。服务端只留哈希——丢了就重新签发。
    /// </summary>
    /// <remarks>
    /// 令牌是「准入证」：对方拿它换一次准入，服务端把对方的来源 IP 放进名单，
    /// 之后他那台机器就能用标准 Modbus 工具直接连。重新签发会让旧令牌失效。
    /// </remarks>
    public string IssueConnectionToken()
    {
        string token = ConnectionToken.New();
        lock (_clients)
        {
            _connectionTokenHash = ConnectionToken.Hash(token);
            _connectionTokenCreatedAt = _clock.GetUtcNow();
        }

        return token;
    }

    /// <summary>作废当前令牌。已经换到准入的来源 IP 不受影响。</summary>
    public bool RevokeConnectionToken()
    {
        lock (_clients)
        {
            bool existed = _connectionTokenHash is not null;
            _connectionTokenHash = null;
            _connectionTokenCreatedAt = null;
            return existed;
        }
    }

    /// <summary>校验令牌是否与本实例当前签发的那个一致。</summary>
    public bool VerifyConnectionToken(string token)
    {
        lock (_clients)
        {
            return _connectionTokenHash is not null && ConnectionToken.Matches(_connectionTokenHash, token);
        }
    }

    /// <summary>Modbus 接入是否已激活（站号已挂到端口上）。</summary>
    public bool IsActivated => _stations is not null;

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
    public double ElapsedSeconds => Engine.ElapsedSeconds;

    /// <summary>每仿真秒一帧的点位历史（默认最近 30 分钟，批量开的实例可设短一些）。只读，随实例停止一起回收。</summary>
    public RunHistory History { get; }

    /// <summary>暂停仿真时钟。已推进的步数保留，继续后接着走。</summary>
    public void PauseClock()
    {
        _runner.Pause();
        if (_state == RunState.Running)
        {
            _state = RunState.Paused;
        }

        _scheduler.Notify(_schedulerId);
    }

    /// <summary>继续仿真时钟。暂停期间的挂钟时长不计入，不会突跳。</summary>
    public void ResumeClock()
    {
        _runner.Resume();
        if (_state == RunState.Paused)
        {
            _state = RunState.Running;
        }

        _scheduler.Notify(_schedulerId);
    }

    /// <summary>单步推进。只在暂停时由界面调用；请求的步数固定。</summary>
    public void StepClock(int steps = 1)
    {
        _runner.RequestStep(steps);
        _scheduler.Notify(_schedulerId);
    }

    /// <summary>设置倍速。0.1~60。</summary>
    public void SetClockSpeed(double speed)
    {
        _runner.SetSpeed(speed);
        _scheduler.Notify(_schedulerId);
    }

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
            StartClock();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private void StartClock()
    {
        // 仿真起点 = 启动时刻；不设基准的话调度器会把开机以来的时长都当成待推进。
        _runner.ResetBase();
        // 历史帧在每轮推进后由 RecordHistoryFrame 记录（步计数已更新）。
        _running = true;
        _scheduler.Notify(_schedulerId);
    }

    // 只由调度器线程调用：推进一次并记历史帧。
    private volatile bool _running;

    internal long ComputeNextDue(long now) => _state == RunState.Running || _state == RunState.Paused || _state == RunState.Created
        ? (_running ? _runner.ComputeNextDue(now) : long.MaxValue)
        : long.MaxValue;

    internal void StepFromScheduler()
    {
        int steps = _runner.StepDue();
        if (steps <= 0)
        {
            return;
        }

        try
        {
            // 整批推进后再记历史帧（此时步计数已经加上）。
            _runner.AdvanceFromScheduler(steps);
            RecordHistoryFrame();
            double jitter = _runner.ClockJitterMilliseconds(_clock.GetTimestamp());
            if (double.IsFinite(jitter) && jitter != 0)
            {
                SimulationMetrics.RecordJitter(jitter);
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "实例 {RunId} 推进失败，自动停止", Id);
            _ = StopAsync();
        }
    }

    /// <summary>整批推进后（步计数已更新）按仿真秒边界记一帧历史；两步/单步推进可能跨过多个整秒，这里补当前秒。</summary>
    private void RecordHistoryFrame()
    {
        double elapsed = ElapsedSeconds;
        if (!double.IsFinite(elapsed) || elapsed < 0)
        {
            return;
        }

        long second = (long)Math.Floor(elapsed + 1e-6);
        // 第 0 秒是仿真起点：传感器尚未完成首次有效采样，不记这一帧；第一帧落在第 1 个整秒。
        if (second <= 0 || second <= History.LastRecordedSecond)
        {
            return;
        }

        History.Record(elapsed, Engine.SimTime, Engine.Snapshot());
    }

    /// <summary>激活、换端口、撤销及停止共享同一把异步锁。</summary>
    public async Task<bool> ActivateAsync(string ipAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ipAddress);
        await _lifecycle.WaitAsync();
        try
        {
            if (State is not (RunState.Running or RunState.Paused))
            {
                return false;
            }

            lock (_clients)
            {
                // 名单而不是单个 IP：共享实例里参与者来自不同机器，谁激活谁加进来。
                if (!_allowedIps.Contains(ipAddress, StringComparer.Ordinal))
                {
                    _allowedIps.Add(ipAddress);
                }

                LastConnectionAt = _clock.GetUtcNow();
            }

            if (_stations is not null)
            {
                return true;
            }

            _stations = await StartStationsAsync();
            // 撤销激活只摘站号，不回拨仿真。重连沿用这条时钟。
            return true;
        }
        finally
        {
            if (_stations is null)
            {
                lock (_clients)
                {
                    _allowedIps.Clear();
                    LastConnectionAt = null;
                }
            }

            _lifecycle.Release();
        }
    }

    /// <summary>
    /// 确保 Modbus 从站已在监听。已在监听则什么都不做。
    /// </summary>
    /// <remarks>
    /// 激活之外还需要「打开端口」的场景有两个：同网段放行，以及凭连接令牌换准入。
    /// 它们都只管准入，不该各自复制一份监听逻辑。
    /// </remarks>
    public async Task<bool> EnsureListeningAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_stations is not null)
            {
                return true;
            }

            if (State is not (RunState.Running or RunState.Paused))
            {
                return false;
            }

            _stations = await StartStationsAsync();
            return true;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// 把本实例的站号登记到 Modbus 网关（共享端口模式）。一个设备组一个站号；
    /// 没有设备组时按旧的单一站号行为登记一个站号。调用方须持有生命周期锁。
    /// </summary>
    private Task<IReadOnlyList<ModbusStation>> StartStationsAsync()
    {
        List<int> units = Context.ModbusPartitions.Count > 0
            ? Context.ModbusPartitions.Select(partition => partition.UnitId).ToList()
            : [Context.ConnectionInfo.UnitId];
        List<ModbusStation> stations = units
            .Select(unitId => new ModbusStation { UnitId = unitId, Run = Context, Access = this })
            .ToList();
        _modbus.Register(Id, stations);
        return Task.FromResult<IReadOnlyList<ModbusStation>>(stations);
    }

    // IModbusStationAccess：按（来源 IP，站号）的准入由本实例的三条通道判定。
    bool IModbusStationAccess.IsAllowed(string ipAddress)
    {
        lock (_clients)
        {
            // 三条放行通道：激活绑定的 IP、令牌换来的 IP、受信任网段。
            bool known = _allowedIps.Contains(ipAddress, StringComparer.Ordinal);
            return known || (_sameSubnetAllowed && _trusted.Contains(ipAddress));
        }
    }

    void IModbusStationAccess.OnRequest() => Connected();

    void IModbusStationAccess.OnClosed() => Disconnected();

    // 准入与计数不能分开，否则超时检查可能在两者之间撤销刚接入的会话。
    private void Connected()
    {
        lock (_clients)
        {
            _connected++;
        }
    }

    /// <summary>开关「同网段放行」。受信任网段由部署方配置，实例自己决定开不开。</summary>
    public void SetSameSubnetAllowed(bool allowed)
    {
        lock (_clients)
        {
            _sameSubnetAllowed = allowed;
        }
    }

    /// <summary>
    /// 把一个来源 IP 放进准入名单。出示连接令牌换准入时走这里。
    /// </summary>
    public void AllowIp(string ipAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ipAddress);
        lock (_clients)
        {
            if (!_allowedIps.Contains(ipAddress, StringComparer.Ordinal))
            {
                _allowedIps.Add(ipAddress);
            }
        }
    }

    /// <summary>
    /// 凭连接令牌换准入：核对令牌，把来源 IP 放进名单，并确保从站已在监听。
    /// </summary>
    /// <remarks>
    /// 顺序有意为之：先确认端口能开，再登记来源 IP。
    /// 否则令牌会白白消耗掉——对方拿到准入却连不上，端口却已经开着了。
    /// </remarks>
    /// <param name="token">出示的令牌明文。</param>
    /// <param name="ipAddress">出示者的来源地址。</param>
    /// <returns>令牌无效或实例不可用时返回 false。</returns>
    public async Task<bool> RedeemConnectionTokenAsync(string token, string ipAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ipAddress);
        if (!VerifyConnectionToken(token))
        {
            return false;
        }

        if (!await EnsureListeningAsync())
        {
            return false;
        }

        AllowIp(ipAddress);
        return true;
    }

    private void Disconnected()
    {
        lock (_clients)
        {
            if (--_connected == 0 && _allowedIps.Count > 0)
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

    private Task<bool> CloseListenerAsync(DateTimeOffset? idleDeadline)
    {
        if (_stations is not { } stations)
        {
            return Task.FromResult(false);
        }

        lock (_clients)
        {
            if (idleDeadline.HasValue && (_connected != 0 || LastConnectionAt > idleDeadline))
            {
                return Task.FromResult(false);
            }

            _allowedIps.Clear();
            LastConnectionAt = null;
            LastDeactivatedAt = _clock.GetUtcNow();
            _stations = null;
        }

        _modbus.Unregister(Id, stations);
        return Task.FromResult(true);
    }

    /// <summary>停止只执行一次；某个清理步骤失败不应阻止其余资源回收。</summary>
    public async Task<bool> StopAsync(string reason = RunStopReasons.User)
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (State == RunState.Stopped)
            {
                return false;
            }

            // 停止原因要在状态变成 Stopping 之前记下：Release 回调会立刻读它并落库。
            StopReason = reason;
            _state = RunState.Stopping;
            try
            {
                await CleanupAsync(_cts.CancelAsync);
                await CleanupAsync(() => CloseListenerAsync(null));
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

/// <summary>实例停止原因的固定取值（声明式恢复靠它决定重启后是否重建）。</summary>
public static class RunStopReasons
{
    /// <summary>用户主动停止或到期停止：不从场景恢复。</summary>
    public const string User = "user";

    /// <summary>宿主正常关闭：重启后按声明重建。</summary>
    public const string HostShutdown = "shutdown";
}
