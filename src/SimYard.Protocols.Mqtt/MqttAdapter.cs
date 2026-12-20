using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt;

/// <summary>虚拟设备的 MQTT 连接方式。</summary>
public enum MqttDeviceTransport
{
    /// <summary>每台设备一条 MQTT 客户端连接（默认）。</summary>
    ClientPerDevice,

    /// <summary>每个实例一条 MQTT 客户端连接，设备靠主题区分。</summary>
    ClientSingle,

    /// <summary>
    /// 不建客户端连接：遥测与在线状态由适配器交给服务端注入（<see cref="MqttServerInjector"/>），命令由服务端转给发布循环。
    /// </summary>
    ServerInject,
}

/// <summary>协议层向 Broker 注入服务端消息的入口。由宿主接到内置 Broker 上。</summary>
public interface MqttServerInjector
{
    /// <summary>像设备客户端一样投递一条消息：保留消息会更新，订阅者按正常路由收到。</summary>
    /// <param name="topic">主题。</param>
    /// <param name="payload">消息内容。</param>
    /// <param name="qos">质量等级。</param>
    /// <param name="retain">是否保留。</param>
    /// <returns>投递成功返回 true。</returns>
    bool TryInject(string topic, string payload, int qos, bool retain);
}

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

    /// <summary>设备侧的连接方式。</summary>
    public MqttDeviceTransport Transport { get; init; } = MqttDeviceTransport.ClientPerDevice;

    /// <summary>服务端注入入口。<see cref="MqttDeviceTransport.ServerInject"/> 时必须提供。</summary>
    public MqttServerInjector? Injector { get; init; }
}

/// <summary>
/// MQTT 适配器。虚拟设备以 MQTT 客户端身份接入平台内置的 Broker：
/// 订阅命令、发布遥测并设置遗嘱（LWT）；测量质量不等于连接状态。
/// </summary>
/// <remarks>
/// 连接方式见 <see cref="MqttDeviceTransport"/>：一设备一连接、一实例一连接、或服务端注入。
/// 三种方式下主题、载荷与 QoS 一致；服务端注入不建立客户端连接，也就没有遗嘱，离线状态由适配器显式发布。
/// </remarks>
public sealed class MqttAdapter : IProtocolAdapter
{
    private readonly MqttAdapterOptions _options;
    private readonly MqttClientFactory _clientFactory = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly List<MqttDeviceClient> _devices = [];
    private RunContext? _run;
    private MqttServerClient? _serverClient;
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

            if (_options.Transport == MqttDeviceTransport.ServerInject && _options.Injector is null)
            {
                throw new InvalidOperationException("服务端注入模式需要提供注入入口。");
            }

            // 用自己的令牌：调用方传进来的可能是长寿命令牌（甚至请求令牌），
            // 联动它会让遥测与重连在别人取消时被悄悄停掉。
            _lifetime = new CancellationTokenSource();
            _run = run;
            try
            {
                switch (_options.Transport)
                {
                    case MqttDeviceTransport.ClientPerDevice:
                        foreach (MqttBinding binding in run.MqttBindings)
                        {
                            _lifetime.Token.ThrowIfCancellationRequested();
                            _devices.Add(new MqttDeviceClient(_clientFactory, run, [binding], _options, run.MqttBindings));
                        }

                        break;
                    case MqttDeviceTransport.ClientSingle:
                        if (run.MqttBindings.Count > 0)
                        {
                            _devices.Add(new MqttDeviceClient(_clientFactory, run, run.MqttBindings, _options));
                        }

                        break;
                    case MqttDeviceTransport.ServerInject:
                        _serverClient = new MqttServerClient(run, _options);
                        break;
                }

                _unsubscribe = SubscribeToChanges(run.Engine);
                foreach (MqttDeviceClient device in _devices)
                {
                    await device.ConnectAsync(_lifetime.Token);
                }

                if (_serverClient is not null)
                {
                    foreach (MqttBinding binding in run.MqttBindings)
                    {
                        _serverClient.PublishStatus(binding, online: true);
                    }
                }

                CancellationToken token = _lifetime.Token;
                List<Task> loops = _devices.Select(device => device.RunAsync(token)).ToList();
                if (_serverClient is not null)
                {
                    loops.Add(_serverClient.RunAsync(token));
                }

                loops.Add(PublishLoopAsync(token));
                _workers = Task.WhenAll(loops);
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
    // 同一组件可能绑定多个主题，按绑定顺序唤醒；引擎回调里不做网络 I/O。
    private Action SubscribeToChanges(SimulationEngine engine)
    {
        Dictionary<string, MqttBinding> bindingsByComponent = new(StringComparer.Ordinal);
        foreach (MqttDeviceClient device in _devices)
        {
            foreach (MqttBinding binding in device.Bindings)
            {
                bindingsByComponent.TryAdd(binding.ComponentId, binding);
            }
        }

        foreach (MqttBinding binding in _serverClient?.Bindings ?? [])
        {
            bindingsByComponent.TryAdd(binding.ComponentId, binding);
        }

        // 变化触发的遥测只发给在线的设备客户端：断线后由周期上报唤醒重连，不靠变化。
        // 服务端注入没有连接，照常按节流投递。
        void Forward(TagState state)
        {
            if (!bindingsByComponent.TryGetValue(state.ComponentId, out MqttBinding? binding))
            {
                return;
            }

            foreach (MqttDeviceClient device in _devices)
            {
                if (device.IsConnected)
                {
                    device.NotifyChange(binding);
                }
            }

            _serverClient?.NotifyChange(state.ComponentId);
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

        MqttServerClient? serverClient = _serverClient;
        serverClient?.StopReceiving();
        _serverClient = null;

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
            serverClient?.Close();
            _run = null;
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

            _serverClient?.RequestPublish();
        }
    }
}
