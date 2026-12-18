using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 场景契约的扩展：室外条件、剧本故障、逐台参数、组件 Id 与展开明细。
/// </summary>
public sealed class SceneContractTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public SceneContractTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 室外条件与剧本故障能存能读()
    {
        using HttpClient user = await NewUserAsync("室外甲");

        using HttpResponseMessage created = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "有室外条件的场景",
            Devices: [new SceneDeviceItemDto("TempHumiditySensor", 2)],
            Outdoor: new SceneOutdoorDto("diurnal", 18, 70000, 55, 400),
            Faults: [new SceneFaultDto(0, 1, "temperature", "Offline", 30, 90, 0, "第二支探头断线")]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        SceneDto? scene = await created.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);
        Assert.Equal("diurnal", scene.Outdoor.Mode);
        Assert.Equal(18, scene.Outdoor.Temperature);
        Assert.Equal(70000, scene.Outdoor.Light);
        Assert.Equal(55, scene.Outdoor.Humidity);
        Assert.Equal(400, scene.Outdoor.Co2);

        SceneFaultDto fault = Assert.Single(scene.Faults);
        Assert.Equal(0, fault.GroupIndex);
        Assert.Equal(1, fault.DeviceIndex);
        Assert.Equal("temperature", fault.TagName);
        Assert.Equal("Offline", fault.Kind);
        Assert.Equal(30, fault.StartSeconds);
        Assert.Equal(90, fault.EndSeconds);
        Assert.Equal("第二支探头断线", fault.Note);

        // 重新读一遍，确认落了库。
        SceneDto? reread = await user.GetFromJsonAsync<SceneDto>($"/api/scenes/{scene.Id}");
        Assert.NotNull(reread);
        Assert.Equal("diurnal", reread.Outdoor.Mode);
        Assert.Single(reread.Faults);
    }

    [Fact]
    public async Task 故障引用不存在的设备或点位时不给建()
    {
        using HttpClient user = await NewUserAsync("故障校验甲");

        using HttpResponseMessage badGroup = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "组不存在",
            Devices: [new SceneDeviceItemDto("TempHumiditySensor", 1)],
            Faults: [new SceneFaultDto(3, 0, "temperature", "Offline")]));
        Assert.Equal(HttpStatusCode.BadRequest, badGroup.StatusCode);

        using HttpResponseMessage badDevice = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "台不存在",
            Devices: [new SceneDeviceItemDto("TempHumiditySensor", 1)],
            Faults: [new SceneFaultDto(0, 5, "temperature", "Offline")]));
        Assert.Equal(HttpStatusCode.BadRequest, badDevice.StatusCode);

        using HttpResponseMessage badTag = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "点位不存在",
            Devices: [new SceneDeviceItemDto("TempHumiditySensor", 1)],
            Faults: [new SceneFaultDto(0, 0, "根本没有这个点位", "Offline")]));
        Assert.Equal(HttpStatusCode.BadRequest, badTag.StatusCode);

        using HttpResponseMessage badKind = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "故障种类不认识",
            Devices: [new SceneDeviceItemDto("TempHumiditySensor", 1)],
            Faults: [new SceneFaultDto(0, 0, "temperature", "着火了")]));
        Assert.Equal(HttpStatusCode.BadRequest, badKind.StatusCode);
    }

    [Fact]
    public async Task 组件Id用类型短名_同类型连续编号()
    {
        using HttpClient user = await NewUserAsync("短名甲");
        SceneInstanceDto instance = await ExpandAsync(user, "短名场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 3),
            new SceneDeviceItemDto("LightSensor", 1),
        ]);

        Assert.Equal(
            new[] { "th", "th2", "th3", "ls" },
            instance.Detail.Select(device => device.ComponentId).ToArray());
    }

    [Fact]
    public async Task 展开明细记下每台设备占的地址段()
    {
        using HttpClient user = await NewUserAsync("明细甲");
        SceneInstanceDto instance = await ExpandAsync(user, "明细场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 2),
        ]);

        Assert.Equal(2, instance.Detail.Count);
        Assert.True(instance.DetailRetained);

        // 两台设备各占两个保持寄存器：40001、40002 与 40003、40004。
        SceneInstanceDeviceDetailDto first = instance.Detail[0];
        SceneAddressSegmentDto segment = Assert.Single(first.AddressSegments);
        Assert.Equal("holding", segment.Area);
        Assert.Equal(40001, segment.DisplayAddress);
        Assert.Equal(2, segment.WordCount);
        Assert.Equal(1, first.UnitId);

        Assert.Equal(40003, Assert.Single(instance.Detail[1].AddressSegments).DisplayAddress);
    }

    [Fact]
    public async Task 不保留明细时展开只留实例本身()
    {
        using HttpClient user = await NewUserAsync("不保留甲");
        SceneDto scene = await CreateSceneAsync(user, "不留明细的场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ]);

        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("不留明细", Persist: false));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        SceneInstanceDto? instance = await response.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);
        Assert.False(instance.DetailRetained);
        Assert.Empty(instance.Detail);
        // 设备清单还在：实例是哪些设备这件事不能丢。
        Assert.Single(instance.Devices);
    }

    [Fact]
    public async Task 逐台参数覆盖生效_第二台有自己的校准()
    {
        using HttpClient user = await NewUserAsync("逐台甲");
        SceneInstanceDto instance = await ExpandAsync(user, "逐台覆盖的场景", [
            new SceneDeviceItemDto(
                "TempHumiditySensor",
                2,
                PerDevice: [null, new Dictionary<string, double> { ["temperatureCalibration"] = -1.5 }]),
        ]);

        SceneInstanceDeviceDetailDto second = instance.Detail.Single(device => device.ComponentId == "th2");
        Assert.Equal(-1.5, second.Parameters["temperatureCalibration"]);
        Assert.Equal(-1.5, second.Calibration["temperature"]);
    }

    [Fact]
    public async Task 逐台覆盖给了不存在的参数时不给建()
    {
        using HttpClient user = await NewUserAsync("逐台校验甲");

        using HttpResponseMessage unknown = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "参数不存在",
            Devices:
            [
                new SceneDeviceItemDto(
                    "TempHumiditySensor",
                    1,
                    PerDevice: [new Dictionary<string, double> { ["并不存在的参数"] = 1 }]),
            ]));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        using HttpResponseMessage tooMany = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "逐台项比台数多",
            Devices:
            [
                new SceneDeviceItemDto(
                    "TempHumiditySensor",
                    1,
                    PerDevice: [new Dictionary<string, double>(), new Dictionary<string, double>()]),
            ]));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
    }

    [Fact]
    public async Task 剧本故障落到具体设备上_只坏那一台()
    {
        using HttpClient user = await NewUserAsync("剧本甲");
        SceneInstanceDto instance = await ExpandAsync(user, "剧本故障的场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 2),
        ], faults: [new SceneFaultDto(0, 1, "temperature", "Offline")]);

        // 等第一台出正常读数：读数正常说明仿真在走。
        RunSnapshotDto snapshot = await WaitForQualityAsync(user, instance.RunId, "th", "temperature", "Good");

        // 第二台从一开始就断了线：质量是坏的。
        SnapshotTagDto broken = snapshot.Tags.Single(tag =>
            tag.ComponentId == "th2" && tag.TagName == "temperature");
        Assert.Equal("Bad", broken.Quality);

        // 第一台不受影响。
        SnapshotTagDto healthy = snapshot.Tags.Single(tag =>
            tag.ComponentId == "th" && tag.TagName == "temperature");
        Assert.Equal("Good", healthy.Quality);
    }

    /// <summary>等某个点位的质量变成期望值，再取快照。</summary>
    private async Task<RunSnapshotDto> WaitForQualityAsync(
        HttpClient user,
        string runId,
        string componentId,
        string tagName,
        string quality)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            RunSnapshotDto? snapshot = await user.GetFromJsonAsync<RunSnapshotDto>($"/api/runs/{runId}/snapshot");
            if (snapshot is not null)
            {
                SnapshotTagDto? tag = snapshot.Tags.FirstOrDefault(item =>
                    item.ComponentId == componentId && item.TagName == tagName);
                if (tag is not null && tag.Quality == quality)
                {
                    return snapshot;
                }
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException($"等待 {componentId}.{tagName} 的质量变成 {quality} 超时。");
    }

    private async Task<HttpClient> NewUserAsync(string displayName)
    {
        string userName = await _factory.ImportStudentAsync(displayName);
        return await _factory.LoginAsync(userName, "student123");
    }

    private static async Task<SceneDto> CreateSceneAsync(
        HttpClient user,
        string name,
        IReadOnlyList<SceneDeviceItemDto> devices)
    {
        using HttpResponseMessage response = await user.PostAsJsonAsync(
            "/api/scenes", new SceneSaveRequest(name, Devices: devices));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        SceneDto? scene = await response.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);
        return scene;
    }

    private static async Task<SceneInstanceDto> ExpandAsync(
        HttpClient user,
        string name,
        IReadOnlyList<SceneDeviceItemDto> devices,
        IReadOnlyList<SceneFaultDto>? faults = null)
    {
        SceneDto scene = await CreateSceneAsync(user, name, devices, faults);
        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        SceneInstanceDto? instance = await response.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);
        return instance;
    }

    private static async Task<SceneDto> CreateSceneAsync(
        HttpClient user,
        string name,
        IReadOnlyList<SceneDeviceItemDto> devices,
        IReadOnlyList<SceneFaultDto>? faults)
    {
        using HttpResponseMessage response = await user.PostAsJsonAsync(
            "/api/scenes", new SceneSaveRequest(name, Devices: devices, Faults: faults));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        SceneDto? scene = await response.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);
        return scene;
    }
}
