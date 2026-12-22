using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 质量点按设备自己的参数入点表：温度探头打开「质量寄存器」后，
/// 质量点必须分到保持寄存器并出现在接线单里，而不是只存在于 MQTT 遥测。
/// </summary>
public sealed class QualityPointBindingTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public QualityPointBindingTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 打开质量寄存器的温度探头_质量点分到保持寄存器并紧跟温度点()
    {
        using HttpClient user = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        SceneDto scene = await CreateSceneAsync(user, "质量点场景", [
            new SceneDeviceItemDto("TemperatureProbe", 2, new Dictionary<string, double> { ["exposeQualityPoint"] = 1 }),
            new SceneDeviceItemDto("Fan", 1),
        ]);

        SceneInstanceDto instance = await InstantiateAsync(user, scene.Id);

        using HttpResponseMessage wiringResponse = await user.GetAsync($"/api/runs/{instance.RunId}/wiring");
        Assert.Equal(HttpStatusCode.OK, wiringResponse.StatusCode);
        WiringSheetDto? sheet = await wiringResponse.Content.ReadFromJsonAsync<WiringSheetDto>();
        Assert.NotNull(sheet);

        // tp 温度 0、质量 1；tp2 温度 2、质量 3；风机给定 4、实际转速 5；线圈 00001 为启停。
        AssertRegister(sheet, "tp.temperature", 40001);
        AssertRegister(sheet, "tp.quality", 40002);
        AssertRegister(sheet, "tp2.temperature", 40003);
        AssertRegister(sheet, "tp2.quality", 40004);
        AssertRegister(sheet, "fan.speedSetpoint", 40005);
        AssertRegister(sheet, "fan.speedActual", 40006);

        WiringPointDto run = Assert.Single(sheet.Rows, row => row.PointId == "fan.run");
        ModbusMappingDto coil = Assert.Single(run.Modbus);
        Assert.Equal(("Coil", 1), (coil.Area, coil.DisplayAddress));
    }

    [Fact]
    public async Task 未打开质量寄存器的温度探头_不声明质量点且地址不受影响()
    {
        using HttpClient user = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        SceneDto scene = await CreateSceneAsync(user, "无质量点场景", [
            new SceneDeviceItemDto("TemperatureProbe", 2),
            new SceneDeviceItemDto("Fan", 1),
        ]);

        SceneInstanceDto instance = await InstantiateAsync(user, scene.Id);

        using HttpResponseMessage wiringResponse = await user.GetAsync($"/api/runs/{instance.RunId}/wiring");
        WiringSheetDto? sheet = await wiringResponse.Content.ReadFromJsonAsync<WiringSheetDto>();
        Assert.NotNull(sheet);
        Assert.DoesNotContain(sheet.Rows, row => row.TagName == "quality" && row.Modbus.Count > 0);
        AssertRegister(sheet, "tp.temperature", 40001);
        AssertRegister(sheet, "tp2.temperature", 40002);
        AssertRegister(sheet, "fan.speedSetpoint", 40003);
        AssertRegister(sheet, "fan.speedActual", 40004);
    }

    private static void AssertRegister(WiringSheetDto sheet, string pointId, int displayAddress)
    {
        WiringPointDto row = Assert.Single(sheet.Rows, item => item.PointId == pointId);
        ModbusMappingDto mapping = Assert.Single(row.Modbus);
        Assert.Equal("HoldingRegister", mapping.Area);
        Assert.Equal(displayAddress, mapping.DisplayAddress);
    }

    private static async Task<SceneDto> CreateSceneAsync(HttpClient user, string name, IReadOnlyList<SceneDeviceItemDto> devices)
    {
        using HttpResponseMessage response = await user.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(name, Devices: devices));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        SceneDto? scene = await response.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);
        return scene;
    }

    private static async Task<SceneInstanceDto> InstantiateAsync(HttpClient user, int sceneId)
    {
        using HttpResponseMessage response = await user.PostAsJsonAsync(
            $"/api/scenes/{sceneId}/instances", new InstantiateSceneRequest("质量点实例"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        SceneInstanceDto? instance = await response.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);
        return instance;
    }
}
