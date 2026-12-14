using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>运行实例接口的行为测试。</summary>
public sealed class RunApiTests : IClassFixture<RunApiTests.Factory>
{
    private readonly Factory _factory;

    public RunApiTests(Factory factory) => _factory = factory;

    [Fact]
    public async Task 创建实例返回运行中状态()
    {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/runs", new { name = "温室一班" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var detail = await response.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);
        Assert.Equal("温室一班", detail.Name);
        Assert.Equal("Running", detail.State);
        Assert.Equal(7, detail.ComponentCount);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 列表只返回自己的实例()
    {
        using var alice = _factory.CreateClient();
        alice.DefaultRequestHeaders.Add("X-SimYard-User", "alice");

        using var bob = _factory.CreateClient();
        bob.DefaultRequestHeaders.Add("X-SimYard-User", "bob");

        var created = await alice.PostAsJsonAsync("/api/runs", new { name = "爱丽丝的实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var bobList = await bob.GetFromJsonAsync<List<RunDetail>>("/api/runs");
        Assert.NotNull(bobList);
        Assert.DoesNotContain(bobList, run => run.Id == detail.Id);

        var aliceList = await alice.GetFromJsonAsync<List<RunDetail>>("/api/runs");
        Assert.NotNull(aliceList);
        Assert.Contains(aliceList, run => run.Id == detail.Id);

        await alice.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 访问他人实例返回403()
    {
        using var alice = _factory.CreateClient();
        alice.DefaultRequestHeaders.Add("X-SimYard-User", "alice");

        using var bob = _factory.CreateClient();
        bob.DefaultRequestHeaders.Add("X-SimYard-User", "bob");

        var created = await alice.PostAsJsonAsync("/api/runs", new { name = "私有实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var forbidden = await bob.GetAsync($"/api/runs/{detail.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var forbiddenInfo = await bob.GetAsync($"/api/runs/{detail.Id}/connection-info");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenInfo.StatusCode);

        await alice.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 停止实例后不可再访问()
    {
        using var client = _factory.CreateClient();

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "待停止" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var stopped = await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);

        var gone = await client.GetAsync($"/api/runs/{detail.Id}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task 超出配额返回409()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-SimYard-User", "quota-user");

        var first = await client.PostAsJsonAsync("/api/runs", new { name = "1" });
        var second = await client.PostAsJsonAsync("/api/runs", new { name = "2" });
        var third = await client.PostAsJsonAsync("/api/runs", new { name = "3" });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);

        foreach (var response in new[] { first, second })
        {
            var detail = await response.Content.ReadFromJsonAsync<RunDetail>();
            Assert.NotNull(detail);
            await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
        }
    }

    [Fact]
    public async Task 连接信息包含端口与MQTT凭据()
    {
        using var client = _factory.CreateClient();

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "连接信息" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var info = await client.GetFromJsonAsync<ConnectionInfoDto>($"/api/runs/{detail.Id}/connection-info");
        Assert.NotNull(info);
        Assert.True(info.Port >= 1502);
        Assert.False(string.IsNullOrEmpty(info.MqttUserName));
        Assert.StartsWith("sim/", info.MqttTopicPrefix);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    /// <summary>测试宿主：MQTT 端口由系统分配，避免与本机服务冲突。</summary>
    public sealed class Factory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Mqtt:Port"] = "0",
                });
            });
        }
    }
}
