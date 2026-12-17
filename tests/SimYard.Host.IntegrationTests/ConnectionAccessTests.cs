using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 接入通道的测试：同网段放行与连接令牌换准入。
/// </summary>
/// <remarks>
/// <para>
/// 回环网段 127.0.0.0/8 整段都在本机，测试可以把客户端绑到 127.0.0.2、127.0.1.2 上，
/// 制造出「不同的来源 IP」，从而验证准入到底认哪一条通道。
/// </para>
/// <para>
/// 受信任网段配成 127.0.0.0/24：127.0.0.2 在段内，127.0.1.2 在段外但同样在本机，
/// 于是「段内放行」与「段外拒绝」两件事都能在一台机器上测出来。
/// </para>
/// </remarks>
public sealed class ConnectionAccessTests : IClassFixture<ConnectionAccessTests.AccessHostFactory>
{
    private readonly AccessHostFactory _factory;

    public ConnectionAccessTests(AccessHostFactory factory) => _factory = factory;

    /// <summary>把请求的来源地址设为指定 IP，模拟从另一台机器发请求。</summary>
    private sealed class RemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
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

    public sealed class AccessHostFactory : TestHostFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    // 只信 127.0.0.0/24：.2 在段内，.3 在段外。
                    ["Modbus:TrustedCidrs"] = "127.0.0.0/24",
                }));
            builder.ConfigureServices(services =>
                services.AddSingleton<IStartupFilter, RemoteIpStartupFilter>());
        }
    }

    private static async Task<RunDetail> CreateRunAsync(HttpClient client, string name)
    {
        var created = await client.PostAsJsonAsync("/api/runs", new { name });
        created.EnsureSuccessStatusCode();
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);
        return detail;
    }

    /// <summary>
    /// 从指定来源地址发一帧读寄存器请求，看有没有回应。
    /// </summary>
    /// <remarks>
    /// 准入不通过时，从站会接受连接再立刻断开：连得上，但读不到任何字节。
    /// 所以判据是「有没有回应」，不是「连得上连不上」。
    /// </remarks>
    private static bool TryReadAsync(int port, int unitId, string source)
    {
        using var socket = new TcpClient();
        socket.Client.Bind(new IPEndPoint(IPAddress.Parse(source), 0));
        socket.Connect(IPAddress.Loopback, port);
        using NetworkStream stream = socket.GetStream();
        stream.ReadTimeout = 3000;

        byte[] request =
        [
            0x00, 0x01, 0x00, 0x00, 0x00, 0x06, (byte)unitId, 0x03, 0x00, 0x00, 0x00, 0x01,
        ];
        byte[] buffer = new byte[64];
        try
        {
            stream.Write(request, 0, request.Length);
            return stream.Read(buffer, 0, buffer.Length) > 0;
        }
        catch (IOException)
        {
            // 读超时或连接被重置：没准入。
            return false;
        }
    }

    [Fact]
    public async Task 同网段放行关闭时同网段的其他机器也连不上()
    {
        string userName = await _factory.ImportStudentAsync("放行关");
        using var client = await _factory.LoginAsync(userName, "student123");

        RunDetail detail = await CreateRunAsync(client, "同网段关");
        var endpoints = await client.GetFromJsonAsync<RunEndpointsDto>($"/api/runs/{detail.Id}/endpoints");
        Assert.NotNull(endpoints);

        // 激活：端口开始监听，绑定的是激活者的地址。
        await client.PostAsync($"/api/runs/{detail.Id}/activate", null);

        // 同在 127.0.0.0/24，但没开放行，不在名单里——连得上，读不到回应。
        Assert.False(TryReadAsync(endpoints.Port, endpoints.UnitId, "127.0.0.2"));

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 打开同网段放行后段内机器能连段外机器不能()
    {
        string userName = await _factory.ImportStudentAsync("放行开");
        using var client = await _factory.LoginAsync(userName, "student123");

        RunDetail detail = await CreateRunAsync(client, "同网段开");
        var endpoints = await client.GetFromJsonAsync<RunEndpointsDto>($"/api/runs/{detail.Id}/endpoints");
        Assert.NotNull(endpoints);
        await client.PostAsync($"/api/runs/{detail.Id}/activate", null);

        var toggled = await client.PostAsJsonAsync(
            $"/api/runs/{detail.Id}/same-subnet", new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, toggled.StatusCode);

        var access = await toggled.Content.ReadFromJsonAsync<RunAccessDto>();
        Assert.NotNull(access);
        Assert.True(access.SameSubnetAllowed);
        Assert.Contains("127.0.0.0/24", access.TrustedCidrs);

        // 段内的 .2 现在能连；段外的 .3 依然不行。
        Assert.True(TryReadAsync(endpoints.Port, endpoints.UnitId, "127.0.0.2"));
        Assert.False(TryReadAsync(endpoints.Port, endpoints.UnitId, "127.0.1.2"));

        // 关掉就又回到只有名单里的地址能连。
        var reverted = await client.PostAsJsonAsync(
            $"/api/runs/{detail.Id}/same-subnet", new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, reverted.StatusCode);
        Assert.False(TryReadAsync(endpoints.Port, endpoints.UnitId, "127.0.0.2"));

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 凭连接令牌换准入后那台机器就能连()
    {
        string userName = await _factory.ImportStudentAsync("令牌");
        using var client = await _factory.LoginAsync(userName, "student123");

        RunDetail detail = await CreateRunAsync(client, "令牌接入");

        var issued = await client.PostAsJsonAsync($"/api/runs/{detail.Id}/connection-token", new { });
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var token = await issued.Content.ReadFromJsonAsync<ConnectionTokenDto>();
        Assert.NotNull(token);
        Assert.False(string.IsNullOrWhiteSpace(token.Token));

        // 没登录也能兑换：令牌本身就是凭证。来源地址按 127.0.0.2 模拟。
        using var anonymous = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/connections/redeem")
        {
            Content = JsonContent.Create(new { token = token.Token }),
        };
        request.Headers.Add("X-Test-Remote-Ip", "127.0.0.2");

        var redeemed = await anonymous.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, redeemed.StatusCode);

        var grant = await redeemed.Content.ReadFromJsonAsync<ConnectionGrantDto>();
        Assert.NotNull(grant);
        Assert.Equal(detail.Id, grant.RunId);
        Assert.True(grant.Port > 0);

        // 兑换的那台机器现在能连；别的地址不行。
        // 实例从没激活过，兑换本身把端口打开了。
        Assert.True(TryReadAsync(grant.Port, grant.UnitId, "127.0.0.2"));
        Assert.False(TryReadAsync(grant.Port, grant.UnitId, "127.0.1.2"));

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 令牌不对换不到准入()
    {
        string userName = await _factory.ImportStudentAsync("错令牌");
        using var client = await _factory.LoginAsync(userName, "student123");
        RunDetail detail = await CreateRunAsync(client, "错令牌");

        var issued = await client.PostAsJsonAsync($"/api/runs/{detail.Id}/connection-token", new { });
        var token = await issued.Content.ReadFromJsonAsync<ConnectionTokenDto>();
        Assert.NotNull(token);

        using var anonymous = _factory.CreateClient();

        var wrong = await anonymous.PostAsJsonAsync(
            "/api/connections/redeem", new { token = "ZZZZZZZZZZZZZZZZ" });
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);

        // 空令牌是请求本身不合法。
        var empty = await anonymous.PostAsJsonAsync("/api/connections/redeem", new { token = "  " });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        // 作废之后，原来的令牌也不再管用。
        var revoked = await client.DeleteAsync($"/api/runs/{detail.Id}/connection-token");
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);

        var afterRevoke = await anonymous.PostAsJsonAsync(
            "/api/connections/redeem", new { token = token.Token });
        Assert.Equal(HttpStatusCode.NotFound, afterRevoke.StatusCode);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 令牌明文不落审计()
    {
        string userName = await _factory.ImportStudentAsync("审计");
        using var client = await _factory.LoginAsync(userName, "student123");
        RunDetail detail = await CreateRunAsync(client, "审计");

        var issued = await client.PostAsJsonAsync($"/api/runs/{detail.Id}/connection-token", new { });
        var token = await issued.Content.ReadFromJsonAsync<ConnectionTokenDto>();
        Assert.NotNull(token);

        using var anonymous = _factory.CreateClient();
        await anonymous.PostAsJsonAsync("/api/connections/redeem", new { token = token.Token });

        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        foreach (string action in new[] { "run.token.issue", "connection.redeem" })
        {
            var page = await admin.GetFromJsonAsync<AuditPageDto>(
                $"/api/admin/audit?action={action}&limit=50");
            Assert.NotNull(page);
            Assert.DoesNotContain(page.Items, entry => entry.Detail.Contains(token.Token, StringComparison.Ordinal));
        }

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 别人不能改接入方式也不能签发令牌()
    {
        string ownerName = await _factory.ImportStudentAsync("归属者");
        string otherName = await _factory.ImportStudentAsync("旁人");
        using var owner = await _factory.LoginAsync(ownerName, "student123");
        using var other = await _factory.LoginAsync(otherName, "student123");

        RunDetail detail = await CreateRunAsync(owner, "我的实例");

        var sameSubnet = await other.PostAsJsonAsync(
            $"/api/runs/{detail.Id}/same-subnet", new { enabled = true });
        Assert.Equal(HttpStatusCode.Forbidden, sameSubnet.StatusCode);

        var token = await other.PostAsJsonAsync($"/api/runs/{detail.Id}/connection-token", new { });
        Assert.Equal(HttpStatusCode.Forbidden, token.StatusCode);

        // 未登录连准入设置都读不到。
        using var anonymous = _factory.CreateClient();
        var access = await anonymous.GetAsync($"/api/runs/{detail.Id}/access");
        Assert.Equal(HttpStatusCode.Unauthorized, access.StatusCode);

        await owner.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }
}
