using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Modbus.Device;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Host.Contracts;
using SimYard.Host.Api;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 设备组的完整闭环：教师批量造设备、指派给学生，学生用自己的站号连上读写。
/// </summary>
public sealed class DeviceGroupFlowTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public DeviceGroupFlowTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 指派后学生看到自己的设备与共享设备_站号与地址都分得清()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("设备学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 4);
        List<int> assigned = devices.Take(2).Select(device => device.Id).ToList();

        using HttpResponseMessage assign = await teacher.PostAsJsonAsync(
            "/api/devices/assign", new DeviceAssignRequest(studentName, assigned));
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);

        // 没指派的两台要由教师点名放进共享池，学生才连得到。
        List<int> toPool = devices.Skip(2).Select(device => device.Id).ToList();
        using HttpResponseMessage pooled = await teacher.PostAsJsonAsync(
            "/api/devices/pool", new DevicePoolRequest(toPool));
        Assert.Equal(HttpStatusCode.OK, pooled.StatusCode);

        List<MyDeviceDto>? mine = await student.GetFromJsonAsync<List<MyDeviceDto>>("/api/my/devices");
        Assert.NotNull(mine);

        // 被指派的两台：站号 1，可写。
        List<MyDeviceDto> personal = mine.Where(device => !device.Shared).ToList();
        Assert.Equal(2, personal.Count);
        Assert.All(personal, device => Assert.Equal(1, device.UnitId));
        Assert.Equal(
            devices.Take(2).Select(device => device.SerialNumber).Order(),
            personal.Select(device => device.SerialNumber).Order());

        // 没被指派的两台：站号 248，只读。
        // 共享池里还有别的用例留下的设备，因此只断言本批的两台在里头。
        List<MyDeviceDto> shared = mine.Where(device => device.Shared).ToList();
        Assert.All(shared, device => Assert.Equal(248, device.UnitId));
        Assert.Equal(
            devices.Skip(2).Select(device => device.SerialNumber).Order(),
            shared.Select(device => device.SerialNumber)
                .Where(serial => devices.Skip(2).Any(device => device.SerialNumber == serial))
                .Order());

        // 每台设备各占两个寄存器：温度在前，湿度在后。
        Assert.All(personal, device =>
        {
            Assert.Equal(["temperature", "humidity"], device.Points.Select(point => point.TagName));
            Assert.All(device.Points, point => Assert.Equal("HoldingRegister", point.Area));
        });

        // 组内设备按顺序连续排地址，互不重叠。
        Assert.Equal([40001, 40002], personal[0].Points.Select(point => point.DisplayAddress));
        Assert.Equal([40003, 40004], personal[1].Points.Select(point => point.DisplayAddress));
    }

    [Fact]
    public async Task 指派会把设备从共享池里取出来_两者互斥()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("互斥的学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 1);
        int id = devices[0].Id;

        await teacher.PostAsJsonAsync("/api/devices/pool", new DevicePoolRequest([id]));
        List<DeviceSummary>? pooled = await teacher.GetFromJsonAsync<List<DeviceSummary>>("/api/devices/pool");
        Assert.NotNull(pooled);
        Assert.Contains(pooled, device => device.Id == id);

        // 指派给某个学生之后，它就不再是共享设备。
        await teacher.PostAsJsonAsync("/api/devices/assign", new DeviceAssignRequest(studentName, [id]));

        List<DeviceSummary>? afterPool = await teacher.GetFromJsonAsync<List<DeviceSummary>>("/api/devices/pool");
        Assert.NotNull(afterPool);
        Assert.DoesNotContain(afterPool, device => device.Id == id);

        // 指派的那台变成个人设备（站号 1、可写），不再出现在共享组里。
        List<MyDeviceDto>? mine = await student.GetFromJsonAsync<List<MyDeviceDto>>("/api/my/devices");
        Assert.NotNull(mine);
        MyDeviceDto personal = Assert.Single(mine, device => !device.Shared);
        Assert.Equal(devices[0].SerialNumber, personal.SerialNumber);
        Assert.Equal(1, personal.UnitId);
        Assert.DoesNotContain(mine, device => device.SerialNumber == devices[0].SerialNumber && device.Shared);
    }


    [Fact]
    public async Task 连接指南给出站号点表与可直接抄的代码()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("看指南的学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        RunDetail detail = await _factory.CreateRunAsync(student, "指南实例");

        ConnectionGuide guide = (await student.GetFromJsonAsync<ConnectionGuide>($"/api/runs/{detail.Id}/guide"))!;
        Assert.NotNull(guide);

        Assert.Equal("modbus-tcp", guide.Protocol);
        Assert.Equal("classroom.example.test", guide.Host);

        // 一个实例一个站号：站号由网关分配（1–247），可写。
        GuideDeviceGroup group = Assert.Single(guide.Groups);
        int unit = group.UnitId;
        Assert.InRange(unit, 1, 247);
        Assert.True(group.Writable);

        // 点表里的地址与设备目录一致。
        GuidePoint first = group.Points[0];
        Assert.Equal(40001, first.DisplayAddress);
        Assert.Equal("temperature", first.TagName);
        Assert.Equal(unit, first.UnitId);

        // 示例代码里填的是真实的地址与站号，不是占位符。
        Assert.Contains("classroom.example.test", guide.CSharp, StringComparison.Ordinal);
        Assert.Contains($"ReadHoldingRegisters({unit}, 0, 1)", guide.CSharp, StringComparison.Ordinal);
        Assert.Contains($"device_id={unit}", guide.Python, StringComparison.Ordinal);
        Assert.Contains($"read_holding_registers(0, count=1, device_id={unit})", guide.Python, StringComparison.Ordinal);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }


    [Fact]
    public async Task 场景展开后实例带上了清单里的设备()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        // 场景 = 若干种设备各若干台；展开时按清单生成设备并排好地址。
        using HttpResponseMessage sceneResponse = await teacher.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "一机一场景", Devices: [new SceneDeviceItemDto("TempHumiditySensor", 1)]));
        Assert.Equal(HttpStatusCode.Created, sceneResponse.StatusCode);
        SceneDto? scene = await sceneResponse.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);

        using HttpResponseMessage instanceResponse = await teacher.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("设备实例"));
        Assert.Equal(HttpStatusCode.Created, instanceResponse.StatusCode);
        SceneInstanceDto? instance = await instanceResponse.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);

        // 实例里的设备有自己的序列号，占站号 1，地址从 40001 起。
        ConnectionGuide guide = (await teacher.GetFromJsonAsync<ConnectionGuide>($"/api/runs/{instance.RunId}/guide"))!;
        Assert.NotNull(guide);
        GuideDeviceGroup personal = Assert.Single(guide.Groups, group => group.UnitId == 1);
        GuideDevice device = Assert.Single(personal.Devices);
        Assert.StartsWith("TH202-", device.SerialNumber, StringComparison.Ordinal);
        Assert.Equal(40001, personal.Points[0].DisplayAddress);
    }

    private static async Task<List<DeviceSummary>> CreateDevicesAsync(HttpClient teacher, int count)
    {
        using HttpResponseMessage response = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("测试用设备", [new DeviceBatchItemDto("TempHumiditySensor", count)]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<DeviceSummary>? devices = await response.Content.ReadFromJsonAsync<List<DeviceSummary>>();
        Assert.NotNull(devices);
        return devices;
    }
}

/// <summary>接线单的传输结构。只取测试要用的部分。</summary>
public sealed record WiringSheetDto(
    int SchemaVersion,
    string RunId,
    IReadOnlyList<WiringPointDto> Rows);

/// <summary>接线单里的一行。</summary>
public sealed record WiringPointDto(
    string DeviceId,
    string PointId,
    string TagName,
    IReadOnlyList<ModbusMappingDto> Modbus,
    IReadOnlyList<MqttMappingDto> Mqtt);

/// <summary>接线单里的 MQTT 映射。</summary>
public sealed record MqttMappingDto(string DeviceId, string TelemetryTopic, string? CommandTopic, string Field);

/// <summary>接线单里的 Modbus 映射。</summary>
public sealed record ModbusMappingDto(int UnitId, string Area, int DisplayAddress);
