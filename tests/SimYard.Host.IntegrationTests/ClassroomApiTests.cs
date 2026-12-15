using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 课堂总览：教师看名单与各组状态，批量发课与批量收尾；学生看不到。
/// </summary>
public sealed class ClassroomApiTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public ClassroomApiTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 教师能看到名册与每个学生的领取状态()
    {
        string teacherName = await _factory.ImportUserAsync("课堂老师", "teacher123", "teacher");
        string firstName = await _factory.ImportStudentAsync("甲同学");
        string secondName = await _factory.ImportStudentAsync("乙同学");

        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");
        using var first = await _factory.LoginAsync(firstName, "student123");

        var published = await teacher.PostAsJsonAsync("/api/lessons", new
        {
            title = "课堂总览实验",
            instructions = "",
            studentUserNames = new[] { firstName },
            sceneTemplateId = (int?)null,
            probeMap = "A",
        });
        published.EnsureSuccessStatusCode();
        var lesson = await published.Content.ReadFromJsonAsync<LessonDto>();
        Assert.NotNull(lesson);

        // 甲同学领取后，教师应当看到「运行中」。
        var claim = await first.PostAsJsonAsync($"/api/lessons/{lesson.Id}/claim", new { });
        claim.EnsureSuccessStatusCode();
        var claimed = await claim.Content.ReadFromJsonAsync<LessonClaimDto>();
        Assert.NotNull(claimed);

        var classroom = await teacher.GetFromJsonAsync<ClassroomDto>("/api/classroom");
        Assert.NotNull(classroom);
        Assert.Contains(classroom.Students, student => student.UserName == firstName);
        Assert.Contains(classroom.Students, student => student.UserName == secondName);

        ClassroomLessonDto board = Assert.Single(classroom.Lessons, item => item.Id == lesson.Id);
        ClassroomAssignmentDto assignment = Assert.Single(board.Assignments);
        Assert.Equal(firstName, assignment.StudentUserName);
        Assert.True(assignment.Claimed);
        Assert.Equal("Running", assignment.RunState);
        Assert.Equal(claimed.RunId, assignment.RunId);

        await first.PostAsync($"/api/runs/{claimed.RunId}/stop", null);
    }

    [Fact]
    public async Task 教师能批量收尾学生的实例()
    {
        string teacherName = await _factory.ImportUserAsync("收尾老师", "teacher123", "teacher");
        string studentName = await _factory.ImportStudentAsync("被收尾的同学");

        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");
        using var student = await _factory.LoginAsync(studentName, "student123");

        var published = await teacher.PostAsJsonAsync("/api/lessons", new
        {
            title = "待收尾实验",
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

        var stopped = await teacher.PostAsJsonAsync("/api/classroom/stop",
            new { runIds = new[] { claimed.RunId } });
        stopped.EnsureSuccessStatusCode();
        var result = await stopped.Content.ReadFromJsonAsync<ClassroomStopResultDto>();
        Assert.NotNull(result);
        Assert.Equal(1, result.Stopped);

        // 实例已停：状态变成已结束，端口也回收了。
        var classroom = await teacher.GetFromJsonAsync<ClassroomDto>("/api/classroom");
        Assert.NotNull(classroom);
        ClassroomLessonDto board = Assert.Single(classroom.Lessons, item => item.Id == lesson.Id);
        ClassroomAssignmentDto assignment = Assert.Single(board.Assignments);
        Assert.Equal("已结束", assignment.RunState);
        Assert.NotNull(assignment.EndedAt);
    }

    [Fact]
    public async Task 学生看不到课堂总览()
    {
        string studentName = await _factory.ImportStudentAsync("旁听的同学");
        using var student = await _factory.LoginAsync(studentName, "student123");

        var response = await student.GetAsync("/api/classroom");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        var stop = await student.PostAsJsonAsync("/api/classroom/stop", new { runIds = new[] { "run-x" } });
        Assert.Equal(HttpStatusCode.Forbidden, stop.StatusCode);
    }
}
