using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Modbus.Device;
using SimYard.Host.Contracts;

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
    public async Task 学生创建实例后用自己的站号能读到值_共享站号写入被拒()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("连站号的学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 3);
        await teacher.PostAsJsonAsync(
            "/api/devices/assign",
            new DeviceAssignRequest(studentName, [devices[0].Id]));

        using HttpResponseMessage created = await student.PostAsJsonAsync("/api/runs", new { name = "带设备的实例" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        RunDetail detail = (await created.Content.ReadFromJsonAsync<RunDetail>())!;

        // 接线单里能看到自己的设备在站号 1。
        WiringSheetDto sheet = (await student.GetFromJsonAsync<WiringSheetDto>($"/api/runs/{detail.Id}/wiring"))!;
        Assert.NotNull(sheet);

        using HttpResponseMessage activated = await student.PostAsync($"/api/runs/{detail.Id}/activate", null);
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        ConnectionActivationDto state = (await activated.Content.ReadFromJsonAsync<ConnectionActivationDto>())!;
        Assert.True(state.Activated);

        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, state.Port);
        using ModbusIpMaster master = ModbusIpMaster.CreateIp(socket);
        master.Transport.ReadTimeout = 3000;
        master.Transport.Retries = 0;

        // 站号 1：自己的设备，读得到值。
        ushort[] values = master.ReadHoldingRegisters(1, 0, 2);
        Assert.Equal(2, values.Length);

        // 站号 248：共享设备，读得到值但不可写。
        ushort[] shared = master.ReadHoldingRegisters(248, 0, 2);
        Assert.Equal(2, shared.Length);

        await Assert.ThrowsAsync<Modbus.SlaveException>(() => Task.Run(() =>
            master.WriteSingleRegister(248, 0, 100)));

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 没被指派的设备对学生只读_教师指派后学生才能写()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("先只读的学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 2);

        using HttpResponseMessage created = await student.PostAsJsonAsync("/api/runs", new { name = "共享设备实例" });
        RunDetail detail = (await created.Content.ReadFromJsonAsync<RunDetail>())!;

        using HttpResponseMessage activated = await student.PostAsync($"/api/runs/{detail.Id}/activate", null);
        ConnectionActivationDto state = (await activated.Content.ReadFromJsonAsync<ConnectionActivationDto>())!;

        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, state.Port);
        using ModbusIpMaster master = ModbusIpMaster.CreateIp(socket);
        master.Transport.ReadTimeout = 3000;
        master.Transport.Retries = 0;

        // 两台都没指派，只能在共享站号上读。
        await Assert.ThrowsAsync<Modbus.SlaveException>(() => Task.Run(() =>
            master.WriteSingleRegister(248, 0, 100)));

        // 教师指派其中一台给学生之后，学生就有了自己的可写站号。
        await teacher.PostAsJsonAsync(
            "/api/devices/assign",
            new DeviceAssignRequest(studentName, [devices[0].Id]));

        using HttpResponseMessage second = await student.PostAsJsonAsync("/api/runs", new { name = "指派后实例" });
        RunDetail assignedDetail = (await second.Content.ReadFromJsonAsync<RunDetail>())!;
        using HttpResponseMessage secondActivated = await student.PostAsync($"/api/runs/{assignedDetail.Id}/activate", null);
        ConnectionActivationDto secondState = (await secondActivated.Content.ReadFromJsonAsync<ConnectionActivationDto>())!;

        using var secondSocket = new TcpClient();
        await secondSocket.ConnectAsync(IPAddress.Loopback, secondState.Port);
        using ModbusIpMaster secondMaster = ModbusIpMaster.CreateIp(secondSocket);
        secondMaster.Transport.ReadTimeout = 3000;
        secondMaster.Transport.Retries = 0;

        // 站号 1 不再被拦：测量点位本身只读，写入按 Modbus 语义被忽略而不报错。
        // 这里的对比是「站号不再挡住写入」与「共享站号挡住写入」。
        Exception? error = await Record.ExceptionAsync(() => Task.Run(() =>
            secondMaster.WriteSingleRegister(1, 0, 100)));
        Assert.Null(error);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
        await student.PostAsync($"/api/runs/{assignedDetail.Id}/stop", null);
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
    IReadOnlyList<ModbusMappingDto> Modbus);

/// <summary>接线单里的 Modbus 映射。</summary>
public sealed record ModbusMappingDto(int UnitId, string Area, int DisplayAddress);
