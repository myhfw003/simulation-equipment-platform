using MQTTnet;
using MQTTnet.Protocol;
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
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly List<MqttDeviceClient> _devices = [];
    private CancellationTokenSource? _lifetime;
    private Task _workers = Task.CompletedTask;
    private bool _disposed;

    /// <summary>创建适配器。</summary>
    public MqttAdapter(MqttAdapterOptions? options = null) => _options = options ?? new MqttAdapterOptions();

    /// <inheritdoc />
    public string ProtocolId => "mqtt";

    /// <summary>已接入的设备数。</summary>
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

            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try
            {
                foreach (MqttBinding binding in run.MqttBindings)
                {
                    MqttDeviceClient device = new(_clientFactory, run, binding, _options);
                    _devices.Add(device);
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
