using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Host.Api;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

public sealed class LessonApiTests(TestHostFactory host) : IClassFixture<TestHostFactory>
{
    [Theory]
    [InlineData(UserRole.Student, false, true)]
    [InlineData(UserRole.Teacher, true, false)]
    [InlineData(UserRole.Admin, true, false)]
    public void 发布与领取权限分开(UserRole role, bool canPublish, bool canClaim)
    {
        Assert.Equal(canPublish, LessonAccess.CanPublish(role));
        Assert.Equal(canClaim, LessonAccess.CanClaim(role));
    }

    [Fact]
    public void 模板可用范围与实例接线单归属分别判断()
    {
        SceneTemplateRecord template = new() { Name = "模板", Json = "{}", OwnerId = "owner", IsPublic = false };
        Assert.True(LessonAccess.CanUseTemplate("owner", template));
        Assert.False(LessonAccess.CanUseTemplate("visitor", template));
        template.IsPublic = true;
        Assert.True(LessonAccess.CanUseTemplate("visitor", template));

        Assert.True(LessonAccess.CanReadWiring("owner", "owner"));
        Assert.False(LessonAccess.CanReadWiring("visitor", "owner"));
        Assert.False(LessonAccess.CanReadWiring("", ""));
    }

    [Fact]
    public async Task 教师发布不启动学生领取后独立激活并下载接线单()
    {
        string teacherName = await host.ImportUserAsync("教师", "teacher123", "teacher");
        string studentName = await host.ImportStudentAsync();
        using HttpClient teacher = await host.LoginAsync(teacherName, "teacher123");
        using HttpClient student = await host.LoginAsync(studentName, "student123");
        RunManager manager = host.Services.GetRequiredService<RunManager>();
        PortPool ports = host.Services.GetRequiredService<PortPool>();
        PublishLessonRequest request = new("温室第一课", [studentName], "按编号读取三支探头。");

        LessonDto lesson = await PublishAsync(teacher, request);
        Assert.Equal(teacherName, lesson.OwnerId);
        Assert.Equal(request.Instructions, lesson.Instructions);
        Assert.Null(lesson.RunId);
        Assert.Equal(0, manager.Count);
        Assert.Equal(0, ports.UsedCount);
        LessonDto[]? list = await student.GetFromJsonAsync<LessonDto[]>("/api/lessons");
        Assert.Equal(lesson, Assert.Single(list!));

        LessonClaimDto claim = await ClaimAsync(student, lesson.Id);
        Assert.False(claim.Reused);
        Assert.Equal(lesson.SnapshotHash, claim.SnapshotHash);
        Assert.Equal(lesson.Id, claim.LessonId);
        string path = $"/api/runs/{claim.RunId}";
        RunDetail? detail = await student.GetFromJsonAsync<RunDetail>(path);
        Assert.NotNull(detail);
        Assert.Equal(studentName, detail.OwnerId);
        Assert.False(detail.ModbusActivated);
        LessonDto? mine = await student.GetFromJsonAsync<LessonDto>($"/api/lessons/{lesson.Id}");
        Assert.Equal(claim.RunId, mine?.RunId);
        LessonDto? issued = await teacher.GetFromJsonAsync<LessonDto>($"/api/lessons/{lesson.Id}");
        Assert.Null(issued!.RunId);

        using HttpResponseMessage start = await student.PostAsync($"{path}/activate", null);
        ConnectionActivationDto? activation = await start.Content.ReadFromJsonAsync<ConnectionActivationDto>();
        Assert.NotNull(activation);
        Assert.True(activation.Activated);
        using HttpResponseMessage connection = await student.GetAsync($"{path}/connection-info");
        Assert.True(connection.Headers.CacheControl?.NoStore);
        ConnectionInfoDto? info = await connection.Content.ReadFromJsonAsync<ConnectionInfoDto>();
        Assert.NotNull(info);
        Assert.Equal(activation.Port, info.Port);
        Assert.False(string.IsNullOrWhiteSpace(info.MqttPassword));

        using HttpResponseMessage wiring = await student.GetAsync($"{path}/wiring");
        WiringSheet? sheet = await wiring.Content.ReadFromJsonAsync<WiringSheet>();
        Assert.NotNull(sheet);
        Assert.Equal(lesson.SnapshotHash, sheet.SnapshotHash);
        Assert.Equal(claim.RunId, sheet.RunId);
        Assert.Equal(lesson.Id, sheet.LessonId);
        Assert.Equal(40005, ProbeAddress(sheet, "th2"));
        Assert.Equal(40006, ProbeAddress(sheet, "th3"));

        using HttpResponseMessage csv = await student.GetAsync($"{path}/wiring?format=csv");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        byte[] exported = await csv.Content.ReadAsByteArrayAsync();
        Assert.True(exported.SequenceEqual(sheet.ToCsv()));
        string[] outputs = [await student.GetStringAsync("/api/lessons"), await wiring.Content.ReadAsStringAsync(),
            Encoding.UTF8.GetString(exported)];
        foreach (string output in outputs)
        {
            Assert.False(output.Contains(info.MqttPassword, StringComparison.Ordinal));
            Assert.False(output.Contains(info.MqttUserName!, StringComparison.Ordinal));
            Assert.False(output.Contains("studentUserNames", StringComparison.OrdinalIgnoreCase));
        }

        using HttpResponseMessage stopped = await student.PostAsync($"{path}/stop", null);
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
    }

    [Fact]
    public async Task 更新源模板不影响旧版接线且新版本只交换指定探头()
    {
        using HttpClient admin = await host.LoginAsync("admin", TestHostFactory.AdminPassword);
        string studentName = await host.ImportStudentAsync();
        using HttpClient student = await host.LoginAsync(studentName, "student123");
        using HttpResponseMessage source = await admin.PostAsJsonAsync(
            "/api/scene-templates", GreenhouseTemplate.CreateTeachingLesson());
        SceneTemplateSummary? template = await source.Content.ReadFromJsonAsync<SceneTemplateSummary>();
        Assert.NotNull(template);

        PublishLessonRequest request = new("按设备编号采样", [studentName], SceneTemplateId: template.Id);
        LessonDto first = await PublishAsync(admin, request);
        using HttpResponseMessage update = await admin.PutAsJsonAsync($"/api/scene-templates/{template.Id}",
            GreenhouseTemplate.CreateTeachingLesson(swapProbeAddresses: true));
        update.EnsureSuccessStatusCode();
        LessonDto next = await PublishAsync(admin, request);
        Assert.NotEqual(first.SnapshotHash, next.SnapshotHash);

        foreach ((LessonDto lesson, int second, int third) in new[] { (first, 40005, 40006), (next, 40006, 40005) })
        {
            LessonClaimDto claim = await ClaimAsync(student, lesson.Id);
            string path = $"/api/runs/{claim.RunId}";
            WiringSheet? sheet = await student.GetFromJsonAsync<WiringSheet>($"{path}/wiring");
            Assert.NotNull(sheet);
            Assert.Equal(lesson.SnapshotHash, sheet.SnapshotHash);
            Assert.Equal(40001, ProbeAddress(sheet, "th"));
            Assert.Equal(second, ProbeAddress(sheet, "th2"));
            Assert.Equal(third, ProbeAddress(sheet, "th3"));
            using HttpResponseMessage stopped = await student.PostAsync($"{path}/stop", null);
            stopped.EnsureSuccessStatusCode();
        }
    }

    private static int ProbeAddress(WiringSheet sheet, string deviceId) =>
        sheet.Rows.Single(row => row.PointId == $"{deviceId}.temperature").Modbus.Single().DisplayAddress;

    internal static async Task<LessonDto> PublishAsync(HttpClient teacher, PublishLessonRequest request)
    {
        using HttpResponseMessage response = await teacher.PostAsJsonAsync("/api/lessons", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        LessonDto? lesson = await response.Content.ReadFromJsonAsync<LessonDto>();
        Assert.NotNull(lesson);
        Assert.Equal($"/api/lessons/{lesson.Id}", response.Headers.Location?.ToString());
        return lesson;
    }

    internal static async Task<LessonClaimDto> ClaimAsync(HttpClient student, int lessonId)
    {
        using HttpResponseMessage response = await student.PostAsync($"/api/lessons/{lessonId}/claim", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        LessonClaimDto? claim = await response.Content.ReadFromJsonAsync<LessonClaimDto>();
        Assert.NotNull(claim);
        return claim;
    }
}
