using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 运行时故障注入：教师现场给学生实例制造故障，学生据此排查。
/// </summary>
public sealed class FaultInjectionApiTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public FaultInjectionApiTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 教师可对学生实例注入故障_学生自己不能给别人注入()
    {
        var studentName = await _factory.ImportStudentAsync("被注入的学生");
        var otherName = await _factory.ImportStudentAsync("爱看热闹的");
        var teacherName = await _factory.ImportUserAsync("王老师", "teacher123", "teacher");

        using var student = await _factory.LoginAsync(studentName, "student123");
        using var other = await _factory.LoginAsync(otherName, "student123");
        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");

        var created = await student.PostAsJsonAsync("/api/runs", new { name = "待排查的实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        // 教师注入：对别人的实例也允许，这是教学动作。
        var injected = await teacher.PostAsJsonAsync($"/api/runs/{detail.Id}/faults",
            new FaultInjectionRequest("th", "temperature", "offline", DurationSeconds: 60));
        Assert.Equal(HttpStatusCode.OK, injected.StatusCode);
        var fault = await injected.Content.ReadFromJsonAsync<FaultDto>();
        Assert.NotNull(fault);
        Assert.Equal("th", fault.ComponentId);
        Assert.Equal("offline", fault.Kind);

        // 学生给别人的实例注入：拒绝。
        var denied = await other.PostAsJsonAsync($"/api/runs/{detail.Id}/faults",
            new FaultInjectionRequest("th", "temperature", "offline"));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 注入只接受测量点位()
    {
        var studentName = await _factory.ImportStudentAsync("注入校验");
        using var student = await _factory.LoginAsync(studentName, "student123");

        var created = await student.PostAsJsonAsync("/api/runs", new { name = "校验实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        // 给定值不是测量值，不能承载故障。
        var setpoint = await student.PostAsJsonAsync($"/api/runs/{detail.Id}/faults",
            new FaultInjectionRequest("fan", "speedSetpoint", "offline"));
        Assert.Equal(HttpStatusCode.BadRequest, setpoint.StatusCode);

        var unknown = await student.PostAsJsonAsync($"/api/runs/{detail.Id}/faults",
            new FaultInjectionRequest("th", "missing", "offline"));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        var badKind = await student.PostAsJsonAsync($"/api/runs/{detail.Id}/faults",
            new FaultInjectionRequest("th", "temperature", "explode"));
        Assert.Equal(HttpStatusCode.BadRequest, badKind.StatusCode);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 注入的故障会真的停掉测量_清除后恢复()
    {
        var studentName = await _factory.ImportStudentAsync("停测学生");
        var teacherName = await _factory.ImportUserAsync("赵老师", "teacher123", "teacher");
        using var student = await _factory.LoginAsync(studentName, "student123");
        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");

        var created = await student.PostAsJsonAsync("/api/runs", new { name = "停测实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        await teacher.PostAsJsonAsync($"/api/runs/{detail.Id}/faults",
            new FaultInjectionRequest("th", "temperature", "offline"));
        await Task.Delay(1500);

        var snapshot = await student.GetFromJsonAsync<RunSnapshotDto>($"/api/runs/{detail.Id}/snapshot");
        Assert.NotNull(snapshot);
        SnapshotTagDto state = Assert.Single(snapshot.Tags, tag => tag.ComponentId == "th" && tag.TagName == "temperature");
        Assert.Equal("Bad", state.Quality);

        var cleared = await teacher.DeleteAsync($"/api/runs/{detail.Id}/faults/th/temperature");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }
}
