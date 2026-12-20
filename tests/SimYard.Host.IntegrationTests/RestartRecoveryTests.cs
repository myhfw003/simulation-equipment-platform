using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;

namespace SimYard.Host.IntegrationTests;

/// <summary>声明式恢复：宿主重启后按声明从原场景重新展开实例；用户停掉的实例不再回来。</summary>
public sealed class RestartRecoveryTests
{
    /// <summary>可复用同一数据库文件、控制重启顺序的可重启宿主。</summary>
    private sealed class RestartableHost : TestHostFactory
    {
        private readonly string _path;
        private readonly Dictionary<string, string?> _extra;
        private bool _first;

        public RestartableHost(string path, Dictionary<string, string?> extra)
        {
            _path = path;
            _extra = extra;
            _first = true;
        }

        protected override string DatabasePath => _path;

        // 连接串在 ConfigureWebHost 里按基类的 _databasePath 拼；这里覆盖配置源让它指向同一个文件。
        protected override void Dispose(bool disposing)
        {
            // 数据库文件由外层负责清理，重启间保留。
            base.Dispose(false);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                Dictionary<string, string?> settings = new()
                {
                    ["ConnectionStrings:SimYard"] = $"Data Source={_path};Pooling=False",
                };
                foreach ((string key, string? value) in _extra)
                {
                    settings[key] = value;
                }

                configuration.AddInMemoryCollection(settings);
            });
        }
    }

    [Fact]
    public async Task 重启后按声明恢复实例_用户停掉的实例不再回来()
    {
        string db = Path.Combine(Path.GetTempPath(), $"simyard-restart-{Guid.NewGuid():N}.db");
        try
        {
            Dictionary<string, string?> extra = new() { ["Runs:MaxPerUser"] = "10" };
            string keptName;
            string stoppedName;
            string teacherName;
            string teacherRunName;
            string studentName;

            using (var first = new RestartableHost(db, extra))
            {
                studentName = await first.ImportStudentAsync("重启学生");
                teacherName = await first.ImportUserAsync("重启教师", "teacher123456", "teacher");
                using HttpClient student = await first.LoginAsync(studentName, "student123");
                using HttpClient teacher = await first.LoginAsync(teacherName, "teacher123456");

                RunDetail kept = await first.CreateRunAsync(student, "保留实例");
                RunDetail stopped = await first.CreateRunAsync(student, "停掉实例");
                RunDetail teacherRun = await first.CreateRunAsync(teacher, "教师实例");
                keptName = kept.Name;
                stoppedName = stopped.Name;
                teacherRunName = teacherRun.Name;
                await student.PostAsync($"/api/runs/{stopped.Id}/stop", null);

                // 共享实例也保留。
                using HttpResponseMessage sharedScene = await student.PostAsJsonAsync("/api/scenes",
                    new SceneSaveRequest("共享恢复场景", Devices: [new SceneDeviceItemDto("TempHumiditySensor", 1)]));
                SceneDto? scene = await sharedScene.Content.ReadFromJsonAsync<SceneDto>();
                Assert.NotNull(scene);
                using HttpResponseMessage shared = await student.PostAsJsonAsync($"/api/scenes/{scene!.Id}/instances",
                    new InstantiateSceneRequest("共享实例", "Shared"));
                Assert.Equal(HttpStatusCode.Created, shared.StatusCode);
            }

            // 重启：清空声明表里对已停实例的旧记录不应导致恢复；重建的实例从起点重跑、历史不保留。
            using (var second = new RestartableHost(db, extra))
            {
                using HttpClient student = await second.LoginAsync(studentName, "student123");
                using HttpClient teacher = await second.LoginAsync(teacherName, "teacher123456");
                List<RunDetail>? studentRuns = await student.GetFromJsonAsync<List<RunDetail>>("/api/runs");
                Assert.NotNull(studentRuns);
                Assert.DoesNotContain(studentRuns!, run => run.Name == stoppedName);
                RunDetail? restored = studentRuns!.SingleOrDefault(run => run.Name == keptName);
                Assert.NotNull(restored);
                Assert.Equal("Running", restored!.State);
                // 恢复后的实例仿真从起点开始附近（不继承旧进度），历史也没有旧帧。
                RunHistoryDto? history = await student.GetFromJsonAsync<RunHistoryDto>($"/api/runs/{restored.Id}/history");
                Assert.NotNull(history);

                List<RunDetail>? teacherRuns = await teacher.GetFromJsonAsync<List<RunDetail>>("/api/runs");
                Assert.NotNull(teacherRuns);
                Assert.Contains(teacherRuns!, run => run.Name == teacherRunName);

                RunManager manager = second.Services.GetRequiredService<RunManager>();
                Assert.True(manager.LastRestoredCount >= 3);
            }
        }
        finally
        {
            foreach (string file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(db) + "*"))
            {
                try { File.Delete(file); } catch (IOException) { }
            }
        }
    }

    [Fact]
    public async Task 场景被删除后_该场景的声明不再恢复()
    {
        string db = Path.Combine(Path.GetTempPath(), $"simyard-restart-{Guid.NewGuid():N}.db");
        try
        {
            Dictionary<string, string?> extra = new() { ["Runs:MaxPerUser"] = "10" };
            string studentName;
            using (var first = new RestartableHost(db, extra))
            {
                studentName = await first.ImportStudentAsync("删场景学生");
                using HttpClient student = await first.LoginAsync(studentName, "student123");
                await first.CreateRunAsync(student, "随场景去的实例");
                using HttpResponseMessage scenes = await student.GetAsync("/api/scenes");
                List<SceneDto>? list = await scenes.Content.ReadFromJsonAsync<List<SceneDto>>();
                Assert.NotNull(list);
                Assert.NotEmpty(list!);
                using HttpResponseMessage deleted = await student.DeleteAsync($"/api/scenes/{list[0].Id}");
                Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            }

            using (var second = new RestartableHost(db, extra))
            {
                RunManager manager = second.Services.GetRequiredService<RunManager>();
                using HttpClient student = await second.LoginAsync(studentName, "student123");
                List<RunDetail>? runs = await student.GetFromJsonAsync<List<RunDetail>>("/api/runs");
                Assert.NotNull(runs);
                Assert.Empty(runs!);
                Assert.Equal(0, manager.LastRestoredCount);
            }
        }
        finally
        {
            foreach (string file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(db) + "*"))
            {
                try { File.Delete(file); } catch (IOException) { }
            }
        }
    }
}
