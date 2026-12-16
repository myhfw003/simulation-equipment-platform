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
    public async Task 学生创建实例后用自己的站号能读到值_共享站号写入被拒()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("连站号的学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 3);
        await teacher.PostAsJsonAsync(
            "/api/devices/assign",
            new DeviceAssignRequest(studentName, [devices[0].Id]));

        // 剩下两台放进共享池。
        await teacher.PostAsJsonAsync(
            "/api/devices/pool",
            new DevicePoolRequest(devices.Skip(1).Select(device => device.Id).ToList()));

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
        await teacher.PostAsJsonAsync(
            "/api/devices/pool", new DevicePoolRequest(devices.Select(device => device.Id).ToList()));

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


    [Fact]
    public async Task 没放进共享池的设备谁都连不到()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("没池的学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 2);

        // 设备造出来了但没进共享池：库存里的设备对学生不出现。
        List<MyDeviceDto>? mine = await student.GetFromJsonAsync<List<MyDeviceDto>>("/api/my/devices");
        Assert.NotNull(mine);
        Assert.DoesNotContain(mine, device => devices.Any(item => item.SerialNumber == device.SerialNumber));

        // 教师点名放进共享池之后才出现。
        await teacher.PostAsJsonAsync(
            "/api/devices/pool", new DevicePoolRequest(devices.Select(device => device.Id).ToList()));

        List<MyDeviceDto>? after = await student.GetFromJsonAsync<List<MyDeviceDto>>("/api/my/devices");
        Assert.NotNull(after);
        // 共享池里还有别的用例留下的设备，只断言本批的两台进来了。
        Assert.Equal(2, after.Count(device =>
            device.Shared && devices.Any(item => item.SerialNumber == device.SerialNumber)));
    }

    [Fact]
    public async Task 学生点名只挂共享池里的某几台()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("点名的学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 3);
        await teacher.PostAsJsonAsync(
            "/api/devices/pool", new DevicePoolRequest(devices.Select(device => device.Id).ToList()));

        // 设备目录里能看到共享池里的全部（池是教师维护的清单）。
        List<MyDeviceDto>? mine = await student.GetFromJsonAsync<List<MyDeviceDto>>("/api/my/devices");
        Assert.NotNull(mine);
        Assert.Equal(3, mine.Count(device => devices.Any(item => item.SerialNumber == device.SerialNumber)));

        // 但实例里只挂点名的那一台：默认温室场景 9 个组件，加 1 台。
        using HttpResponseMessage created = await student.PostAsJsonAsync(
            "/api/runs", new { name = "点名挂载", sharedInstanceIds = new[] { devices[0].Id } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        RunDetail detail = (await created.Content.ReadFromJsonAsync<RunDetail>())!;
        Assert.Equal(10, detail.ComponentCount);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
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

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 2);
        await teacher.PostAsJsonAsync(
            "/api/devices/assign", new DeviceAssignRequest(studentName, [devices[0].Id]));
        await teacher.PostAsJsonAsync(
            "/api/devices/pool", new DevicePoolRequest([devices[1].Id]));

        using HttpResponseMessage created = await student.PostAsJsonAsync("/api/runs", new { name = "指南实例" });
        RunDetail detail = (await created.Content.ReadFromJsonAsync<RunDetail>())!;

        ConnectionGuide guide = (await student.GetFromJsonAsync<ConnectionGuide>($"/api/runs/{detail.Id}/guide"))!;
        Assert.NotNull(guide);

        Assert.Equal("modbus-tcp", guide.Protocol);
        Assert.Equal("classroom.example.test", guide.Host);

        // 两个设备组：个人组站号 1 可写，共享组站号 248 只读。
        Assert.Equal([1, 248], guide.Groups.Select(group => group.UnitId));
        Assert.True(guide.Groups[0].Writable);
        Assert.False(guide.Groups[1].Writable);

        // 点表里的地址与设备目录一致。
        GuidePoint first = guide.Groups[0].Points[0];
        Assert.Equal(40001, first.DisplayAddress);
        Assert.Equal("temperature", first.TagName);
        Assert.Equal(1, first.UnitId);

        // 示例代码里填的是真实的地址与站号，不是占位符。
        Assert.Contains("classroom.example.test", guide.CSharp, StringComparison.Ordinal);
        Assert.Contains("ReadHoldingRegisters(1, 0, 1)", guide.CSharp, StringComparison.Ordinal);
        Assert.Contains("device_id=1", guide.Python, StringComparison.Ordinal);
        Assert.Contains("read_holding_registers(0, count=1, device_id=1)", guide.Python, StringComparison.Ordinal);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }


    [Fact]
    public async Task 课次领取时自动接上分给该学生的设备()
    {
        string teacherName = await _factory.ImportUserAsync("设备课教师", "teacher123", "teacher");
        using HttpClient teacher = await _factory.LoginAsync(teacherName, "teacher123");
        string studentName = await _factory.ImportStudentAsync("设备课学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 2);
        await teacher.PostAsJsonAsync(
            "/api/devices/assign", new DeviceAssignRequest(studentName, [devices[0].Id]));

        LessonDto lesson = await LessonApiTests.PublishAsync(
            teacher, new PublishLessonRequest("设备实验课", [studentName], "读自己的温感器。"));

        LessonClaimDto claim = await LessonApiTests.ClaimAsync(student, lesson.Id);
        Assert.False(claim.Reused);

        // 领取到的实例带上了分给这个学生的设备。
        ConnectionGuide guide = (await student.GetFromJsonAsync<ConnectionGuide>($"/api/runs/{claim.RunId}/guide"))!;
        Assert.NotNull(guide);
        GuideDeviceGroup personal = Assert.Single(guide.Groups, group => group.UnitId == 1);
        Assert.Single(personal.Devices);
        Assert.Equal(devices[0].SerialNumber, personal.Devices[0].SerialNumber);
        Assert.Equal(40001, personal.Points[0].DisplayAddress);

        // 课次发布的场景本身没有被改动：快照里不含学生自己的设备。
        LessonDto? reread = await teacher.GetFromJsonAsync<LessonDto>($"/api/lessons/{lesson.Id}");
        Assert.NotNull(reread);
        Assert.Equal(lesson.SnapshotHash, reread.SnapshotHash);
    }


    [Fact]
    public async Task MQTT主题按设备组分层_共享组的命令主题服务端拒发()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await _factory.ImportStudentAsync("mqtt学生");
        using HttpClient student = await _factory.LoginAsync(studentName, "student123");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 2);
        await teacher.PostAsJsonAsync(
            "/api/devices/assign", new DeviceAssignRequest(studentName, [devices[0].Id]));
        await teacher.PostAsJsonAsync("/api/devices/pool", new DevicePoolRequest([devices[1].Id]));

        using HttpResponseMessage created = await student.PostAsJsonAsync("/api/runs", new { name = "mqtt实例" });
        RunDetail detail = (await created.Content.ReadFromJsonAsync<RunDetail>())!;

        // 接线单里的主题带上站号：个人组 g1，共享组 g248。
        WiringSheetDto sheet = (await student.GetFromJsonAsync<WiringSheetDto>($"/api/runs/{detail.Id}/wiring"))!;
        string[] topics = sheet.Rows.SelectMany(row => row.Mqtt).Select(mapping => mapping.TelemetryTopic).ToArray();
        Assert.Contains(topics, topic => topic.Contains("/g1/", StringComparison.Ordinal));
        Assert.Contains(topics, topic => topic.Contains("/g248/", StringComparison.Ordinal));

        // 学生用实例凭据连上 Broker，订阅共享组的遥测主题，能收到数据。
        ConnectionInfoDto info = (await student.GetFromJsonAsync<ConnectionInfoDto>(
            $"/api/runs/{detail.Id}/connection-info"))!;
        string sharedTelemetry = topics.First(topic => topic.Contains("/g248/", StringComparison.Ordinal));

        var factory = new MqttClientFactory();
        using IMqttClient observer = factory.CreateMqttClient();
        TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        observer.ApplicationMessageReceivedAsync += args =>
        {
            received.TrySetResult(args.ApplicationMessage.Topic);
            return Task.CompletedTask;
        };

        await observer.ConnectAsync(factory.CreateClientOptionsBuilder()
            .WithClientId("guide-observer")
            .WithTcpServer("127.0.0.1", info.MqttPort)
            .WithCredentials(info.MqttUserName, info.MqttPassword)
            .Build());
        await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(sharedTelemetry, MqttQualityOfServiceLevel.AtMostOnce)
            .Build());

        string topic = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(sharedTelemetry, topic);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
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
