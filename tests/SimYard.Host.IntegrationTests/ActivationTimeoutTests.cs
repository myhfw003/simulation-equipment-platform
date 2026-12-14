using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>长时间无人连接时自动撤销激活。</summary>
public sealed class ActivationTimeoutTests : IClassFixture<ActivationTimeoutTests.ShortTimeoutFactory>
{
    private readonly ShortTimeoutFactory _factory;

    public ActivationTimeoutTests(ShortTimeoutFactory factory) => _factory = factory;

    /// <summary>把自动撤销的超时压到 0 分钟，看门狗每秒检查一次。</summary>
    public sealed class ShortTimeoutFactory : TestHostFactory
    {
        protected override int ActivationTimeoutMinutes => 0;
    }

    [Fact]
    public async Task 超时后自动撤销激活并留痕()
    {
        var userName = await _factory.ImportStudentAsync("超时对象");
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "会超时的实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        await client.PostAsync($"/api/runs/{detail.Id}/activate", null);

        var activated = await client.GetFromJsonAsync<RunDetail>($"/api/runs/{detail.Id}");
        Assert.NotNull(activated);
        Assert.True(activated.ModbusActivated);

        // 测试配置的超时是 0 分钟，看门狗每秒检查一次。
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        var revoked = false;

        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(500);

            var current = await client.GetFromJsonAsync<RunDetail>($"/api/runs/{detail.Id}");
            if (current is not null && !current.ModbusActivated)
            {
                revoked = true;
                break;
            }
        }

        Assert.True(revoked);

        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        var entries = await admin.GetFromJsonAsync<List<AuditEntryDto>>("/api/admin/audit");
        Assert.NotNull(entries);
        Assert.Contains(entries, entry => entry.Action == "run.deactivate.timeout" && entry.TargetId == detail.Id);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }
}
