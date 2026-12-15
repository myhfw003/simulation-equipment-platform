using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 实时推送通道：订阅鉴权、全量快照与点位增量。
/// </summary>
public sealed class RunHubTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public RunHubTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 订阅后先收全量快照再收点位增量()
    {
        string studentName = await _factory.ImportStudentAsync("订阅者");
        string cookie = await _factory.LoginCookieAsync(studentName, "student123");

        using var student = await _factory.LoginAsync(studentName, "student123");
        var created = await student.PostAsJsonAsync("/api/runs", new { name = "可订阅实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        await using HubConnection connection = BuildConnection(cookie);
        TaskCompletionSource<RunSnapshotDto> snapshotReceived = new();
        TaskCompletionSource<TagsChangedDto> tagsReceived = new();
        connection.On<RunSnapshotDto>("Snapshot", message => snapshotReceived.TrySetResult(message));
        connection.On<TagsChangedDto>("TagsChanged", message => tagsReceived.TrySetResult(message));

        await connection.StartAsync();
        await connection.InvokeAsync("Subscribe", detail.Id);

        RunSnapshotDto snapshot = await snapshotReceived.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(detail.Id, snapshot.RunId);
        Assert.NotEmpty(snapshot.Tags);
        Assert.Contains(snapshot.Tags, tag => tag.Semantic == "Measurement");

        // 仿真在推进，点位值会变：应当收到增量。
        TagsChangedDto changed = await tagsReceived.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(detail.Id, changed.RunId);
        Assert.NotEmpty(changed.Tags);
        Assert.Contains(changed.Tags, tag => tag.ComponentId.Length > 0 && tag.TagName.Length > 0);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 学生不能订阅别人的实例()
    {
        string ownerName = await _factory.ImportStudentAsync("实例主人");
        string otherName = await _factory.ImportStudentAsync("另一个人");
        string otherCookie = await _factory.LoginCookieAsync(otherName, "student123");

        using var owner = await _factory.LoginAsync(ownerName, "student123");
        var created = await owner.PostAsJsonAsync("/api/runs", new { name = "私有实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        await using HubConnection connection = BuildConnection(otherCookie);
        await connection.StartAsync();

        HubException error = await Assert.ThrowsAsync<HubException>(
            () => connection.InvokeAsync("Subscribe", detail.Id));
        Assert.Contains("无权", error.Message);

        await owner.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 教师可以订阅学生实例()
    {
        string studentName = await _factory.ImportStudentAsync("被巡视者");
        string teacherName = await _factory.ImportUserAsync("王老师", "teacher123", "teacher");
        string teacherCookie = await _factory.LoginCookieAsync(teacherName, "teacher123");

        using var student = await _factory.LoginAsync(studentName, "student123");
        var created = await student.PostAsJsonAsync("/api/runs", new { name = "可巡视实例" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        await using HubConnection connection = BuildConnection(teacherCookie);
        TaskCompletionSource<RunSnapshotDto> snapshotReceived = new();
        connection.On<RunSnapshotDto>("Snapshot", message => snapshotReceived.TrySetResult(message));

        await connection.StartAsync();
        await connection.InvokeAsync("Subscribe", detail.Id);

        RunSnapshotDto snapshot = await snapshotReceived.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(detail.Id, snapshot.RunId);

        await student.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    // 测试宿主是内存版，不提供 WebSocket：强制走长轮询，消息语义与真实部署一致。
    private HubConnection BuildConnection(string cookie)
    {
        return new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, "/hubs/run"), options =>
            {
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Headers["Cookie"] = cookie;
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
    }
}
