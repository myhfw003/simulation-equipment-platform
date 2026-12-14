using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>认证与账号管理的接口测试。</summary>
public sealed class AuthApiTests : IClassFixture<TestHostFactory>
{
    private const string AdminPassword = TestHostFactory.AdminPassword;

    private readonly TestHostFactory _factory;

    public AuthApiTests(TestHostFactory factory) => _factory = factory;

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
