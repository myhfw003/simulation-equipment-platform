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

        var detail = await _factory.CreateRunAsync(client, "温室一班");
        Assert.Equal("温室一班", detail.Name);
        Assert.Equal("Running", detail.State);
        // 场景路径上组件是「过程对象 + 清单里的设备」：一个温室过程加一支温湿度变送器。
        Assert.Equal(2, detail.ComponentCount);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 列表只返回自己的实例()
    {
        var aliceName = await _factory.ImportStudentAsync("爱丽丝");
        var bobName = await _factory.ImportStudentAsync("鲍勃");

        using var alice = await _factory.LoginAsync(aliceName, "student123");
        using var bob = await _factory.LoginAsync(bobName, "student123");

        var detail = await _factory.CreateRunAsync(alice, "爱丽丝的实例");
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

        var detail = await _factory.CreateRunAsync(alice, "私有实例");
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

        var detail = await _factory.CreateRunAsync(client, "待停止");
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
        List<RunDetail> created = [];
        for (int index = 0; index < TestHostFactory.MaxRunsPerUser; index++)
        {
            created.Add(await _factory.CreateRunAsync(client, $"{index + 1}"));
        }

        using var over = await _factory.ExpandSceneAsync(client, "超了");
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);

        foreach (RunDetail detail in created)
        {
            await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
        }
    }

    [Fact]
    public async Task 连接信息包含端口与MQTT凭据()
    {
        var userName = await _factory.ImportStudentAsync();
        using var client = await _factory.LoginAsync(userName, "student123");

        var detail = await _factory.CreateRunAsync(client, "连接信息");
        var info = await client.GetFromJsonAsync<ConnectionInfoDto>($"/api/runs/{detail.Id}/connection-info");
        Assert.NotNull(info);
        Assert.InRange(info.Port, _factory.ModbusPortStart, _factory.ModbusPortStart + 99);
        Assert.Equal("classroom.example.test", info.Host);
        Assert.Equal("broker.example.test", info.MqttHost);
        RunInstance instance = _factory.Services.GetRequiredService<RunManager>().Find(detail.Id)!;
        Assert.Equal("127.0.0.1", instance.Context.ConnectionInfo.MqttHost);
        // MQTT 连接按有点位的组件建：清单里那支变送器一支，过程对象没有点位不建连接。
        Assert.Equal(1, instance.Mqtt.DeviceCount);
        Assert.False(string.IsNullOrEmpty(info.MqttUserName));
        Assert.StartsWith("sim/", info.MqttTopicPrefix);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 并发创建按预留名额计数且重复停止只回收一次()
    {
        // 用专属账号：实例配额按人算，管理员是全类共用的，别把名额占掉。
        string userName = await _factory.ImportStudentAsync("并发同学");
        using HttpClient client = await _factory.LoginAsync(userName, "student123");
        ModbusGateway ports = _factory.Services.GetRequiredService<ModbusGateway>();
        int before = ports.ReservedCount;
        HttpResponseMessage[] results = await Task.WhenAll(Enumerable.Range(0, TestHostFactory.MaxRunsPerUser + 2)
            .Select(index => _factory.ExpandSceneAsync(client, $"并行{index}")));
        Assert.Equal(TestHostFactory.MaxRunsPerUser, results.Count(result => result.StatusCode == HttpStatusCode.Created));
        Assert.Equal(2, results.Count(result => result.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(before + TestHostFactory.MaxRunsPerUser, ports.ReservedCount);

        foreach (HttpResponseMessage response in results.Where(result => result.IsSuccessStatusCode))
        {
            SceneInstanceDto? instance = await response.Content.ReadFromJsonAsync<SceneInstanceDto>();
            Assert.NotNull(instance);
            string stop = $"/api/runs/{instance.RunId}/stop";
            HttpResponseMessage[] stopped = await Task.WhenAll(client.PostAsync(stop, null), client.PostAsync(stop, null));
            // 本人重复停止是幂等的：两次都成功，但端口只回收一次。
            Assert.Equal(2, stopped.Count(result => result.StatusCode == HttpStatusCode.NoContent));
            Assert.DoesNotContain(stopped, result => result.StatusCode == HttpStatusCode.NotFound);
        }

        Assert.Equal(before, ports.ReservedCount);
    }

    [Fact]
    public async Task 场景构建失败和已取消的启动均不占配额与端口()
    {
        RunManager manager = _factory.Services.GetRequiredService<RunManager>();
        ModbusGateway ports = _factory.Services.GetRequiredService<ModbusGateway>();
        int runs = manager.Count;
        int used = ports.ReservedCount;
        SceneTemplate invalid = GreenhouseTemplate.CreateDefault();
        invalid.Components.Add(invalid.Components[0]);
        await Assert.ThrowsAsync<SceneValidationException>(() => manager.CreateAsync("test", "配置错误", invalid));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.CreateAsync("test", "取消", GreenhouseTemplate.CreateDefault(), new CancellationToken(true)));
        Assert.Equal(runs, manager.Count);
        Assert.Equal(used, ports.ReservedCount);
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
        ModbusGateway ports = _factory.Services.GetRequiredService<ModbusGateway>();
        MqttBroker broker = _factory.Services.GetRequiredService<MqttBroker>();
        int used = ports.ReservedCount;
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
        Assert.Equal(used, ports.ReservedCount);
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
