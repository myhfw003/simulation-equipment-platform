using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Protocols.Mqtt;
using static SimYard.Host.IntegrationTests.LessonApiTests;

namespace SimYard.Host.IntegrationTests;

public sealed class LessonLifecycleTests
{
    [Fact]
    public async Task 等待中的领取不重复占配额且停止后可重领()
    {
        await using TestHostFactory host = new();
        using HttpClient teacher = await host.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await host.ImportStudentAsync();
        using HttpClient student = await host.LoginAsync(studentName, "student123");
        PortPool ports = host.Services.GetRequiredService<PortPool>();
        RunManager manager = host.Services.GetRequiredService<RunManager>();
        MqttBroker broker = host.Services.GetRequiredService<MqttBroker>();
        LessonDto lesson = await PublishAsync(teacher, new("测温", [studentName]));

        // 自由练习先占一个名额，课堂只剩一个；所有重试都应成功且返回同一实例。
        using HttpResponseMessage practice = await student.PostAsJsonAsync("/api/runs", new { name = "自由练习" });
        RunDetail? freeRun = await practice.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(freeRun);
        LessonClaimDto[] attempts = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(_ => ClaimAsync(student, lesson.Id)));
        LessonClaimDto created = Assert.Single(attempts, claim => !claim.Reused);
        Assert.All(attempts, claim => Assert.Equal(created.RunId, claim.RunId));
        Assert.Equal(2, manager.Count);
        Assert.Equal(2, ports.UsedCount);
        AuditPageDto? page = await teacher.GetFromJsonAsync<AuditPageDto>("/api/admin/audit");
        AuditEntryDto[]? audit = page?.Items.ToArray();
        Assert.Single(audit!, entry => entry.Action == "lesson.claim" && entry.TargetId == lesson.Id.ToString());
        Assert.Single(audit!, entry => entry.Action == "run.create" && entry.TargetId == created.RunId);

        LessonDto second = await PublishAsync(teacher, new("另一份测温实验", [studentName], "更换任务说明"));
        Assert.NotEqual(lesson.Id, second.Id);
        Assert.Equal(lesson.SnapshotHash, second.SnapshotHash);
        using HttpResponseMessage conflict = await student.PostAsync($"/api/lessons/{second.Id}/claim", null);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(2, ports.UsedCount);

        string? oldLogin = manager.Find(created.RunId)!.Context.ConnectionInfo.MqttUserName;
        await StopAsync(student, created.RunId);
        Assert.Null(broker.GetTopicPrefix(oldLogin));
        Assert.Equal(1, ports.UsedCount);
        LessonDto? after = await student.GetFromJsonAsync<LessonDto>($"/api/lessons/{lesson.Id}");
        Assert.Null(after!.RunId);

        LessonClaimDto fresh = await ClaimAsync(student, lesson.Id);
        Assert.False(fresh.Reused);
        Assert.NotEqual(created.RunId, fresh.RunId);
        await StopAsync(student, fresh.RunId);
        await StopAsync(student, freeRun.Id);
        await StopAsync(student, (await ClaimAsync(student, second.Id)).RunId);
        Assert.Equal(0, manager.Count);
        Assert.Equal(0, ports.UsedCount);
    }

    [Fact]
    public async Task 两名同名学生领取相同版本但拥有各自的实例与接线()
    {
        await using TestHostFactory host = new();
        using HttpClient teacher = await host.LoginAsync("admin", TestHostFactory.AdminPassword);
        string first = await host.ImportStudentAsync("同名学生");
        string second = await host.ImportStudentAsync("同名学生");
        using HttpClient alice = await host.LoginAsync(first, "student123");
        using HttpClient bob = await host.LoginAsync(second, "student123");
        LessonDto lesson = await PublishAsync(teacher, new("温室", [first, second], ProbeMap: "B"));
        LessonClaimDto[] claims = await Task.WhenAll(ClaimAsync(alice, lesson.Id), ClaimAsync(bob, lesson.Id));
        Assert.NotEqual(claims[0].RunId, claims[1].RunId);
        Assert.All(claims, claim => Assert.Equal(lesson.SnapshotHash, claim.SnapshotHash));

        RunManager manager = host.Services.GetRequiredService<RunManager>();
        RunInstance a = Assert.Single(manager.ListFor(first));
        RunInstance b = Assert.Single(manager.ListFor(second));
        Assert.Equal(claims[0].RunId, a.Id);
        Assert.Equal(claims[1].RunId, b.Id);
        Assert.NotEqual(a.Port, b.Port);
        Assert.NotSame(a.Engine, b.Engine);
        Assert.False(a.Context.ConnectionInfo.MqttPassword == b.Context.ConnectionInfo.MqttPassword);

        await StopAsync(alice, a.Id);
        Assert.Equal(b.Id, (await ClaimAsync(bob, lesson.Id)).RunId);
        await StopAsync(bob, b.Id);
    }

    [Fact]
    public async Task 宿主重启保留课次但不恢复运行凭据()
    {
        string database = Path.Combine(Path.GetTempPath(), $"simyard-reopen-{Guid.NewGuid():N}.db");
        try
        {
            string studentName;
            LessonDto lesson;
            LessonClaimDto old;
            await using (RestartHost host = new(database))
            {
                using HttpClient teacher = await host.LoginAsync("admin", TestHostFactory.AdminPassword);
                studentName = await host.ImportStudentAsync();
                using HttpClient student = await host.LoginAsync(studentName, "student123");
                lesson = await PublishAsync(teacher, new("重启验证", [studentName]));
                old = await ClaimAsync(student, lesson.Id);
            }

            await using RestartHost next = new(database);
            using HttpClient returning = await next.LoginAsync(studentName, "student123");
            LessonDto? retained = await returning.GetFromJsonAsync<LessonDto>($"/api/lessons/{lesson.Id}");
            Assert.Equal(lesson, retained);
            Assert.Equal(0, next.Services.GetRequiredService<PortPool>().UsedCount);
            LessonClaimDto fresh = await ClaimAsync(returning, lesson.Id);
            Assert.NotEqual(old.RunId, fresh.RunId);
            Assert.Equal(old.SnapshotHash, fresh.SnapshotHash);
            await StopAsync(returning, fresh.RunId);
        }
        finally
        {
            // 两个宿主共用这个库文件，谁都删不掉，得由测试自己收尾。
            TempDatabase.Remove(database);
        }
    }

    private sealed class RestartHost(string database) : TestHostFactory
    {
        // 这里不覆盖 DatabasePath：两个宿主共用同一个库文件，
        // 谁在 Dispose 时删都会把另一个要用的数据删掉。收尾交给测试自己。

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:SimYard"] = $"Data Source={database};Pooling=False" }));
        }
    }

    private static async Task StopAsync(HttpClient client, string runId)
    {
        using HttpResponseMessage response = await client.PostAsync($"/api/runs/{runId}/stop", null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
