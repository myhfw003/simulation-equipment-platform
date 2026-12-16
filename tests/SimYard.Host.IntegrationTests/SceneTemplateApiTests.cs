using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SimYard.Host.Contracts;
using SimYard.Scenes;

namespace SimYard.Host.IntegrationTests;

/// <summary>场景模板接口的测试。</summary>
public sealed class SceneTemplateApiTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public SceneTemplateApiTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 管理员更新模板后可回读并查到完整的增改删审计()
    {
        using HttpClient admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        using HttpResponseMessage created = await admin.PostAsJsonAsync(
            "/api/scene-templates", GreenhouseTemplate.CreateDefault("初版"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        SceneTemplateSummary? summary = await created.Content.ReadFromJsonAsync<SceneTemplateSummary>();
        Assert.NotNull(summary);
        string path = $"/api/scene-templates/{summary.Id}";
        using HttpResponseMessage updated = await admin.PutAsJsonAsync(path, GreenhouseTemplate.CreateDefault("新版"));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("新版", (await admin.GetFromJsonAsync<SceneTemplate>(path))?.Name);
        using HttpResponseMessage deleted = await admin.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        AuditPageDto? page = await admin.GetFromJsonAsync<AuditPageDto>("/api/admin/audit");
        List<AuditEntryDto>? entries = page?.Items.ToList();
        Assert.NotNull(entries);
        foreach (string action in new[] { "scene-template.create", "scene-template.update", "scene-template.delete" })
        {
            Assert.Single(entries, entry => entry.TargetId == summary.Id.ToString()
                && entry.UserId == "admin" && entry.Action == action);
        }
    }

    [Fact]
    public async Task 教师可以创建模板且学生可以选用()
    {
        var teacherName = await _factory.ImportUserAsync("王老师", "teacher123", "teacher");
        var studentName = await _factory.ImportStudentAsync("学生甲");

        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");
        using var student = await _factory.LoginAsync(studentName, "student123");

        var template = GreenhouseTemplate.CreateDefault("自定义温室");
        var payload = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);

        var created = await teacher.PostAsync(
            "/api/scene-templates",
            new StringContent(payload, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var summary = await created.Content.ReadFromJsonAsync<SceneTemplateSummary>();
        Assert.NotNull(summary);
        Assert.Equal("自定义温室", summary.Name);

        // 学生能列出这个模板（公开模板）。
        var list = await student.GetFromJsonAsync<List<SceneTemplateSummary>>("/api/scene-templates");
        Assert.NotNull(list);
        Assert.Contains(list, item => item.Id == summary.Id);

        // 学生能用它创建实例。
        var run = await student.PostAsJsonAsync("/api/runs", new { name = "按模板创建", sceneTemplateId = summary.Id });
        Assert.Equal(HttpStatusCode.Created, run.StatusCode);

        var detail = await run.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);
        Assert.Equal(7, detail.ComponentCount);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 学生不能创建模板()
    {
        var studentName = await _factory.ImportStudentAsync("学生乙");
        using var student = await _factory.LoginAsync(studentName, "student123");

        var template = GreenhouseTemplate.CreateDefault("学生想建的模板");
        var payload = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);

        var response = await student.PostAsync(
            "/api/scene-templates",
            new StringContent(payload, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task 模板被删除后不能再创建实例()
    {
        var teacherName = await _factory.ImportUserAsync("李老师", "teacher123", "teacher");
        var studentName = await _factory.ImportStudentAsync("学生丙");

        using var teacher = await _factory.LoginAsync(teacherName, "teacher123");
        using var student = await _factory.LoginAsync(studentName, "student123");

        var template = GreenhouseTemplate.CreateDefault("待删除模板");
        var payload = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);

        var created = await teacher.PostAsync(
            "/api/scene-templates",
            new StringContent(payload, System.Text.Encoding.UTF8, "application/json"));

        var summary = await created.Content.ReadFromJsonAsync<SceneTemplateSummary>();
        Assert.NotNull(summary);

        var deleted = await teacher.DeleteAsync($"/api/scene-templates/{summary.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, deleted.StatusCode); // 删除只限管理员

        using var admin = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        var removed = await admin.DeleteAsync($"/api/scene-templates/{summary.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        var run = await student.PostAsJsonAsync("/api/runs", new { name = "用已删模板", sceneTemplateId = summary.Id });
        Assert.Equal(HttpStatusCode.NotFound, run.StatusCode);
    }
}
