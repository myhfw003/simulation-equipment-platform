using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 教师巡视：教师与管理员可以查看学生的运行实例状态，但不能读取连接凭据与接线单。
/// </summary>
public sealed class TeacherVisibilityTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public TeacherVisibilityTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 教师能看到学生实例但读不到凭据()
    {
        var studentName = await _factory.ImportStudentAsync("爱丽丝");
        var teacherName = await _factory.ImportUserAsync("王老师", "teacher123", "teacher");

        using var student = await _factory.LoginAsync(studentName, "student123");
        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");

        var created = await student.PostAsJsonAsync("/api/runs", new { name = "爱丽丝的实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        // 巡视：列表里看得到，且知道归谁。
        var list = await teacher.GetFromJsonAsync<List<RunDetail>>("/api/runs");
        Assert.NotNull(list);
        var seen = Assert.Single(list, run => run.Id == detail.Id);
        Assert.Equal(studentName, seen.OwnerId);

        // 巡视：详情可读。
        var fetched = await teacher.GetAsync($"/api/runs/{detail.Id}");
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);

        // 但凭据与接线单仍只给归属者。
        var forbiddenInfo = await teacher.GetAsync($"/api/runs/{detail.Id}/connection-info");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenInfo.StatusCode);

        var forbiddenWiring = await teacher.GetAsync($"/api/runs/{detail.Id}/wiring");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenWiring.StatusCode);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 教师能读学生实例快照但不能改写与控制时钟()
    {
        var studentName = await _factory.ImportStudentAsync("快照主人");
        var otherName = await _factory.ImportStudentAsync("旁人");
        var teacherName = await _factory.ImportUserAsync("周老师", "teacher123", "teacher");

        using var student = await _factory.LoginAsync(studentName, "student123");
        using var other = await _factory.LoginAsync(otherName, "student123");
        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");

        var created = await student.PostAsJsonAsync("/api/runs", new { name = "可巡视的实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        // 巡视：教师要看到点位值，才能判断哪台设备出了问题。
        var snapshot = await teacher.GetFromJsonAsync<RunSnapshotDto>($"/api/runs/{detail.Id}/snapshot");
        Assert.NotNull(snapshot);
        Assert.NotEmpty(snapshot.Tags);

        // 但写入与时钟仍归归属者。
        var pause = await teacher.PostAsync($"/api/runs/{detail.Id}/pause", null);
        Assert.Equal(HttpStatusCode.Forbidden, pause.StatusCode);

        var write = await teacher.PostAsJsonAsync(
            $"/api/runs/{detail.Id}/tags/th/temperature/write", new { value = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);

        // 学生仍然读不到别人的快照。
        var forbidden = await other.GetAsync($"/api/runs/{detail.Id}/snapshot");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 教师可按归属筛选实例()
    {
        var firstName = await _factory.ImportStudentAsync("甲同学");
        var secondName = await _factory.ImportStudentAsync("乙同学");
        var teacherName = await _factory.ImportUserAsync("李老师", "teacher123", "teacher");

        using var first = await _factory.LoginAsync(firstName, "student123");
        using var second = await _factory.LoginAsync(secondName, "student123");
        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");

        var firstRun = await (await first.PostAsJsonAsync("/api/runs", new { name = "甲的实例" }))
            .Content.ReadFromJsonAsync<RunDetail>();
        var secondRun = await (await second.PostAsJsonAsync("/api/runs", new { name = "乙的实例" }))
            .Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(firstRun);
        Assert.NotNull(secondRun);

        var filtered = await teacher.GetFromJsonAsync<List<RunDetail>>($"/api/runs?owner={firstName}");
        Assert.NotNull(filtered);
        Assert.Contains(filtered, run => run.Id == firstRun.Id);
        Assert.DoesNotContain(filtered, run => run.Id == secondRun.Id);

        await first.PostAsync($"/api/runs/{firstRun.Id}/stop", null);
        await second.PostAsync($"/api/runs/{secondRun.Id}/stop", null);
    }

    [Fact]
    public async Task 学生仍然看不到他人实例()
    {
        var ownerName = await _factory.ImportStudentAsync("实例主人");
        var otherName = await _factory.ImportStudentAsync("另一个人");

        using var owner = await _factory.LoginAsync(ownerName, "student123");
        using var other = await _factory.LoginAsync(otherName, "student123");

        var created = await owner.PostAsJsonAsync("/api/runs", new { name = "私有实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var list = await other.GetFromJsonAsync<List<RunDetail>>("/api/runs");
        Assert.NotNull(list);
        Assert.DoesNotContain(list, run => run.Id == detail.Id);

        var detailResponse = await other.GetAsync($"/api/runs/{detail.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, detailResponse.StatusCode);

        // 学生不能用 owner 参数绕过。
        var filtered = await other.GetFromJsonAsync<List<RunDetail>>($"/api/runs?owner={ownerName}");
        Assert.NotNull(filtered);
        Assert.DoesNotContain(filtered, run => run.Id == detail.Id);

        await owner.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }
}
