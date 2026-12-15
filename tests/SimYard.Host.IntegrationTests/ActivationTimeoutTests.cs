using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Host.Simulation;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>长时间无人连接时自动撤销激活。</summary>
public sealed class ActivationTimeoutTests : IClassFixture<ActivationTimeoutTests.ShortTimeoutFactory>
{
    private readonly ShortTimeoutFactory _factory;

    public ActivationTimeoutTests(ShortTimeoutFactory factory) => _factory = factory;

    private sealed class TestClock : TimeProvider
    {
        private int _minutes;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(Volatile.Read(ref _minutes));
        public void Advance(int minutes) => Interlocked.Add(ref _minutes, minutes);
    }

    public sealed class ShortTimeoutFactory : TestHostFactory
    {
        private readonly TestClock _clock = new();
        protected override int ActivationTimeoutMinutes => 1;
        public DateTimeOffset ClockNow => _clock.GetUtcNow();
        public void Advance(int minutes) => _clock.Advance(minutes);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(_clock));
        }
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

        _factory.Advance(2);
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
        await AwaitAuditAsync(admin, "run.deactivate.timeout", detail.Id);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 活跃连接不会被撤销且断开后重新计算空闲时间()
    {
        RunManager manager = _factory.Services.GetRequiredService<RunManager>();
        await using RunInstance run = await manager.CreateAsync("active", "持续连接", SimYard.Scenes.GreenhouseTemplate.CreateDefault());
        await run.ActivateAsync(IPAddress.Loopback.ToString());
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using (TcpClient client = new())
        {
            await client.ConnectAsync(IPAddress.Loopback, run.Port, timeout.Token);
            while (run.ConnectedClients == 0)
            {
                await Task.Delay(20, timeout.Token);
            }

            _factory.Advance(2);
            Assert.False(await run.DeactivateAsync(_factory.ClockNow.AddMinutes(-1)));
            Assert.True(run.IsActivated);
        }

        while (run.ConnectedClients != 0)
        {
            await Task.Delay(20, timeout.Token);
        }

        Assert.False(await run.DeactivateAsync(_factory.ClockNow.AddMinutes(-1)));
        _factory.Advance(2);
        while (run.IsActivated)
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    [Fact]
    public async Task 四小时上限回收未激活实例并记录停止()
    {
        using HttpClient admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        RunManager manager = _factory.Services.GetRequiredService<RunManager>();
        PortPool ports = _factory.Services.GetRequiredService<PortPool>();
        int before = ports.UsedCount;
        await using RunInstance run = await manager.CreateAsync("age", "未激活", SimYard.Scenes.GreenhouseTemplate.CreateDefault());
        _factory.Advance(241);
        await AwaitAuditAsync(admin, "run.stop.timeout", run.Id);
        Assert.Equal(before, ports.UsedCount);
        Assert.Null(manager.Find(run.Id));
    }

    private static async Task AwaitAuditAsync(HttpClient admin, string action, string id)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(12));
        while (true)
        {
            List<AuditEntryDto>? entries = await admin.GetFromJsonAsync<List<AuditEntryDto>>("/api/admin/audit", timeout.Token);
            Assert.NotNull(entries);
            if (entries.Any(entry => entry.Action == action && entry.TargetId == id))
            {
                Assert.Single(entries, entry => entry.Action == action && entry.TargetId == id);
                return;
            }

            await Task.Delay(100, timeout.Token);
        }
    }
}
