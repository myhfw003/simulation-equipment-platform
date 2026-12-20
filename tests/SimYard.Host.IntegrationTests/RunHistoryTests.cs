using System.Net;
using System.Net.Http.Json;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;

namespace SimYard.Host.IntegrationTests;

/// <summary>点位历史的环形缓冲与只读接口。</summary>
public sealed class RunHistoryTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public RunHistoryTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public void 环形缓冲按整秒记帧_只保留最近容量()
    {
        RunHistory history = new(["th.temperature"], 3);
        Assert.Equal(-1, history.LastRecordedSecond);
        Assert.True(history.Record(0.0, DateTimeOffset.UnixEpoch, [Tag("th.temperature", 20.0, TagQuality.Good)]));
        Assert.False(history.Record(0.4, DateTimeOffset.UnixEpoch, [Tag("th.temperature", 20.4, TagQuality.Good)]));
        Assert.True(history.Record(1.0, DateTimeOffset.UnixEpoch, [Tag("th.temperature", 21.0, TagQuality.Good)]));
        Assert.False(history.Record(1.9, DateTimeOffset.UnixEpoch, [Tag("th.temperature", 21.9, TagQuality.Good)]));
        Assert.True(history.Record(2.0, DateTimeOffset.UnixEpoch, [Tag("th.temperature", 22.0, TagQuality.Good)]));
        Assert.True(history.Record(3.2, DateTimeOffset.UnixEpoch, [Tag("th.temperature", 23.2, TagQuality.Bad)]));

        IReadOnlyList<HistoryFrame> frames = history.Snapshot();
        Assert.Equal(3, frames.Count);
        Assert.Equal([1, 2, 3], frames.Select(frame => (int)frame.ElapsedSeconds).ToArray());
        Assert.Equal(21.0, frames[0].Values[0]);
        Assert.Equal((byte)TagQuality.Bad, frames[^1].Qualities[0]);
        Assert.Equal(3, history.LastRecordedSecond);
        Assert.False(history.Record(3.9, DateTimeOffset.UnixEpoch, [Tag("th.temperature", 0, TagQuality.Good)]));

        // 调小容量立即丢掉旧帧；按数组存储的每帧估算约 0.2–0.3 KB（20 点位）。
        long before = history.EstimatedBytes;
        history.Resize(2);
        Assert.Equal(2, history.Count);
        Assert.Equal(2, history.CapacitySeconds);
        Assert.True(history.EstimatedBytes < before);
        Assert.Equal([2, 3], history.Snapshot().Select(frame => (int)frame.ElapsedSeconds).ToArray());
    }

    [Fact]
    public async Task 实例推进后历史接口返回按整秒升序的帧()
    {
        string userName = await _factory.ImportStudentAsync("历史同学");
        using HttpClient user = await _factory.LoginAsync(userName, "student123");
        RunDetail run = await _factory.CreateRunAsync(user, "历史实例", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ]);

        // 等几秒让仿真推进，再暂停稳住。
        await Task.Delay(1200);
        await user.PostAsync($"/api/runs/{run.Id}/pause", null);
        await Task.Delay(150);

        using HttpResponseMessage response = await user.GetAsync($"/api/runs/{run.Id}/history");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        RunHistoryDto? history = await response.Content.ReadFromJsonAsync<RunHistoryDto>();
        Assert.NotNull(history);
        Assert.Equal(run.Id, history.RunId);
        Assert.Equal("Paused", history.State);
        Assert.Equal(RunHistory.DefaultCapacitySeconds, history.CapacitySeconds);
        Assert.Equal(1, history.StepSeconds);
        Assert.NotEmpty(history.Frames);

        // T 严格递增且都是整数；第一帧从 0 开始（或者已经滚出窗口，这里至少不小于 0）。
        for (int i = 0; i < history.Frames.Count; i++)
        {
            HistoryFrameDto frame = history.Frames[i];
            Assert.Equal(Math.Floor(frame.T), frame.T);
            if (i > 0) Assert.Equal(1, frame.T - history.Frames[i - 1].T);
            Assert.Contains("th.temperature", frame.Values.Keys);
            Assert.Contains("th.humidity", frame.Values.Keys);
            Assert.Equal("Good", frame.Qualities["th.temperature"]);
        }

        // 暂停后不再产生新帧。
        int before = history.Frames.Count;
        await Task.Delay(600);
        RunHistoryDto? again = await user.GetFromJsonAsync<RunHistoryDto>($"/api/runs/{run.Id}/history");
        Assert.NotNull(again);
        Assert.Equal(before, again.Frames.Count);

        await user.PostAsync($"/api/runs/{run.Id}/stop", null);
    }

    [Fact]
    public async Task 历史CSV导出为长表_权限一致且列齐全()
    {
        string ownerName = await _factory.ImportStudentAsync("导出同学");
        string otherName = await _factory.ImportStudentAsync("导出旁人");
        using HttpClient owner = await _factory.LoginAsync(ownerName, "student123");
        using HttpClient other = await _factory.LoginAsync(otherName, "student123");
        RunDetail run = await _factory.CreateRunAsync(owner, "导出实例", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ]);
        await Task.Delay(1200);
        await owner.PostAsync($"/api/runs/{run.Id}/pause", null);
        // 暂停后显式推 10 步（1 秒），保证至少有一帧历史再导出。
        await owner.PostAsJsonAsync($"/api/runs/{run.Id}/step", new { steps = 10 });
        await Task.Delay(150);

        using HttpResponseMessage response = await owner.GetAsync($"/api/runs/{run.Id}/history?format=csv");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        // 带 UTF-8 BOM，表格软件才认中文表头；比较前去掉 BOM。
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        string csv = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        string[] lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
        Assert.StartsWith("elapsedSeconds,simTime,point,value,quality", lines[0]);
        Assert.True(lines.Length > 1, $"CSV 只有表头：{csv}");
        Assert.Contains(lines, l => l.Contains("th.temperature") && l.Contains(",Good"));
        Assert.Contains(lines, l => l.Contains("th.humidity"));

        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/runs/{run.Id}/history?format=csv")).StatusCode);
        await owner.PostAsync($"/api/runs/{run.Id}/stop", null);
    }

    [Fact]
    public async Task 历史与快照权限一致_别人拿403且未登录401()
    {
        string ownerName = await _factory.ImportStudentAsync("历史主人");
        string otherName = await _factory.ImportStudentAsync("历史旁人");
        string teacherName = await _factory.ImportUserAsync("历史老师", "teacher123", "teacher");
        using HttpClient owner = await _factory.LoginAsync(ownerName, "student123");
        using HttpClient other = await _factory.LoginAsync(otherName, "student123");
        using HttpClient teacher = await _factory.LoginAsync(teacherName, "teacher123");
        RunDetail run = await _factory.CreateRunAsync(owner, "私有历史", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
        ]);

        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/runs/{run.Id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await teacher.GetAsync($"/api/runs/{run.Id}/history")).StatusCode);

        using HttpClient anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/runs/{run.Id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await teacher.GetAsync("/api/runs/run-nope/history")).StatusCode);

        await owner.PostAsync($"/api/runs/{run.Id}/stop", null);
    }

    [Fact]
    public async Task 历史帧不含故障真值且记录点位值()
    {
        string ownerName = await _factory.ImportStudentAsync("写值同学");
        using HttpClient owner = await _factory.LoginAsync(ownerName, "student123");
        RunDetail run = await _factory.CreateRunAsync(owner, "写值历史", [
            new SceneDeviceItemDto("TempHumiditySensor", 1),
            new SceneDeviceItemDto("Fan", 1),
        ]);

        await owner.PostAsync($"/api/runs/{run.Id}/pause", null);
        // 写风机的转速给定值；历史按整秒采样，写完后推几步跨过下一个整秒。
        await owner.PostAsJsonAsync($"/api/runs/{run.Id}/tags/fan/speedSetpoint/write", new { value = 33 });
        await owner.PostAsJsonAsync($"/api/runs/{run.Id}/step", new { steps = 10 });
        await Task.Delay(200);

        RunHistoryDto? history = await owner.GetFromJsonAsync<RunHistoryDto>($"/api/runs/{run.Id}/history");
        Assert.NotNull(history);
        Assert.NotEmpty(history.Frames);
        HistoryFrameDto last = history.Frames[^1];
        Assert.Equal(33, last.Values["fan.speedSetpoint"]);
        // 帧里只有点位键，没有故障规则字段（真值只走 /faults）。
        Assert.All(last.Values.Keys, key => Assert.Contains('.', key));

        await owner.PostAsync($"/api/runs/{run.Id}/stop", null);
    }

    private static TagState Tag(string pointId, double value, TagQuality quality)
    {
        int dot = pointId.IndexOf('.');
        return new TagState(pointId[..dot], pointId[(dot + 1)..], value, quality, DateTimeOffset.UnixEpoch);
    }
}
