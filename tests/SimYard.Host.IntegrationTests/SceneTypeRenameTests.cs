using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 设备改名后的存量数据订正。
/// </summary>
/// <remarks>
/// 类型名是模板 JSON 的一部分。改名后旧名不再注册，库里存着旧名字的模板与
/// 课次快照就构建不了，必须一并改过来——名字统一了不留旧尾巴。
/// </remarks>
public sealed class SceneTypeRenameTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public SceneTypeRenameTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 存量模板与课次快照里的旧类型名被改过来()
    {
        // 造两份改名前的存量数据：模板与课次快照里的组件类型都是旧名。
        SceneTemplate template = GreenhouseTemplate.CreateDefault();
        int valveIndex = template.Components.FindIndex(item => item.Id == "valve");
        template.Components[valveIndex] = new ComponentTemplate { Id = "valve", Type = "IrrigationValve" };
        string json = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);

        int templateId;
        int lessonId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            SceneTemplateRecord record = new()
            {
                Name = "改名前的模板",
                SchemaVersion = 1,
                Json = json,
                OwnerId = "admin",
                IsPublic = true,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            database.SceneTemplates.Add(record);

            UserAccount owner = await database.Users.SingleAsync(user => user.UserName == "admin");
            LessonPublicationRow lesson = new()
            {
                OwnerAccountId = owner.Id,
                Title = "改名前的课次",
                Instructions = string.Empty,
                SnapshotJson = json,
                SnapshotHash = LessonPublicationService.HashSnapshot(json),
                PublishedAt = DateTimeOffset.UtcNow,
            };
            database.LessonPublications.Add(lesson);
            await database.SaveChangesAsync();
            templateId = record.Id;
            lessonId = lesson.Id;
        }

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            SceneTypeRenameService service = scope.ServiceProvider.GetRequiredService<SceneTypeRenameService>();
            int changed = await service.ApplyAsync(GreenhouseTemplate.TypeRenames);
            Assert.Equal(2, changed);
        }

        // 模板：旧名换成新名，改完能构建。
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            SceneTemplateRecord record = await database.SceneTemplates.SingleAsync(item => item.Id == templateId);
            Assert.DoesNotContain("IrrigationValve", record.Json);

            SceneTemplate fixedTemplate = JsonSerializer.Deserialize<SceneTemplate>(
                record.Json, SceneTemplateSerializer.Options)!;
            Assert.Equal("SprayValve", fixedTemplate.Components.Single(item => item.Id == "valve").Type);

            // 改完的模板构建得起来：这正是订正要保证的事。
            BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(fixedTemplate);
            Assert.Contains(scene.Engine.Components, component => component.Id == "valve");
        }

        // 课次：快照与摘要一起改，否则读课次会因摘要不一致而报错。
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            LessonPublicationRow lesson = await database.Set<LessonPublicationRow>()
                .SingleAsync(item => item.Id == lessonId);
            Assert.DoesNotContain("IrrigationValve", lesson.SnapshotJson);
            Assert.Equal(LessonPublicationService.HashSnapshot(lesson.SnapshotJson), lesson.SnapshotHash);
        }

        // 幂等：再跑一次不动任何东西。
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            SceneTypeRenameService service = scope.ServiceProvider.GetRequiredService<SceneTypeRenameService>();
            Assert.Equal(0, await service.ApplyAsync(GreenhouseTemplate.TypeRenames));
        }
    }

    [Fact]
    public async Task 改名对照登记在设备注册表里()
    {
        // 旧名不再注册：名字统一了就不留旧尾巴。
        IReadOnlyCollection<string> types = GreenhouseTemplate.CreateBuilder().RegisteredTypes;
        Assert.Contains("SprayValve", types);
        Assert.DoesNotContain("IrrigationValve", types);

        // 改名必须同时登记存量订正，否则库里存着旧名字的模板构建不了。
        Assert.Contains(
            GreenhouseTemplate.TypeRenames,
            item => item.OldType == "IrrigationValve" && item.NewType == "SprayValve");
    }
}
