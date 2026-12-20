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

        var detail = await _factory.CreateRunAsync(client, "会超时的实例");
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
        int unit = run.Context.ModbusPartitions.Count > 0 ? run.Context.ModbusPartitions[0].UnitId : run.Context.ConnectionInfo.UnitId;
        int port = run.Port;
        using (TcpClient client = new())
        {
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            // 共享端口上「连上」不等于被实例接纳：要发一条发往本站号的请求才计入活跃连接。
            NetworkStream stream = client.GetStream();
            byte[] request = [0x00, 0x01, 0x00, 0x00, 0x00, 0x06, (byte)unit, 0x03, 0x00, 0x00, 0x00, 0x01];
            await stream.WriteAsync(request, timeout.Token);
            byte[] reply = new byte[64];
            Assert.True(await stream.ReadAsync(reply, timeout.Token) > 0);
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
    public async Task 四小时上限回收学生未激活实例并记录停止()
    {
        using HttpClient admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string student = await _factory.ImportStudentAsync("到期学生");
        using HttpClient studentClient = await _factory.LoginAsync(student, "student123");
        string runId = (await _factory.CreateRunAsync(studentClient, "到期实例")).Id;

        _factory.Advance(241);
        await AwaitAuditAsync(admin, "run.stop.timeout", runId);
        Assert.Null(_factory.Services.GetRequiredService<RunManager>().Find(runId));
    }

    [Fact]
    public async Task 教师与管理员实例默认不限时长_单独设过配额的账号按设定配额判()
    {
        using HttpClient admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string teacher = await _factory.ImportUserAsync("到期教师", "teacher123456", "teacher");
        using HttpClient teacherClient = await _factory.LoginAsync(teacher, "teacher123456");
        string teacherRunId = (await _factory.CreateRunAsync(teacherClient, "教师实例")).Id;

        RunManager manager = _factory.Services.GetRequiredService<RunManager>();
        await using RunInstance staffRun = await manager.CreateAsync("admin", "管理员实例", SimYard.Scenes.GreenhouseTemplate.CreateDefault());

        _factory.Advance(241);
        // 教师与管理员实例 241 分钟后仍在（学生实例的回收见上一个用例）。
        Assert.NotNull(manager.Find(teacherRunId));
        Assert.Equal(0, staffRun.DurationMinutes);
        await teacherClient.PostAsync($"/api/runs/{teacherRunId}/stop", null);
    }

    [Fact]
    public async Task 学生配额可由管理员单独设定_0不限_恢复默认()
    {
        using var factory = new QuotaProbeFactory();
        string student = await factory.ImportStudentAsync("配额学生");
        using HttpClient quotaClient = await factory.LoginAsync(student, "student123");
        using HttpClient quotaAdmin = await factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        for (int i = 0; i < TestHostFactory.MaxRunsPerUser; i++)
        {
            await factory.CreateRunAsync(quotaClient, $"默认配额 {i}");
        }

        using HttpResponseMessage over = await factory.ExpandSceneAsync(quotaClient, "超额");
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);

        // 管理员给该账号单独设 7 个（默认 5）：能再开 2 个，第 3 个被拒。
        const int customQuota = TestHostFactory.MaxRunsPerUser + 2;
        using HttpResponseMessage set = await quotaAdmin.PostAsJsonAsync(
            $"/api/admin/users/{student}/run-quota", new SetRunQuotaRequest(customQuota));
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        await factory.CreateRunAsync(quotaClient, "单独配额 1");
        await factory.CreateRunAsync(quotaClient, "单独配额 2");
        using HttpResponseMessage third = await factory.ExpandSceneAsync(quotaClient, "单独配额 3");
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
        Assert.Contains($"最多创建 {customQuota} 个", await third.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // 0 表示不限。
        using HttpResponseMessage unlimited = await quotaAdmin.PostAsJsonAsync(
            $"/api/admin/users/{student}/run-quota", new SetRunQuotaRequest(0));
        Assert.Equal(HttpStatusCode.NoContent, unlimited.StatusCode);
        await factory.CreateRunAsync(quotaClient, "不限 1");
        await factory.CreateRunAsync(quotaClient, "不限 2");

        // 账号列表里带出单独配额；null 恢复全局默认。
        List<AdminUserDto>? users = await quotaAdmin.GetFromJsonAsync<List<AdminUserDto>>("/api/admin/users");
        Assert.Equal(0, users!.Single(user => user.UserName == student).RunQuota);
        await quotaAdmin.PostAsJsonAsync($"/api/admin/users/{student}/run-quota", new SetRunQuotaRequest(null));
        List<AdminUserDto>? after = await quotaAdmin.GetFromJsonAsync<List<AdminUserDto>>("/api/admin/users");
        Assert.Null(after!.Single(user => user.UserName == student).RunQuota);

        // 负数是非法值。
        using HttpResponseMessage invalid = await quotaAdmin.PostAsJsonAsync(
            $"/api/admin/users/{student}/run-quota", new SetRunQuotaRequest(-1));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    /// <summary>单独配额用例用独立宿主，避免和学生配额互相干扰。</summary>
    private sealed class QuotaProbeFactory : TestHostFactory
    {
    }

    private static async Task AwaitAuditAsync(HttpClient admin, string action, string id)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(12));
        while (true)
        {
            AuditPageDto? page = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit", timeout.Token);
            Assert.NotNull(page);
            if (page.Items.Any(entry => entry.Action == action && entry.TargetId == id))
            {
                Assert.Single(page.Items, entry => entry.Action == action && entry.TargetId == id);
                return;
            }

            await Task.Delay(100, timeout.Token);
        }
    }
}
