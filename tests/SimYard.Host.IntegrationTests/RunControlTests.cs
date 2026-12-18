using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 实例控制面：故障真值的可见性、实例级写开关、设备档案与过程参数元数据。
/// </summary>
public sealed class RunControlTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public RunControlTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 故障清单只给教师与管理员_学生看不到()
    {
        using HttpClient owner = await NewUserAsync("故障可见甲");
        SceneInstanceDto instance = await ExpandAsync(owner, "带故障的场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ], faults: [new SceneFaultDto(0, 0, "temperature", "Offline")]);

        // 学生：看不到真值。
        using HttpResponseMessage denied = await owner.GetAsync($"/api/runs/{instance.RunId}/faults");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // 教师：看得到。
        using HttpClient teacher = await _factory.LoginAsync(
            await _factory.ImportUserAsync("巡视老师", "teacher123", "teacher"), "teacher123");
        using HttpResponseMessage allowed = await teacher.GetAsync($"/api/runs/{instance.RunId}/faults");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        List<FaultDto>? faults = await allowed.Content.ReadFromJsonAsync<List<FaultDto>>();
        Assert.NotNull(faults);
        FaultDto fault = Assert.Single(faults);
        Assert.Equal("th", fault.ComponentId);
        Assert.Equal("temperature", fault.TagName);
        Assert.Equal("offline", fault.Kind);
    }

    [Fact]
    public async Task 写开关关掉时执行器不接受写入_打开又能写()
    {
        using HttpClient owner = await NewUserAsync("写开关甲");
        SceneInstanceDto instance = await ExpandAsync(owner, "带风机的场景", [
            new SceneDeviceItemDto("Fan", 1),
        ]);

        // 默认可写。
        using HttpResponseMessage before = await owner.GetAsync($"/api/runs/{instance.RunId}/access");
        RunAccessDto? access = await before.Content.ReadFromJsonAsync<RunAccessDto>();
        Assert.NotNull(access);
        Assert.True(access.WriteEnabled);

        // 关掉：只读工位。
        using HttpResponseMessage off = await owner.PostAsJsonAsync(
            $"/api/runs/{instance.RunId}/write-enabled", new WriteEnabledRequest(false));
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);

        using HttpResponseMessage refused = await owner.PostAsJsonAsync(
            $"/api/runs/{instance.RunId}/tags/fan/speedSetpoint/write", new { value = 42 });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        // 打开：又能写了。
        using HttpResponseMessage on = await owner.PostAsJsonAsync(
            $"/api/runs/{instance.RunId}/write-enabled", new WriteEnabledRequest(true));
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);

        using HttpResponseMessage accepted = await owner.PostAsJsonAsync(
            $"/api/runs/{instance.RunId}/tags/fan/speedSetpoint/write", new { value = 42 });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Fact]
    public async Task 设备档案_教师看得到学生实例里的设备()
    {
        using HttpClient owner = await NewUserAsync("档案甲");
        SceneInstanceDto instance = await ExpandAsync(owner, "看档案的场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 2),
        ]);

        using HttpClient teacher = await _factory.LoginAsync(
            await _factory.ImportUserAsync("查档案的老师", "teacher123", "teacher"), "teacher123");
        using HttpResponseMessage response = await teacher.GetAsync($"/api/runs/{instance.RunId}/devices");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<RunDeviceDto>? devices = await response.Content.ReadFromJsonAsync<List<RunDeviceDto>>();
        Assert.NotNull(devices);
        Assert.Equal(2, devices.Count);
        Assert.Equal(new[] { "th", "th2" }, devices.Select(device => device.ComponentId).ToArray());
        Assert.All(devices, device => Assert.StartsWith("TH202-", device.SerialNumber, StringComparison.Ordinal));
    }

    [Fact]
    public async Task 过程参数元数据照实际组件推导()
    {
        using HttpClient user = await NewUserAsync("元数据甲");

        using HttpResponseMessage response = await user.GetAsync("/api/process-types/GreenhouseProcess");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        ProcessTypeDto? process = await response.Content.ReadFromJsonAsync<ProcessTypeDto>();
        Assert.NotNull(process);
        Assert.Equal("GreenhouseProcess", process.Type);

        // 参数名要能用：场景里的过程参数覆盖就是按这些键存的。
        Assert.Contains(process.Parameters, parameter => parameter.Name == "thermalCapacity");
        ProcessParameterDto capacity = process.Parameters.First(parameter => parameter.Name == "thermalCapacity");
        Assert.Equal("number", capacity.Kind);
        Assert.Equal("J/℃", capacity.Unit);
        Assert.Equal(13500, capacity.DefaultNumber);

        // 不认识的过程底座不给。
        using HttpResponseMessage unknown = await user.GetAsync("/api/process-types/并不存在");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task 审计记的是实际操作者_不是实例归属者()
    {
        using HttpClient owner = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string guestName = await _factory.ImportStudentAsync("动手的参与者");
        using HttpClient guest = await _factory.LoginAsync(guestName, "student123");

        SceneInstanceDto instance = await ExpandAsync(owner, "共享给参与者", [
            new SceneDeviceItemDto("Fan", 1),
        ], mode: SceneInstanceMode.Shared);

        // 参与者凭邀请码加入。
        using HttpResponseMessage invite = await owner.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/invite", new { });
        SceneInviteDto? code = await invite.Content.ReadFromJsonAsync<SceneInviteDto>();
        Assert.NotNull(code);
        using HttpResponseMessage joined = await guest.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/join", new SceneJoinRequest(code.Code));
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);

        // 参与者暂停实例。
        using HttpResponseMessage paused = await guest.PostAsync($"/api/runs/{instance.RunId}/pause", null);
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);

        using HttpResponseMessage audit = await owner.GetAsync("/api/admin/audit");
        AuditPageDto? page = await audit.Content.ReadFromJsonAsync<AuditPageDto>();
        Assert.NotNull(page);
        AuditEntryDto entry = page.Items.First(item =>
            item.Action == "run.pause" && item.TargetId == instance.RunId);

        // 操作者是参与者本人，不是实例的归属者。
        Assert.Equal(guestName, entry.UserId);

        // 用完就停：管理员的实例配额是共享的，别占着。
        await owner.PostAsync($"/api/runs/{instance.RunId}/stop", null);
    }

    private async Task<HttpClient> NewUserAsync(string displayName)
    {
        string userName = await _factory.ImportStudentAsync(displayName);
        return await _factory.LoginAsync(userName, "student123");
    }

    private static async Task<SceneInstanceDto> ExpandAsync(
        HttpClient user,
        string name,
        IReadOnlyList<SceneDeviceItemDto> devices,
        IReadOnlyList<SceneFaultDto>? faults = null,
        string mode = SceneInstanceMode.Independent)
    {
        using HttpResponseMessage sceneResponse = await user.PostAsJsonAsync(
            "/api/scenes", new SceneSaveRequest(name, Devices: devices, Faults: faults));
        Assert.Equal(HttpStatusCode.Created, sceneResponse.StatusCode);
        SceneDto? scene = await sceneResponse.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);

        using HttpResponseMessage instanceResponse = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest(name, mode));
        Assert.Equal(HttpStatusCode.Created, instanceResponse.StatusCode);
        SceneInstanceDto? instance = await instanceResponse.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);
        return instance;
    }
}
