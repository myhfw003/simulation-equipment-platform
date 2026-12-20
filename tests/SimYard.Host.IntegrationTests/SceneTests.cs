using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
        using HttpClient user = await NewUserAsync("展开甲");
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
    public async Task 展开后的点表地址连续_站号由网关分配()
    {
        using HttpClient user = await NewUserAsync("点表甲");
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
        // 站号由网关按端口槽位分配（1–247），不再固定是 1；同一实例内唯一且为正。
        Assert.InRange(group.UnitId, 1, 247);
        Assert.True(group.Writable);

        // 两台设备各占两个寄存器：40001、40002 与 40003、40004。
        Assert.Equal(
            new[] { 40001, 40002, 40003, 40004 },
            group.Points.Select(point => point.DisplayAddress).OrderBy(address => address).ToArray());
    }

    [Fact]
    public async Task 展开后的地址按清单顺序排_与需求规格的默认点表一致()
    {
        using HttpClient user = await NewUserAsync("清单序甲");
        SceneDto scene = await CreateSceneAsync(user, "清单顺序场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
            new SceneDeviceItemDto("Fan", 1),
            new SceneDeviceItemDto("LightSensor", 1),
            new SceneDeviceItemDto("Co2Sensor", 1),
        ]);

        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("清单序实例"));
        SceneInstanceDto? instance = await response.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);

        using HttpResponseMessage guide = await user.GetAsync($"/api/runs/{instance.RunId}/guide");
        ConnectionGuide? connection = await guide.Content.ReadFromJsonAsync<ConnectionGuide>();
        Assert.NotNull(connection);
        GuideDeviceGroup group = Assert.Single(connection.Groups);

        // 地址按清单顺序排：清单第一台是温湿度，它拿 40001、40002。
        // 序列号带型号前缀，按字母序排会把 CO₂ 排到最前面，与默认点表对不上。
        Assert.Equal(40001, AddressOf(group, "th", "temperature"));
        Assert.Equal(40002, AddressOf(group, "th", "humidity"));
        Assert.Equal(40003, AddressOf(group, "fan", "speedSetpoint"));
        Assert.Equal(40004, AddressOf(group, "fan", "speedActual"));
        Assert.Equal(40005, AddressOf(group, "ls", "light"));
        Assert.Equal(40007, AddressOf(group, "co2", "co2"));

        // 风机的启停是布尔点位，进线圈区，从 00001 起。
        GuidePoint run = group.Points.Single(point => point.ComponentId == "fan" && point.TagName == "run");
        Assert.Equal("coil", run.Area, ignoreCase: true);
        Assert.Equal(1, run.DisplayAddress);
    }

    /// <summary>点表里某个组件某个点位的显示地址。</summary>
    private static int AddressOf(GuideDeviceGroup group, string componentId, string tagName) =>
        group.Points.Single(point => point.ComponentId == componentId && point.TagName == tagName).DisplayAddress;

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

    [Fact]
    public async Task 取自库存的设备继承母本的个体特征_但序列号是新的()
    {
        // 母本：教师在设备库里造好并调过，个体特征记在它身上。
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        using HttpResponseMessage batch = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("库存母本", [new DeviceBatchItemDto("TempHumiditySensor", 1)]));
        List<DeviceSummary>? stock = await batch.Content.ReadFromJsonAsync<List<DeviceSummary>>();
        Assert.NotNull(stock);
        DeviceSummary original = Assert.Single(stock);

        using HttpClient user = await NewUserAsync("库存甲");
        SceneDto scene = await CreateSceneAsync(user, "取自库存的场景", [
            new SceneDeviceItemDto("TempHumiditySensor", 1, null, SceneDeviceSource.Stock),
        ]);

        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("库存副本"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        SceneInstanceDto? instance = await response.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);
        SceneInstanceDeviceDto device = Assert.Single(instance.Devices);

        // 序列号是资产身份：副本要占新的号，不能和母本重号。
        Assert.NotEqual(original.SerialNumber, device.SerialNumber);

        // 个体特征照抄母本：校准偏差与噪声种子都继承过来。
        using HttpResponseMessage list = await user.GetAsync("/api/devices?type=TempHumiditySensor&take=500");
        using JsonDocument page = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        List<DeviceSummary> all = page.RootElement.GetProperty("items")
            .Deserialize<List<DeviceSummary>>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
        DeviceSummary copy = all.First(item => item.SerialNumber == device.SerialNumber);
        Assert.Equal(original.Calibration, copy.Calibration);
        Assert.Equal(original.Seed, copy.Seed);
        Assert.Equal(original.Model, copy.Model);
    }

    [Fact]
    public async Task 库存不够时明确报错_不给出半套设备()
    {
        using HttpClient user = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        SceneDto scene = await CreateSceneAsync(user, "缺货的场景", [
            new SceneDeviceItemDto("LightSensor", 3, null, SceneDeviceSource.Stock),
        ]);

        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("缺货实例"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("只有 0 台", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // 一台都不该留下：缺货就不给实例。
        using HttpResponseMessage instances = await user.GetAsync("/api/scene-instances");
        List<SceneInstanceDto>? list = await instances.Content.ReadFromJsonAsync<List<SceneInstanceDto>>();
        Assert.NotNull(list);
        Assert.DoesNotContain(list, item => item.Name == "缺货实例");
    }

    [Fact]
    public async Task 公开的场景进场景库_别人能展开但改不了()
    {
        using HttpClient author = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string other = await _factory.ImportStudentAsync("借用场景的人");
        using HttpClient guest = await _factory.LoginAsync(other, "student123");

        using HttpResponseMessage created = await author.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "公开的教学场景", "谁都能拿去用", IsPublic: true,
            Devices: [new SceneDeviceItemDto("TemperatureProbe", 1)]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        SceneDto? scene = await created.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);
        Assert.True(scene.IsPublic);

        // 场景库里能看到。
        List<SceneDto>? visible = await guest.GetFromJsonAsync<List<SceneDto>>("/api/scenes");
        Assert.NotNull(visible);
        Assert.Contains(visible, item => item.Id == scene.Id);

        // 能展开成自己的实例。
        using HttpResponseMessage instance = await guest.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("借来的实例"));
        Assert.Equal(HttpStatusCode.Created, instance.StatusCode);

        // 但改不动：只有作者能改场景。
        using HttpResponseMessage update = await guest.PutAsJsonAsync($"/api/scenes/{scene.Id}", new SceneSaveRequest(
            "我要改名字", IsPublic: false,
            Devices: [new SceneDeviceItemDto("TemperatureProbe", 9)]));
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);

        using HttpResponseMessage remove = await guest.DeleteAsync($"/api/scenes/{scene.Id}");
        Assert.Equal(HttpStatusCode.NotFound, remove.StatusCode);

        // 作者那边没被动过。
        SceneDto? reread = await author.GetFromJsonAsync<SceneDto>($"/api/scenes/{scene.Id}");
        Assert.NotNull(reread);
        Assert.Equal("公开的教学场景", reread.Name);
        Assert.True(reread.IsPublic);
    }

    [Fact]
    public async Task 私有场景别人看不见_改成公开后才进场景库()
    {
        using HttpClient author = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string other = await _factory.ImportStudentAsync("看不到的人");
        using HttpClient guest = await _factory.LoginAsync(other, "student123");

        using HttpResponseMessage created = await author.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "先私有", Devices: [new SceneDeviceItemDto("TemperatureProbe", 1)]));
        SceneDto? scene = await created.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);

        List<SceneDto>? before = await guest.GetFromJsonAsync<List<SceneDto>>("/api/scenes");
        Assert.NotNull(before);
        Assert.DoesNotContain(before, item => item.Id == scene.Id);

        using HttpResponseMessage hidden = await guest.GetAsync($"/api/scenes/{scene.Id}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        // 改成公开。
        using HttpResponseMessage opened = await author.PutAsJsonAsync($"/api/scenes/{scene.Id}", new SceneSaveRequest(
            "先私有", IsPublic: true, Devices: [new SceneDeviceItemDto("TemperatureProbe", 1)]));
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);

        List<SceneDto>? after = await guest.GetFromJsonAsync<List<SceneDto>>("/api/scenes");
        Assert.NotNull(after);
        Assert.Contains(after, item => item.Id == scene.Id);
    }

    /// <summary>开一个属于这个用例的账号。实例配额按人算，不能都挤在同一个账号上。</summary>
    [Fact]
    public async Task 管理员可导出全部场景_导出结果可原样导入()
    {
        using HttpClient admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("有私有场景的学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");
        string teacherName = await _factory.ImportUserAsync("不能导出的老师", "teacher123", "teacher");
        using HttpClient teacher = await _factory.LoginAsync(teacherName, "teacher123");

        using HttpResponseMessage created = await student.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "私有备份场景",
            "只属于这个学生",
            IsPublic: false,
            Devices: [new SceneDeviceItemDto("Fan", 1)],
            Faults: [new SceneFaultDto(0, 0, "speedActual", "stuck", StartSeconds: 5, EndSeconds: 15)]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // 学生与教师都不能导出。
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync("/api/scenes/export")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetAsync("/api/scenes/export")).StatusCode);

        using HttpResponseMessage exported = await admin.GetAsync("/api/scenes/export");
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        SceneExport? export = await exported.Content.ReadFromJsonAsync<SceneExport>();
        Assert.NotNull(export);
        Assert.Equal(SceneExport.CurrentSchemaVersion, export.SchemaVersion);
        SceneExportItem? item = Assert.Single(export.Scenes, scene => scene.Name == "私有备份场景");
        Assert.False(item.IsPublic);
        Assert.Equal("Fan", item.Devices[0].Type);
        Assert.Equal("stuck", item.Faults[0].Kind);
        // 导出里不带账号与凭据字段（口令、用户名只在审计与账号表，不在这里）。
        string raw = await exported.Content.ReadAsStringAsync();
        Assert.DoesNotContain("password", raw, StringComparison.OrdinalIgnoreCase);

        // 导入：取导出项，去掉同名的那个学生场景（已存在则改名保存），这里直接以管理员身份另存。
        SceneSaveRequest request = new(
            item.Name + "（导入）", item.Description, item.IsPublic, item.ProcessType,
            item.ProcessParameters, item.Devices, item.StartTime, item.StepSeconds, item.Outdoor, item.Faults);
        using HttpResponseMessage imported = await admin.PostAsJsonAsync("/api/scenes", request);
        Assert.Equal(HttpStatusCode.Created, imported.StatusCode);
        SceneDto? reimported = await imported.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(reimported);
        Assert.Equal(item.Devices.Count, reimported.Devices.Count);
        Assert.Equal(item.Faults.Count, reimported.Faults.Count);

        // 导出记了审计。
        using HttpResponseMessage audit = await admin.GetAsync("/api/admin/audit?action=scene.export");
        Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
        AuditPageDto? page = await audit.Content.ReadFromJsonAsync<AuditPageDto>();
        Assert.NotNull(page);
        Assert.Contains(page.Items, entry => entry.Action == "scene.export");

        // 收尾：删掉本次导入的场景。导出项没有 Id，用列表找到它。
        using HttpResponseMessage list = await admin.GetAsync("/api/scenes");
        List<SceneDto>? scenes = await list.Content.ReadFromJsonAsync<List<SceneDto>>();
        SceneDto? extra = scenes?.SingleOrDefault(scene => scene.Id == reimported.Id);
        Assert.NotNull(extra);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/scenes/{extra.Id}")).StatusCode);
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
}
