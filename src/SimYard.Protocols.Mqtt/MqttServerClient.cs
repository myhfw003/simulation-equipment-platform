using System.Diagnostics;
using System.Threading.Channels;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt;

/// <summary>
/// 服务端注入方式下的设备侧逻辑：不建 MQTT 连接，遥测按周期与变化节流后经 <see cref="MqttServerInjector"/> 投递；
/// 命令由 Broker 转给 <see cref="DeliverCommand"/>。
/// </summary>
/// <remarks>
/// 没有客户端连接就没有遗嘱；实例停止时由 <see cref="Close"/> 显式发布离线保留状态。
/// </remarks>
internal sealed class MqttServerClient
{
    private readonly RunContext _run;
    private readonly MqttAdapterOptions _options;
    private readonly MqttServerInjector _injector;
    private readonly Dictionary<string, MqttBinding> _byComponent;
    private readonly Dictionary<string, MqttBinding> _byCommandTopic;
    private readonly Dictionary<string, long> _lastChange = new(StringComparer.Ordinal);
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(1);
    private long _lastPublished;
    private volatile bool _stopping;

    public MqttServerClient(RunContext run, MqttAdapterOptions options)
    {
        _run = run;
        _options = options;
        _injector = options.Injector ?? throw new InvalidOperationException("服务端注入模式需要提供注入入口。");
        Bindings = run.MqttBindings;
        _byComponent = new Dictionary<string, MqttBinding>(StringComparer.Ordinal);
        _byCommandTopic = new Dictionary<string, MqttBinding>(StringComparer.Ordinal);
        foreach (MqttBinding binding in Bindings)
        {
            _byComponent[binding.ComponentId] = binding;
            _byCommandTopic[binding.ExpandTopic(binding.CommandTopicTemplate, run.RunId)] = binding;
        }
    }

    public IReadOnlyList<MqttBinding> Bindings { get; }

    public void NotifyChange(string componentId)
    {
        if (_stopping || !_byComponent.ContainsKey(componentId))
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (_lastChange.TryGetValue(componentId, out long previous)
            && Stopwatch.GetElapsedTime(previous, now).TotalSeconds < _options.PublishIntervalSeconds)
        {
            return;
        }

        _lastChange[componentId] = now;
        RequestPublish();
    }

    public void RequestPublish() => _requests.Writer.TryWrite(true);

    public void PublishStatus(MqttBinding binding, bool online)
    {
        _injector.TryInject(
            binding.ExpandTopic(binding.StatusTopicTemplate, _run.RunId),
            MqttPayloads.Status(online),
            (int)MqttQualityOfServiceLevel.AtLeastOnce,
            retain: true);
    }

    /// <summary>Broker 收到发往命令主题的消息时调用。返回 false 表示该主题不属于本实例的命令绑定。</summary>
    public bool DeliverCommand(string topic, string payload)
    {
        if (_stopping || !_byCommandTopic.TryGetValue(topic, out MqttBinding? binding))
        {
            return false;
        }

        var tags = MqttPayloads.ParseCommands(payload);
        string component = binding.ComponentId;
        List<TagWriteCommand> commands = [];
        foreach (var (key, value) in tags)
        {
            string name = key.StartsWith(component + ".", StringComparison.Ordinal)
                ? key[(component.Length + 1)..]
                : key;
            if (name.Length == 0 || name.Contains('.'))
            {
                continue;
            }

            commands.Add(new TagWriteCommand(component, name, value, "mqtt"));
        }

        if (commands.Count > 0)
        {
            _run.Engine.TryWriteBatch(commands);
        }

        return true;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _requests.Reader.ReadAsync(cancellationToken);
                if (_stopping)
                {
                    continue;
                }

                long now = Stopwatch.GetTimestamp();
                long last = Interlocked.Read(ref _lastPublished);
                if (last != 0 && Stopwatch.GetElapsedTime(last, now).TotalSeconds < _options.PublishIntervalSeconds)
                {
                    continue;
                }

                Interlocked.Exchange(ref _lastPublished, now);
                foreach (MqttBinding binding in Bindings)
                {
                    var states = _run.Engine.Snapshot(binding.ComponentId);
                    _injector.TryInject(
                        binding.ExpandTopic(binding.TelemetryTopicTemplate, _run.RunId),
                        MqttPayloads.Telemetry(DateTimeOffset.UtcNow, states),
                        (int)_options.TelemetryQoS,
                        retain: false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _run.Log("Warn", $"MQTT 服务端注入失败：{exception.GetType().Name}");
            }
        }
    }

    public void StopReceiving() => _stopping = true;

    public void Close()
    {
        _stopping = true;
        foreach (MqttBinding binding in _byCommandTopic.Values)
        {
            PublishStatus(binding, online: false);
        }
    }
}
