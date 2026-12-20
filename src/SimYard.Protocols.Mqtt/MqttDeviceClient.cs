using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt;

/// <summary>
/// 一个实例的 MQTT 设备侧连接：所有设备共用一条连接，命令订阅、在线状态与遗嘱按设备合并。
/// 引擎回调不做网络 I/O。
/// </summary>
/// <remarks>
/// 设备之间靠主题区分（<c>sim/{实例}/g{站号}/{设备}/…</c>），不需要一设备一连接。
/// 改成一条连接后，连接数与设备数无关，只与实例数有关。
/// </remarks>
internal sealed class MqttDeviceClient
{
    private readonly RunContext _run;
    private readonly IReadOnlyList<MqttBinding> _bindings;
    private readonly Dictionary<string, MqttBinding> _byComponent;
    private readonly Dictionary<string, MqttBinding> _byCommandTopic;
    private readonly MqttAdapterOptions _options;
    private readonly IMqttClient _client;
    private readonly MqttClientOptions _connection;
    private readonly MqttClientSubscribeOptions _subscription;

    // 每次取最新快照，无须为慢连接堆积历史快照。
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(1);
    private readonly ConcurrentDictionary<MqttBinding, long> _lastChange = new();
    private long _lastPublished;
    private volatile bool _stopping;
    private volatile bool _connected;

    /// <param name="bindings">本连接承载的设备绑定。</param>
    /// <param name="routes">同实例全部设备的绑定，用于按组件路由变化；单连接模式与 bindings 相同。</param>
    public MqttDeviceClient(MqttClientFactory factory, RunContext run, IReadOnlyList<MqttBinding> bindings,
        MqttAdapterOptions options, IReadOnlyList<MqttBinding>? routes = null)
    {
        _run = run;
        _bindings = bindings;
        _options = options;
        _byComponent = (routes ?? bindings)
            .GroupBy(binding => binding.ComponentId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        _byCommandTopic = new Dictionary<string, MqttBinding>(StringComparer.Ordinal);
        MqttClientOptionsBuilder connection = factory.CreateClientOptionsBuilder()
            // 客户端标识必须全 Broker 唯一：单连接模式下多个绑定共用一个客户端，不能带设备名，用实例 Id + 随机后缀。
            .WithClientId($"sim-{run.RunId}-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant())
            .WithTcpServer(run.ConnectionInfo.MqttHost ?? "127.0.0.1", run.ConnectionInfo.MqttPort)
            .WithCredentials(run.ConnectionInfo.MqttUserName, run.ConnectionInfo.MqttPassword)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(15));
        MqttClientSubscribeOptionsBuilder subscription = new();
        foreach (MqttBinding binding in bindings)
        {
            string statusTopic = Expand(binding, binding.StatusTopicTemplate);
            connection.WithWillTopic(statusTopic).WithWillPayload(MqttPayloads.Status(false))
                .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).WithWillRetain(true);
            string commandTopic = Expand(binding, binding.CommandTopicTemplate);
            _byCommandTopic[commandTopic] = binding;
            subscription.WithTopicFilter(commandTopic, options.CommandQoS);
        }

        _connection = connection.Build();
        _subscription = subscription.Build();

        _client = factory.CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += OnMessageAsync;
        _client.DisconnectedAsync += args =>
        {
            _connected = false;
            if (!args.ClientWasConnected)
            {
                // 重连尝试失败：由退避等待决定下一次，不让变化触发的唤醒把它变成热循环。
                return Task.CompletedTask;
            }

            RequestPublish(); // 唤醒发布循环，不必等到下一次定时上报。
            return Task.CompletedTask;
        };
    }

    public IReadOnlyList<MqttBinding> Bindings => _bindings;

    /// <summary>设备侧客户端是否在线（客户端连接方式才适用）。</summary>
    public bool IsConnected => _connected && _client.IsConnected;

    private string Expand(MqttBinding binding, string template) => binding.ExpandTopic(template, _run.RunId);

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (!_client.IsConnected)
        {
            MqttClientConnectResult result = await _client.ConnectAsync(_connection, cancellationToken);
            if (result.ResultCode != MqttClientConnectResultCode.Success)
            {
                throw new InvalidOperationException($"实例 {_run.RunId} 的 MQTT 设备连接未成功：{result.ResultCode}");
            }
        }

        if (_bindings.Count > 0)
        {
            MqttClientSubscribeResult subscription = await _client.SubscribeAsync(_subscription, cancellationToken);
            if (subscription.Items.Count != _bindings.Count || subscription.Items.Any(item => item.ResultCode is not
                (MqttClientSubscribeResultCode.GrantedQoS0 or MqttClientSubscribeResultCode.GrantedQoS1
                or MqttClientSubscribeResultCode.GrantedQoS2)))
            {
                throw new InvalidOperationException($"实例 {_run.RunId} 的 MQTT 命令订阅未全部成功。");
            }

            foreach (MqttBinding binding in _byCommandTopic.Values)
            {
                await PublishStatusAsync(binding, true, cancellationToken);
            }
        }

        // 连接、订阅、上线状态都完成之后才算在线，变化路由据此决定是否投递。
        _connected = true;
    }

    private Task OnMessageAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        if (_stopping)
        {
            return Task.CompletedTask;
        }

        string topic = args.ApplicationMessage.Topic;
        if (!_byCommandTopic.TryGetValue(topic, out MqttBinding? binding))
        {
            // 没有绑定对应的命令主题：不路由到任何设备。
            return Task.CompletedTask;
        }

        var tags = MqttPayloads.ParseCommands(args.ApplicationMessage.ConvertPayloadToString());
        string component = binding.ComponentId;
        List<TagWriteCommand> commands = [];
        foreach (var (key, value) in tags)
        {
            // 组件名仅是当前设备名称的可选限定，不是命令的路由参数。
            string name = key.StartsWith(component + ".", StringComparison.Ordinal)
                ? key[(component.Length + 1)..]
                : key;
            if (name.Length == 0 || name.Contains('.'))
            {
                continue;
            }

            commands.Add(new TagWriteCommand(component, name, value, "mqtt"));
        }

        if (commands.Count > 0 && !_stopping)
        {
            _run.Engine.TryWriteBatch(commands);
        }

        return Task.CompletedTask;
    }

    /// <summary>某台设备的状态变化：按该设备自己的最短间隔节流后再唤醒发布。</summary>
    public void NotifyChange(MqttBinding binding)
    {
        if (_stopping)
        {
            return;
        }

        // 这里只做节流判定，不记录「已发送」：真正发出遥测后再记，否则暂停期间的变化会一直被压住。
        long previous = _lastChange.GetValueOrDefault(binding);
        if (previous != 0 && Stopwatch.GetElapsedTime(previous).TotalSeconds < _options.PublishIntervalSeconds)
        {
            return;
        }

        RequestPublish();
    }

    public void RequestPublish() => _requests.Writer.TryWrite(true);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        int delaySeconds = 1;
        bool ready = true;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!ready || !_client.IsConnected)
                {
                    ready = false;
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
                    await ConnectAsync(cancellationToken);
                    delaySeconds = 1;
                    ready = true;
                }

                await _requests.Reader.ReadAsync(cancellationToken);
                if (!_client.IsConnected)
                {
                    continue;
                }

                await PublishTelemetryAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // 已连接但未完成订阅时仍需重试。
                if (!ready)
                {
                    delaySeconds = Math.Min(30, delaySeconds * 2);
                }

                ready = false;
                _run.Log("Warn", $"MQTT 设备连接将重试：{exception.GetType().Name}");
            }
        }
    }

    private static MqttApplicationMessage BuildTelemetry(MqttBinding binding, string topic, IReadOnlyList<TagState> states,
        MqttQualityOfServiceLevel qos) =>
        new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(MqttPayloads.Telemetry(DateTimeOffset.UtcNow, states))
            .WithQualityOfServiceLevel(qos)
            .Build();

    private async Task PublishTelemetryAsync(CancellationToken cancellationToken)
    {
        long now = Stopwatch.GetTimestamp();
        bool periodic = Interlocked.Read(ref _lastPublished) == 0
            || Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastPublished), now).TotalSeconds
            >= _options.TelemetryIntervalSeconds;
        bool published = false;
        foreach (MqttBinding binding in _bindings)
        {
            // 单连接模式：每次发布带全部设备，但节流按设备各自算，没到本设备的最短间隔就跳过。
            if (!periodic && _lastChange.TryGetValue(binding, out long changed)
                && Stopwatch.GetElapsedTime(changed, now).TotalSeconds < _options.PublishIntervalSeconds)
            {
                continue;
            }

            var states = _run.Engine.Snapshot(binding.ComponentId);
            var telemetry = BuildTelemetry(binding, Expand(binding, binding.TelemetryTopicTemplate), states,
                _options.TelemetryQoS);
            MqttClientPublishResult result = await _client.PublishAsync(telemetry, cancellationToken);
            if (result.IsSuccess)
            {
                published = true;
                // 本次变化已随遥测发出：节流计时从真正发出的时刻算起。
                _lastChange[binding] = now;
            }
            else
            {
                _run.Log("Warn", $"MQTT 设备 {binding.DeviceId} 遥测未送达：{result.ReasonCode}");
            }
        }

        if (published)
        {
            Interlocked.Exchange(ref _lastPublished, now);
        }
    }

    private async Task PublishStatusAsync(MqttBinding binding, bool online, CancellationToken cancellationToken)
    {
        var status = new MqttApplicationMessageBuilder()
            .WithTopic(Expand(binding, binding.StatusTopicTemplate))
            .WithPayload(MqttPayloads.Status(online))
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithRetainFlag(true)
            .Build();
        MqttClientPublishResult result = await _client.PublishAsync(status, cancellationToken);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"设备 {binding.DeviceId} 状态发布未成功：{result.ReasonCode}");
        }
    }

    public void StopReceiving()
    {
        _stopping = true;
        _client.ApplicationMessageReceivedAsync -= OnMessageAsync;
    }

    public async Task CloseAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                // 正常断开不会触发遗嘱，须先覆盖旧的在线保留消息。
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
                foreach (MqttBinding binding in _byCommandTopic.Values)
                {
                    await PublishStatusAsync(binding, false, timeout.Token);
                }

                await _client.DisconnectAsync(new MqttClientDisconnectOptions(), timeout.Token);
            }
        }
        catch (Exception exception)
        {
            _run.Log("Warn", $"MQTT 设备连接未能正常下线：{exception.GetType().Name}");
        }
        finally
        {
            _client.Dispose();
        }
    }
}
