using Microsoft.AspNetCore.Mvc.Testing;

namespace SimYard.Host.IntegrationTests;

/// <summary>宿主骨架的冒烟测试。</summary>
public sealed class HostSmokeTests(TestHostFactory factory) : IClassFixture<TestHostFactory>
{
    [Fact]
    public async Task 健康检查返回ok()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/healthz");

        response.EnsureSuccessStatusCode();
        Assert.Contains("ok", await response.Content.ReadAsStringAsync());
    }
}
