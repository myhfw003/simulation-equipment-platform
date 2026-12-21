using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.Mqtt;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.Simulation;

/// <summary>实例层面的冲突：配额、端口池、状态机等。消息是给人看的。</summary>
internal sealed class RunConflictException(string message) : InvalidOperationException(message);

/// <summary>一页实例与符合条件的总数。</summary>
public sealed record PagedRuns(IReadOnlyList<RunInstance> Items, int Total);

/// <summary>停止运行实例的结果。</summary>
public enum StopOutcome
{
    /// <summary>实例已停止。</summary>
    Stopped,

    /// <summary>实例本来就已经停了。</summary>
    AlreadyStopped,

    /// <summary>实例不属于该用户，或从未存在。</summary>
    NotOwned,

    /// <summary>实例已不在（停止后被回收，或从未存在）。</summary>
    NotFound,
}

/// <summary>管理实例、端口、凭据及全宿主唯一的到期巡检。</summary>
public sealed partial class RunManager : IHostedService, IAsyncDisposable
{
    private readonly MqttBroker _broker;
    private readonly ModbusGateway _gateway;
    private readonly SimulationScheduler _scheduler;
    private readonly MqttAdapterOptions _mqttOptions;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RunManager> _logger;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, RunInstance> _runs = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private const int RecentStopLimit = 256;
    private readonly Dictionary<string, string> _recentStops = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _shutdown = new();
    private RunDeclarationStore? _declarations;
    private Func<RunDeclarationRow, Task<RunInstance?>>? _restorer;
    private bool _shuttingDown;
    private bool _restoring;
    private readonly Dictionary<string, long> _declarationIds = new(StringComparer.Ordinal);

    // 可以写日志的停止器由宿主设置；不设时只改内存状态（单元测试直接构造 RunManager 的情形）。
    private Func<RunInstance, string, Task>? _stopRecorder;

    /// <summary>声明式恢复的存储；由宿主注入后，实例的创建与停止会同步落库，启动时据此重建。</summary>
    internal RunDeclarationStore? Declarations
    {
        get => _declarations;
        set => _declarations = value;
    }

    /// <summary>声明式恢复时重建一个实例的委托（由宿主设置：走正常的场景展开路径）。</summary>
    internal Func<RunDeclarationRow, Task<RunInstance?>>? Restorer
    {
        get => _restorer;
        set => _restorer = value;
    }

    /// <summary>
    /// 声明式恢复委托：重启后按声明从原场景重新展开。由宿主在启动时设置（需要走 SceneService 的展开路径）。
    /// 返回 <c>(Instance, Error)</c>：声明对应的场景已不存在时抛出带明确消息的异常，由恢复循环跳过。
    /// </summary>
    internal Func<RunDeclarationRow, CancellationToken, Task<RunInstance>>? DeclarationRestorer { get; set; }

    /// <summary>最近一次启动时从声明恢复成功的实例数。</summary>
    public int LastRestoredCount { get; private set; }

    /// <summary>最近一次启动恢复时失败的声明数。</summary>
    public int LastRestoreFailedCount { get; private set; }
    private Task? _watchdog;
    private Task? _stopping;

    public RunManager(
        MqttBroker broker,
        IServiceScopeFactory scopeFactory,
        ModbusGateway gateway,
        SimulationScheduler scheduler,
        MqttAdapterOptions mqttOptions,
        ILogger<RunManager>? logger = null,
        TimeProvider? clock = null)
    {
        _broker = broker;
        _scopeFactory = scopeFactory;
        _gateway = gateway;
        _scheduler = scheduler;
        _mqttOptions = mqttOptions;
        _logger = logger ?? NullLogger<RunManager>.Instance;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>每个用户同时能有多少个运行实例；0 表示不限。默认 20。</summary>
    public int MaxRunsPerUser { get; init; } = 20;

    /// <summary>整个进程同时能有多少个运行实例；0 表示不限。默认 1000。</summary>
    public int MaxTotalRuns { get; init; } = 1000;

    /// <summary>实例最长运行分钟数；0 表示不到期。默认 240。</summary>
    public int MaxDurationMinutes { get; init; } = 240;

    /// <summary>教师与管理员实例的最长运行分钟数；0 表示不到期。默认 0（不限时长）。</summary>
    public int StaffMaxDurationMinutes { get; init; } = 0;

    /// <summary>每个实例默认保留的点位历史秒数。</summary>
    public int HistoryCapacitySeconds { get; init; } = RunHistory.DefaultCapacitySeconds;

    /// <summary>全部实例历史的总内存预算（MB），超出时按最久未访问优先缩短。</summary>
    public int HistoryBudgetMegabytes { get; init; } = 512;

    /// <summary>当前入队推进的实例数（调度器口径）。</summary>
    public int ActiveScheduled => _scheduler.ActiveCount;
    public int ActivationTimeoutMinutes { get; init; } = 120;
    public int ActivationCheckSeconds { get; init; } = 30;
    public string ModbusPublicHost { get; init; } = "127.0.0.1";
    public string MqttPublicHost { get; init; } = "127.0.0.1";

    /// <summary>节点号（多节点部署时写入实例 Id，如 run-n3-9f2a1c07）；0 表示单节点，Id 不带节点号。</summary>
    public int NodeId { get; init; }

    /// <summary>本节点对外可用的 API 地址（多节点时 connection-info 之外的提示与参考用）；未配置为空串。</summary>
    public string PublicApiUrl { get; init; } = string.Empty;

    /// <summary>
    /// 受信任网段：这些网段里的机器算「同网段」，实例开启同网段放行后可直接连 Modbus。
    /// </summary>
    /// <remarks>
    /// 网段范围由部署方决定（按对外地址自动推 /24，另可追加）。默认没有网段——
    /// 什么都不配就等于没有同网段放行这条通道。
    /// </remarks>
    public TrustedNetworks Trusted { get; init; } = TrustedNetworks.Empty;

    /// <summary>包含尚在启动的预留名额。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _runs.Count;
            }
        }
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaxRunsPerUser);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxTotalRuns);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxDurationMinutes);
        ArgumentOutOfRangeException.ThrowIfNegative(StaffMaxDurationMinutes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(HistoryCapacitySeconds);
        ArgumentOutOfRangeException.ThrowIfNegative(ActivationTimeoutMinutes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ActivationCheckSeconds);
        await _broker.StartAsync(cancellationToken);
        await RestoreDeclarationsAsync(cancellationToken);
        _watchdog = WatchdogAsync(_shutdown.Token);
    }

    /// <summary>
    /// 重启后按声明重建实例：逐个调用恢复委托（从原场景重新展开，仿真从起点重跑、历史不恢复），
    /// 新实例记下声明 Id 并把它写回声明；失败（场景已删、配额已满等）记日志并删除孤立声明。
    /// </summary>
    private async Task RestoreDeclarationsAsync(CancellationToken cancellationToken)
    {
        if (_declarations is null || DeclarationRestorer is null)
        {
            return;
        }

        IReadOnlyList<RunDeclarationRow> rows;
        try
        {
            await _declarations.RemoveOrphansAsync(cancellationToken);
            rows = await _declarations.ListAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "读取声明式恢复记录失败，跳过恢复");
            return;
        }

        // 恢复不受新建配额限制：之前的实例本来就占着名额，重启只是把它们找回来。
        int restored = 0;
        int failed = 0;
        _restoring = true;
        try
        {
            foreach (RunDeclarationRow row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await DeclarationRestorer(row, cancellationToken);
                    restored++;
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    failed++;
                    _logger.LogWarning(exception, "恢复声明实例 {DeclarationId}（{Name}）失败，已移除该声明", row.Id, row.Name);
                    await _declarations.RemoveAsync(row.Id, cancellationToken);
                }
            }
        }
        finally
        {
            _restoring = false;
        }

        LastRestoredCount = restored;
        LastRestoreFailedCount = failed;
    }

    /// <summary>
    /// 声明式恢复用的创建入口：按原名称、原归属、原创建时刻创建并立即启动；运行实例 Id 由调用方在成功后写回声明。
    /// </summary>
    internal async Task<RunInstance?> CreateRestoredAsync(RunDeclarationRow declaration, SceneTemplate template,
        IReadOnlyList<ModbusPartition> partitions, IReadOnlyList<RunDeviceGroup> deviceGroups,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        return await StartNewAsync(declaration.OwnerId, declaration.Name, template, partitions, deviceGroups, cancellationToken,
            RunHistory.BulkCapacitySeconds, declaration.CreatedAt, declaration.Id, declaration.Id);
    }

    /// <summary>公开的创建入口加声明元数据（场景展开路径用）：sourceSceneId 非空时创建后落一条声明。</summary>
    public Task<RunInstance> CreateFromSceneAsync(
        string ownerId,
        string name,
        SceneTemplate template,
        IReadOnlyList<ModbusPartition> partitions,
        IReadOnlyList<RunDeviceGroup>? deviceGroups,
        int sceneId,
        string mode,
        CancellationToken cancellationToken = default,
        int? historyCapacitySeconds = null,
        long? declarationId = null,
        DateTimeOffset? createdAt = null) =>
        StartNewAsync(ownerId, name, template, partitions, deviceGroups ?? [], cancellationToken, historyCapacitySeconds,
            createdAt, declarationId, sourceSceneId: sceneId, mode: mode);

    /// <summary>某用户的有效实例配额：账号单独设定的值优先，否则用全局 <see cref="MaxRunsPerUser"/>。0 表示不限。</summary>
    public async Task<int> EffectiveQuotaAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        AccountService accounts = scope.ServiceProvider.GetRequiredService<AccountService>();
        UserAccount? account = await accounts.FindAsync(ownerId, cancellationToken);
        return account?.RunQuota ?? MaxRunsPerUser;
    }

    /// <summary>预检能否再创建 <paramref name="count"/> 个实例（批量创建前置检查，避免开一半失败）。</summary>
    /// <param name="ownerId">归属用户。</param>
    /// <param name="count">本次要创建的数量。</param>
    /// <param name="quotaOverride">已查好的该用户配额；null 时按全局默认 <see cref="MaxRunsPerUser"/>。</param>
    public void EnsureCanCreate(string ownerId, int count, int? quotaOverride = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        int quota = quotaOverride ?? MaxRunsPerUser;
        lock (_gate)
        {
            if (_stopping is not null)
            {
                throw new RunConflictException("服务正在停止。");
            }

            if (MaxTotalRuns > 0 && _runs.Count + count > MaxTotalRuns)
            {
                throw new RunConflictException($"本节点同时最多运行 {MaxTotalRuns} 个实例，请稍后再试或联系管理员。");
            }

            if (quota > 0 && _runs.Values.Count(run => run.OwnerId == ownerId) + count > quota)
            {
                throw new RunConflictException($"每个用户最多创建 {quota} 个运行实例。");
            }

            if (_gateway.ReservedCount + count > _gateway.Capacity)
            {
                throw new RunConflictException("Modbus 网关站号已耗尽，请稍后再试或联系管理员。");
            }
        }
    }

    // 在 _gate 内检查总上限与用户配额（同步版，正式创建路径用）。
    private void CheckQuotaLocked(string ownerId, int count, int quota)
    {
        if (MaxTotalRuns > 0 && _runs.Count + count > MaxTotalRuns)
        {
            throw new RunConflictException($"本节点同时最多运行 {MaxTotalRuns} 个实例，请稍后再试或联系管理员。");
        }

        if (quota > 0 && _runs.Values.Count(run => run.OwnerId == ownerId) + count > quota)
        {
            throw new RunConflictException($"每个用户最多创建 {quota} 个运行实例。");
        }
    }

    /// <summary>先构建和验证，成功后才预留配额、租约、凭据。</summary>
    public Task<RunInstance> CreateAsync(
        string ownerId,
        string name,
        SceneTemplate template,
        CancellationToken cancellationToken = default) =>
        StartNewAsync(ownerId, name, template, [], [], cancellationToken);

    /// <summary>
    /// 创建带设备组的运行实例。
    /// </summary>
    /// <param name="ownerId">归属用户。</param>
    /// <param name="name">实例名称。</param>
    /// <param name="template">场景模板。</param>
    /// <param name="partitions">
    /// Modbus 接入分区：一个设备组一个站号。为空时退回单一站号的老行为。
    /// </param>
    /// <param name="deviceGroups">
    /// 设备组元数据：站号对应到哪些设备。连接指南靠它生成点表与示例代码。
    /// </param>
    /// <param name="cancellationToken">取消令牌。</param>
    public Task<RunInstance> CreateAsync(
        string ownerId,
        string name,
        SceneTemplate template,
        IReadOnlyList<ModbusPartition> partitions,
        IReadOnlyList<RunDeviceGroup>? deviceGroups = null,
        CancellationToken cancellationToken = default,
        int? historyCapacitySeconds = null) =>
        StartNewAsync(ownerId, name, template, partitions, deviceGroups ?? [], cancellationToken, historyCapacitySeconds);

    private async Task<RunInstance> StartNewAsync(
        string ownerId,
        string name,
        SceneTemplate template,
        IReadOnlyList<ModbusPartition> partitions,
        IReadOnlyList<RunDeviceGroup> deviceGroups,
        CancellationToken cancellationToken,
        int? historyCapacitySeconds = null,
        DateTimeOffset? createdAt = null,
        long? declarationId = null,
        long? restoreDeclarationId = null,
        int? sourceSceneId = null,
        string? mode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        cancellationToken.ThrowIfCancellationRequested();
        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(template);
        (UserRole role, int? quotaOverride) = await LookupOwnerAsync(ownerId, cancellationToken);
        int quota = quotaOverride ?? MaxRunsPerUser;
        int durationMinutes = MaxDurationMinutesFor(role);
        RunInstance instance;
        CancellationTokenSource startup;
        lock (_gate)
        {
            if (_stopping is not null)
            {
                throw new RunConflictException("服务正在停止。");
            }

            // 恢复不进配额检查：重启前已经占着名额，配置降低后也不能把原有实例丢掉。
            if (!_restoring)
            {
                CheckQuotaLocked(ownerId, 1, quota);
            }
            cancellationToken.ThrowIfCancellationRequested();
            string effectiveName = string.IsNullOrWhiteSpace(name) ? template.Name : name;
            instance = Reserve(ownerId, effectiveName, scene, partitions, deviceGroups,
                historyCapacitySeconds ?? HistoryCapacitySeconds, durationMinutes, createdAt, declarationId);
            startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        }
        using (startup)
        {
            try
            {
                await instance.StartAsync(startup.Token);
                startup.Token.ThrowIfCancellationRequested();
                if (_declarations is not null)
                {
                    if (instance.DeclarationId is not null)
                    {
                        // 恢复路径：旧声明保留，只把运行实例 Id 换成新的。
                        await _declarations.BindRunAsync(instance.DeclarationId.Value, instance.Id, startup.Token);
                        _declarationIds[instance.Id] = instance.DeclarationId.Value;
                    }
                    else if (sourceSceneId is not null)
                    {
                        // 新建：落一条声明，重启后据此重建（与创建实例同一路径，不经过异步队列）。
                        RunDeclarationRow row = await _declarations.AddAndBindAsync(sourceSceneId.Value, instance.Name,
                            ownerId, mode ?? "Independent", instance.CreatedAt, instance.Id, startup.Token);
                        _declarationIds[instance.Id] = row.Id;
                    }
                }

                return instance;
            }
            catch
            {
                await instance.DisposeAsync();
                lock (_gate)
                {
                    // 启动失败：停止清理时可能还没登记停止记录，这里把预留名额一并还掉。
                    _runs.Remove(instance.Id);
                    _gateway.Release(instance.Id);
                    _scheduler.Unregister(instance.SchedulerId);
                    _declarationIds.Remove(instance.Id);
                }

                throw;
            }
        }
    }

    /// <summary>按角色给出到期分钟数：教师与管理员用 <see cref="StaffMaxDurationMinutes"/>，学生用 <see cref="MaxDurationMinutes"/>。</summary>
    private int MaxDurationMinutesFor(UserRole role) =>
        role is UserRole.Teacher or UserRole.Admin ? StaffMaxDurationMinutes : MaxDurationMinutes;

    private async Task<(UserRole Role, int? QuotaOverride)> LookupOwnerAsync(string ownerId, CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        AccountService accounts = scope.ServiceProvider.GetRequiredService<AccountService>();
        UserAccount? account = await accounts.FindAsync(ownerId, cancellationToken);
        return (account?.Role ?? UserRole.Student, account?.RunQuota);
    }

    // 在 _gate 内预留；Created 占配额，但不会通过查询接口提前公布。
    private RunInstance Reserve(string ownerId, string name, BuiltScene scene,
        IReadOnlyList<ModbusPartition> partitions, IReadOnlyList<RunDeviceGroup> deviceGroups, int historyCapacitySeconds,
        int durationMinutes, DateTimeOffset? createdAt = null, long? declarationId = null)
    {
        // 运行实例 Id 每次新建都换一个（重启恢复也换新 Id，旧 Id 作废，避免客户端连到已消失的端点）。
        string runId;
        string prefix = NodeId > 0 ? $"run-n{NodeId}-" : "run-";
        do
        {
            byte[] id = System.Security.Cryptography.RandomNumberGenerator.GetBytes(4);
            runId = prefix + Convert.ToHexStringLower(id);
        }
        while (_runs.ContainsKey(runId));

        if (!_gateway.TryReserve(runId, out int port, out int unitId))
        {
            throw new RunConflictException("Modbus 网关站号已耗尽，请稍后再试或联系管理员。");
        }

        // 创建时确定端口与站号；激活时挂到网关上。多设备组时主站号取预留值，其余分区由网关顺延。
        // ConnectionInfo.UnitId 是默认站号（1）：单分区实例就是它；多分区实例的实际站号以分区为准。
        if (partitions.Count > 0)
        {
            partitions = partitions
                .Select((partition, index) => index == 0 ? partition with { UnitId = unitId } : partition)
                .ToList();
            deviceGroups = deviceGroups
                .Select((group, index) => index == 0 ? group with { UnitId = unitId } : group)
                .ToList();
        }

        try
        {
            // 设备组里的设备主题带站号；共享组只读，其主题前缀在 Broker 侧拒发。
            string[] groupComponents = deviceGroups
                .SelectMany(group => group.Devices)
                .Select(device => device.ComponentId)
                .ToArray();
            IReadOnlyList<MqttBinding> mqttBindings = [
                .. MqttDeviceBindings.For(scene.Engine, groupComponents),
                .. MqttDeviceBindings.ForGroups(deviceGroups),
            ];
            // 只读的是「命令主题」，不是整个组：共享设备的遥测与状态照常发布。
            List<string> readOnlyPrefixes = [];
            foreach (RunDeviceGroup group in deviceGroups.Where(group => !group.Writable))
            {
                foreach (RunDevice device in group.Devices)
                {
                    readOnlyPrefixes.Add($"sim/{runId}/g{group.UnitId}/{device.ComponentId}/command");
                }
            }
            MqttCredentials credentials = _broker.IssueCredentials(runId, readOnlyPrefixes);
            string brokerHost = _broker.Endpoint.Host;
            RunContext context = new()
            {
                RunId = runId,
                Engine = scene.Engine,
                ConnectionInfo = new RunConnectionInfo
                {
                    Port = port,
                    MqttHost = brokerHost == "0.0.0.0" ? IPAddress.Loopback.ToString() : brokerHost,
                    MqttPort = _broker.BoundPort,
                    MqttUserName = credentials.UserName,
                    MqttPassword = credentials.Password,
                    MqttTopicPrefix = credentials.TopicPrefix,
                },
                RegisterBindings = scene.RegisterBindings,
                ModbusPartitions = partitions,
                MqttBindings = mqttBindings,
            };

            RunInstance instance = new(runId, name, ownerId, context, new MqttAdapter(_mqttOptions), Release,
                _clock, _logger, Trusted, _scheduler, _gateway, historyCapacitySeconds, durationMinutes)
            {
                CreatedAt = createdAt ?? _clock.GetUtcNow(),
                DeclarationId = declarationId,
                NodeId = NodeId,
                DeviceGroups = deviceGroups,
                ComponentTypes = scene.Engine.Components.ToDictionary(
                    component => component.Id,
                    component => scene.ComponentTypes.GetValueOrDefault(component.Id, "Component"),
                    StringComparer.Ordinal),
            };
            _runs.Add(runId, instance);
            EnforceHistoryBudget();
            return instance;
        }
        catch
        {
            _broker.RevokeCredentials(runId);
            _gateway.Release(runId);
            throw;
        }
    }

    private async Task Release(RunInstance instance)
    {
        long? declarationId;
        bool removeDeclaration;
        lock (_gate)
        {
            if (_runs.GetValueOrDefault(instance.Id) != instance)
            {
                return;
            }

            _broker.RevokeCredentials(instance.Id);
            _gateway.Release(instance.Id);
            _scheduler.Unregister(instance.SchedulerId);
            _runs.Remove(instance.Id);
            _declarationIds.Remove(instance.Id, out long id);
            declarationId = id != 0 ? id : instance.DeclarationId;
            RememberStop(instance.Id, instance.OwnerId);
            // 宿主正常关闭时保留声明（重启后重建）；用户主动停止或到期则删掉声明。
            removeDeclaration = declarationId is not null && !_shuttingDown
                && instance.StopReason != RunStopReasons.HostShutdown;
        }

        if (removeDeclaration && _declarations is not null && declarationId is not null)
        {
            try
            {
                await _declarations.RemoveAsync(declarationId.Value);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "删除实例 {RunId} 的声明记录失败", instance.Id);
            }
        }

        // 凭据撤销只让后续发布被拒，已经建立的连接还挂着。
        // 显式断开，学生端才能立刻知道实例已经停了。
        await _broker.DisconnectClientsAsync(instance.Id);
    }

    // 停止后实例就从内存里消失了。留一份最近的归属记录，
    // 好让「本人重复停止」与「冒用他人实例」在审计里分得开。
    private void RememberStop(string runId, string ownerId)
    {
        _recentStops[runId] = ownerId;
        if (_recentStops.Count > RecentStopLimit)
        {
            string? oldest = _recentStops.Keys.FirstOrDefault();
            if (oldest is not null)
            {
                _recentStops.Remove(oldest);
            }
        }
    }

    // 和 _runs 一样，只能在 _gate 内访问。
    // 暂停的实例仍然对外可见：暂停只是时钟状态，不是生命周期终态。
    private bool IsPublished(RunInstance instance) =>
        instance.State is RunState.Running or RunState.Paused;

    public RunInstance? Find(string runId)
    {
        lock (_gate)
        {
            RunInstance? instance = _runs.GetValueOrDefault(runId);
            return instance is not null && IsPublished(instance) ? instance : null;
        }
    }

    /// <summary>
    /// 按连接令牌找出对应的实例。
    /// </summary>
    /// <remarks>
    /// 令牌是「准入证」，出示者未必是平台用户，所以要能从令牌本身定位到实例。
    /// 实例数量有限（受端口池约束），逐个比对哈希即可。
    /// </remarks>
    public RunInstance? FindByConnectionToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        RunInstance[] snapshot;
        lock (_gate)
        {
            snapshot = _runs.Values.ToArray();
        }

        return snapshot.FirstOrDefault(run => run.VerifyConnectionToken(token));
    }

    /// <summary>某用户的已发布实例数（内存口径，分页与配额提示用）。</summary>
    public int CountOwned(string ownerId)
    {
        lock (_gate)
        {
            return _runs.Values.Count(run => run.OwnerId == ownerId && IsPublished(run));
        }
    }

    /// <summary>全部已发布实例数。</summary>
    public int PublishedCount
    {
        get
        {
            lock (_gate)
            {
                return _runs.Values.Count(IsPublished);
            }
        }
    }

    /// <summary>全部实例点位历史的估算总字节数（受 <see cref="HistoryBudgetMegabytes"/> 约束）。</summary>
    public long HistoryEstimatedBytes
    {
        get
        {
            lock (_gate)
            {
                return _runs.Values.Sum(run => run.History.EstimatedBytes);
            }
        }
    }

    /// <summary>超出历史内存预算时，按最久未访问优先调小实例的保留秒数（不低于 <see cref="RunHistory.MinCapacitySeconds"/>）。</summary>
    private void EnforceHistoryBudget()
    {
        if (HistoryBudgetMegabytes <= 0)
        {
            return;
        }

        long budget = (long)HistoryBudgetMegabytes * 1024 * 1024;
        long total = _runs.Values.Sum(run => run.History.EstimatedBytes);
        if (total <= budget)
        {
            return;
        }

        foreach (RunInstance run in _runs.Values.OrderBy(run => run.History.LastAccessTimestamp).ToList())
        {
            if (total <= budget)
            {
                break;
            }

            RunHistory history = run.History;
            int capacity = history.CapacitySeconds;
            if (capacity <= RunHistory.MinCapacitySeconds)
            {
                continue;
            }

            long excess = total - budget;
            int cut = (int)Math.Ceiling(excess / (double)Math.Max(1, history.BytesPerSecond)) + 1;
            int target = Math.Max(RunHistory.MinCapacitySeconds, capacity - cut);
            if (target < capacity)
            {
                history.Resize(target);
                total = _runs.Values.Sum(item => item.History.EstimatedBytes);
            }
        }
    }

    public IReadOnlyList<RunInstance> ListFor(string ownerId)
    {
        lock (_gate)
        {
            return _runs.Values
                .Where(run => run.OwnerId == ownerId && IsPublished(run))
                .OrderBy(run => run.CreatedAt)
                .ToList();
        }
    }

    /// <summary>某用户已发布实例的分页视图（按创建时间升序）。千级实例时列表接口不再一次返回全部。</summary>
    public PagedRuns PageFor(string ownerId, int skip, int take)
    {
        lock (_gate)
        {
            IEnumerable<RunInstance> query = _runs.Values
                .Where(run => run.OwnerId == ownerId && IsPublished(run))
                .OrderBy(run => run.CreatedAt);
            return Page(query, skip, take);
        }
    }

    /// <summary>全部已发布实例的分页视图（教师与管理员用）。</summary>
    public PagedRuns PageAll(int skip, int take, string? ownerId = null)
    {
        lock (_gate)
        {
            IEnumerable<RunInstance> query = _runs.Values
                .Where(run => IsPublished(run) && (ownerId is null || run.OwnerId == ownerId))
                .OrderBy(run => run.CreatedAt);
            return Page(query, skip, take);
        }
    }

    private static PagedRuns Page(IEnumerable<RunInstance> ordered, int skip, int take)
    {
        List<RunInstance> all = ordered.ToList();
        return new PagedRuns(all.Skip(skip).Take(take).ToList(), all.Count);
    }

    /// <summary>全部已发布实例，供教师巡视与管理员排障使用。</summary>
    public IReadOnlyList<RunInstance> ListAll()
    {
        lock (_gate)
        {
            return _runs.Values
                .Where(IsPublished)
                .OrderBy(run => run.CreatedAt)
                .ToList();
        }
    }

    /// <summary>
    /// 实例级写开关。关掉时整个实例变只读工位：Modbus 拒写，MQTT 命令主题拒发。
    /// </summary>
    /// <param name="runId">运行实例 Id。</param>
    /// <param name="enabled">true 表示允许写。</param>
    /// <returns>实例不存在时返回 false。</returns>
    /// <remarks>
    /// 默认是允许写的——学生程序要能控执行器。只读工位是教师演示「多组同看一份设备、
    /// 但谁都别动」时才用的开关，不是默认状态。
    /// </remarks>
    public bool SetWriteEnabled(string runId, bool enabled)
    {
        RunInstance? run = Find(runId);
        if (run is null)
        {
            return false;
        }

        run.Context.WriteAllowed = enabled;

        List<string> prefixes = [];
        // 共享组本来就只读：命令主题一直拒发，与写开关无关。
        foreach (RunDeviceGroup group in run.DeviceGroups.Where(group => !group.Writable))
        {
            prefixes.AddRange(CommandTopics(runId, group));
        }

        // 开关关掉：整实例的命令主题都拒发。
        if (!enabled)
        {
            foreach (RunDeviceGroup group in run.DeviceGroups)
            {
                prefixes.AddRange(CommandTopics(runId, group));
            }
        }

        _broker.SetReadOnlyPrefixes(runId, prefixes);
        return true;
    }

    /// <summary>设备组里各设备的命令主题。</summary>
    private static IEnumerable<string> CommandTopics(string runId, RunDeviceGroup group) =>
        group.Devices.Select(device => $"sim/{runId}/g{group.UnitId}/{device.ComponentId}/command");

    /// <summary>只有实际停止的调用返回 Stopped；其余调用不重复归还租约。</summary>
    /// <param name="ownerId">发起停止的人。</param>
    /// <param name="runId">运行实例 Id。</param>
    /// <param name="participant">发起停止的是共享实例的参与者。参与者与创建者同权。</param>
    public async Task<StopOutcome> StopAsync(string ownerId, string runId, bool participant = false, string reason = RunStopReasons.User)
    {
        RunInstance? instance;
        lock (_gate)
        {
            // 这里查全部实例，不查「已发布」的：正在停止中的实例（状态 Stopping）
            // 对本人重复停止应当算作已停止，而不是越权。
            instance = _runs.GetValueOrDefault(runId);
        }

        if (instance is null)
        {
            lock (_gate)
            {
                // 实例已不在：本人重复停止与越权在这里分开。
                return _recentStops.TryGetValue(runId, out string? previous)
                    && previous.Equals(ownerId, StringComparison.Ordinal)
                    ? StopOutcome.AlreadyStopped
                    : StopOutcome.NotOwned;
            }
        }

        if (!instance.OwnerId.Equals(ownerId, StringComparison.Ordinal) && !participant)
        {
            return StopOutcome.NotOwned;
        }

        return await instance.StopAsync(reason) ? StopOutcome.Stopped : StopOutcome.AlreadyStopped;
    }

    /// <summary>
    /// 教师或管理员停止他人的实例：课堂收尾用。
    /// </summary>
    /// <remarks>
    /// 归属校验由调用方的角色判定完成，这里只负责停。停止仍会归还端口、
    /// 撤销凭据并断开该实例的 MQTT 会话。
    /// </remarks>
    public async Task<StopOutcome> StopByTeacherAsync(string runId)
    {
        RunInstance? instance;
        lock (_gate)
        {
            instance = _runs.GetValueOrDefault(runId);
        }

        if (instance is null)
        {
            return StopOutcome.NotFound;
        }

        return await instance.StopAsync() ? StopOutcome.Stopped : StopOutcome.AlreadyStopped;
    }

    private async Task WatchdogAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(ActivationCheckSeconds), _clock);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                RunInstance[] snapshot;
                lock (_gate)
                {
                    snapshot = _runs.Values.Where(IsPublished).ToArray();
                }

                DateTimeOffset now = _clock.GetUtcNow();
                foreach (RunInstance instance in snapshot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        await ExpireAsync(instance, now);
                    }
                    catch (Exception exception)
                    {
                        _logger.LogError(exception, "实例 {RunId} 到期处理失败", instance.Id);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 宿主退出。
        }
    }

    private async Task ExpireAsync(RunInstance instance, DateTimeOffset now)
    {
        int durationMinutes = instance.DurationMinutes;
        bool expired = durationMinutes > 0 && now - instance.CreatedAt >= TimeSpan.FromMinutes(durationMinutes);
        bool changed = expired
            ? await instance.StopAsync(RunStopReasons.User)
            : await instance.DeactivateAsync(now.AddMinutes(-ActivationTimeoutMinutes));
        if (!changed)
        {
            return;
        }

        using IServiceScope scope = _scopeFactory.CreateScope();
        AuditService audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        await audit.RecordAsync(
            expired ? "run.stop.timeout" : "run.deactivate.timeout",
            instance.OwnerId,
            "run",
            instance.Id,
            expired ? $"达到 {durationMinutes} 分钟运行上限" : $"{ActivationTimeoutMinutes} 分钟没有客户端连接");
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _shuttingDown = true;
            return _stopping ??= ShutdownAsync(_runs.Values.ToArray());
        }
    }

    private async Task ShutdownAsync(RunInstance[] snapshot)
    {
        await _shutdown.CancelAsync();
        if (_watchdog is not null)
        {
            await _watchdog;
        }

        // 宿主关闭时保留声明，重启后重建；其余停止原因（到期等）照常删除声明。
        await Task.WhenAll(snapshot.Select(instance => instance.StopAsync(RunStopReasons.HostShutdown)));
        await _broker.StopAsync();
        await _gateway.DisposeAsync();
        await _scheduler.DisposeAsync();
        _shutdown.Dispose();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));
}
