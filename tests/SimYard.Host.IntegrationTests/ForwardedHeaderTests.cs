using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 代理转发的来源 IP 还原。
/// </summary>
/// <remarks>
/// <para>
/// 开发服务器（vite）把浏览器请求代理到本机服务端，服务端看到的来源地址是回环，
/// 于是激活时绑定的准入 IP 也是回环——学生机自己的程序接不上。
/// 服务端按可信代理还原真实来源 IP，Modbus 准入才绑得住学生机。
/// </para>
/// <para>
/// 还原只对可信代理生效：直连的请求不认转发头，客户端自己塞的
/// <c>X-Forwarded-For</c> 不算数。
/// </para>
/// </remarks>
public sealed class ForwardedHeaderTests : IClassFixture<ForwardedHeaderTests.ProxyHostFactory>
{
    private readonly ProxyHostFactory _factory;

    public ForwardedHeaderTests(ProxyHostFactory factory) => _factory = factory;

    /// <summary>把请求的来源地址设为指定 IP，模拟经代理或直连的不同情形。</summary>
    private sealed class RemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                // 测试专用：请求头指定来源地址，让用例能分别模拟代理与直连。
                if (context.Request.Headers.TryGetValue("X-Test-Remote-Ip", out var value)
                    && IPAddress.TryParse(value.ToString(), out IPAddress? address))
                {
                    context.Connection.RemoteIpAddress = address;
                }

                await nextMiddleware();
            });

            next(app);
        };
    }

    public sealed class ProxyHostFactory : TestHostFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
                services.AddSingleton<IStartupFilter, RemoteIpStartupFilter>());
        }
    }

    [Fact]
    public async Task 可信代理转来的真实地址被还原()
    {
        string userName = await _factory.ImportStudentAsync("代理学生");
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "经代理激活" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        // 浏览器在 192.168.1.50 上，请求经本机代理转发到服务端。
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/runs/{detail.Id}/activate");
        request.Headers.Add("X-Test-Remote-Ip", "127.0.0.1");
        request.Headers.Add("X-Forwarded-For", "192.168.1.50");

        var activated = await client.SendAsync(request);
        activated.EnsureSuccessStatusCode();
        var state = await activated.Content.ReadFromJsonAsync<ConnectionActivationDto>();
        Assert.NotNull(state);
        Assert.Equal("192.168.1.50", state.AllowedIp);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 直连时不认客户端自己塞的转发头()
    {
        string userName = await _factory.ImportStudentAsync("直连学生");
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "直连激活" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        // 来源不是可信代理，转发头一律不认，绑定的是直连的真实来源地址。
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/runs/{detail.Id}/activate");
        request.Headers.Add("X-Test-Remote-Ip", "192.168.1.60");
        request.Headers.Add("X-Forwarded-For", "203.0.113.99");

        var activated = await client.SendAsync(request);
        activated.EnsureSuccessStatusCode();
        var state = await activated.Content.ReadFromJsonAsync<ConnectionActivationDto>();
        Assert.NotNull(state);
        Assert.Equal("192.168.1.60", state.AllowedIp);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 转发头有多条时取最右一条()
    {
        string userName = await _factory.ImportStudentAsync("多跳代理");
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "多跳激活" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        // 代理把真实 IP 追加在最后；左边是客户端自己塞的伪造值，不算数。
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/runs/{detail.Id}/activate");
        request.Headers.Add("X-Test-Remote-Ip", "127.0.0.1");
        request.Headers.Add("X-Forwarded-For", "203.0.113.7, 192.168.1.70");

        var activated = await client.SendAsync(request);
        activated.EnsureSuccessStatusCode();
        var state = await activated.Content.ReadFromJsonAsync<ConnectionActivationDto>();
        Assert.NotNull(state);
        Assert.Equal("192.168.1.70", state.AllowedIp);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }
}
