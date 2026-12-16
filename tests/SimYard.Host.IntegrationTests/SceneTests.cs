using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>场景的测试：清单、展开、点表与权限。</summary>
public sealed class SceneTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public SceneTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 保存场景后能读回_设备清单按种类与数量存着()
    {
        using HttpClient user = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        using HttpResponseMessage created = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "两台温湿度加一台风机",
            "课堂演练用",
            Devices:
            [
                new SceneDeviceItemDto("TempHumiditySensor", 2),
                new SceneDeviceItemDto("Fan", 1),
            ]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        SceneDto? scene = await created.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);
        Assert.Equal("两台温湿度加一台风机", scene.Name);
        Assert.Equal(2, scene.Devices.Count);

        using HttpResponseMessage list = await user.GetAsync("/api/scenes");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        List<SceneDto>? scenes = await list.Content.ReadFromJsonAsync<List<SceneDto>>();
        Assert.NotNull(scenes);
        Assert.Contains(scenes, item => item.Id == scene.Id);
    }

    [Fact]
    public async Task 展开场景会按清单生成设备_每台有自己的序列号()
    {
        using HttpClient user = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        SceneDto scene = await CreateSceneAsync(user, "展开用场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 3),
        ]);

        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("演练实例"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        SceneInstanceDto? instance = await response.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);
        Assert.True(instance.Running);
        Assert.Equal(3, instance.Devices.Count);

        // 序列号是设备的身份，同一批里不能重号。
        Assert.Equal(3, instance.Devices.Select(device => device.SerialNumber).Distinct().Count());
        Assert.All(instance.Devices, device => Assert.StartsWith("TH202-", device.SerialNumber, StringComparison.Ordinal));
    }

    [Fact]
    public async Task 展开后的点表地址连续_站号是1()
    {
        using HttpClient user = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        SceneDto scene = await CreateSceneAsync(user, "点表用场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 2),
        ]);

        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("点表实例"));
        SceneInstanceDto? instance = await response.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);

        using HttpResponseMessage guide = await user.GetAsync($"/api/runs/{instance.RunId}/guide");
        Assert.Equal(HttpStatusCode.OK, guide.StatusCode);
        ConnectionGuide? connection = await guide.Content.ReadFromJsonAsync<ConnectionGuide>();
        Assert.NotNull(connection);
        Assert.Single(connection.Groups);

        GuideDeviceGroup group = connection.Groups[0];
        Assert.Equal(1, group.UnitId);
        Assert.True(group.Writable);

        // 两台设备各占两个寄存器：40001、40002 与 40003、40004。
        Assert.Equal(
            new[] { 40001, 40002, 40003, 40004 },
            group.Points.Select(point => point.DisplayAddress).OrderBy(address => address).ToArray());
    }

    [Fact]
    public async Task 别人的场景读不到也改不了()
    {
        using HttpClient owner = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        SceneDto scene = await CreateSceneAsync(owner, "私有场景", [
            new SceneDeviceItemDto("TemperatureProbe", 1),
        ]);

        string other = await _factory.ImportStudentAsync("另一个人");
        using HttpClient stranger = await _factory.LoginAsync(other, "student123");

        using HttpResponseMessage read = await stranger.GetAsync($"/api/scenes/{scene.Id}");
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);

        using HttpResponseMessage update = await stranger.PutAsJsonAsync($"/api/scenes/{scene.Id}", new SceneSaveRequest(
            "改名", Devices: [new SceneDeviceItemDto("TemperatureProbe", 9)]));
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);

        // 改不动：原场景还是原来那份。
        using HttpResponseMessage reload = await owner.GetAsync($"/api/scenes/{scene.Id}");
        SceneDto? unchanged = await reload.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(unchanged);
        Assert.Equal("私有场景", unchanged.Name);
        Assert.Equal(1, unchanged.Devices[0].Count);
    }

    [Fact]
    public async Task 清单不合法时不给建_未知类型与零数量都要拦下()
    {
        using HttpClient user = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        using HttpResponseMessage unknownType = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "坏类型", Devices: [new SceneDeviceItemDto("并不存在的设备", 1)]));
        Assert.Equal(HttpStatusCode.BadRequest, unknownType.StatusCode);

        using HttpResponseMessage zeroCount = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "零数量", Devices: [new SceneDeviceItemDto("TemperatureProbe", 0)]));
        Assert.Equal(HttpStatusCode.BadRequest, zeroCount.StatusCode);

        using HttpResponseMessage noName = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest("  "));
        Assert.Equal(HttpStatusCode.BadRequest, noName.StatusCode);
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
}
