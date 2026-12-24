using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using SimYard.Host.Api;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>登录限流：失败太多次要锁住，锁定期内不再校验口令。</summary>
public sealed class LoginThrottleTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public LoginThrottleTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 连续失败超过阈值后返回429并带RetryAfter()
    {
        using TestHostFactory isolated = new();
        using WebApplicationFactory<Program> host = isolated.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Security:LoginMaxAttempts"] = "3",
                    ["Security:LoginLockoutSeconds"] = "60",
                })));
        using HttpClient client = host.CreateClient();

        // 前三次失败仍是 401：只是计数。
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage failed = await client.PostAsJsonAsync(
                "/api/auth/login", new LoginRequest("admin", "错误口令"));
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        // 第四次触发锁定。
        using HttpResponseMessage locked = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("admin", "错误口令"));
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.True(locked.Headers.Contains("Retry-After"));

        // 锁定期内即使口令正确也不放行。
        using HttpResponseMessage duringLock = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("admin", TestHostFactory.AdminPassword));
        Assert.Equal(HttpStatusCode.TooManyRequests, duringLock.StatusCode);
    }

    [Fact]
    public async Task 登录成功后清掉失败计数()
    {
        using TestHostFactory isolated = new();
        using WebApplicationFactory<Program> host = isolated.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Security:LoginMaxAttempts"] = "3",
                })));
        using HttpClient client = host.CreateClient();

        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage failed = await client.PostAsJsonAsync(
                "/api/auth/login", new LoginRequest("admin", "错误口令"));
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using HttpResponseMessage ok = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("admin", TestHostFactory.AdminPassword));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        // 成功一次之后计数清零，再错两次也不该锁。
        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage failed = await client.PostAsJsonAsync(
                "/api/auth/login", new LoginRequest("admin", "错误口令"));
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }
    }

    [Fact]
    public void 阈值设为零时不启用限流()
    {
        LoginThrottle throttle = new(maxAttempts: 0);
        for (int i = 0; i < 100; i++)
        {
            throttle.RegisterFailure("admin", "127.0.0.1");
        }

        Assert.False(throttle.Enabled);
        Assert.False(throttle.IsLocked("admin", "127.0.0.1"));
    }

    [Fact]
    public void 同一来源试很多账号也会被锁()
    {
        LoginThrottle throttle = new(maxAttempts: 3, windowSeconds: 300, lockoutSeconds: 60);

        // 三个不同账号各失败一次：按账号算是三次，按来源 IP 也算三次。
        throttle.RegisterFailure("a", "10.0.0.9");
        throttle.RegisterFailure("b", "10.0.0.9");
        throttle.RegisterFailure("c", "10.0.0.9");

        Assert.True(throttle.IsLocked("d", "10.0.0.9"));
        Assert.True(throttle.RetryAfterSeconds("d", "10.0.0.9") > 0);
    }

    [Fact]
    public void 不同来源互不影响()
    {
        LoginThrottle throttle = new(maxAttempts: 2, windowSeconds: 300, lockoutSeconds: 60);
        throttle.RegisterFailure("admin", "10.0.0.9");
        throttle.RegisterFailure("admin", "10.0.0.9");

        Assert.True(throttle.IsLocked("admin", "10.0.0.9"));
        Assert.False(throttle.IsLocked("admin", "10.0.0.10"));
    }

    [Fact]
    public void 成功登录解除锁定()
    {
        LoginThrottle throttle = new(maxAttempts: 1, windowSeconds: 300, lockoutSeconds: 60);
        throttle.RegisterFailure("admin", "10.0.0.9");
        Assert.True(throttle.IsLocked("admin", "10.0.0.9"));

        throttle.RegisterSuccess("admin", "10.0.0.9");
        Assert.False(throttle.IsLocked("admin", "10.0.0.9"));
    }
}
