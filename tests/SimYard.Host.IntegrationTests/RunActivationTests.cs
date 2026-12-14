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

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "未激活" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);
        Assert.False(detail.ModbusActivated);

        var info = await client.GetFromJsonAsync<ConnectionInfoDto>($"/api/runs/{detail.Id}/connection-info");
        Assert.NotNull(info);

        // 端口已经分配，但没人监听：连不上。
        await Assert.ThrowsAnyAsync<SocketException>(async () =>
        {
            using var socket = new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback, info.Port);
        });

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 激活后端口开始监听且可以撤销()
    {
        var userName = await _factory.ImportStudentAsync();
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "已激活" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var activated = await client.PostAsync($"/api/runs/{detail.Id}/activate", null);
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);

        var state = await activated.Content.ReadFromJsonAsync<ConnectionActivationDto>();
        Assert.NotNull(state);
        Assert.True(state.Activated);
        Assert.Equal("127.0.0.1", state.AllowedIp);

        // 现在能连上了。
        using (var socket = new TcpClient())
        {
            await socket.ConnectAsync(IPAddress.Loopback, state.Port);
        }

        var deactivated = await client.PostAsync($"/api/runs/{detail.Id}/deactivate", null);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        var after = await deactivated.Content.ReadFromJsonAsync<ConnectionActivationDto>();
        Assert.NotNull(after);
        Assert.False(after.Activated);

        // 撤销之后又连不上了。
        await Assert.ThrowsAnyAsync<SocketException>(async () =>
        {
            using var socket = new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback, state.Port);
        });

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 别人不能激活我的实例()
    {
        var aliceName = await _factory.ImportStudentAsync("爱丽丝");
        var bobName = await _factory.ImportStudentAsync("鲍勃");

        using var alice = await _factory.LoginAsync(aliceName, "student123");
        using var bob = await _factory.LoginAsync(bobName, "student123");

        var created = await alice.PostAsJsonAsync("/api/runs", new { name = "我的实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var forbidden = await bob.PostAsync($"/api/runs/{detail.Id}/activate", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        await alice.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 端口被占时并发激活仅更换一次且保持单一租约()
    {
        RunManager manager = _factory.Services.GetRequiredService<RunManager>();
        PortPool ports = _factory.Services.GetRequiredService<PortPool>();
        int before = ports.UsedCount;
        await using RunInstance run = await manager.CreateAsync("sameRun", "并发激活", GreenhouseTemplate.CreateDefault());
        int original = run.Port;
        using TcpListener occupied = new(IPAddress.Loopback, original);
        occupied.Start();

        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> ActivateAsync()
        {
            await ready.Task;
            return await run.ActivateAsync(IPAddress.Loopback.ToString());
        }

        Task<bool>[] attempts = [ActivateAsync(), ActivateAsync()];
        ready.SetResult();
        Assert.All(await Task.WhenAll(attempts), succeeded => Assert.True(succeeded));
        Assert.NotEqual(original, run.Port);
        Assert.Equal(run.Port, run.Modbus?.BoundPort);
        Assert.Equal(before + 1, ports.UsedCount);

        Assert.True(await run.StopAsync());
        Assert.False(await run.ActivateAsync(IPAddress.Loopback.ToString()));
        Assert.Equal(before, ports.UsedCount);
    }

    [Fact]
    public async Task 退出宿主同时停止活跃实例和未激活实例()
    {
        await using TestHostFactory host = new();
        RunManager manager = host.Services.GetRequiredService<RunManager>();
        PortPool ports = host.Services.GetRequiredService<PortPool>();
        MqttBroker broker = host.Services.GetRequiredService<MqttBroker>();
        RunInstance first = await manager.CreateAsync("a", "激活", GreenhouseTemplate.CreateDefault());
        RunInstance second = await manager.CreateAsync("b", "未激活", GreenhouseTemplate.CreateDefault());
        await first.ActivateAsync(IPAddress.Loopback.ToString());

        await Task.WhenAll(manager.StopAsync(CancellationToken.None), manager.StopAsync(CancellationToken.None));
        Assert.Equal(RunState.Stopped, first.State);
        Assert.Equal(RunState.Stopped, second.State);
        Assert.False(first.IsActivated);
        Assert.Equal(0, manager.Count);
        Assert.Equal(0, ports.UsedCount);
        Assert.Null(broker.GetTopicPrefix(first.Context.ConnectionInfo.MqttUserName));
        Assert.Null(broker.GetTopicPrefix(second.Context.ConnectionInfo.MqttUserName));
    }
}
