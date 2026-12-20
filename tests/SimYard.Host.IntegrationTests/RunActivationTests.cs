using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Protocols.Mqtt;
using SimYard.Scenes;

namespace SimYard.Host.IntegrationTests;

/// <summary>Modbus 连接激活的测试：默认不监听，激活后才监听且绑定来源 IP。</summary>
public sealed class RunActivationTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public RunActivationTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 实例默认不监听端口()
    {
        var userName = await _factory.ImportStudentAsync();
        using var client = await _factory.LoginAsync(userName, "student123");

        var detail = await _factory.CreateRunAsync(client, "未激活");
        Assert.False(detail.ModbusActivated);

        var info = await client.GetFromJsonAsync<ConnectionInfoDto>($"/api/runs/{detail.Id}/connection-info");
        Assert.NotNull(info);

        // 站号已预留，但未激活：网关端口可能因别的实例在监听，这一台不可访问——读不到任何字节。
        // 若这个端口还没有实例激活，连不上；有别的实例在用同一端口时，连上也是无回包。
        int port = info.Port;
        int unitId = info.UnitId;
        Assert.True(port > 0);
        if (!await GatewayPortListeningAsync(port))
        {
            await Assert.ThrowsAnyAsync<SocketException>(async () =>
            {
                using var socket = new TcpClient();
                await socket.ConnectAsync(IPAddress.Loopback, port);
            });
        }

        Assert.False(TryReadHoldingRegister(port, unitId));

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 激活后端口开始监听且可以撤销()
    {
        var userName = await _factory.ImportStudentAsync();
        using var client = await _factory.LoginAsync(userName, "student123");

        var detail = await _factory.CreateRunAsync(client, "已激活");
        var activated = await client.PostAsync($"/api/runs/{detail.Id}/activate", null);
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);

        var state = await activated.Content.ReadFromJsonAsync<ConnectionActivationDto>();
        Assert.NotNull(state);
        Assert.True(state.Activated);
        Assert.Equal("127.0.0.1", state.AllowedIp);

        // 激活之后端口在监听，按站号读得到寄存器。
        Assert.True(TryReadHoldingRegister(state.Port, state.UnitId));

        var deactivated = await client.PostAsync($"/api/runs/{detail.Id}/deactivate", null);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        var after = await deactivated.Content.ReadFromJsonAsync<ConnectionActivationDto>();
        Assert.NotNull(after);
        Assert.False(after.Activated);

        // 撤销之后同一端口上的这个站号不再应答。
        Assert.False(TryReadHoldingRegister(state.Port, state.UnitId));

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 别人不能激活我的实例()
    {
        var aliceName = await _factory.ImportStudentAsync("爱丽丝");
        var bobName = await _factory.ImportStudentAsync("鲍勃");

        using var alice = await _factory.LoginAsync(aliceName, "student123");
        using var bob = await _factory.LoginAsync(bobName, "student123");

        var detail = await _factory.CreateRunAsync(alice, "我的实例");
        var forbidden = await bob.PostAsync($"/api/runs/{detail.Id}/activate", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        await alice.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 并发激活只挂一次站号_停止后归还槽位()
    {
        RunManager manager = _factory.Services.GetRequiredService<RunManager>();
        ModbusGateway gateway = _factory.Services.GetRequiredService<ModbusGateway>();
        int before = gateway.ReservedCount;
        await using RunInstance run = await manager.CreateAsync("sameRun", "并发激活", GreenhouseTemplate.CreateDefault());
        int original = run.Port;

        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> ActivateAsync()
        {
            await ready.Task;
            return await run.ActivateAsync(IPAddress.Loopback.ToString());
        }

        Task<bool>[] attempts = [ActivateAsync(), ActivateAsync()];
        ready.SetResult();
        Assert.All(await Task.WhenAll(attempts), succeeded => Assert.True(succeeded));
        // 激活不改端口：端口与站号在创建时就固定了，激活只是在网关上把站号挂到该端口的槽位。
        Assert.Equal(original, run.Port);
        Assert.True(run.IsActivated);
        Assert.Contains(run.Context.ConnectionInfo.UnitId, run.ActiveUnits ?? []);
        Assert.Equal(before + 1, gateway.ReservedCount);
        Assert.True(gateway.ListeningPortCount >= 1);

        Assert.True(await run.StopAsync());
        Assert.False(await run.ActivateAsync(IPAddress.Loopback.ToString()));
        Assert.Equal(before, gateway.ReservedCount);
    }

    [Fact]
    public async Task 退出宿主同时停止活跃实例和未激活实例()
    {
        await using TestHostFactory host = new();
        RunManager manager = host.Services.GetRequiredService<RunManager>();
        ModbusGateway ports = host.Services.GetRequiredService<ModbusGateway>();
        MqttBroker broker = host.Services.GetRequiredService<MqttBroker>();
        RunInstance first = await manager.CreateAsync("a", "激活", GreenhouseTemplate.CreateDefault());
        RunInstance second = await manager.CreateAsync("b", "未激活", GreenhouseTemplate.CreateDefault());
        await first.ActivateAsync(IPAddress.Loopback.ToString());

        await Task.WhenAll(manager.StopAsync(CancellationToken.None), manager.StopAsync(CancellationToken.None));
        Assert.Equal(RunState.Stopped, first.State);
        Assert.Equal(RunState.Stopped, second.State);
        Assert.False(first.IsActivated);
        Assert.Equal(0, manager.Count);
        Assert.Equal(0, ports.ReservedCount);
        Assert.Null(broker.GetTopicPrefix(first.Context.ConnectionInfo.MqttUserName));
        Assert.Null(broker.GetTopicPrefix(second.Context.ConnectionInfo.MqttUserName));
    }

    private static async Task<bool> GatewayPortListeningAsync(int port)
    {
        try
        {
            using var socket = new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback, port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>发一帧读保持寄存器（站号 + 功能码 03），收到响应即视为站号可访问。</summary>
    private static bool TryReadHoldingRegister(int port, int unitId)
    {
        try
        {
            using var socket = new TcpClient();
            socket.Connect(IPAddress.Loopback, port);
            using NetworkStream stream = socket.GetStream();
            stream.ReadTimeout = 1500;
            byte[] request = [0x00, 0x01, 0x00, 0x00, 0x00, 0x06, (byte)unitId, 0x03, 0x00, 0x00, 0x00, 0x01];
            stream.Write(request, 0, request.Length);
            byte[] buffer = new byte[64];
            return stream.Read(buffer, 0, buffer.Length) > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
