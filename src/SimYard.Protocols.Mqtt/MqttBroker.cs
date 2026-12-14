using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MQTTnet.Protocol;
using MQTTnet.Server;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt;

/// <summary>Broker 的配置。</summary>
public sealed record MqttBrokerOptions
{
    /// <summary>监听地址。</summary>
    public IPAddress BoundAddress { get; init; } = IPAddress.Any;

    /// <summary>监听端口，0 表示由系统分配。</summary>
    public int Port { get; init; } = 1883;
}

/// <summary>
/// 平台内置的 MQTT Broker。
/// </summary>
/// <remarks>
/// <para>隔离靠三件事：连接时校验凭据、发布时校验主题前缀、订阅时校验主题过滤器。</para>
/// <para>凭据按运行实例发放，主题前缀形如 <c>sim/{runId}</c>，实例之间互不可见。</para>
/// </remarks>
public sealed class MqttBroker : IMqttBroker, IAsyncDisposable
{
    private readonly MqttBrokerOptions _options;
    private readonly MqttServerFactory _factory = new();
    private readonly Dictionary<string, CredentialEntry> _credentialsByUser = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _runIdByUser = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    private MqttServer? _server;

    /// <summary>创建 Broker。</summary>
    public MqttBroker(MqttBrokerOptions? options = null) => _options = options ?? new MqttBrokerOptions();

    /// <inheritdoc />
    public Uri Endpoint => new($"tcp://{_options.BoundAddress}:{BoundPort}");

    /// <summary>实际监听的端口。配置为 0 时由系统分配。</summary>
    public int BoundPort { get; private set; }

    /// <summary>启动 Broker。</summary>
    /// <remarks>
    /// 端口为 0 时由系统分配：先探一个空闲端口再交给 MQTTnet 绑定。
    /// 探测与绑定之间有极小的竞争窗口，并行启动多个实例时可能撞车，
    /// 因此绑定失败会换端口重试。
    /// </remarks>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        const int maxAttempts = 20;

        var candidate = _options.Port == 0 ? FreePort.Allocate() : _options.Port;

        for (var attempt = 1; ; attempt++)
        {
            var port = candidate;

            var options = _factory.CreateServerOptionsBuilder()
                .WithDefaultEndpoint()
                .WithDefaultEndpointBoundIPAddress(_options.BoundAddress)
                .WithDefaultEndpointPort(port)
                .Build();

            var server = _factory.CreateMqttServer(options);
            server.ValidatingConnectionAsync += OnValidatingConnectionAsync;
            server.InterceptingPublishAsync += OnInterceptingPublishAsync;
            server.InterceptingSubscriptionAsync += OnInterceptingSubscriptionAsync;

            try
            {
                await server.StartAsync();
            }
            catch (Exception exception)
                when (_options.Port == 0 && attempt < maxAttempts && IsAddressInUse(exception))
            {
                // 端口刚被别人抢走：往后挪一个再试。
                server.Dispose();
                candidate = candidate + 1 > 59999 ? FreePort.Allocate() : candidate + 1;
                Console.WriteLine($"[MqttBroker] 端口 {port} 被占用，换到 {candidate} 重试。");
                await Task.Delay(20, cancellationToken);
                continue;
            }

            _server = server;
            BoundPort = port;
            return;
        }
    }

    /// <summary>停止 Broker。</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_server is not null)
        {
            await _server.StopAsync(new MqttServerStopOptions());
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _server?.Dispose();
    }

    /// <inheritdoc />
    public MqttCredentials IssueCredentials(string runId)
    {
        var userName = $"sim-{runId}";
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var prefix = $"sim/{runId}";

        lock (_gate)
        {
            _credentialsByUser[userName] = new CredentialEntry(runId, password, prefix);
            _runIdByUser[userName] = runId;
        }

        return new MqttCredentials(userName, password, prefix);
    }

    /// <inheritdoc />
    public void RevokeCredentials(string runId)
    {
        lock (_gate)
        {
            foreach (var (userName, entry) in _credentialsByUser.ToArray())
            {
                if (entry.RunId == runId)
                {
                    _credentialsByUser.Remove(userName);
                    _runIdByUser.Remove(userName);
                }
            }
        }
    }

    /// <summary>取某个用户名允许访问的主题前缀；凭据不存在时返回 null。</summary>
    public string? GetTopicPrefix(string? userName)
    {
        if (string.IsNullOrEmpty(userName))
        {
            return null;
        }

        lock (_gate)
        {
            return _credentialsByUser.TryGetValue(userName, out var entry) ? entry.TopicPrefix : null;
        }
    }

    private Task OnValidatingConnectionAsync(ValidatingConnectionEventArgs args)
    {
        lock (_gate)
        {
            if (!_credentialsByUser.TryGetValue(args.UserName ?? string.Empty, out var entry)
                || !string.Equals(entry.Password, args.Password, StringComparison.Ordinal))
            {
                args.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                args.ReasonString = "凭据无效";
            }
        }

        return Task.CompletedTask;
    }

    private Task OnInterceptingPublishAsync(InterceptingPublishEventArgs args)
    {
        var prefix = GetTopicPrefix(args.UserName);
        var topic = args.ApplicationMessage?.Topic ?? string.Empty;

        if (prefix is null || !IsUnderPrefix(topic, prefix))
        {
            // 静默丢弃：不告诉越权方「这个主题存在」，也不把消息发出去。
            args.ProcessPublish = false;
        }

        return Task.CompletedTask;
    }

    private Task OnInterceptingSubscriptionAsync(InterceptingSubscriptionEventArgs args)
    {
        var prefix = GetTopicPrefix(args.UserName);
        var filter = args.TopicFilter?.Topic ?? string.Empty;

        if (prefix is null || !IsUnderPrefix(filter, prefix))
        {
            // MQTTnet 的 ProcessSubscription=false 只表示「不处理」，客户端仍会收到 Granted。
            // 要真正拒绝，必须给出协议层原因码。
            args.Response.ReasonCode = MqttSubscribeReasonCode.NotAuthorized;
            args.Response.ReasonString = "无权订阅该主题";
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 异常是不是「端口已被占用」。MQTTnet 会把多个监听器的异常包进
    /// AggregateException，所以要顺着内部异常找。
    /// </summary>
    private static bool IsAddressInUse(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException socket
                && socket.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>主题是否落在允许的前缀之下。前缀后面必须跟分隔符，避免 <c>sim/run1</c> 命中 <c>sim/run10</c>。</summary>
    private static bool IsUnderPrefix(string topic, string prefix) =>
        topic.StartsWith(prefix + "/", StringComparison.Ordinal);

    private sealed record CredentialEntry(string RunId, string Password, string TopicPrefix);
}
