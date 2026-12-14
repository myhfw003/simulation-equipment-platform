using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;
using SimYard.Protocols.Mqtt;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.Simulation;

/// <summary>
/// 运行实例管理器：负责实例的创建、查询、停止与资源回收。
/// </summary>
/// <remarks>
/// 资源归属校验集中在这里，Controller 不自己判断——这是架构设计 §6.2 的要求。
/// </remarks>
public sealed class RunManager : IAsyncDisposable
{
    private readonly MqttBroker _broker;
    private readonly PortPool _ports;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Dictionary<string, RunInstance> _runs = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly CancellationTokenSource _watchdog = new();

    /// <summary>创建管理器。</summary>
    public RunManager(MqttBroker broker, IServiceScopeFactory scopeFactory, PortPool? ports = null)
    {
        _broker = broker;
        _scopeFactory = scopeFactory;
        _ports = ports ?? new PortPool();
    }

    /// <summary>每个用户最多可创建的实例数。</summary>
    public int MaxRunsPerUser { get; init; } = 2;

    /// <summary>
    /// 激活后多久没有客户端连接就自动撤销。默认 2 小时。
    /// </summary>
    /// <remarks>
    /// 学生上完课忘了撤销，端口会一直开着；而端口开着就意味着隔离有洞。
    /// </remarks>
    public int ActivationTimeoutMinutes { get; init; } = 120;

    /// <summary>看门狗的检查间隔（秒）。默认 30 秒。</summary>
    public int ActivationCheckSeconds { get; init; } = 30;

    /// <summary>当前实例数。</summary>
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

    /// <summary>创建一个运行实例并启动它。</summary>
    /// <exception cref="InvalidOperationException">超出配额或端口池耗尽。</exception>
    public async Task<RunInstance> CreateAsync(
        string ownerId,
        string name,
        SceneTemplate template,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        lock (_gate)
        {
            var owned = _runs.Values.Count(run => run.OwnerId == ownerId && run.State != RunState.Stopped);
            if (owned >= MaxRunsPerUser)
            {
                throw new InvalidOperationException($"每个用户最多创建 {MaxRunsPerUser} 个运行实例。");
            }
        }

        if (!_ports.TryAllocate(out var port))
        {
            throw new InvalidOperationException("Modbus 端口池已耗尽，请稍后再试或联系管理员。");
        }

        // 目前只有内置的温室模板；场景模板存储落地后，这里按 template 的组件清单构建。
        var scene = GreenhouseTemplate.CreateBuilder().Build(template);
        var runId = NewRunId();
        var credentials = _broker.IssueCredentials(runId);

        var context = new RunContext
        {
            RunId = runId,
            Engine = scene.Engine,
            ConnectionInfo = new RunConnectionInfo
            {
                Host = "127.0.0.1",
                Port = port,
                UnitId = 1,
                MqttHost = "127.0.0.1",
                MqttPort = _broker.BoundPort,
                MqttUserName = credentials.UserName,
                MqttPassword = credentials.Password,
                MqttTopicPrefix = credentials.TopicPrefix,
            },
            RegisterBindings = scene.RegisterBindings,
            MqttBindings = MqttDeviceBindings.Default,
        };

        var instance = new RunInstance(
            runId,
            string.IsNullOrWhiteSpace(name) ? template.Name : name,
            ownerId,
            context,
            new MqttAdapter(),
            _ports,
            port);

        try
        {
            await instance.StartAsync();
        }
        catch
        {
            _broker.RevokeCredentials(runId);
            _ports.Release(port);
            await instance.DisposeAsync();
            throw;
        }

        lock (_gate)
        {
            _runs[runId] = instance;
        }

        _ = Task.Run(() => WatchdogAsync(_watchdog.Token), CancellationToken.None);

        return instance;
    }

    /// <summary>按 Id 查找实例。</summary>
    public RunInstance? Find(string runId)
    {
        lock (_gate)
        {
            return _runs.GetValueOrDefault(runId);
        }
    }

    /// <summary>列出某个用户的实例。</summary>
    public IReadOnlyList<RunInstance> ListFor(string ownerId)
    {
        lock (_gate)
        {
            return _runs.Values
                .Where(run => run.OwnerId == ownerId)
                .OrderBy(run => run.CreatedAt)
                .ToList();
        }
    }

    /// <summary>停止实例。归属不符时返回 false。</summary>
    public async Task<bool> StopAsync(string ownerId, string runId)
    {
        var instance = Find(runId);
        if (instance is null || !instance.OwnerId.Equals(ownerId, StringComparison.Ordinal))
        {
            return false;
        }

        await instance.StopAsync();
        _broker.RevokeCredentials(runId);
        _ports.Release(instance.Port);

        lock (_gate)
        {
            _runs.Remove(runId);
        }

        await instance.DisposeAsync();
        return true;
    }

    /// <summary>定期检查：激活后长时间没有客户端连上的实例，自动撤销激活。</summary>
    private async Task WatchdogAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, ActivationCheckSeconds)), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await ExpireIdleActivationsAsync();
        }
    }

    private async Task ExpireIdleActivationsAsync()
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(-Math.Max(0, ActivationTimeoutMinutes));

        List<RunInstance> candidates;
        lock (_gate)
        {
            candidates = _runs.Values.ToList();
        }

        foreach (var instance in candidates)
        {
            if (!instance.IsActivated
                || instance.LastConnectionAt is null
                || instance.LastConnectionAt > deadline)
            {
                continue;
            }

            await instance.DeactivateAsync();

            using var scope = _scopeFactory.CreateScope();
            var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
            await audit.RecordAsync(
                "run.deactivate.timeout",
                instance.OwnerId,
                "run",
                instance.Id,
                $"{ActivationTimeoutMinutes} 分钟没有客户端连接",
                null);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _watchdog.CancelAsync();
        List<RunInstance> instances;
        lock (_gate)
        {
            instances = _runs.Values.ToList();
            _runs.Clear();
        }

        foreach (var instance in instances)
        {
            _broker.RevokeCredentials(instance.Id);
            _ports.Release(instance.Port);
            await instance.DisposeAsync();
        }
    }

    /// <summary>实例 Id：短、随机、不含用户信息。</summary>
    private static string NewRunId() =>
        "run-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

}
