using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Host.Api;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Storage;
using static SimYard.Host.IntegrationTests.LessonApiTests;

namespace SimYard.Host.IntegrationTests;

public sealed class ExperimentApiTests
{
    [Fact]
    public void 复核限定发布者且观察限定学生本人()
    {
        Assert.True(LessonAccess.CanReviewExperiment(UserRole.Admin, "owner", "owner"));
        Assert.True(LessonAccess.CanReviewExperiment(UserRole.Teacher, "owner", "owner"));
        Assert.False(LessonAccess.CanReviewExperiment(UserRole.Teacher, "other", "owner"));
        Assert.False(LessonAccess.CanReviewExperiment(UserRole.Student, "owner", "owner"));
        Assert.True(LessonAccess.CanReportObservation(UserRole.Student, "me", "me"));
        Assert.False(LessonAccess.CanReportObservation(UserRole.Student, "me", "other"));
        Assert.False(LessonAccess.CanReportObservation(UserRole.Teacher, "me", "me"));
    }

    [Fact]
    public async Task 首次激活才起表且复核区分实际越阈和热源开启()
    {
        await using ExperimentHost host = new();
        string teacherName = await host.ImportUserAsync("教师", "teacher123", "teacher");
        string user = await host.ImportStudentAsync();
        using HttpClient teacher = await host.LoginAsync(teacherName, "teacher123");
        using HttpClient student = await host.LoginAsync(user, "student123");
        LessonDto lesson = await PublishAsync(teacher, new("温室诊断", [user], ProbeMap: "heat"));
        Assert.Equal("heat", lesson.ExperimentKind);
        Assert.Equal(lesson, Assert.Single((await student.GetFromJsonAsync<LessonDto[]>("/api/lessons"))!));
        LessonClaimDto claim = await ClaimAsync(student, lesson.Id);
        string runPath = $"/api/runs/{claim.RunId}";
        string review = $"/api/lessons/{lesson.Id}/experiment/attempts/{claim.RunId}";
        string post = $"{runPath}/experiment/observations";
        WiringSheet? sheet = await student.GetFromJsonAsync<WiringSheet>($"{runPath}/wiring");
        Assert.Equal(lesson.SnapshotHash, sheet!.SnapshotHash);
        Assert.Equal(40007, sheet.Rows.Single(row => row.PointId == "th2.quality").Modbus.Single().DisplayAddress);

        host.Clock.Advance(100);
        Detail initial = await ReadAsync(teacher, review);
        Assert.Null(initial.ElapsedSeconds);
        Assert.Empty(initial.Events);
        using HttpResponseMessage early = await student.PostAsJsonAsync(post, new ObservationRequest("offline", "th2.temperature"));
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        await CommandAsync(student, runPath, "activate");
        host.Clock.Advance(30);
        Detail heating = await WaitAsync(teacher, review, 30, 1);
        Assert.Equal(new ExperimentSignal("heat.on", "th3.temperature", 30), Assert.Single(heating.Events));

        await CommandAsync(student, runPath, "activate");
        host.Clock.Advance(15.5);
        Detail offline = await WaitAsync(teacher, review, 45.5, 3);
        Assert.Equal(new ExperimentSignal("overheat", "th3.temperature", 41), offline.Events[1]);
        Assert.Equal(new ExperimentSignal("fault.offline", "th2.temperature", 45), offline.Events[2]);

        ObservationRequest mark = new("offline", "th2.temperature");
        ExperimentSignal[] pair = await Task.WhenAll(ReportAsync(student, post, mark), ReportAsync(student, post, mark));
        Assert.All(pair, signal => Assert.Equal(new ExperimentSignal("offline", "th2.temperature", 45.5), signal));
        await CommandAsync(student, runPath, "deactivate");
        host.Clock.Advance(19.5);
        Detail restored = await WaitAsync(teacher, review, 65, 4);
        Assert.Equal(new ExperimentSignal("fault.cleared", "th2.temperature", 65), restored.Events[3]);
        Assert.Equal(pair[0], await ReportAsync(student, post, mark));
        await ReportAsync(student, post, new("recovery", "th2.temperature"));
        host.Clock.Advance(25);
        Detail finished = await WaitAsync(teacher, review, 90, 5);
        Assert.Equal(new ExperimentSignal("heat.off", "th3.temperature", 90), finished.Events[4]);
        Assert.Equal(2, finished.ObservationCount);

        await CommandAsync(student, runPath, "stop");
        Detail own = await ReadAsync(student, review);
        Assert.NotNull(own.EndedAt);
        Assert.Null(own.ElapsedSeconds);
        Assert.False(own.Interrupted);
        Assert.Empty(own.Events);
        Assert.Equal(finished.Observations, own.Observations);
        Assert.Equal(finished.Events, (await ReadAsync(teacher, review)).Events);
    }

    [Fact]
    public async Task 同课只看自己的上报且停后重跑保留旧证据()
    {
        await using ExperimentHost host = new();
        string first = await host.ImportStudentAsync("同名学生");
        string second = await host.ImportStudentAsync("同名学生");
        using HttpClient teacher = await host.LoginAsync("admin", TestHostFactory.AdminPassword);
        using HttpClient alice = await host.LoginAsync(first, "student123");
        using HttpClient bob = await host.LoginAsync(second, "student123");
        LessonDto lesson = await PublishAsync(teacher, new("诊断", [first, second], ProbeMap: "heat"));
        string collection = $"/api/lessons/{lesson.Id}/experiment";
        Assert.Empty(await ListAsync(teacher, collection));

        LessonClaimDto[] claims = await Task.WhenAll(
            ClaimAsync(alice, lesson.Id), ClaimAsync(alice, lesson.Id), ClaimAsync(bob, lesson.Id));
        Assert.Equal(claims[0].RunId, claims[1].RunId);
        Assert.NotEqual(claims[0].RunId, claims[2].RunId);
        Assert.Equal(first, Assert.Single(await ListAsync(alice, collection)).StudentUserName);
        Assert.Equal(second, Assert.Single(await ListAsync(bob, collection)).StudentUserName);
        Assert.Equal(2, (await ListAsync(teacher, collection)).Length);

        string path = $"/api/runs/{claims[0].RunId}";
        await CommandAsync(alice, path, "activate");
        await ReportAsync(alice, $"{path}/experiment/observations", new("overheat", "th.temperature"));
        await CommandAsync(alice, path, "stop");
        LessonClaimDto fresh = await ClaimAsync(alice, lesson.Id);
        Assert.NotEqual(fresh.RunId, claims[0].RunId);
        ExperimentAttempt[] attempts = await ListAsync(alice, collection);
        Assert.Equal(2, attempts.Length);
        Assert.Equal(1, attempts.Single(item => item.EndedAt.HasValue).ObservationCount);
        Assert.Equal(0, attempts.Single(item => !item.EndedAt.HasValue).ObservationCount);
        Assert.Equal(3, (await ListAsync(teacher, collection)).Length);
        Assert.Equal(0, Assert.Single(await ListAsync(bob, collection)).ObservationCount);
    }

    [Fact]
    public async Task 上报写入失败不确认且真值写入失败中断并释放()
    {
        await using ExperimentHost host = new();
        string user = await host.ImportStudentAsync();
        using HttpClient teacher = await host.LoginAsync("admin", TestHostFactory.AdminPassword);
        using HttpClient student = await host.LoginAsync(user, "student123");
        LessonDto lesson = await PublishAsync(teacher, new("中断验证", [user], ProbeMap: "heat"));
        LessonClaimDto claim = await ClaimAsync(student, lesson.Id);
        string path = $"/api/runs/{claim.RunId}";
        string review = $"/api/lessons/{lesson.Id}/experiment/attempts/{claim.RunId}";
        await CommandAsync(student, path, "activate");

        host.Writes.FailOnce();
        using HttpResponseMessage response = await student.PostAsJsonAsync(
            $"{path}/experiment/observations", new ObservationRequest("overheat", "th.temperature"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Empty((await ReadAsync(student, review)).Observations);

        host.Writes.FailOnce();
        host.Clock.Advance(30);
        RunManager manager = host.Services.GetRequiredService<RunManager>();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (manager.Count != 0)
        {
            await Task.Delay(20, timeout.Token);
        }

        Assert.Equal(0, host.Services.GetRequiredService<PortPool>().UsedCount);
        Detail interrupted = await ReadAsync(teacher, review);
        Assert.True(interrupted.Interrupted);
        Assert.NotNull(interrupted.EndedAt);
        Assert.Empty(interrupted.Events);
        Assert.NotEqual(claim.RunId, (await ClaimAsync(student, lesson.Id)).RunId);
    }

    private sealed record Detail(
        double? ElapsedSeconds, DateTimeOffset? EndedAt, bool Interrupted, int ObservationCount,
        ExperimentSignal[] Observations, ExperimentSignal[] Events);

    private sealed record Overview(ExperimentAttempt[] Attempts);

    private static async Task<ExperimentAttempt[]> ListAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<Overview>(path))!.Attempts;

    private static async Task<Detail> ReadAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<Detail>(path))!;

    /// <summary>
    /// 等后台仿真推进到期望的仿真时刻与事件数。
    /// </summary>
    /// <remarks>
    /// 整仓并行跑时后台推进可能落后，等待要给足时间；超时时要报出当时读到了什么，
    /// 而不是甩一个取消异常让人猜。
    /// </remarks>
    private static async Task<Detail> WaitAsync(HttpClient client, string path, double elapsed, int events)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        Detail? latest = null;
        try
        {
            while (true)
            {
                latest = await ReadAsync(client, path);
                if (latest.ElapsedSeconds == elapsed && latest.Events.Length == events)
                {
                    return latest;
                }
                await Task.Delay(20, timeout.Token);
            }
        }
        catch (OperationCanceledException)
        {
            Assert.Fail(
                $"等待仿真推进到 {elapsed} 秒、{events} 条事件超时；最后一次读到 " +
                $"elapsed={latest?.ElapsedSeconds}、events={latest?.Events.Length}。");
            throw;
        }
    }

    private static async Task<ExperimentSignal> ReportAsync(HttpClient client, string path, ObservationRequest mark)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(path, mark);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ExperimentSignal>())!;
    }

    private static async Task CommandAsync(HttpClient client, string path, string command)
    {
        using HttpResponseMessage response = await client.PostAsync($"{path}/{command}", null);
        response.EnsureSuccessStatusCode();
    }

    private sealed class ExperimentHost : TestHostFactory
    {
        public ExperimentClock Clock { get; } = new();
        public TestWrites Writes { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(Clock);
                services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(Writes));
            });
        }
    }

    // 只在本测试宿主拦截一次 SaveChanges，不修改数据库文件或表结构。
    private sealed class TestWrites : SaveChangesInterceptor
    {
        private int _fail;
        public void FailOnce() => Interlocked.Exchange(ref _fail, 1);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _fail, 0) == 1)
            {
                throw new DbUpdateException("测试用写入中断");
            }
            return ValueTask.FromResult(result);
        }
    }

    // 只替换单调时钟；由真实 SimulationRunner 决定推进步数并触发事件，而非测试代写事实。
    private sealed class ExperimentClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(double seconds) => Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
    }
}
