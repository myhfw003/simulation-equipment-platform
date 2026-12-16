using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>按学生名单批量铺开设备的测试。</summary>
public sealed class DeviceDistributionTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public DeviceDistributionTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 铺开设备按顺序一人一份_序列号连续且不重复()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string first = await _factory.ImportStudentAsync("铺开甲");
        string second = await _factory.ImportStudentAsync("铺开乙");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 4);
        int[] ids = devices.Select(device => device.Id).ToArray();

        using HttpResponseMessage response = await teacher.PostAsJsonAsync(
            "/api/devices/distribute",
            new DeviceDistributeRequest(ids, [first, second]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        DeviceDistributeResultDto? result = await response.Content.ReadFromJsonAsync<DeviceDistributeResultDto>();
        Assert.NotNull(result);
        Assert.Equal(2, result.Items.Count);
        Assert.Empty(result.Unassigned);

        // 一人一半，且各拿到的序列号是连续的：教师看清单时才对得上号。
        Assert.Equal(2, result.Items[0].Count);
        Assert.Equal(2, result.Items[1].Count);
        Assert.Equal(first, result.Items[0].Assignee);
        Assert.Equal(second, result.Items[1].Assignee);
        Assert.Equal(
            devices.Take(2).Select(device => device.SerialNumber).ToArray(),
            result.Items[0].SerialNumbers);
        Assert.Equal(
            devices.Skip(2).Select(device => device.SerialNumber).ToArray(),
            result.Items[1].SerialNumbers);

        // 铺开后，学生在自己的视角里就能看到这几台设备。
        using HttpClient student = await _factory.LoginAsync(first, "student123");
        using HttpResponseMessage mine = await student.GetAsync("/api/my/devices");
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        List<MyDeviceDto>? myDevices = await mine.Content.ReadFromJsonAsync<List<MyDeviceDto>>();
        Assert.NotNull(myDevices);
        Assert.Equal(2, myDevices.Count);
        Assert.All(myDevices, device => Assert.Equal(1, device.UnitId));
    }

    [Fact]
    public async Task 设备不够时排在后面的人分不到_而且不会有人多拿()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string first = await _factory.ImportStudentAsync("够得着甲");
        string second = await _factory.ImportStudentAsync("够得着乙");
        string third = await _factory.ImportStudentAsync("够不着丙");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 2);
        int[] ids = devices.Select(device => device.Id).ToArray();

        using HttpResponseMessage response = await teacher.PostAsJsonAsync(
            "/api/devices/distribute",
            new DeviceDistributeRequest(ids, [first, second, third]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        DeviceDistributeResultDto? result = await response.Content.ReadFromJsonAsync<DeviceDistributeResultDto>();
        Assert.NotNull(result);

        // 两台分三个人：前两个各一台，第三个没有。总数不能超出手上的设备。
        Assert.Equal(1, result.Items[0].Count);
        Assert.Equal(1, result.Items[1].Count);
        Assert.Equal([third], result.Unassigned);
        Assert.Equal(2, result.Items.Sum(item => item.Count));
    }

    [Fact]
    public async Task 设备多于人数时每人分到尽量均等的一份()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string first = await _factory.ImportStudentAsync("均等甲");
        string second = await _factory.ImportStudentAsync("均等乙");
        string third = await _factory.ImportStudentAsync("均等丙");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 5);
        int[] ids = devices.Select(device => device.Id).ToArray();

        using HttpResponseMessage response = await teacher.PostAsJsonAsync(
            "/api/devices/distribute",
            new DeviceDistributeRequest(ids, [first, second, third]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        DeviceDistributeResultDto? result = await response.Content.ReadFromJsonAsync<DeviceDistributeResultDto>();
        Assert.NotNull(result);

        // 五台分三个人：2、2、1。人人都有，谁也不落空。
        Assert.Equal([2, 2, 1], result.Items.Select(item => item.Count).ToArray());
        Assert.Empty(result.Unassigned);
        Assert.Equal(5, result.Items.Sum(item => item.Count));

        // 分到两台的那两个，拿到的是连续的序列号。
        Assert.Equal(
            devices.Take(2).Select(device => device.SerialNumber).ToArray(),
            result.Items[0].SerialNumbers);
        Assert.Equal(
            devices.Skip(2).Take(2).Select(device => device.SerialNumber).ToArray(),
            result.Items[1].SerialNumbers);
    }

    [Fact]
    public async Task 账号不存在时整批不铺_库里不留下半截指派()
    {
        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string student = await _factory.ImportStudentAsync("在场丁");

        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 2);
        int[] ids = devices.Select(device => device.Id).ToArray();

        using HttpResponseMessage response = await teacher.PostAsJsonAsync(
            "/api/devices/distribute",
            new DeviceDistributeRequest(ids, [student, "查无此人"]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        // 一台都不能指出去：名字错了就整批停下，不做「先给几个」。
        using HttpResponseMessage assignments = await teacher.GetAsync("/api/devices/assignments");
        Assert.Equal(HttpStatusCode.OK, assignments.StatusCode);
        string body = await assignments.Content.ReadAsStringAsync();
        foreach (DeviceSummary device in devices)
        {
            Assert.DoesNotContain(device.SerialNumber, body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task 学生不能铺开设备_教师铺开后共享池里的设备退出共享()
    {
        string student = await _factory.ImportStudentAsync("越权戊");
        using HttpClient studentClient = await _factory.LoginAsync(student, "student123");

        using HttpClient teacher = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        List<DeviceSummary> devices = await CreateDevicesAsync(teacher, 1);
        DeviceSummary device = Assert.Single(devices);

        using HttpResponseMessage forbidden = await studentClient.PostAsJsonAsync(
            "/api/devices/distribute",
            new DeviceDistributeRequest([device.Id], [student]));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // 先放进共享池，再指派给学生：指派与共享互斥，设备要退出共享池。
        using HttpResponseMessage pooled = await teacher.PostAsJsonAsync(
            "/api/devices/pool", new DevicePoolRequest([device.Id]));
        Assert.Equal(HttpStatusCode.OK, pooled.StatusCode);

        using HttpResponseMessage distributed = await teacher.PostAsJsonAsync(
            "/api/devices/distribute",
            new DeviceDistributeRequest([device.Id], [student]));
        Assert.Equal(HttpStatusCode.OK, distributed.StatusCode);

        using HttpResponseMessage pool = await teacher.GetAsync("/api/devices/pool");
        Assert.Equal(HttpStatusCode.OK, pool.StatusCode);
        string body = await pool.Content.ReadAsStringAsync();
        Assert.DoesNotContain(device.SerialNumber, body, StringComparison.Ordinal);
    }

    private static async Task<List<DeviceSummary>> CreateDevicesAsync(HttpClient teacher, int count)
    {
        using HttpResponseMessage response = await teacher.PostAsJsonAsync(
            "/api/devices/batch",
            new DeviceBatchRequest("待铺开", [new DeviceBatchItemDto("TempHumiditySensor", count)]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<DeviceSummary>? devices = await response.Content.ReadFromJsonAsync<List<DeviceSummary>>();
        Assert.NotNull(devices);
        return devices;
    }
}
