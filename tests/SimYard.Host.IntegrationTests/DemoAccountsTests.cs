using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>开发演示账号：开关打开时可用、关闭时不出现。</summary>
public sealed class DemoAccountsTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public DemoAccountsTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 未启用时清单为空且账号不存在()
    {
        using HttpClient client = _factory.CreateClient();
        List<DemoAccountDto>? demos = await client.GetFromJsonAsync<List<DemoAccountDto>>("/api/auth/demo-accounts");
        Assert.NotNull(demos);
        Assert.Empty(demos);

        using HttpResponseMessage login = await _factory.TryLoginAsync("stu_demo", "Demo@SimYard-2026");
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task 启用时三类账号可点击登录_清单只给已启用账号()
    {
        using TestHostFactory enabled = new(new Dictionary<string, string?> { ["Demo:Enabled"] = "true" });

        using HttpClient client = enabled.CreateClient();
        List<DemoAccountDto>? demos = await client.GetFromJsonAsync<List<DemoAccountDto>>("/api/auth/demo-accounts");
        Assert.NotNull(demos);
        Assert.Equal(3, demos.Count);
        Assert.Equal(["Admin", "Student", "Teacher"], demos.Select(d => d.Role).OrderBy(r => r).ToArray());

        foreach (DemoAccountDto demo in demos)
        {
            using HttpResponseMessage login = await enabled.TryLoginAsync(demo.UserName, demo.Password);
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        }
    }
}
