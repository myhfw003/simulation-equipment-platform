using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MQTTnet.Formatter;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;
using SimYard.Core;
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
public sealed class MqttBroker : IMqttBroker, MqttServerInjector, IAsyncDisposable
{
    private readonly MqttBrokerOptions _options;
    private readonly MqttServerFactory _factory = new();
    private readonly Dictionary<string, CredentialEntry> _credentialsByUser = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MqttProtocolVersion> _protocolByClient = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _runIdByUser = new(StringComparer.Ordinal);
    // 客户端 Id 到运行实例的对照：连接时记下，实例停止时据此断开该实例的会话。
    private readonly Dictionary<string, string> _runIdByClient = new(StringComparer.Ordinal);
    // 服务端注入方式下，实例命令主题的转发目标：由宿主的 RunManager 在实例启动时登记。
    private readonly Dictionary<string, Func<string, string, bool>> _commandSinks = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    // 服务端注入消息的发送方标识前缀。注入消息没有登录用户名，拦截器必须认得它，否则会被当成越权发布丢弃。
    internal const string InjectSenderPrefix = "simyard-inject-";

    private MqttServer? _server;
    private int? _assignedPort;
    private int _connectedClientCount;

    /// <summary>创建 Broker。</summary>
    public MqttBroker(MqttBrokerOptions? options = null) => _options = options ?? new MqttBrokerOptions();

    /// <inheritdoc />
    public Uri Endpoint => new($"tcp://{_options.BoundAddress}:{BoundPort}");

    /// <summary>实际监听的端口。配置为 0 时由系统分配。</summary>
    public int BoundPort { get; private set; }

    /// <summary>当前连着的客户端数。</summary>
    public int ConnectedClientCount => Volatile.Read(ref _connectedClientCount);

    /// <summary>启动 Broker。</summary>
    /// <remarks>
    /// 端口为 0 时由系统分配：先探一个空闲端口再交给 MQTTnet 绑定。
    /// 探测与绑定之间有极小的竞争窗口，并行启动多个实例时可能撞车，
    /// 因此绑定失败会换端口重试。
    /// </remarks>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        const int maxAttempts = 20;

        // 端口一旦分配就记下来：重启时用同一个端口，设备端的重连才对得上。
        var reuseAssignedPort = _assignedPort is not null;
        var candidate = _options.Port == 0 ? (_assignedPort ?? FreePort.Allocate(_options.BoundAddress)) : _options.Port;

        for (var attempt = 1; ; attempt++)
        {
            var port = candidate;

            // MQTTnet 分别配置两个地址族；未选择的一侧必须显式停用。
            bool ipv4 = _options.BoundAddress.AddressFamily == AddressFamily.InterNetwork;
            var options = _factory.CreateServerOptionsBuilder()
                .WithDefaultEndpoint()
                .WithDefaultEndpointBoundIPAddress(ipv4 ? _options.BoundAddress : IPAddress.None)
                .WithDefaultEndpointBoundIPV6Address(ipv4 ? IPAddress.None : _options.BoundAddress)
                .WithDefaultEndpointPort(port)
                .Build();

            var server = _factory.CreateMqttServer(options);
            server.ValidatingConnectionAsync += OnValidatingConnectionAsync;
            server.InterceptingPublishAsync += OnInterceptingPublishAsync;
            server.InterceptingSubscriptionAsync += OnInterceptingSubscriptionAsync;
            server.ClientConnectedAsync += _ =>
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_server, server))
                    {
                        _connectedClientCount++;
                    }
                }

                return Task.CompletedTask;
            };
            server.ClientDisconnectedAsync += args =>
            {
                lock (_gate)
                {
                    // 停服后的旧连接回调可能晚于下一轮启动，不得污染新一轮统计。
                    if (ReferenceEquals(_server, server))
                    {
                        _connectedClientCount--;
                        _protocolByClient.Remove(args.ClientId ?? string.Empty);
                        _runIdByClient.Remove(args.ClientId ?? string.Empty);
                    }
                }

                return Task.CompletedTask;
            };

            lock (_gate)
            {
                _server = server;
            }

            try
            {
                await server.StartAsync();
            }
            catch (Exception exception)
            {
                ClearServer();
                server.Dispose();
                if (_options.Port != 0 || reuseAssignedPort || attempt >= maxAttempts || !IsAddressInUse(exception))
                {
                    throw;
                }

                // 端口刚被别人抢走：往后挪一个再试。
                candidate = candidate + 1 > 59999 ? FreePort.Allocate(_options.BoundAddress) : candidate + 1;
                Console.WriteLine($"[MqttBroker] 端口 {port} 被占用，换到 {candidate} 重试。");
                await Task.Delay(20, cancellationToken);
                continue;
            }

            BoundPort = port;
            _assignedPort = port;
            return;
        }
    }

    /// <summary>停止 Broker。</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_server is null)
        {
            return;
        }

        // 停完还要 Dispose：只停监听的话，已经建立的连接不会立刻断，
        // 客户端会一直以为自己连着，也就不会触发重连。
        await _server.StopAsync(new MqttServerStopOptions());
        _server.Dispose();
        ClearServer();
    }

    private void ClearServer()
    {
        lock (_gate)
        {
            _server = null;
            _connectedClientCount = 0;
            _protocolByClient.Clear();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _server?.Dispose();
    }

    /// <inheritdoc />
    /// <param name="runId">运行实例 Id。</param>
    /// <param name="readOnlyPrefixes">
    /// 只读主题前缀。落在这些前缀下的主题，发布一律拒绝：
    /// 共享设备只读，这条限制必须在服务端，不能只靠设备不订阅。
    /// </param>
    public MqttCredentials IssueCredentials(string runId, IReadOnlyList<string>? readOnlyPrefixes = null)
    {
        var userName = $"sim-{runId}";
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var prefix = $"sim/{runId}";

        lock (_gate)
        {
            _credentialsByUser[userName] = new CredentialEntry(
                runId, password, prefix, readOnlyPrefixes?.ToList() ?? []);
            _runIdByUser[userName] = runId;
        }

        return new MqttCredentials(userName, password, prefix);
    }

    /// <inheritdoc />
    public void SetReadOnlyPrefixes(string runId, IReadOnlyList<string> prefixes)
    {
        lock (_gate)
        {
            foreach (CredentialEntry entry in _credentialsByUser.Values)
            {
                if (!entry.RunId.Equals(runId, StringComparison.Ordinal))
                {
                    continue;
                }

                // 换掉整份清单：写开关切过来时，共享只读项要留着，实例自己的要跟着开关走。
                entry.ReadOnlyPrefixes.Clear();
                entry.ReadOnlyPrefixes.AddRange(prefixes);
                return;
            }
        }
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

    /// <inheritdoc />
    public async Task DisconnectClientsAsync(string runId)
    {
        MqttServer? server;
        string[] clientIds;
        lock (_gate)
        {
            server = _server;
            clientIds = _runIdByClient
                .Where(pair => pair.Value == runId)
                .Select(pair => pair.Key)
                .ToArray();
        }

        if (server is null)
        {
            return;
        }

        // 凭据已撤销，学生端即使重连也拿不到会话；这里再把还挂着的连接断掉，
        // 免得客户端以为自己还连着、一直收不到任何数据也不知道原因。
        foreach (string clientId in clientIds)
        {
            try
            {
                await server.DisconnectClientAsync(clientId, new MqttServerClientDisconnectOptions
                {
                    ReasonCode = MqttDisconnectReasonCode.AdministrativeAction,
                    ReasonString = "实例已停止",
                });
            }
            catch
            {
                // 连接可能已经自己断了：断开失败不影响其余资源的回收。
            }
        }
    }

    /// <summary>登记一个实例的命令转交目标（服务端注入方式）。返回的参数是主题与载荷，返回 false 表示不是本实例的命令。</summary>
    public void SetCommandSink(string runId, Func<string, string, bool> sink)
    {
        lock (_gate)
        {
            _commandSinks[runId] = sink;
        }
    }

    /// <summary>注销命令转交目标。</summary>
    public void ClearCommandSink(string runId)
    {
        lock (_gate)
        {
            _commandSinks.Remove(runId);
        }
    }

    bool MqttServerInjector.TryInject(string topic, string payload, int qos, bool retain) => TryInject(topic, payload, qos, retain);

    /// <summary>服务端注入：像已认证的设备客户端一样投递一条消息（保留消息会更新，订阅者按正常路由收到）。</summary>
    public bool TryInject(string topic, string payload, int qos, bool retain)
    {
        MqttServer? server;
        lock (_gate)
        {
            server = _server;
        }

        if (server is null)
        {
            return false;
        }

        try
        {
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(payload)
                .WithQualityOfServiceLevel((MqttQualityOfServiceLevel)qos)
                .WithRetainFlag(retain)
                .Build();
            // 发送方标识只用于区分来源，不参与认证与授权。
            var injected = new InjectedMqttApplicationMessage(message)
            {
                SenderClientId = InjectSenderPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)),
            };
            server.InjectApplicationMessage(injected).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryInjectConcat(string topic, string payload, int qos, bool retain)
    {
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(System.Text.Encoding.UTF8.GetBytes(payload))
            .WithQualityOfServiceLevel((MqttQualityOfServiceLevel)qos)
            .WithRetainFlag(retain)
            .Build();
        var injected = new InjectedMqttApplicationMessage(message) { SenderClientId = "zz-" + Guid.NewGuid().ToString("N") };
        _server!.InjectApplicationMessage(injected).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        return true;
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
            // 记下这个客户端用的协议版本：3.1.1 没有订阅失败原因码，
            // 越权订阅要用「断开连接」的方式拒绝。
            _protocolByClient[args.ClientId ?? string.Empty] = args.ProtocolVersion;

            // 定长比较口令：普通字符串比较会按字节提前退出，能被时序差推出前缀。
            if (!_credentialsByUser.TryGetValue(args.UserName ?? string.Empty, out var entry)
                || !SecretComparer.Matches(entry.Password, args.Password))
            {
                args.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                args.ReasonString = "凭据无效";
            }
            else
            {
                // 凭据属于哪个实例，就记在哪个实例名下：实例停止时要断开它的会话。
                _runIdByClient[args.ClientId ?? string.Empty] = entry.RunId;
            }
        }

        return Task.CompletedTask;
    }

    private Task OnInterceptingPublishAsync(InterceptingPublishEventArgs args)
    {
        // 服务端注入：来源是适配器自己，不经过前缀、只读与命令转交规则（消息内容本来就由平台生成）。
        if (args.ClientId?.StartsWith(InjectSenderPrefix, StringComparison.Ordinal) == true)
        {
            return Task.CompletedTask;
        }

        var prefix = GetTopicPrefix(args.UserName);
        var topic = args.ApplicationMessage?.Topic ?? string.Empty;

        if (prefix is null || !IsUnderPrefix(topic, prefix))
        {
            // 静默丢弃：不告诉越权方「这个主题存在」，也不把消息发出去。
            args.ProcessPublish = false;
            return Task.CompletedTask;
        }

        // 只读前缀：共享设备的命令主题。服务端直接拒发，不依赖设备端不订阅。
        // 只读项就是命令主题本身，所以要「等于或落在其下」才算命中。
        foreach (string readOnly in GetReadOnlyPrefixes(args.UserName))
        {
            if (string.Equals(topic, readOnly, StringComparison.Ordinal)
                || IsUnderPrefix(topic, readOnly))
            {
                args.ProcessPublish = false;
                return Task.CompletedTask;
            }
        }

        // 服务端注入方式下，设备没有客户端连接：命令由 Broker 转交给实例的命令接收目标。
        // 前缀与只读规则已在上方判定，这里只做转发。客户端连接方式下没有登记接收目标，命令照常路由给设备客户端。
        if (topic.EndsWith("/command", StringComparison.Ordinal))
        {
            Func<string, string, bool>? sink = GetCommandSink(args.UserName);
            if (sink is not null && !sink(topic, args.ApplicationMessage?.ConvertPayloadToString() ?? string.Empty))
            {
                args.ProcessPublish = false;
            }
        }

        return Task.CompletedTask;
    }

    private Func<string, string, bool>? GetCommandSink(string? userName)
    {
        if (string.IsNullOrEmpty(userName))
        {
            return null;
        }

        lock (_gate)
        {
            return _credentialsByUser.TryGetValue(userName, out var entry)
                && _commandSinks.TryGetValue(entry.RunId, out Func<string, string, bool>? sink)
                ? sink
                : null;
        }
    }

    /// <summary>取某个用户名下的只读主题前缀。</summary>
    private IReadOnlyList<string> GetReadOnlyPrefixes(string? userName)
    {
        if (string.IsNullOrEmpty(userName))
        {
            return [];
        }

        lock (_gate)
        {
            return _credentialsByUser.TryGetValue(userName, out var entry)
                ? entry.ReadOnlyPrefixes.ToArray()
                : [];
        }
    }

    private Task OnInterceptingSubscriptionAsync(InterceptingSubscriptionEventArgs args)
    {
        var prefix = GetTopicPrefix(args.UserName);
        var filter = args.TopicFilter?.Topic ?? string.Empty;

        if (prefix is null || !IsUnderPrefix(filter, prefix))
        {
            // MQTTnet 的 ProcessSubscription=false 只表示「不处理」，客户端仍会收到 Granted。
            // 要真正拒绝，必须给出协议层原因码。
            if (IsLegacyClient(args.ClientId))
            {
                // MQTT 3.1.1 的 SUBACK 没有原因码，只有成功与失败两种。
                // 拒绝的办法是把连接断开——客户端既拿不到订阅，也收不到消息。
                args.CloseConnection = true;
                args.ReasonString = "无权订阅该主题";
                return Task.CompletedTask;
            }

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

    /// <summary>这个客户端是不是 MQTT 3.1.1 这类没有订阅原因码的老协议。</summary>
    private bool IsLegacyClient(string? clientId)
    {
        lock (_gate)
        {
            return clientId is not null
                && _protocolByClient.TryGetValue(clientId, out var version)
                && version != MqttProtocolVersion.V500;
        }
    }

    /// <summary>主题是否落在允许的前缀之下。前缀后面必须跟分隔符，避免 <c>sim/run1</c> 命中 <c>sim/run10</c>。</summary>
    private static bool IsUnderPrefix(string topic, string prefix) =>
        topic.StartsWith(prefix + "/", StringComparison.Ordinal);

    private sealed record CredentialEntry(
        string RunId,
        string Password,
        string TopicPrefix,
        List<string> ReadOnlyPrefixes);
}
