using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using SimYard.Host.Contracts;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

/// <summary>认证与账号管理的接口测试。</summary>
public sealed class AuthApiTests : IClassFixture<TestHostFactory>
{
    private const string AdminPassword = TestHostFactory.AdminPassword;

    private readonly TestHostFactory _factory;

    public AuthApiTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public void 空库没有显式初始口令时停止启动()
    {
        using TestHostFactory isolated = new();
        using WebApplicationFactory<Program> missing = WithBootstrapPassword(isolated, string.Empty);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => missing.CreateClient());
        Assert.Contains("Database:AdminPassword", error.Message);
    }

    [Fact]
    public async Task 已有账号时启动不重设初始口令()
    {
        using TestHostFactory isolated = new();
        using HttpClient firstStartup = isolated.CreateClient();
        using WebApplicationFactory<Program> restarted = WithBootstrapPassword(isolated, Guid.NewGuid().ToString("N"));
        using HttpClient client = restarted.CreateClient();
        using HttpResponseMessage login = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("admin", AdminPassword));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    private static WebApplicationFactory<Program> WithBootstrapPassword(TestHostFactory factory, string password) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:AdminPassword"] = password,
            })));

    [Fact]
    public async Task 正确密码登录成功()
    {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("admin", AdminPassword));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var user = await response.Content.ReadFromJsonAsync<UserDto>();
        Assert.NotNull(user);
        Assert.Equal("admin", user.UserName);
        Assert.Equal("Admin", user.Role);
    }

    [Fact]
    public async Task 密码错误返回401()
    {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("admin", "错误的密码"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task 未登录访问受限接口返回401()
    {
        using var client = _factory.CreateClient();

        var me = await client.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);

        var runs = await client.GetAsync("/api/runs");
        Assert.Equal(HttpStatusCode.Unauthorized, runs.StatusCode);
    }

    [Fact]
    public async Task 生产环境下请求头不能冒充身份()
    {
        using var client = _factory.CreateClient();

        // 认证落地前用请求头占位；正式环境必须忽略它，否则任何人都能冒充他人。
        client.DefaultRequestHeaders.Add("X-SimYard-User", "someone-else");

        var runs = await client.GetAsync("/api/runs");
        Assert.Equal(HttpStatusCode.Unauthorized, runs.StatusCode);
    }

    [Fact]
    public async Task 管理员导入账号后可登录()
    {
        using var admin = await _factory.LoginAsync("admin", AdminPassword);

        var csv = "用户名,显示名,初始密码,角色\n" +
                  $"s-{Guid.NewGuid():N},学生甲,student123,student\n";

        var response = await admin.PostAsync("/api/admin/users/import", new StringContent(csv));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"created\":1", payload);

        // 导入的用户名带随机后缀，这里从 CSV 里取出来再登录。
        var userName = csv.Split('\n')[1].Split(',')[0];
        using var student = await _factory.LoginAsync(userName, "student123");

        var me = await student.GetFromJsonAsync<UserDto>("/api/me");
        Assert.NotNull(me);
        Assert.Equal("Student", me.Role);
        Assert.Equal("学生甲", me.DisplayName);
    }

    [Fact]
    public void 导入角色策略只允许已明确授权的组合()
    {
        Assert.True(AccountService.CanImportRole(UserRole.Admin, UserRole.Teacher));
        Assert.True(AccountService.CanImportRole(UserRole.Teacher, UserRole.Student));
        Assert.False(AccountService.CanImportRole(UserRole.Teacher, UserRole.Teacher));
        Assert.False(AccountService.CanImportRole(UserRole.Teacher, UserRole.Admin));
        Assert.False(AccountService.CanImportRole(UserRole.Student, UserRole.Student));
    }

    [Fact]
    public async Task 教师导入学生保留带逗号的显示名并统计重复行()
    {
        string password = Guid.NewGuid().ToString("N");
        string teacherName = await _factory.ImportUserAsync("任课教师", password, "teacher");
        using HttpClient teacher = await _factory.LoginAsync(teacherName, password);
        string studentName = $"s-{Guid.NewGuid():N}";
        string row = $"{studentName},\"班级,学生\",{password},student\r\n";
        using HttpResponseMessage response = await teacher.PostAsync(
            "/api/admin/users/import", new StringContent("用户名,显示名,初始密码,角色\r\n" + row + row));
        response.EnsureSuccessStatusCode();
        Assert.Equal(new ImportResult(1, 1, 0), await response.Content.ReadFromJsonAsync<ImportResult>());

        using HttpClient student = await _factory.LoginAsync(studentName, password);
        UserDto? me = await student.GetFromJsonAsync<UserDto>("/api/me");
        Assert.Equal("班级,学生", me?.DisplayName);
    }

    [Fact]
    public async Task 本人改密后重新登录并留下不含口令的审计()
    {
        string currentPassword = Guid.NewGuid().ToString("N");
        string newPassword = Guid.NewGuid().ToString("N");
        string name = await _factory.ImportStudentAsync("改密测试", currentPassword);
        using HttpClient student = await _factory.LoginAsync(name, currentPassword);
        using HttpResponseMessage response = await student.PostAsJsonAsync(
            "/api/auth/change-password", new { currentPassword, newPassword });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(response.Headers.Contains("Set-Cookie"));

        using HttpClient renewed = await _factory.LoginAsync(name, newPassword);
        Assert.Equal(name, (await renewed.GetFromJsonAsync<UserDto>("/api/me"))?.UserName);
        using HttpClient admin = await _factory.LoginAsync("admin", AdminPassword);
        AuditPageDto? page = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit");
        List<AuditEntryDto>? audit = page?.Items.ToList();
        Assert.NotNull(audit);
        Assert.Contains(audit, entry => entry.Action == "auth.password.changed" && entry.UserId == name
            && entry.TargetId == name && entry.Detail == string.Empty);
    }

    [Fact]
    public async Task 学生无权导入账号()
    {
        using var admin = await _factory.LoginAsync("admin", AdminPassword);

        var userName = $"s-{Guid.NewGuid():N}";
        var csv = $"{userName},学生乙,student123,student\n";

        var response = await admin.PostAsync("/api/admin/users/import", new StringContent(csv));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var student = await _factory.LoginAsync(userName, "student123");

        var forbidden = await student.PostAsync("/api/admin/users/import", new StringContent(csv));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var list = await student.GetAsync("/api/admin/users");
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
    }

}
