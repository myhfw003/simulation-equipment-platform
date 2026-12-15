using MQTTnet;
using MQTTnet.Protocol;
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
/// 每条设备绑定独立连接、订阅、发布并设置遗嘱（LWT）；测量质量不等于连接状态。
/// </summary>
public sealed class MqttAdapter : IProtocolAdapter
{
    private readonly MqttAdapterOptions _options;
    private readonly MqttClientFactory _clientFactory = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly List<MqttDeviceClient> _devices = [];
    private CancellationTokenSource? _lifetime;
    private Action? _unsubscribe;
    private Task _workers = Task.CompletedTask;
    private bool _disposed;

    /// <summary>创建适配器。</summary>
    public MqttAdapter(MqttAdapterOptions? options = null) => _options = options ?? new MqttAdapterOptions();

    /// <inheritdoc />
    public string ProtocolId => "mqtt";

    /// <summary>本轮创建的设备客户端数，含连接中或正在重连的客户端，不能当作在线数。</summary>
    public int DeviceCount => _devices.Count;

    /// <inheritdoc />
    public async Task StartAsync(RunContext run, CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_lifetime is not null)
            {
                throw new InvalidOperationException("MQTT 适配器已启动。");
            }

            // 用自己的令牌：调用方传进来的可能是长寿命令牌（甚至请求令牌），
            // 联动它会让遥测与重连在别人取消时被悄悄停掉。
            _lifetime = new CancellationTokenSource();
            try
            {
                foreach (MqttBinding binding in run.MqttBindings)
                {
                    _lifetime.Token.ThrowIfCancellationRequested();
                    _devices.Add(new MqttDeviceClient(_clientFactory, run, binding, _options));
                }

                _unsubscribe = SubscribeToChanges(run.Engine);
                foreach (MqttDeviceClient device in _devices)
                {
                    await device.ConnectAsync(_lifetime.Token);
                }

                CancellationToken token = _lifetime.Token;
                _workers = Task.WhenAll(_devices.Select(device => device.RunAsync(token))
                    .Append(PublishLoopAsync(token)));
            }
            catch
            {
                await StopCoreAsync();
                throw;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => StopAsync(false, cancellationToken);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(StopAsync(true, CancellationToken.None));

    // 每个适配器只挂一个引擎回调，避免每个点变化都通知全部设备。
    // 同一组件可能绑定多个主题，组内按原绑定顺序唤醒各客户端；独立连接之间不保证到达顺序。
    private Action SubscribeToChanges(SimulationEngine engine)
    {
        Dictionary<string, MqttDeviceClient[]> routes = _devices
            .GroupBy(device => device.ComponentId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        void Forward(TagState state)
        {
            if (routes.TryGetValue(state.ComponentId, out MqttDeviceClient[]? targets))
            {
                foreach (MqttDeviceClient device in targets)
                {
                    device.NotifyChange();
                }
            }
        }

        engine.TagChanged += Forward;
        return () => engine.TagChanged -= Forward;
    }

    private async Task StopAsync(bool dispose, CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            _disposed |= dispose;
            await StopCoreAsync();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        if (_lifetime is null)
        {
            return;
        }

        // 启动失败也走这里。先解绑本轮的 Forward，避免重启后引擎仍持有旧路由和客户端。
        _unsubscribe?.Invoke();
        _unsubscribe = null;
        foreach (MqttDeviceClient device in _devices)
        {
            device.StopReceiving();
        }

        try
        {
            await _lifetime.CancelAsync();
            await _workers;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // 所有设备的发布、重连均已退出后，再发送离线状态。
        }
        finally
        {
            _lifetime.Dispose();
            _lifetime = null;
            _workers = Task.CompletedTask;
            MqttDeviceClient[] devices = _devices.ToArray();
            _devices.Clear();
            await Task.WhenAll(devices.Select(device => device.CloseAsync()));
        }
    }

    private async Task PublishLoopAsync(CancellationToken cancellationToken)
    {
        TimeSpan interval = TimeSpan.FromSeconds(Math.Max(0.1, _options.TelemetryIntervalSeconds));
        using PeriodicTimer timer = new(interval);
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            foreach (MqttDeviceClient device in _devices)
            {
                device.RequestPublish();
            }
        }
    }
}
