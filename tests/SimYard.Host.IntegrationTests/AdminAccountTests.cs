using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 管理员侧的账号处置与审计查询。
/// </summary>
public sealed class AdminAccountTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public AdminAccountTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 停用后账号不能登录且能看到停用记录()
    {
        string adminName = "admin";
        string studentName = await _factory.ImportStudentAsync("将被停用的同学");

        using var admin = await _factory.LoginAsync(adminName, TestHostFactory.AdminPassword);
        using var student = await _factory.LoginAsync(studentName, "student123");

        var disabled = await admin.PostAsync($"/api/admin/users/{studentName}/disable", null);
        Assert.Equal(HttpStatusCode.NoContent, disabled.StatusCode);

        // 停用后不能重新登录。
        using var denied = await _factory.TryLoginAsync(studentName, "student123");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        // 已登录的会话在下一次请求时失效。
        var stale = await student.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);

        var users = await admin.GetFromJsonAsync<List<AdminUserDto>>("/api/admin/users");
        Assert.NotNull(users);
        AdminUserDto target = Assert.Single(users, item => item.UserName == studentName);
        Assert.False(target.IsActive);

        // 审计里有这次停用。
        var page = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit?action=account.disable");
        Assert.NotNull(page);
        Assert.Contains(page.Items, entry => entry.TargetId == studentName && entry.UserId == adminName);
    }

    [Fact]
    public async Task 管理员重置口令后旧口令失效旧会话也失效()
    {
        string studentName = await _factory.ImportStudentAsync("将被重置的同学");
        const string NewPassword = "重置后的新口令-2026";

        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        using var student = await _factory.LoginAsync(studentName, "student123");

        var reset = await admin.PostAsJsonAsync(
            $"/api/admin/users/{studentName}/reset-password", new { newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        // 旧口令不能再登录。
        using var oldLogin = await _factory.TryLoginAsync(studentName, "student123");
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);

        // 新口令可以登录。
        using var withNew = await _factory.LoginAsync(studentName, NewPassword);
        var me = await withNew.GetFromJsonAsync<UserDto>("/api/me");
        Assert.NotNull(me);
        Assert.Equal(studentName, me.UserName);

        // 旧会话失效。
        var stale = await student.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);

        // 口令本身不出现在审计里。
        var page = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit?action=account");
        Assert.NotNull(page);
        Assert.Contains(page.Items, entry => entry.Action == "account.reset-password");
        Assert.DoesNotContain(page.Items, entry => entry.Detail.Contains(NewPassword, StringComparison.Ordinal));
    }

    [Fact]
    public async Task 不能停用自己的账号()
    {
        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        var response = await admin.PostAsync("/api/admin/users/admin/disable", null);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        // 自己仍然是启用状态。
        var me = await admin.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task 审计可以按动作前缀与操作者过滤并分页()
    {
        string studentName = await _factory.ImportStudentAsync("审计里的同学");

        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        using var student = await _factory.LoginAsync(studentName, "student123");
        await _factory.CreateRunAsync(student, "审计用实例");

        // 建场景与开实例都记在 scene.* 下面。
        var byAction = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit?action=scene&limit=10");
        Assert.NotNull(byAction);
        Assert.All(byAction.Items, entry => Assert.StartsWith("scene.", entry.Action, StringComparison.Ordinal));
        Assert.True(byAction.Total > 0);
        Assert.True(byAction.Items.Count <= 10);

        var byActor = await admin.GetFromJsonAsync<AuditPageDto>($"/api/admin/audit?actor={studentName}");
        Assert.NotNull(byActor);
        Assert.All(byActor.Items, entry => Assert.Equal(studentName, entry.UserId));

        // 分页：第二页不与第一页重复。
        var first = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit?limit=2&offset=0");
        var second = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit?limit=2&offset=2");
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.Total, second.Total);
        Assert.Empty(first.Items.Select(entry => entry.OccurredAt + entry.Action + entry.TargetId)
            .Intersect(second.Items.Select(entry => entry.OccurredAt + entry.Action + entry.TargetId)));
    }

    [Fact]
    public async Task 教师不能管理账号也不能看审计()
    {
        string teacherName = await _factory.ImportUserAsync("越权老师", "teacher123", "teacher");
        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");

        var users = await teacher.GetAsync("/api/admin/users");
        Assert.Equal(HttpStatusCode.Forbidden, users.StatusCode);

        var audit = await teacher.GetAsync("/api/admin/audit");
        Assert.Equal(HttpStatusCode.Forbidden, audit.StatusCode);

        var disable = await teacher.PostAsync("/api/admin/users/somebody/disable", null);
        Assert.Equal(HttpStatusCode.Forbidden, disable.StatusCode);

        var create = await teacher.PostAsJsonAsync("/api/admin/users", new CreateUserRequest(
            $"m-{Guid.NewGuid():N}", "教师建的", "教师建的初始口令-2026", "Student"));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }

    [Fact]
    public async Task 管理员新建的账号立刻能用_重复与弱口令要拦下()
    {
        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string userName = $"m-{Guid.NewGuid():N}";
        const string Password = "新建账号的初始口令-2026";

        using var created = await admin.PostAsJsonAsync("/api/admin/users", new CreateUserRequest(
            userName, "手工建的账号", Password, "Student"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        AdminUserDto? dto = await created.Content.ReadFromJsonAsync<AdminUserDto>();
        Assert.NotNull(dto);
        Assert.Equal(userName, dto.UserName);
        Assert.Equal("手工建的账号", dto.DisplayName);
        Assert.Equal("Student", dto.Role);
        Assert.True(dto.IsActive);

        // 新账号立刻能用初始口令登录。
        using var login = await _factory.TryLoginAsync(userName, Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        // 同名不再给建。
        using var duplicate = await admin.PostAsJsonAsync("/api/admin/users", new CreateUserRequest(
            userName, "重名的", Password, "Student"));
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        // 口令太短不给建。
        using var weak = await admin.PostAsJsonAsync("/api/admin/users", new CreateUserRequest(
            $"m-{Guid.NewGuid():N}", "弱口令", "123", "Student"));
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        // 角色不认识不给建。
        using var badRole = await admin.PostAsJsonAsync("/api/admin/users", new CreateUserRequest(
            $"m-{Guid.NewGuid():N}", "怪角色", Password, "Root"));
        Assert.Equal(HttpStatusCode.BadRequest, badRole.StatusCode);

        // 审计里有这次新建。
        var page = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit?action=account.create");
        Assert.NotNull(page);
        Assert.Contains(page.Items, entry => entry.TargetId == userName);
    }
}
