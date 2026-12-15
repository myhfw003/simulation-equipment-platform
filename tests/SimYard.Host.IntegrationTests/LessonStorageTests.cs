using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

/// <summary>只使用内存 SQLite；PostgreSQL 只生成增量 SQL，不连接服务器。</summary>
public sealed class LessonStorageTests
{
    [Fact]
    public async Task 从已有账号和模板增量升级后各次实验快照独立可领取()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection).Options;
        string original = Snapshot(0);
        string revised = Snapshot(15);
        int sourceId;
        await using (AppDbContext before = new(options))
        {
            await before.Database.MigrateAsync("20261214125841_AddAuditLog");
            await AddAccountsAsync(before);
            SceneTemplateService templates = new(before);
            sourceId = (await templates.CreateAsync("原始模板", 1, original, "TeacherA", false)).Id;
            await new AuditService(before).RecordAsync("scene-template.create", "TeacherA", "scene-template", sourceId.ToString());
        }

        LessonPublication first;
        LessonPublication second;
        LessonPublication parallel;
        await using (AppDbContext upgraded = new(options))
        {
            await upgraded.Database.MigrateAsync();
            Assert.False(upgraded.Database.HasPendingModelChanges());
            Assert.Equal(4, await upgraded.Users.CountAsync());
            Assert.Single(await upgraded.AuditEntries.ToListAsync());
            SceneTemplateService templates = new(upgraded);
            SceneTemplateRecord? source = await templates.FindAsync(sourceId);
            Assert.NotNull(source);
            Assert.Equal(original, source.Json);

            LessonPublicationService lessons = new(upgraded);
            first = await lessons.PublishAsync("TeacherA", " 读取温度 ", source.Json, [" S01 ", "S02"], "记录初值");
            await templates.UpdateAsync(source.Id, "新版模板", 1, revised, false);
            second = await lessons.PublishAsync("TeacherA", first.Title, source.Json, ["S01"], "记录新地址");
            Assert.True(await templates.DeleteAsync(source.Id));
            parallel = await lessons.PublishAsync("TeacherB", "同一场景的另一节课", original, ["S02"], "核对量程");
        }

        await using AppDbContext reopened = new(options);
        LessonPublicationService reader = new(reopened);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("读取温度", first.Title);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(original))), first.SnapshotHash);
        Assert.NotEqual(first.SnapshotHash, second.SnapshotHash);
        Assert.Equal(first.SnapshotHash, parallel.SnapshotHash);
        Assert.NotEqual(first.Id, parallel.Id);
        Assert.Equal(original, first.SnapshotJson);
        Assert.Equal(revised, second.SnapshotJson);
        Assert.Equal(first, await reader.FindForClaimAsync(first.Id, "S02"));
        Assert.Equal(second, await reader.FindForClaimAsync(second.Id, "S01"));
        Assert.Equal(first, await reader.FindAsync(first.Id, "TeacherA"));
        Assert.Equal(new[] { second.Id, first.Id }, (await reader.ListForAsync("S01")).Select(item => item.Id));
        Assert.Equal(new[] { parallel.Id, first.Id }, (await reader.ListForAsync("S02")).Select(item => item.Id));
        Assert.Equal(new[] { second.Id, first.Id }, (await reader.ListForAsync("TeacherA")).Select(item => item.Id));
        Assert.Equal(parallel.Id, Assert.Single(await reader.ListForAsync("TeacherB")).Id);
    }

    [Fact]
    public async Task 发布版本与名单随外层审计事务共同回滚()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        await using AppDbContext database = new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await database.Database.MigrateAsync();
        await AddAccountsAsync(database);
        LessonPublicationService lessons = new(database);
        AuditService audit = new(database);
        await using (IDbContextTransaction transaction = await audit.BeginTransactionAsync())
        {
            LessonPublication lesson = await lessons.PublishAsync("TeacherB", "课堂", Snapshot(0), ["S02"], "");
            await audit.RecordAsync("lesson.publish", "TeacherB", "lesson", lesson.Id.ToString());
            Assert.Single(await lessons.ListForAsync("S02"));
            Assert.Single(await audit.ListAsync());
        }

        Assert.Empty(await lessons.ListForAsync("S02"));
        Assert.Empty(await lessons.ListForAsync("TeacherB"));
        Assert.Empty(await audit.ListAsync());
    }

    [Fact]
    public void PostgreSQL模型与迁移快照一致且增量只新增课程与名单()
    {
        using PostgresAppDbContext database = new(new DbContextOptionsBuilder<PostgresAppDbContext>().UseNpgsql().Options);
        Assert.False(database.Database.HasPendingModelChanges());
        string delta = database.GetService<IMigrator>().GenerateScript(
            "20261214125848_AddAuditLog", "20261214153804_AddLessonPublications");
        Assert.Contains("CREATE TABLE \"LessonPublications\"", delta);
        Assert.Contains("CREATE TABLE \"LessonRecipients\"", delta);
        Assert.Contains("REFERENCES \"Users\" (\"Id\")", delta);
        Assert.DoesNotContain("DROP TABLE", delta);
        Assert.DoesNotContain("ALTER TABLE", delta);
    }

    private static async Task AddAccountsAsync(AppDbContext database)
    {
        AccountService accounts = new(database);
        foreach (string name in new[] { "TeacherA", "TeacherB", "S01", "S02" })
        {
            UserRole role = name.StartsWith('T') ? UserRole.Teacher : UserRole.Student;
            Assert.True(await accounts.CreateAsync(name, "同名", Guid.NewGuid().ToString("N"), role));
        }
    }

    private static string Snapshot(int address)
    {
        SceneTemplate scene = GreenhouseTemplate.CreateDefault();
        scene.Bindings[0] = new BindingTemplate { Component = "th", Tag = "temperature", Address = address };
        GreenhouseTemplate.CreateBuilder().Build(scene);
        return JsonSerializer.Serialize(scene, SceneTemplateSerializer.Options);
    }
}
