using System.Diagnostics;
using System.Threading.Channels;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt;

/// <summary>每台设备独立维护命令订阅、保留状态、遥测及重连；引擎回调不做网络 I/O。</summary>
internal sealed class MqttDeviceClient
{
    private readonly RunContext _run;
    private readonly MqttBinding _binding;
    private readonly MqttAdapterOptions _options;
    private readonly IMqttClient _client;
    private readonly MqttClientOptions _connection;
    private readonly MqttClientSubscribeOptions _subscription;

    // 每次取最新快照，无须为慢连接堆积历史快照。
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(1);
    private long _lastChange;
    private volatile bool _stopping;

    public MqttDeviceClient(MqttClientFactory factory, RunContext run, MqttBinding binding, MqttAdapterOptions options)
    {
        _run = run;
        _binding = binding;
        _options = options;
        _connection = factory.CreateClientOptionsBuilder()
            .WithClientId($"sim-{run.RunId}-{binding.DeviceId}")
            .WithTcpServer(run.ConnectionInfo.MqttHost, run.ConnectionInfo.MqttPort)
            .WithCredentials(run.ConnectionInfo.MqttUserName, run.ConnectionInfo.MqttPassword)
            .WithWillTopic(Expand(binding.StatusTopicTemplate))
            .WithWillPayload(MqttPayloads.Status(false))
            .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithWillRetain(true)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(15))
            .Build();
        _subscription = new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(Expand(binding.CommandTopicTemplate), options.CommandQoS)
            .Build();

        _client = factory.CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += OnMessageAsync;
        _client.DisconnectedAsync += _ =>
        {
            RequestPublish(); // 唤醒本设备的循环，不必等到下一次定时上报。
            return Task.CompletedTask;
        };
        _run.Engine.TagChanged += OnTagChanged;
    }

    private string Expand(string template) => template
        .Replace("{run}", _run.RunId, StringComparison.Ordinal)
        .Replace("{device}", _binding.DeviceId, StringComparison.Ordinal);

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (!_client.IsConnected)
        {
            MqttClientConnectResult result = await _client.ConnectAsync(_connection, cancellationToken);
            if (result.ResultCode != MqttClientConnectResultCode.Success)
            {
                throw new InvalidOperationException($"设备 {_binding.DeviceId} 连接未成功：{result.ResultCode}");
            }
        }

        MqttClientSubscribeResult subscription = await _client.SubscribeAsync(_subscription, cancellationToken);
        if (subscription.Items.Count != 1 || subscription.Items.Single().ResultCode is not
            (MqttClientSubscribeResultCode.GrantedQoS0 or MqttClientSubscribeResultCode.GrantedQoS1
            or MqttClientSubscribeResultCode.GrantedQoS2))
        {
            throw new InvalidOperationException($"设备 {_binding.DeviceId} 订阅未成功。");
        }

        await PublishStatusAsync(true, cancellationToken);
    }

    private Task OnMessageAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        if (_stopping)
        {
            return Task.CompletedTask;
        }

        var tags = MqttPayloads.ParseCommands(args.ApplicationMessage.ConvertPayloadToString());
        string component = _binding.ComponentId;
        List<TagWriteCommand> commands = [];
        foreach (var (key, value) in tags)
        {
            // 组件名仅是当前设备名称的可选限定，不是命令的路由参数。
            string name = key.StartsWith(component + ".", StringComparison.Ordinal)
                ? key[(component.Length + 1)..]
                : key;
            if (name.Length == 0 || name.Contains('.'))
            {
                return Task.CompletedTask;
            }

            commands.Add(new TagWriteCommand(component, name, value, "mqtt"));
        }

        if (commands.Count > 0 && !_stopping)
        {
            _run.Engine.TryWriteBatch(commands);
        }

        return Task.CompletedTask;
    }

    private void OnTagChanged(TagState state)
    {
        if (_stopping || state.ComponentId != _binding.ComponentId)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        long previous = Interlocked.Read(ref _lastChange);
        if (previous != 0 && Stopwatch.GetElapsedTime(previous, now).TotalSeconds < _options.PublishIntervalSeconds)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastChange, now, previous) == previous)
        {
            RequestPublish();
        }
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

                var states = _run.Engine.Snapshot(_binding.ComponentId);
                var telemetry = new MqttApplicationMessageBuilder()
                    .WithTopic(Expand(_binding.TelemetryTopicTemplate))
                    .WithPayload(MqttPayloads.Telemetry(DateTimeOffset.UtcNow, states))
                    .WithQualityOfServiceLevel(_options.TelemetryQoS)
                    .Build();
                MqttClientPublishResult result = await _client.PublishAsync(telemetry, cancellationToken);
                if (!result.IsSuccess)
                {
                    _run.Log("Warn", $"MQTT 设备 {_binding.DeviceId} 遥测未送达：{result.ReasonCode}");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // 已连接但未完成订阅时仍需重试。各设备的退避互不阻塞。
                if (!ready)
                {
                    delaySeconds = Math.Min(30, delaySeconds * 2);
                }

                ready = false;
                _run.Log("Warn", $"MQTT 设备 {_binding.DeviceId} 将重试：{exception.GetType().Name}");
            }
        }
    }

    private async Task PublishStatusAsync(bool online, CancellationToken cancellationToken)
    {
        var status = new MqttApplicationMessageBuilder()
            .WithTopic(Expand(_binding.StatusTopicTemplate))
            .WithPayload(MqttPayloads.Status(online))
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithRetainFlag(true)
            .Build();
        MqttClientPublishResult result = await _client.PublishAsync(status, cancellationToken);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"设备 {_binding.DeviceId} 状态发布未成功：{result.ReasonCode}");
        }
    }

    public void StopReceiving()
    {
        _stopping = true;
        _run.Engine.TagChanged -= OnTagChanged;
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
                await PublishStatusAsync(false, timeout.Token);
                await _client.DisconnectAsync(new MqttClientDisconnectOptions(), timeout.Token);
            }
        }
        catch (Exception exception)
        {
            _run.Log("Warn", $"MQTT 设备 {_binding.DeviceId} 未能正常下线：{exception.GetType().Name}");
        }
        finally
        {
            _client.Dispose();
        }
    }
}
