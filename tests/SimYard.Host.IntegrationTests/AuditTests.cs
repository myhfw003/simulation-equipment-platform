using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SimYard.Host.Contracts;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

/// <summary>审计日志的测试。</summary>
public sealed class AuditTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public AuditTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 未提交的模板和审计在同一事务中一起回滚()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection).Options;
        await using AppDbContext database = new(options);
        await database.Database.EnsureCreatedAsync();
        SceneTemplateService templates = new(database);
        AuditService audit = new(database);
        await using (IDbContextTransaction transaction = await audit.BeginTransactionAsync())
        {
            SceneTemplateRecord record = await templates.CreateAsync("临时模板", 1, "{}", "owner", true);
            await audit.RecordAsync("scene-template.create", record.OwnerId, "scene-template", record.Id.ToString());
            Assert.Single(await templates.ListAsync());
            Assert.Single(await audit.ListAsync());
        }

        Assert.Empty(await templates.ListAsync());
        Assert.Empty(await audit.ListAsync());
    }

    [Fact]
    public async Task 关键操作会被记录下来()
    {
        var userName = await _factory.ImportStudentAsync("审计对象");

        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "留痕的实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        await client.PostAsync($"/api/runs/{detail.Id}/activate", null);
        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);

        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        var page = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit");
        Assert.NotNull(page);
        IReadOnlyList<AuditEntryDto> entries = page.Items;

        // 登录、创建、激活、停止都应该有痕迹。
        Assert.Contains(entries, entry => entry.Action == "auth.login" && entry.UserId == userName);
        Assert.Contains(entries, entry => entry.Action == "run.create" && entry.TargetId == detail.Id);
        Assert.Contains(entries, entry => entry.Action == "run.activate" && entry.TargetId == detail.Id);
        Assert.Contains(entries, entry => entry.Action == "run.stop" && entry.TargetId == detail.Id);
    }

    [Fact]
    public async Task 登录失败也会留痕()
    {
        using var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("查无此人", "whatever"));

        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);

        var page = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit");
        Assert.NotNull(page);
        Assert.Contains(page.Items, entry => entry.Action == "auth.login.failed" && entry.TargetId == "查无此人");
    }

    [Fact]
    public async Task 越权访问会被记录()
    {
        var aliceName = await _factory.ImportStudentAsync("爱丽丝");
        var bobName = await _factory.ImportStudentAsync("鲍勃");

        using var alice = await _factory.LoginAsync(aliceName, "student123");
        using var bob = await _factory.LoginAsync(bobName, "student123");

        var created = await alice.PostAsJsonAsync("/api/runs", new { name = "私有实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var forbidden = await bob.PostAsync($"/api/runs/{detail.Id}/activate", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        var page = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit");
        Assert.NotNull(page);
        Assert.Contains(page.Items, entry => entry.Action == "run.activate.denied" && entry.UserId == bobName);

        await alice.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 学生看不到审计日志()
    {
        var studentName = await _factory.ImportStudentAsync("普通学生");
        using var student = await _factory.LoginAsync(studentName, "student123");

        var response = await student.GetAsync("/api/admin/audit");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
