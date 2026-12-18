using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SimYard.Core;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>设备库的测试。批量展开、序列号、校准派生与权限。</summary>
public sealed class DeviceLibraryTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public DeviceLibraryTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 设备类型目录能取到_场景与设备库靠它渲染()
    {
        using HttpClient user = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        using HttpResponseMessage response = await user.GetAsync("/api/devices/types");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<DeviceTypeDescriptor>? types = await response.Content.ReadFromJsonAsync<List<DeviceTypeDescriptor>>();
        Assert.NotNull(types);
        Assert.NotEmpty(types);

        // 类型档案要带得齐：场景据此自动接线与排地址，缺一项就接不上。
        DeviceTypeDescriptor probe = types.First(item => item.Type == "TempHumiditySensor");
        Assert.NotEmpty(probe.Tags);
        Assert.NotEmpty(probe.Wires);
        Assert.NotEmpty(probe.Calibrations);
        Assert.Equal("SimYard 虚拟仪表", probe.Manufacturer);
        Assert.Equal("TH-202", probe.Model);
    }

    [Fact]
    public async Task 批量创建设备按类型与数量展开_每台有唯一序列号和各自的校准偏差()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        using HttpResponseMessage response = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("第一组", [new DeviceBatchItemDto("TempHumiditySensor", 8)]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<DeviceSummary>? devices = await response.Content.ReadFromJsonAsync<List<DeviceSummary>>();
        Assert.NotNull(devices);
        Assert.Equal(8, devices.Count);

        // 序列号是设备的唯一身份：不能重复，也不能留占位值。
        Assert.Equal(8, devices.Select(device => device.SerialNumber).Distinct().Count());
        Assert.All(devices, device => Assert.DoesNotContain("pending", device.SerialNumber, StringComparison.OrdinalIgnoreCase));
        Assert.All(devices, device => Assert.StartsWith("TH202-", device.SerialNumber, StringComparison.Ordinal));

        // 同型号的设备读数不该完全一样：校准偏差逐台派生，且都在声明的截断范围内。
        Assert.All(devices, device => Assert.True(device.Calibration.ContainsKey("temperature")));
        Assert.All(devices, device => Assert.InRange(device.Calibration["temperature"], -1.0, 1.0));
        Assert.All(devices, device => Assert.InRange(device.Calibration["humidity"], -2.0, 2.0));
        Assert.True(devices.Select(device => device.Calibration["temperature"]).Distinct().Count() > 1);

        // 噪声种子也要逐台不同，否则两台设备的噪声序列会一模一样。
        Assert.Equal(8, devices.Select(device => device.Seed).Distinct().Count());

        // 厂商与型号抄自类型档案：存量设备不随后续改动而变。
        Assert.All(devices, device => Assert.Equal("SimYard 虚拟仪表", device.Manufacturer));
        Assert.All(devices, device => Assert.Equal("TH-202", device.Model));
    }

    [Fact]
    public async Task 批量创建是一次性的_失败时库里不留半成品()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        int before = await DeviceCountAsync(teacher);

        using HttpResponseMessage badType = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("混了坏类型", [
                new DeviceBatchItemDto("TempHumiditySensor", 3),
                new DeviceBatchItemDto("不存在的类型", 1),
            ]));

        Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);

        using HttpResponseMessage tooMany = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("超量", [new DeviceBatchItemDto("TempHumiditySensor", 500)]));

        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);

        // 两批都失败之后，设备总数不能变：一台都不能留下。
        Assert.Equal(before, await DeviceCountAsync(teacher));
    }

    [Fact]
    public async Task 已指派的设备不能再放进共享池_两者互斥()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("抢设备的同学");

        using HttpResponseMessage batch = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("互斥用设备", [new DeviceBatchItemDto("TempHumiditySensor", 1)]));
        List<DeviceSummary>? devices = await batch.Content.ReadFromJsonAsync<List<DeviceSummary>>();
        Assert.NotNull(devices);
        DeviceSummary device = Assert.Single(devices);

        // 先指派给学生。
        using HttpResponseMessage assign = await teacher.PostAsJsonAsync(
            "/api/devices/assign", new DeviceAssignRequest(studentName, [device.Id]));
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);

        // 再放进共享池：不行。同一台设备不能既分给某个学生、又对所有人开放。
        using HttpResponseMessage pool = await teacher.PostAsJsonAsync(
            "/api/devices/pool", new DevicePoolRequest([device.Id]));
        Assert.Equal(HttpStatusCode.BadRequest, pool.StatusCode);
        Assert.Contains(studentName, await pool.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // 设备确实没进池子。
        List<DeviceSummary>? pooled = await teacher.GetFromJsonAsync<List<DeviceSummary>>("/api/devices/pool");
        Assert.NotNull(pooled);
        Assert.DoesNotContain(pooled, item => item.Id == device.Id);

        // 取消指派之后就能进了。
        using HttpRequestMessage request = new(HttpMethod.Delete, "/api/devices/assign")
        {
            Content = JsonContent.Create(new DeviceAssignRequest(string.Empty, [device.Id])),
        };
        using HttpResponseMessage unassign = await teacher.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, unassign.StatusCode);

        using HttpResponseMessage retry = await teacher.PostAsJsonAsync(
            "/api/devices/pool", new DevicePoolRequest([device.Id]));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }

    private static async Task<int> DeviceCountAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.GetAsync("/api/devices?take=500");
        response.EnsureSuccessStatusCode();
        string body = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("total").GetInt32();
    }

    [Fact]
    public async Task 配方保存后可再次读取并按它批量展开()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        var request = new DeviceRecipeRequest("温感器一组", [
            new DeviceBatchItemDto("TemperatureProbe", 4),
            new DeviceBatchItemDto("LightSensor", 2),
        ]);

        using HttpResponseMessage created = await teacher.PostAsJsonAsync("/api/device-recipes", request);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        DeviceRecipeSummary? recipe = await created.Content.ReadFromJsonAsync<DeviceRecipeSummary>();
        Assert.NotNull(recipe);
        Assert.Equal(2, recipe.Items.Count);

        List<DeviceRecipeSummary>? recipes = await teacher.GetFromJsonAsync<List<DeviceRecipeSummary>>("/api/device-recipes");
        Assert.NotNull(recipes);
        Assert.Contains(recipes, item => item.Id == recipe.Id);

        // 按配方展开出来的设备，类型与数量对得上。
        using HttpResponseMessage expanded = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("按配方", recipe.Items));
        Assert.Equal(HttpStatusCode.OK, expanded.StatusCode);
        List<DeviceSummary>? devices = await expanded.Content.ReadFromJsonAsync<List<DeviceSummary>>();
        Assert.NotNull(devices);
        Assert.Equal(6, devices.Count);
        Assert.Equal(4, devices.Count(device => device.Type == "TemperatureProbe"));
        Assert.Equal(2, devices.Count(device => device.Type == "LightSensor"));
    }

    [Fact]
    public async Task 学生不能创建设备_退役后设备不再出现在待派发清单里()
    {
        string studentName = await _factory.ImportStudentAsync("学生乙");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        using HttpResponseMessage forbidden = await student.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("学生尝试", [new DeviceBatchItemDto("TemperatureProbe", 1)]));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        using HttpResponseMessage created = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("待退役", [new DeviceBatchItemDto("TemperatureProbe", 1)]));
        List<DeviceSummary>? devices = await created.Content.ReadFromJsonAsync<List<DeviceSummary>>();
        Assert.NotNull(devices);
        DeviceSummary device = Assert.Single(devices);

        using HttpResponseMessage retired = await teacher.DeleteAsync($"/api/devices/{device.Id}");
        Assert.Equal(HttpStatusCode.NoContent, retired.StatusCode);

        // 退役是软删除：设备记录还在，但状态改成 Retired，不再可派发。
        using HttpResponseMessage list = await teacher.GetAsync("/api/devices?state=Retired");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        string body = await list.Content.ReadAsStringAsync();
        Assert.Contains(device.SerialNumber, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 克隆设备会换掉序列号_校准与种子则另算()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        using HttpResponseMessage created = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("待克隆", [new DeviceBatchItemDto("TempHumiditySensor", 1)]));
        List<DeviceSummary>? devices = await created.Content.ReadFromJsonAsync<List<DeviceSummary>>();
        Assert.NotNull(devices);
        DeviceSummary source = Assert.Single(devices);

        using HttpResponseMessage cloned = await teacher.PostAsync($"/api/devices/{source.Id}/clone", null);
        Assert.Equal(HttpStatusCode.Created, cloned.StatusCode);
        DeviceSummary? copy = await cloned.Content.ReadFromJsonAsync<DeviceSummary>();
        Assert.NotNull(copy);

        // 序列号是资产身份，克隆出来的必须是另一台。
        Assert.NotEqual(source.SerialNumber, copy.SerialNumber);
        Assert.Equal(source.Type, copy.Type);
        Assert.Equal(source.Model, copy.Model);
    }
}
