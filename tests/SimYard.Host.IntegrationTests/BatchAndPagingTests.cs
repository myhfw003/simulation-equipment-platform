using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;

namespace SimYard.Host.IntegrationTests;

/// <summary>批量展开 / 激活 / 停止 / 导出连接信息，以及实例列表分页与筛选。</summary>
public sealed class BatchAndPagingTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public BatchAndPagingTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 批量展开_名称按序号_历史容量取批量默认值()
    {
        string userName = await _factory.ImportStudentAsync("批量同学");
        using HttpClient user = await _factory.LoginAsync(userName, "student123");
        SceneDto scene = await CreateSceneAsync(user, "批量场景");

        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("批量实例", Count: 2));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        List<SceneInstanceDto>? instances = await response.Content.ReadFromJsonAsync<List<SceneInstanceDto>>();
        Assert.NotNull(instances);
        Assert.Equal(2, instances.Count);
        Assert.Equal(["批量实例-01", "批量实例-02"], instances.Select(item => item.Name).ToArray());
        Assert.All(instances, item => Assert.True(item.Running));
        Assert.NotEqual(instances[0].RunId, instances[1].RunId);

        foreach (SceneInstanceDto instance in instances)
        {
            RunHistoryDto? history = await user.GetFromJsonAsync<RunHistoryDto>($"/api/runs/{instance.RunId}/history");
            Assert.NotNull(history);
            Assert.Equal(RunHistory.BulkCapacitySeconds, history.CapacitySeconds);
        }

        await user.PostAsJsonAsync("/api/runs/batch/stop",
            new BatchRunsRequest([.. instances.Select(item => item.RunId)]));
    }

    [Fact]
    public async Task 批量展开超出配额_返回冲突且不留实例()
    {
        string userName = await _factory.ImportStudentAsync("超额同学");
        using HttpClient user = await _factory.LoginAsync(userName, "student123");
        SceneDto scene = await CreateSceneAsync(user, "超额场景");

        // 测试宿主每用户上限 5，一次要 6 个：整体拒绝，不落库、不起实例。
        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("超额实例", Count: 6));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        using HttpResponseMessage instancesResponse = await user.GetAsync("/api/runs");
        List<RunDetail>? runs = await instancesResponse.Content.ReadFromJsonAsync<List<RunDetail>>();
        Assert.NotNull(runs);
        Assert.Empty(runs);
    }

    [Fact]
    public async Task 批量激活_导出连接信息_批量停止()
    {
        string userName = await _factory.ImportStudentAsync("批量接入同学");
        string otherName = await _factory.ImportStudentAsync("旁人");
        using HttpClient user = await _factory.LoginAsync(userName, "student123");
        using HttpClient other = await _factory.LoginAsync(otherName, "student123");
        SceneDto scene = await CreateSceneAsync(user, "接入场景");

        using HttpResponseMessage created = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("接入实例", Count: 2));
        List<SceneInstanceDto>? instances = await created.Content.ReadFromJsonAsync<List<SceneInstanceDto>>();
        Assert.NotNull(instances);
        string[] runIds = [.. instances.Select(item => item.RunId)];

        using HttpResponseMessage activated = await user.PostAsJsonAsync(
            "/api/runs/batch/activate", new BatchRunsRequest(runIds));
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        List<BatchActivateItem>? results = await activated.Content.ReadFromJsonAsync<List<BatchActivateItem>>();
        Assert.NotNull(results);
        Assert.Equal(2, results.Count);
        Assert.All(results, item => Assert.True(item.Ok, item.Error));
        Assert.All(results, item => Assert.InRange(item.UnitId ?? 0, 1, 247));
        // 网关端口共享：同一端口上不同站号，而不是一实例一端口。
        Assert.Equal(results[0].Port, results[1].Port);
        Assert.NotEqual(results[0].UnitId, results[1].UnitId);

        // JSON 导出带凭据，站号与激活结果一致。
        using HttpResponseMessage json = await user.PostAsJsonAsync(
            "/api/runs/batch/connection-info", new BatchRunsRequest(runIds));
        Assert.Equal(HttpStatusCode.OK, json.StatusCode);
        List<BatchConnectionInfoItem>? infos = await json.Content.ReadFromJsonAsync<List<BatchConnectionInfoItem>>();
        Assert.NotNull(infos);
        Assert.Equal(2, infos.Count);
        Assert.All(infos, info =>
        {
            Assert.False(string.IsNullOrEmpty(info.MqttUserName));
            Assert.False(string.IsNullOrEmpty(info.MqttPassword));
            Assert.Equal(results.Single(item => item.RunId == info.RunId).UnitId, info.UnitId);
        });

        using HttpResponseMessage csv = await user.PostAsJsonAsync(
            "/api/runs/batch/connection-info?format=csv", new BatchRunsRequest(runIds));
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        string text = await csv.Content.ReadAsStringAsync();
        Assert.StartsWith("runId,name,modbusHost,port,unitId,mqttHost,mqttPort,mqttUserName,mqttPassword,mqttTopicPrefix", text);
        Assert.Contains(runIds[0], text, StringComparison.Ordinal);

        // 别人导出不了这些实例的连接信息。
        using HttpResponseMessage denied = await other.PostAsJsonAsync(
            "/api/runs/batch/connection-info", new BatchRunsRequest(runIds));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using HttpResponseMessage stopped = await user.PostAsJsonAsync(
            "/api/runs/batch/stop", new BatchRunsRequest(runIds));
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        List<BatchStopItem>? stopResults = await stopped.Content.ReadFromJsonAsync<List<BatchStopItem>>();
        Assert.NotNull(stopResults);
        Assert.All(stopResults, item => Assert.True(item.Ok, item.Error));
    }

    [Fact]
    public async Task 实例列表分页_按状态与场景筛选_旧数组格式仍可用()
    {
        string userName = await _factory.ImportStudentAsync("分页同学");
        using HttpClient user = await _factory.LoginAsync(userName, "student123");
        SceneDto scene = await CreateSceneAsync(user, "分页场景");

        using HttpResponseMessage created = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("分页实例", Count: 3));
        List<SceneInstanceDto>? instances = await created.Content.ReadFromJsonAsync<List<SceneInstanceDto>>();
        Assert.NotNull(instances);

        RunPageDto? first = await user.GetFromJsonAsync<RunPageDto>("/api/runs?skip=0&take=2");
        Assert.NotNull(first);
        Assert.Equal(3, first.Total);
        Assert.Equal(2, first.Items.Count);

        RunPageDto? last = await user.GetFromJsonAsync<RunPageDto>("/api/runs?skip=2&take=2");
        Assert.NotNull(last);
        Assert.Equal(3, last.Total);
        Assert.Equal(1, last.Items.Count);
        Assert.DoesNotContain(last.Items[0].Id, first.Items.Select(item => item.Id));

        RunPageDto? running = await user.GetFromJsonAsync<RunPageDto>("/api/runs?status=Running&take=10");
        Assert.NotNull(running);
        Assert.Equal(3, running.Total);

        RunPageDto? paused = await user.GetFromJsonAsync<RunPageDto>("/api/runs?status=Paused&take=10");
        Assert.NotNull(paused);
        Assert.Equal(0, paused.Total);

        RunPageDto? byScene = await user.GetFromJsonAsync<RunPageDto>($"/api/runs?sceneId={scene.Id}&take=10");
        Assert.NotNull(byScene);
        Assert.Equal(3, byScene.Total);

        RunPageDto? otherScene = await user.GetFromJsonAsync<RunPageDto>("/api/runs?sceneId=999999&take=10");
        Assert.NotNull(otherScene);
        Assert.Equal(0, otherScene.Total);

        // 不带分页参数仍是数组，旧客户端不受影响。
        using HttpResponseMessage legacy = await user.GetAsync("/api/runs");
        List<RunDetail>? all = await legacy.Content.ReadFromJsonAsync<List<RunDetail>>();
        Assert.NotNull(all);
        Assert.Equal(3, all.Count);

        await user.PostAsJsonAsync("/api/runs/batch/stop", new BatchRunsRequest([.. instances.Select(item => item.RunId)]));
    }

    private static async Task<SceneDto> CreateSceneAsync(HttpClient user, string name)
    {
        using HttpResponseMessage response = await user.PostAsJsonAsync(
            "/api/scenes",
            new SceneSaveRequest(name, Devices: [new SceneDeviceItemDto("TempHumiditySensor", 1)]));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        SceneDto? scene = await response.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);
        return scene;
    }
}
