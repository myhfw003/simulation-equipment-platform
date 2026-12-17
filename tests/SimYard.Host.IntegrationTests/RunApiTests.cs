using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Core;
using SimYard.Core.Components;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Protocols.Mqtt;
using SimYard.Scenes;

namespace SimYard.Host.IntegrationTests;

/// <summary>运行实例接口的行为测试。</summary>
public sealed class RunApiTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public RunApiTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 创建实例返回运行中状态()
    {
        using var client = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        var response = await client.PostAsJsonAsync("/api/runs", new { name = "温室一班" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var detail = await response.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);
        Assert.Equal("温室一班", detail.Name);
        Assert.Equal("Running", detail.State);
        Assert.Equal(9, detail.ComponentCount);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 列表只返回自己的实例()
    {
        var aliceName = await _factory.ImportStudentAsync("爱丽丝");
        var bobName = await _factory.ImportStudentAsync("鲍勃");

        using var alice = await _factory.LoginAsync(aliceName, "student123");
        using var bob = await _factory.LoginAsync(bobName, "student123");

        var created = await alice.PostAsJsonAsync("/api/runs", new { name = "爱丽丝的实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var bobList = await bob.GetFromJsonAsync<List<RunDetail>>("/api/runs");
        Assert.NotNull(bobList);
        Assert.DoesNotContain(bobList, run => run.Id == detail.Id);

        var aliceList = await alice.GetFromJsonAsync<List<RunDetail>>("/api/runs");
        Assert.NotNull(aliceList);
        Assert.Contains(aliceList, run => run.Id == detail.Id);

        await alice.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 访问他人实例返回403()
    {
        var aliceName = await _factory.ImportStudentAsync("爱丽丝");
        var bobName = await _factory.ImportStudentAsync("鲍勃");

        using var alice = await _factory.LoginAsync(aliceName, "student123");
        using var bob = await _factory.LoginAsync(bobName, "student123");

        var created = await alice.PostAsJsonAsync("/api/runs", new { name = "私有实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var forbidden = await bob.GetAsync($"/api/runs/{detail.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var forbiddenInfo = await bob.GetAsync($"/api/runs/{detail.Id}/connection-info");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenInfo.StatusCode);

        await alice.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 停止实例后不可再访问()
    {
        var userName = await _factory.ImportStudentAsync();
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "待停止" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var stopped = await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);

        var gone = await client.GetAsync($"/api/runs/{detail.Id}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task 超出配额返回409()
    {
        var userName = await _factory.ImportStudentAsync();
        using var client = await _factory.LoginAsync(userName, "student123");

        // 配额是固定的（见 TestHostFactory），多开一个就该被挡下。
        HttpResponseMessage[] created = new HttpResponseMessage[TestHostFactory.MaxRunsPerUser];
        for (int index = 0; index < created.Length; index++)
        {
            created[index] = await client.PostAsJsonAsync("/api/runs", new { name = $"{index + 1}" });
            Assert.Equal(HttpStatusCode.Created, created[index].StatusCode);
        }

        using HttpResponseMessage over = await client.PostAsJsonAsync("/api/runs", new { name = "超了" });
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);

        foreach (var response in created)
        {
            var detail = await response.Content.ReadFromJsonAsync<RunDetail>();
            Assert.NotNull(detail);
            await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
        }
    }

    [Fact]
    public async Task 连接信息包含端口与MQTT凭据()
    {
        var userName = await _factory.ImportStudentAsync();
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "连接信息" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var info = await client.GetFromJsonAsync<ConnectionInfoDto>($"/api/runs/{detail.Id}/connection-info");
        Assert.NotNull(info);
        Assert.InRange(info.Port, _factory.ModbusPortStart, _factory.ModbusPortStart + 99);
        Assert.Equal("classroom.example.test", info.Host);
        Assert.Equal("broker.example.test", info.MqttHost);
        RunInstance instance = _factory.Services.GetRequiredService<RunManager>().Find(detail.Id)!;
        Assert.Equal("127.0.0.1", instance.Context.ConnectionInfo.MqttHost);
        Assert.Equal(8, instance.Mqtt.DeviceCount);
        Assert.False(string.IsNullOrEmpty(info.MqttUserName));
        Assert.StartsWith("sim/", info.MqttTopicPrefix);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 并发创建按预留名额计数且重复停止只回收一次()
    {
        using HttpClient client = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        PortPool ports = _factory.Services.GetRequiredService<PortPool>();
        int before = ports.UsedCount;
        HttpResponseMessage[] results = await Task.WhenAll(Enumerable.Range(0, TestHostFactory.MaxRunsPerUser + 2)
            .Select(index => client.PostAsJsonAsync("/api/runs", new { name = $"并行{index}" })));
        Assert.Equal(TestHostFactory.MaxRunsPerUser, results.Count(result => result.StatusCode == HttpStatusCode.Created));
        Assert.Equal(2, results.Count(result => result.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(before + TestHostFactory.MaxRunsPerUser, ports.UsedCount);

        foreach (HttpResponseMessage response in results.Where(result => result.IsSuccessStatusCode))
        {
            RunDetail? detail = await response.Content.ReadFromJsonAsync<RunDetail>();
            Assert.NotNull(detail);
            string stop = $"/api/runs/{detail.Id}/stop";
            HttpResponseMessage[] stopped = await Task.WhenAll(client.PostAsync(stop, null), client.PostAsync(stop, null));
            // 本人重复停止是幂等的：两次都成功，但端口只回收一次。
            Assert.Equal(2, stopped.Count(result => result.StatusCode == HttpStatusCode.NoContent));
            Assert.DoesNotContain(stopped, result => result.StatusCode == HttpStatusCode.NotFound);
        }

        Assert.Equal(before, ports.UsedCount);
    }

    [Fact]
    public async Task 场景构建失败和已取消的启动均不占配额与端口()
    {
        RunManager manager = _factory.Services.GetRequiredService<RunManager>();
        PortPool ports = _factory.Services.GetRequiredService<PortPool>();
        int runs = manager.Count;
        int used = ports.UsedCount;
        SceneTemplate invalid = GreenhouseTemplate.CreateDefault();
        invalid.Components.Add(invalid.Components[0]);
        await Assert.ThrowsAsync<SceneValidationException>(() => manager.CreateAsync("test", "配置错误", invalid));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.CreateAsync("test", "取消", GreenhouseTemplate.CreateDefault(), new CancellationToken(true)));
        Assert.Equal(runs, manager.Count);
        Assert.Equal(used, ports.UsedCount);
    }

    [Fact]
    public async Task 自定义设备绑定按实际组件生成且长步长仍会推进()
    {
        RunManager manager = _factory.Services.GetRequiredService<RunManager>();
        SceneTemplate template = new()
        {
            Name = "单风机",
            StepSeconds = 2,
            Components = [new ComponentTemplate { Id = "fanB", Type = "Fan" }],
        };
        await using RunInstance run = await manager.CreateAsync("custom", template.Name, template);
        Assert.Equal("fanB", Assert.Single(run.Context.MqttBindings).DeviceId);
        Assert.Equal(1, run.Mqtt.DeviceCount);

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (run.Engine.StepCount == 0)
        {
            await Task.Delay(50, timeout.Token);
        }

        Assert.True(run.Engine.SimTime >= SceneBuilder.ParseStartTime(template.StartTime).AddSeconds(2));
    }

    [Fact]
    public async Task 推进故障后自动回收实例端口和凭据()
    {
        RunManager manager = _factory.Services.GetRequiredService<RunManager>();
        PortPool ports = _factory.Services.GetRequiredService<PortPool>();
        MqttBroker broker = _factory.Services.GetRequiredService<MqttBroker>();
        int used = ports.UsedCount;
        await using RunInstance run = await manager.CreateAsync("fault", "异常组件", GreenhouseTemplate.CreateDefault());
        string? user = run.Context.ConnectionInfo.MqttUserName;
        Assert.NotNull(broker.GetTopicPrefix(user));
        run.Engine.Add(new FaultingComponent());

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (manager.Count != 0)
        {
            await Task.Delay(50, timeout.Token);
        }

        Assert.Null(manager.Find(run.Id));
        Assert.Equal(RunState.Stopped, run.State);
        Assert.Equal(used, ports.UsedCount);
        Assert.Null(broker.GetTopicPrefix(user));
    }

    private sealed class FaultingComponent : IComponent
    {
        public string Id => "testComponent";
        public IReadOnlyList<Port> Ports => [];
        public void Initialize(IComponentContext context) { }
        public void ComputeOutputs(double dt) => throw new InvalidOperationException("模拟组件计算失败");
        public void ApplyState(double dt) { }
    }
}
