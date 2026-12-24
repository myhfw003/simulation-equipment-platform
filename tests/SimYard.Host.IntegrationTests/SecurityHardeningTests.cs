using System.Net;
using System.Net.Http.Json;
using SimYard.Core;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>安全加固：安全响应头、健康检查、常量时间比较。</summary>
public sealed class SecurityHardeningTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public SecurityHardeningTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 响应带安全头()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/api/me");

        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("DENY", Header(response, "X-Frame-Options"));
        Assert.Equal("no-referrer", Header(response, "Referrer-Policy"));
        Assert.Contains("camera=()", Header(response, "Permissions-Policy"));

        string policy = Header(response, "Content-Security-Policy");
        Assert.Contains("default-src 'self'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        // 实时通道走 WebSocket，不能把它挡掉。
        Assert.Contains("connect-src 'self' ws: wss:", policy);
    }

    [Fact]
    public async Task 首页也带安全头()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/");

        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.NotEmpty(Header(response, "Content-Security-Policy"));
    }

    [Fact]
    public async Task 健康检查在数据库可用时返回ok()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"status\":\"ok\"", body);
        Assert.Contains("\"database\":\"ok\"", body);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Secret", false)]
    [InlineData("secret ", false)]
    [InlineData("secret2", false)]
    [InlineData("secret", true)]
    public void 共享口令按定长比较(string provided, bool shouldMatch)
    {
        Assert.Equal(shouldMatch, SecretComparer.Matches("secret", provided));
    }

    [Fact]
    public void 共享口令为空或缺失时不通过()
    {
        Assert.False(SecretComparer.Matches("", "secret"));
        Assert.False(SecretComparer.Matches("secret", ""));
        Assert.False(SecretComparer.Matches(null, "secret"));
        Assert.False(SecretComparer.Matches("secret", null));
        Assert.False(SecretComparer.Matches("", ""));
    }

    [Fact]
    public async Task 集群远程接口没有正确共享口令时拒绝()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/api/runs/cluster/remote");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out IEnumerable<string>? values)
            ? string.Join(",", values)
            : string.Empty;
}
