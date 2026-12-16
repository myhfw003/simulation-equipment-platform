using MQTTnet;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;
using SimYard.Scenes;

namespace SimYard.Protocols.Mqtt.Tests;

/// <summary>跑着一个内置 Broker 与一个接入设备的运行实例。</summary>
internal sealed class MqttServerFixture : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();

    public MqttServerFixture(string runId = "run-1", IReadOnlyList<MqttBinding>? bindings = null,
        MqttAdapterOptions? options = null, IReadOnlyList<string>? readOnlyPrefixes = null)
    {
        Broker = new MqttBroker(new MqttBrokerOptions { Port = 0, BoundAddress = System.Net.IPAddress.Loopback });
        Broker.StartAsync().GetAwaiter().GetResult();

        var template = GreenhouseTemplate.CreateDefault();
        var scene = GreenhouseTemplate.CreateBuilder().Build(template);

        Engine = scene.Engine;
        Credentials = Broker.IssueCredentials(runId, readOnlyPrefixes);

        Run = new RunContext
        {
            RunId = runId,
            Engine = Engine,
            ConnectionInfo = new RunConnectionInfo
            {
                Host = "127.0.0.1",
                MqttHost = "127.0.0.1",
                MqttPort = Broker.BoundPort,
                MqttUserName = Credentials.UserName,
                MqttPassword = Credentials.Password,
                MqttTopicPrefix = Credentials.TopicPrefix,
            },
            MqttBindings = bindings ??
            [
                new MqttBinding { ComponentId = "th", DeviceId = "th" },
                new MqttBinding { ComponentId = "fan", DeviceId = "fan" },
            ],
        };

        Adapter = new MqttAdapter(options);
        Adapter.StartAsync(Run, _cts.Token).GetAwaiter().GetResult();
    }

    public MqttBroker Broker { get; }

    public MqttCredentials Credentials { get; }

    public SimulationEngine Engine { get; }

    public RunContext Run { get; }

    public MqttAdapter Adapter { get; }

    /// <summary>停掉 Broker，模拟服务端掉线。端口会被释放。</summary>
    public Task StopBrokerAsync() => Broker.StopAsync();

    /// <summary>重新拉起 Broker，沿用原来的端口与凭据。</summary>
    public Task StartBrokerAsync() => Broker.StartAsync();

    /// <summary>用指定凭据建立一个测试客户端。</summary>
    public async Task<IMqttClient> ConnectClientAsync(string userName, string password, string clientId)
    {
        var factory = new MqttClientFactory();
        var options = factory.CreateClientOptionsBuilder()
            .WithClientId(clientId)
            .WithTcpServer("127.0.0.1", Broker.BoundPort)
            .WithCredentials(userName, password)
            .Build();

        var client = factory.CreateMqttClient();
        await client.ConnectAsync(options);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await Adapter.DisposeAsync();
        await Broker.DisposeAsync();
        _cts.Dispose();
    }
}
