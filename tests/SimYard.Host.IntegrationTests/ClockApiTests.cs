using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>时钟控制、快照与手动写点位的接口行为。</summary>
public sealed class ClockApiTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public ClockApiTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 暂停后单步只推进一步()
    {
        var userName = await _factory.ImportStudentAsync("时钟同学");
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "时钟实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var paused = await client.PostAsync($"/api/runs/{detail.Id}/pause", null);
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        var clock = await paused.Content.ReadFromJsonAsync<ClockDto>();
        Assert.NotNull(clock);
        Assert.True(clock.Paused);

        // 暂停期间时间不再前进。
        await Task.Delay(300);
        var snapshot = await client.GetFromJsonAsync<RunSnapshotDto>($"/api/runs/{detail.Id}/snapshot");
        Assert.NotNull(snapshot);
        Assert.True(snapshot.Paused);
        double before = snapshot.ElapsedSeconds;

        await Task.Delay(300);
        var still = await client.GetFromJsonAsync<RunSnapshotDto>($"/api/runs/{detail.Id}/snapshot");
        Assert.NotNull(still);
        Assert.Equal(before, still.ElapsedSeconds, 3);

        // 单步只走一步：默认步长 0.1 秒。
        var stepped = await client.PostAsJsonAsync($"/api/runs/{detail.Id}/step", new { steps = 1 });
        Assert.Equal(HttpStatusCode.OK, stepped.StatusCode);
        // 接口要等这一步真正走完再返回，界面上的时钟才是准的。
        var stepClock = await stepped.Content.ReadFromJsonAsync<ClockDto>();
        Assert.NotNull(stepClock);
        Assert.Equal(before + 0.1, stepClock.ElapsedSeconds, 3);
        await Task.Delay(300);
        var after = await client.GetFromJsonAsync<RunSnapshotDto>($"/api/runs/{detail.Id}/snapshot");
        Assert.NotNull(after);
        Assert.Equal(before + 0.1, after.ElapsedSeconds, 3);

        var resumed = await client.PostAsync($"/api/runs/{detail.Id}/resume", null);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        var running = await resumed.Content.ReadFromJsonAsync<ClockDto>();
        Assert.NotNull(running);
        Assert.False(running.Paused);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 调速只接受合理范围()
    {
        var userName = await _factory.ImportStudentAsync("调速同学");
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "调速实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var ok = await client.PostAsJsonAsync($"/api/runs/{detail.Id}/speed", new { speed = 2 });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var clock = await ok.Content.ReadFromJsonAsync<ClockDto>();
        Assert.NotNull(clock);
        Assert.Equal(2, clock.Speed, 3);

        var tooFast = await client.PostAsJsonAsync($"/api/runs/{detail.Id}/speed", new { speed = 100 });
        Assert.Equal(HttpStatusCode.BadRequest, tooFast.StatusCode);

        var tooSlow = await client.PostAsJsonAsync($"/api/runs/{detail.Id}/speed", new { speed = 0.01 });
        Assert.Equal(HttpStatusCode.BadRequest, tooSlow.StatusCode);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 快照给出组件与点位()
    {
        var userName = await _factory.ImportStudentAsync("快照同学");
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "快照实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var snapshot = await client.GetFromJsonAsync<RunSnapshotDto>($"/api/runs/{detail.Id}/snapshot");
        Assert.NotNull(snapshot);
        Assert.Equal(detail.Id, snapshot.RunId);
        Assert.NotEmpty(snapshot.Components);
        Assert.Contains(snapshot.Components, component => component.Id == "th");
        Assert.Contains(snapshot.Tags, tag => tag.ComponentId == "th" && tag.TagName == "temperature");
        Assert.All(snapshot.Tags, tag => Assert.Contains(tag.Quality, new[] { "Good", "Bad", "Uncertain" }));

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 手动写点位按量程与读写方向把关()
    {
        var userName = await _factory.ImportStudentAsync("写入同学");
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "写入实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        // 只读测量值不能写。
        var readOnly = await client.PostAsJsonAsync(
            $"/api/runs/{detail.Id}/tags/th/temperature/write", new { value = 30 });
        Assert.Equal(HttpStatusCode.BadRequest, readOnly.StatusCode);

        // 越界不给定值不能写。
        var outOfRange = await client.PostAsJsonAsync(
            $"/api/runs/{detail.Id}/tags/fan/speedSetpoint/write", new { value = 500 });
        Assert.Equal(HttpStatusCode.BadRequest, outOfRange.StatusCode);

        // 合法写入立即生效。
        var ok = await client.PostAsJsonAsync(
            $"/api/runs/{detail.Id}/tags/fan/speedSetpoint/write", new { value = 80 });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        await Task.Delay(200);
        var snapshot = await client.GetFromJsonAsync<RunSnapshotDto>($"/api/runs/{detail.Id}/snapshot");
        Assert.NotNull(snapshot);
        Assert.Contains(snapshot.Tags,
            tag => tag.ComponentId == "fan" && tag.TagName == "speedSetpoint" && Math.Abs(tag.Value - 80) < 0.001);

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 别人的实例不可控()
    {
        var ownerName = await _factory.ImportStudentAsync("实例主人");
        var otherName = await _factory.ImportStudentAsync("另一个人");

        using var owner = await _factory.LoginAsync(ownerName, "student123");
        using var other = await _factory.LoginAsync(otherName, "student123");

        var created = await owner.PostAsJsonAsync("/api/runs", new { name = "私有实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync($"/api/runs/{detail.Id}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync($"/api/runs/{detail.Id}/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync($"/api/runs/{detail.Id}/step", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/runs/{detail.Id}/snapshot")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync(
            $"/api/runs/{detail.Id}/tags/fan/speedSetpoint/write", new { value = 50 })).StatusCode);

        await owner.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }
}
