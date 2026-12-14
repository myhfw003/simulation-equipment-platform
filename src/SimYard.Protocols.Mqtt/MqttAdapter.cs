using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt;

/// <summary>MQTT 适配器的配置。</summary>
public sealed record MqttAdapterOptions
{
    /// <summary>同一设备的遥测最短发布间隔（秒）。防止执行器状态在每个仿真步都发一遍。</summary>
    public double PublishIntervalSeconds { get; init; } = 0.2;

    /// <summary>遥测的周期上报间隔（秒）。真实设备是定时上报，与数据是否变化无关。</summary>
    public double TelemetryIntervalSeconds { get; init; } = 1.0;

    /// <summary>遥测发布的 QoS。</summary>
    public MqttQualityOfServiceLevel TelemetryQoS { get; init; } = MqttQualityOfServiceLevel.AtMostOnce;

    /// <summary>命令订阅的 QoS。</summary>
    public MqttQualityOfServiceLevel CommandQoS { get; init; } = MqttQualityOfServiceLevel.AtLeastOnce;
}

/// <summary>
/// MQTT 适配器。虚拟设备以 MQTT 客户端身份接入平台内置的 Broker：
/// 连接、订阅、发布、遗嘱（LWT）全部真实发生，学生用 MQTTX 抓包看到的行为与真实设备一致。
/// </summary>
public sealed class MqttAdapter : IProtocolAdapter
{
    private readonly MqttAdapterOptions _options;
    private readonly MqttClientFactory _clientFactory = new();
    private readonly List<DeviceClient> _devices = [];

    private RunContext? _run;
    private CancellationTokenSource? _publishing;
    private Task? _publishLoop;
    private Task? _reconnectLoop;

    /// <summary>创建适配器。</summary>
    public MqttAdapter(MqttAdapterOptions? options = null) => _options = options ?? new MqttAdapterOptions();

    /// <inheritdoc />
    public string ProtocolId => "mqtt";

    /// <summary>已接入的设备数。</summary>
    public int DeviceCount => _devices.Count;

    /// <inheritdoc />
    public async Task StartAsync(RunContext run, CancellationToken cancellationToken)
    {
        _run = run;
        run.Engine.TagChanged += OnTagChanged;

        foreach (var binding in run.MqttBindings)
        {
            var owners = BuildTagOwners(run, binding);
            var client = _clientFactory.CreateMqttClient();
            var device = new DeviceClient(client, binding, owners, _options);

            // 每个设备单独挂处理器：命令必须由「收到这条消息的那台设备」来解析，
            // 否则不同设备上同名的点位会被解析到别的组件上去。
            client.ApplicationMessageReceivedAsync += args => OnMessageAsync(device, args);
            client.DisconnectedAsync += _ =>
            {
                device.MarkDisconnected();
                return Task.CompletedTask;
            };

            await ConnectAsync(device, run, binding, cancellationToken);
            _devices.Add(device);
        }

        // 周期上报：真实设备不管数据变没变都定时发，学生的程序才能稳定地轮询到数据。
        _publishing = new CancellationTokenSource();
        _publishLoop = PublishLoopAsync(run, _publishing.Token);
        _reconnectLoop = ReconnectLoopAsync(_publishing.Token);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_run is not null)
        {
            _run.Engine.TagChanged -= OnTagChanged;
        }

        if (_publishing is not null)
        {
            await _publishing.CancelAsync();
        }

        if (_publishLoop is not null)
        {
            await _publishLoop;
            _publishLoop = null;
        }

        if (_reconnectLoop is not null)
        {
            await _reconnectLoop;
            _reconnectLoop = null;
        }

        foreach (var device in _devices)
        {
            await device.DisconnectAsync();
        }

        _devices.Clear();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var device in _devices)
        {
            await device.DisposeAsync();
        }

        _devices.Clear();
    }

    /// <summary>重连循环。设备掉线后按指数退避重连。</summary>
    /// <remarks>
    /// 教学中「拔网线」是常见操作，设备必须自己爬回来，而不是要教师重启实例。
    /// </remarks>
    private async Task ReconnectLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_run is null)
            {
                continue;
            }

            foreach (var device in _devices)
            {
                if (device.IsConnected || !device.NeedsReconnect)
                {
                    continue;
                }

                try
                {
                    await Task.Delay(device.ReconnectDelay, cancellationToken);
                    await ConnectAsync(device, _run, device.Binding, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception exception)
                {
                    // 还没连上：退避时间翻倍，下一轮再试。
                    Console.WriteLine($"[MqttAdapter] 重连失败：{exception.GetType().Name} {exception.Message}");
                    device.BackOff();
                }
            }
        }
    }

    private async Task PublishLoopAsync(RunContext run, CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(0.1, _options.TelemetryIntervalSeconds));

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(interval, cancellationToken);

                foreach (var device in _devices)
                {
                    device.Publish(run, _options.TelemetryQoS);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常退出。
        }
    }

    /// <summary>收集该设备组件上的点位，建立「点位名 → 组件」的归属表。</summary>
    private static Dictionary<string, string> BuildTagOwners(RunContext run, MqttBinding binding)
    {
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (tagKey, _) in run.Engine.TagDefinitions)
        {
            var separator = tagKey.IndexOf('.', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            if (tagKey[..separator].Equals(binding.ComponentId, StringComparison.Ordinal))
            {
                owners[tagKey[(separator + 1)..]] = binding.ComponentId;
            }
        }

        return owners;
    }

    /// <summary>建立连接、订阅命令主题、发布在线状态。</summary>
    private async Task ConnectAsync(
        DeviceClient device,
        RunContext run,
        MqttBinding binding,
        CancellationToken cancellationToken)
    {
        var client = device.Client;
        var clientId = $"sim-{run.RunId}-{binding.DeviceId}";

        var options = _clientFactory.CreateClientOptionsBuilder()
            .WithClientId(clientId)
            .WithTcpServer(run.ConnectionInfo.MqttHost ?? "127.0.0.1", run.ConnectionInfo.MqttPort)
            .WithCredentials(run.ConnectionInfo.MqttUserName, run.ConnectionInfo.MqttPassword)
            .WithWillTopic(Expand(run, binding.StatusTopicTemplate, binding))
            .WithWillPayload(MqttPayloads.Status(false))
            .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            // 心跳：服务端重启后连接已经死了，客户端要能自己发现，
            // 否则它会一直以为自己连着，永远不触发重连。
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(15))
            .Build();

        await client.ConnectAsync(options, cancellationToken);

        var commandTopic = Expand(run, binding.CommandTopicTemplate, binding);
        var subscribeOptions = new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(commandTopic, _options.CommandQoS)
            .Build();

        await client.SubscribeAsync(subscribeOptions, cancellationToken);

        // 上线状态用保留消息发布：订阅者一连上就能看到设备当前在线与否。
        await client.PublishAsync(
            new MqttApplicationMessageBuilder()
                .WithTopic(Expand(run, binding.StatusTopicTemplate, binding))
                .WithPayload(MqttPayloads.Status(true))
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .WithRetainFlag(true)
                .Build(),
            cancellationToken);

        device.MarkConnected();
    }

    private async Task OnMessageAsync(DeviceClient device, MqttApplicationMessageReceivedEventArgs args)
    {
        var payload = args.ApplicationMessage.ConvertPayloadToString();
        var commands = MqttPayloads.ParseCommands(payload);

        if (_run is null || commands.Count == 0)
        {
            return;
        }

        foreach (var (key, value) in commands)
        {
            var (componentId, tagName) = ResolveTarget(device, key);
            _run.EnqueueWrite(componentId, tagName, value, ProtocolId);
        }

        await Task.CompletedTask;
    }

    /// <summary>命令里的键可以是 <c>tagName</c>（本设备内）或 <c>component.tagName</c>（显式指定）。</summary>
    private static (string ComponentId, string TagName) ResolveTarget(DeviceClient device, string key)
    {
        var separator = key.IndexOf('.', StringComparison.Ordinal);
        if (separator > 0)
        {
            return (key[..separator], key[(separator + 1)..]);
        }

        // 未指定组件时，先按本设备的点位表解析；查不到则默认写本设备所属组件。
        return device.TagOwners.TryGetValue(key, out var componentId)
            ? (componentId, key)
            : (device.Binding.ComponentId, key);
    }

    private void OnTagChanged(TagState state)
    {
        if (_run is null)
        {
            return;
        }

        foreach (var device in _devices)
        {
            if (!device.Binding.ComponentId.Equals(state.ComponentId, StringComparison.Ordinal))
            {
                continue;
            }

            device.TryPublish(_run, _options.PublishIntervalSeconds);
        }
    }

    private static string Expand(RunContext run, string template, MqttBinding binding) =>
        template
            .Replace("{run}", run.RunId, StringComparison.Ordinal)
            .Replace("{device}", binding.DeviceId, StringComparison.Ordinal);

    /// <summary>一个虚拟设备的 MQTT 连接。</summary>
    private sealed class DeviceClient(
        IMqttClient client,
        MqttBinding binding,
        Dictionary<string, string> tagOwners,
        MqttAdapterOptions options)
    {
        private DateTimeOffset _lastPublish = DateTimeOffset.MinValue;
        private bool _reconnectRequested;
        private TimeSpan _reconnectDelay = TimeSpan.FromSeconds(1);

        public IMqttClient Client { get; } = client;

        public MqttBinding Binding { get; } = binding;

        /// <summary>连接是否还在。</summary>
        public bool IsConnected => Client.IsConnected;

        /// <summary>是否需要重连。</summary>
        public bool NeedsReconnect => _reconnectRequested && !Client.IsConnected;

        /// <summary>本次重连前要等多久。退避上限 30 秒。</summary>
        public TimeSpan ReconnectDelay => _reconnectDelay;

        /// <summary>记录掉线，等待重连。</summary>
        public void MarkDisconnected() => _reconnectRequested = true;

        /// <summary>连接成功，退避时间复位。</summary>
        public void MarkConnected()
        {
            _reconnectRequested = false;
            _reconnectDelay = TimeSpan.FromSeconds(1);
        }

        /// <summary>退避时间翻倍。</summary>
        public void BackOff()
        {
            var next = _reconnectDelay * 2;
            _reconnectDelay = next > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : next;
        }

        /// <summary>本设备组件上的点位表：点位名 → 组件 Id。</summary>
        public Dictionary<string, string> TagOwners { get; } = tagOwners;

        private MqttAdapterOptions Options { get; } = options;

        /// <summary>是否到了发布时刻。返回 true 表示已发布。</summary>
        public bool TryPublish(RunContext context, double intervalSeconds)
        {
            var now = DateTimeOffset.UtcNow;

            if (_lastPublish != DateTimeOffset.MinValue && (now - _lastPublish).TotalSeconds < intervalSeconds)
            {
                return false;
            }

            _lastPublish = now;
            Publish(context, Options.TelemetryQoS);
            return true;
        }

        /// <summary>无条件发布一次遥测。</summary>
        public void Publish(RunContext context, MqttQualityOfServiceLevel qos)
        {
            var now = DateTimeOffset.UtcNow;
            var states = context.Engine.Snapshot(Binding.ComponentId);
            var payload = MqttPayloads.Telemetry(now, states);

            var message = new MqttApplicationMessageBuilder()
                .WithTopic(Expand(context, Binding.TelemetryTopicTemplate, Binding))
                .WithPayload(payload)
                .WithQualityOfServiceLevel(qos)
                .Build();

            _ = Client.PublishAsync(message);
        }

        public async Task DisconnectAsync()
        {
            if (Client.IsConnected)
            {
                await Client.DisconnectAsync();
            }
        }

        public async Task DisposeAsync()
        {
            Client.Dispose();
            await Task.CompletedTask;
        }
    }
}
