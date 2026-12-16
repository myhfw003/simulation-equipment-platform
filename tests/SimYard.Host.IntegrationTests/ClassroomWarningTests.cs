using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Host.Contracts;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 课堂总览的异常提示。
/// </summary>
/// <remarks>
/// 教师一屏看到的是结果，不是过程：实例还占着端口、仿真钟还没启动、领取被中断，
/// 这些在页面上都是一个「运行中」，教师只能挨个点进去看。异常提示就是把这些
/// 情况直接摆在总览上。
/// </remarks>
public sealed class ClassroomWarningTests
    : IClassFixture<ClassroomWarningTests.WarningClockFactory>,
      IClassFixture<ClassroomWarningTests.ShortNeverFactory>
{
    private readonly WarningClockFactory _factory;
    private readonly ShortNeverFactory _shortNever;

    public ClassroomWarningTests(WarningClockFactory factory, ShortNeverFactory shortNever)
    {
        _factory = factory;
        _shortNever = shortNever;
    }

    /// <summary>可控时钟：让「十分钟没激活」「一分钟空闲超时」这类时限可以复现。</summary>
    private sealed class TestClock : TimeProvider
    {
        private int _minutes;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(Volatile.Read(ref _minutes));
        public void Advance(int minutes) => Interlocked.Add(ref _minutes, minutes);
    }

    public sealed class WarningClockFactory : TestHostFactory
    {
        private readonly TestClock _clock = new();

        protected override int ActivationTimeoutMinutes => 1;

        public void Advance(int minutes) => _clock.Advance(minutes);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(_clock));
        }
    }

    /// <summary>把「未激活」的判定时限压到一分钟，用来验证这个阈值是可配的。</summary>
    public sealed class ShortNeverFactory : TestHostFactory
    {
        private readonly TestClock _clock = new();

        public void Advance(int minutes) => _clock.Advance(minutes);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Classroom:NeverActivatedMinutes"] = "1",
                }));
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(_clock));
        }
    }

    [Fact]
    public async Task 未激活提示的时限可配置()
    {
        (HttpClient teacher, HttpClient student, LessonDto lesson, LessonClaimDto claim) =
            await StartLessonAsync("可配时限", _shortNever);

        _shortNever.Advance(2);

        var classroom = await teacher.GetFromJsonAsync<ClassroomDto>("/api/classroom");
        Assert.NotNull(classroom);
        ClassroomAssignmentDto row = Assert.Single(
            classroom.Lessons.Single(item => item.Id == lesson.Id).Assignments);
        Assert.Contains("never-activated", row.WarningCodes);

        await student.PostAsync($"/api/runs/{claim.RunId}/stop", null);
    }

    [Fact]
    public async Task 领取后长时间未激活会被提示()
    {
        (HttpClient teacher, HttpClient student, LessonDto lesson, LessonClaimDto claim) =
            await StartLessonAsync("未激活提示", _factory);

        // 十分钟内不提示：刚领时还没连上是正常的。
        var early = await teacher.GetFromJsonAsync<ClassroomDto>("/api/classroom");
        Assert.NotNull(early);
        ClassroomAssignmentDto earlyRow = Assert.Single(
            early.Lessons.Single(item => item.Id == lesson.Id).Assignments);
        Assert.DoesNotContain("never-activated", earlyRow.WarningCodes);

        _factory.Advance(11);

        var classroom = await teacher.GetFromJsonAsync<ClassroomDto>("/api/classroom");
        Assert.NotNull(classroom);
        ClassroomAssignmentDto row = Assert.Single(
            classroom.Lessons.Single(item => item.Id == lesson.Id).Assignments);
        Assert.Contains("never-activated", row.WarningCodes);

        ClassroomWarningDto warning = Assert.Single(
            classroom.Warnings, item => item.Code == "never-activated");
        Assert.Equal(claim.RunId, warning.RunId);
        Assert.Equal(lesson.Title, warning.LessonTitle);

        await student.PostAsync($"/api/runs/{claim.RunId}/stop", null);
    }

    [Fact]
    public async Task 空闲超时撤销激活后会被提示()
    {
        (HttpClient teacher, HttpClient student, LessonDto lesson, LessonClaimDto claim) =
            await StartLessonAsync("空闲超时提示", _factory);

        var activated = await student.PostAsync($"/api/runs/{claim.RunId}/activate", null);
        activated.EnsureSuccessStatusCode();

        _factory.Advance(2);

        // 撤销激活由看门狗异步做，等它发生。
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        var revoked = false;
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(200);
            var current = await student.GetFromJsonAsync<RunDetail>($"/api/runs/{claim.RunId}");
            if (current is not null && !current.ModbusActivated)
            {
                revoked = true;
                break;
            }
        }

        Assert.True(revoked, "看门狗应当已因空闲超时撤销激活。");

        var classroom = await teacher.GetFromJsonAsync<ClassroomDto>("/api/classroom");
        Assert.NotNull(classroom);
        ClassroomAssignmentDto row = Assert.Single(
            classroom.Lessons.Single(item => item.Id == lesson.Id).Assignments);
        Assert.Contains("idle-timeout", row.WarningCodes);
        Assert.DoesNotContain("never-activated", row.WarningCodes);
        Assert.Contains(classroom.Warnings, item => item.Code == "idle-timeout");

        await student.PostAsync($"/api/runs/{claim.RunId}/stop", null);
    }

    [Fact]
    public async Task 领取被中断会被提示()
    {
        (HttpClient teacher, HttpClient student, LessonDto lesson, LessonClaimDto claim) =
            await StartLessonAsync("中断提示", _factory);

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            ExperimentLedger ledger = scope.ServiceProvider.GetRequiredService<ExperimentLedger>();
            await ledger.MarkInterruptedAsync(claim.RunId);
        }

        var classroom = await teacher.GetFromJsonAsync<ClassroomDto>("/api/classroom");
        Assert.NotNull(classroom);
        ClassroomAssignmentDto row = Assert.Single(
            classroom.Lessons.Single(item => item.Id == lesson.Id).Assignments);
        Assert.Contains("interrupted", row.WarningCodes);
        Assert.Contains(classroom.Warnings, item => item.Code == "interrupted");

        await student.PostAsync($"/api/runs/{claim.RunId}/stop", null);
    }

    [Fact]
    public async Task 实例数达到上限且未领取会被提示()
    {
        string teacherName = await _factory.ImportUserAsync("配额提示老师", "teacher123", "teacher");
        string studentName = await _factory.ImportStudentAsync("配额提示学生");
        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");
        using var student = await _factory.LoginAsync(studentName, "student123");

        // 先把配额占满：默认每人最多 2 个实例。
        for (int index = 0; index < 2; index++)
        {
            var created = await student.PostAsJsonAsync("/api/runs", new { name = $"占位{index}" });
            created.EnsureSuccessStatusCode();
        }

        var published = await teacher.PostAsJsonAsync("/api/lessons", new
        {
            title = "配额提示实验",
            instructions = "",
            studentUserNames = new[] { studentName },
            sceneTemplateId = (int?)null,
            probeMap = "A",
        });
        published.EnsureSuccessStatusCode();
        var lesson = await published.Content.ReadFromJsonAsync<LessonDto>();
        Assert.NotNull(lesson);

        var classroom = await teacher.GetFromJsonAsync<ClassroomDto>("/api/classroom");
        Assert.NotNull(classroom);
        ClassroomAssignmentDto row = Assert.Single(
            classroom.Lessons.Single(item => item.Id == lesson.Id).Assignments);
        Assert.Contains("quota-full", row.WarningCodes);

        // 顶层按学生报一次，与课次无关：批量发课用的是名册，
        // 名册上配额已满的学生不在任何课次里也该被看见。
        ClassroomWarningDto warning = Assert.Single(
            classroom.Warnings, item => item.Code == "quota-full" && item.StudentUserName == studentName);
        Assert.Null(warning.LessonTitle);
    }

    [Fact]
    public async Task 不在任何课次里的配额已满学生也会被提示()
    {
        string teacherName = await _factory.ImportUserAsync("名册提示老师", "teacher123", "teacher");
        string studentName = await _factory.ImportStudentAsync("名册提示学生");
        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");
        using var student = await _factory.LoginAsync(studentName, "student123");

        for (int index = 0; index < 2; index++)
        {
            var created = await student.PostAsJsonAsync("/api/runs", new { name = $"占位{index}" });
            created.EnsureSuccessStatusCode();
        }

        // 名册里有这个学生，但没有任何课次包含他。
        var classroom = await teacher.GetFromJsonAsync<ClassroomDto>("/api/classroom");
        Assert.NotNull(classroom);
        Assert.Contains(classroom.Students, item => item.UserName == studentName);
        Assert.Contains(classroom.Warnings,
            item => item.Code == "quota-full" && item.StudentUserName == studentName);
    }

    /// <summary>教师发布一课次，学生领取，拿到双方客户端。</summary>
    private async Task<(HttpClient Teacher, HttpClient Student, LessonDto Lesson, LessonClaimDto Claim)>
        StartLessonAsync(string title, TestHostFactory factory)
    {
        string teacherName = await factory.ImportUserAsync($"{title}老师", "teacher123", "teacher");
        string studentName = await factory.ImportStudentAsync($"{title}学生");
        var teacher = await factory.LoginAsync(teacherName, "teacher123");
        var student = await factory.LoginAsync(studentName, "student123");

        var published = await teacher.PostAsJsonAsync("/api/lessons", new
        {
            title,
            instructions = "",
            studentUserNames = new[] { studentName },
            sceneTemplateId = (int?)null,
            probeMap = "A",
        });
        published.EnsureSuccessStatusCode();
        var lesson = await published.Content.ReadFromJsonAsync<LessonDto>();
        Assert.NotNull(lesson);

        var claim = await student.PostAsJsonAsync($"/api/lessons/{lesson.Id}/claim", new { });
        claim.EnsureSuccessStatusCode();
        var claimed = await claim.Content.ReadFromJsonAsync<LessonClaimDto>();
        Assert.NotNull(claimed);

        return (teacher, student, lesson, claimed);
    }
}
