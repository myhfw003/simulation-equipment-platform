using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

/// <summary>测试账户、实验和事件均在独立的内存库中生成。PostgreSQL 只生成 SQL。</summary>
public sealed class ExperimentLedgerTests
{
    private const string Window = "th3.temperature";
    private const string Vent = "th2.temperature";

    [Fact]
    public async Task 仓储可保存另一种设备的实验定义和证据而不代替场景校验()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        await using AppDbContext database = Open(connection);
        await database.Database.MigrateAsync();
        AccountService accounts = new(database);
        await accounts.CreateAsync("teacher", "教师", Guid.NewGuid().ToString("N"), UserRole.Teacher);
        await accounts.CreateAsync("s1", "学员", Guid.NewGuid().ToString("N"), UserRole.Student);
        // 仅作为已冻结的仓储样本，不表示宿主已实现水箱场景或设备。
        const string snapshot = """{"schemaVersion":1,"name":"水箱","components":[{"id":"t2","type":"LevelGauge"}]}""";
        LessonPublicationService lessons = new(database);
        LessonPublication lesson = await lessons.PublishAsync("teacher", "液位试验", snapshot, ["s1"], "", "level.v1");
        Assert.Equal("level.v1", Assert.Single(await lessons.ListForAsync("s1")).ExperimentKind);
        ExperimentLedger ledger = new(database);
        await ledger.StartAsync("level-attempt", lesson.Id, "s1", lesson.SnapshotHash);
        await ledger.AppendEventAsync("level-attempt", "level.high", "t2.level", 9.2);
        await ledger.ReportAsync("level-attempt", "s1", "limit-seen", "t2.level", 10.4);
        ExperimentDetails? evidence = await ledger.ReadAsync(lesson.Id, "level-attempt", "teacher");
        Assert.NotNull(evidence);
        Assert.Equal(new ExperimentSignal("level.high", "t2.level", 9.2), Assert.Single(evidence.Events));
        Assert.Equal(new ExperimentSignal("limit-seen", "t2.level", 10.4), Assert.Single(evidence.Observations));
    }

    [Fact]
    public async Task 同名事件分来源去重且恢复后可再次报告()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        await using AppDbContext database = Open(connection);
        LessonPublication lesson = await SeedAsync(database);
        ExperimentLedger ledger = new(database);
        await ledger.StartAsync("run-a", lesson.Id, "s1", lesson.SnapshotHash);
        await ledger.StartAsync("run-a", lesson.Id, "s1", lesson.SnapshotHash);
        await ledger.StartAsync("run-b", lesson.Id, "s2", lesson.SnapshotHash);

        await ledger.AppendEventAsync("run-a", "overheat", Window, 36.5);
        await ledger.AppendEventAsync("run-a", "overheat", Window, 36.5);
        await ledger.ReportAsync("run-a", "s1", "overheat", Window, 38.75);
        ExperimentSignal original = await ledger.ReportAsync("run-a", "s1", "offline", Vent, 46);
        Assert.Equal(original, await ledger.ReportAsync("run-a", "s1", "offline", Vent, 46.5));
        await ledger.ReportAsync("run-a", "s1", "recovery", Vent, 61);
        await ledger.ReportAsync("run-a", "s1", "offline", Vent, 62);
        await ledger.ReportAsync("run-a", "s1", "recovery", Vent, 66);
        await ledger.AppendEventAsync("run-a", "probe.restored", Vent, 65);

        ExperimentDetails? student = await ledger.ReadAsync(lesson.Id, "run-a", "s1");
        Assert.NotNull(student);
        Assert.Empty(student.Events);
        Assert.Equal(5, student.ObservationCount);
        Assert.Equal(new[] { 38.75, 46, 61, 62, 66 }, student.Observations.Select(item => item.ElapsedSeconds));
        ExperimentDetails? teacher = await ledger.ReadAsync(lesson.Id, "run-a", "teacher");
        Assert.NotNull(teacher);
        Assert.Equal(new[] { 36.5, 65 }, teacher.Events.Select(item => item.ElapsedSeconds));
        Assert.Equal(student.Observations, teacher.Observations);
        Assert.Equal("run-b", Assert.Single(await ledger.ListAsync(lesson.Id, "s2")).RunId);
        Assert.Equal(2, (await ledger.ListAsync(lesson.Id, "teacher")).Count);
    }

    [Fact]
    public async Task 关闭重领与重启中断保留各自历史并以稳定账号键读取()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        LessonPublication lesson;
        await using (AppDbContext database = Open(connection))
        {
            lesson = await SeedAsync(database);
            ExperimentLedger ledger = new(database);
            await ledger.StartAsync("first", lesson.Id, "s1", lesson.SnapshotHash);
            await ledger.ReportAsync("first", "s1", "overheat", Window, 41);
            await ledger.EndAsync("first");
            await ledger.StartAsync("second", lesson.Id, "s1", lesson.SnapshotHash);
            await ledger.ReportAsync("second", "s1", "offline", Vent, 49);
            // 模拟账号表将来支持改名；历史展示名不作授权键。
            UserAccount account = await database.Users.SingleAsync(user => user.UserName == "s1");
            account.UserName = "renamed";
            await database.SaveChangesAsync();
        }

        await using AppDbContext reopened = Open(connection);
        ExperimentLedger reader = new(reopened);
        await reader.CloseInterruptedAsync();
        IReadOnlyList<ExperimentAttempt> history = await reader.ListAsync(lesson.Id, "renamed");
        Assert.Equal(2, history.Count);
        Assert.All(history, entry =>
        {
            Assert.NotNull(entry.EndedAt);
            Assert.Equal("s1", entry.StudentUserName);
            Assert.Equal(1, entry.ObservationCount);
        });
        Assert.False(history.Single(item => item.RunId == "first").Interrupted);
        Assert.True(history.Single(item => item.RunId == "second").Interrupted);
        await reader.StartAsync("third", lesson.Id, "renamed", lesson.SnapshotHash);
        await reader.MarkInterruptedAsync("third");
        ExperimentDetails? third = await reader.ReadAsync(lesson.Id, "third", "teacher");
        Assert.NotNull(third);
        Assert.True(third.Interrupted);
        Assert.Empty(third.Observations);
    }

    [Fact]
    public async Task 上报达到上限后末次重试仍幂等且不挤掉引擎事实()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        await using AppDbContext database = Open(connection);
        LessonPublication lesson = await SeedAsync(database);
        ExperimentLedger ledger = new(database);
        await ledger.StartAsync("bounded", lesson.Id, "s1", lesson.SnapshotHash);
        for (int i = 0; i < 100; i++)
        {
            await ledger.ReportAsync("bounded", "s1", i % 2 == 0 ? "offline" : "recovery", Vent, i);
        }

        Assert.Equal(99, (await ledger.ReportAsync("bounded", "s1", "recovery", Vent, 100)).ElapsedSeconds);
        ExperimentConflictException error = await Assert.ThrowsAsync<ExperimentConflictException>(() =>
            ledger.ReportAsync("bounded", "s1", "offline", Vent, 101));
        Assert.Contains("100", error.Message);
        await ledger.AppendEventAsync("bounded", "heat.off", Window, 90);
        ExperimentDetails? detail = await ledger.ReadAsync(lesson.Id, "bounded", "teacher");
        Assert.NotNull(detail);
        Assert.Single(detail.Events);
        Assert.Equal(100, detail.ObservationCount);
    }

    [Fact]
    public async Task 从上版迁移保留既有实验且不自动成为热实验()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        await using AppDbContext database = Open(connection);
        await database.Database.MigrateAsync("20261214153802_AddLessonPublications");
        AccountService accounts = new(database);
        await accounts.CreateAsync("teacher", "教师", Guid.NewGuid().ToString("N"), UserRole.Teacher);
        int id = await database.Users.Select(user => user.Id).SingleAsync();
        string original = JsonSerializer.Serialize(GreenhouseTemplate.CreateTeachingLesson(), SceneTemplateSerializer.Options);
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(original)));
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO LessonPublications (OwnerAccountId, Title, Instructions, SnapshotJson, SnapshotHash, PublishedAt)
            VALUES ({id}, 'A', '', {original}, {digest}, {DateTimeOffset.UtcNow})
            """);
        await database.Database.MigrateAsync();
        Assert.False(database.Database.HasPendingModelChanges());
        LessonPublicationService lessons = new(database);
        LessonPublicationSummary prior = Assert.Single(await lessons.ListForAsync("teacher"));
        Assert.Null(prior.ExperimentKind);
        Assert.Equal(original, (await lessons.FindAsync(prior.Id, "teacher"))?.SnapshotJson);
    }

    [Fact]
    public void PostgreSQL仅追加可空课程类型及尝试和信号两张表()
    {
        using PostgresAppDbContext database = new(new DbContextOptionsBuilder<PostgresAppDbContext>().UseNpgsql().Options);
        Assert.False(database.Database.HasPendingModelChanges());
        string delta = database.GetService<IMigrator>().GenerateScript(
            "20261214153804_AddLessonPublications", "20261214155119_AddExperimentEvidence");
        Assert.Contains("ADD \"ExperimentKind\"", delta);
        Assert.Contains("CREATE TABLE \"ExperimentAttempts\"", delta);
        Assert.Contains("CREATE TABLE \"ExperimentSignals\"", delta);
        Assert.Contains("REFERENCES \"LessonRecipients\"", delta);
        Assert.DoesNotContain("DROP TABLE", delta);
    }

    private static AppDbContext Open(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);

    private static async Task<LessonPublication> SeedAsync(AppDbContext database)
    {
        await database.Database.MigrateAsync();
        AccountService accounts = new(database);
        await accounts.CreateAsync("teacher", "教师", Guid.NewGuid().ToString("N"), UserRole.Teacher);
        foreach (string name in new[] { "s1", "s2" })
        {
            await accounts.CreateAsync(name, "学生", Guid.NewGuid().ToString("N"), UserRole.Student);
        }

        SceneTemplate template = GreenhouseTemplate.CreateHeatLesson();
        GreenhouseTemplate.CreateBuilder().Build(template);
        return await new LessonPublicationService(database).PublishAsync("teacher", "热实验",
            JsonSerializer.Serialize(template, SceneTemplateSerializer.Options), ["s1", "s2"], "", "heat");
    }
}
