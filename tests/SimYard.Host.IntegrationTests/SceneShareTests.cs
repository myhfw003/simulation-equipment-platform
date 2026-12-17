using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SimYard.Host.Contracts;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

/// <summary>共享实例的测试：邀请码、参与者与同权。</summary>
public sealed class SceneShareTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public SceneShareTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 参与者凭邀请码加入后与创建者同权_能拿凭据点表也能写()
    {
        using HttpClient owner = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string guestName = await _factory.ImportStudentAsync("共享里的同学");
        using HttpClient guest = await _factory.LoginAsync(guestName, "student123");

        // 创建者开一个共享实例：一台风机是可写的。
        SceneInstanceDto instance = await CreateSharedInstanceAsync(owner);

        // 邀请码只给创建者，且只给一次。
        using HttpResponseMessage inviteResponse = await owner.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/invite", new { });
        Assert.Equal(HttpStatusCode.OK, inviteResponse.StatusCode);
        string inviteBody = await inviteResponse.Content.ReadAsStringAsync();
        Assert.True(inviteResponse.IsSuccessStatusCode, $"邀请码接口失败：{inviteResponse.StatusCode} {inviteBody}");
        SceneInviteDto? invite = JsonSerializer.Deserialize<SceneInviteDto>(inviteBody, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(invite);
        Assert.False(string.IsNullOrWhiteSpace(invite.Code));

        // 参与者凭码加入。
        using HttpResponseMessage joinResponse = await guest.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/join", new SceneJoinRequest(invite.Code));
        Assert.Equal(HttpStatusCode.OK, joinResponse.StatusCode);
        SceneInstanceDto? joined = await joinResponse.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(joined);
        Assert.Contains(joined.Participants, item => item.UserName == guestName);

        // 与创建者同权：端点、凭据、点表、指南都拿得到。
        using HttpResponseMessage endpoints = await guest.GetAsync($"/api/runs/{instance.RunId}/endpoints");
        Assert.Equal(HttpStatusCode.OK, endpoints.StatusCode);
        using HttpResponseMessage connection = await guest.GetAsync($"/api/runs/{instance.RunId}/connection-info");
        Assert.Equal(HttpStatusCode.OK, connection.StatusCode);
        using HttpResponseMessage wiring = await guest.GetAsync($"/api/runs/{instance.RunId}/wiring");
        Assert.Equal(HttpStatusCode.OK, wiring.StatusCode);
        using HttpResponseMessage guide = await guest.GetAsync($"/api/runs/{instance.RunId}/guide");
        Assert.Equal(HttpStatusCode.OK, guide.StatusCode);

        // 也能写执行器：风机转速给定。
        using HttpResponseMessage write = await guest.PostAsJsonAsync(
            $"/api/runs/{instance.RunId}/tags/p000/speedSetpoint/write", new { value = 42 });
        Assert.Equal(HttpStatusCode.OK, write.StatusCode);
    }

    [Fact]
    public async Task 邀请码不对就进不去_没加入的人拿不到凭据()
    {
        using HttpClient owner = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string strangerName = await _factory.ImportStudentAsync("没拿到码的人");
        using HttpClient stranger = await _factory.LoginAsync(strangerName, "student123");

        SceneInstanceDto instance = await CreateSharedInstanceAsync(owner);
        using HttpResponseMessage inviteResponse = await owner.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/invite", new { });
        SceneInviteDto? invite = await inviteResponse.Content.ReadFromJsonAsync<SceneInviteDto>();
        Assert.NotNull(invite);

        using HttpResponseMessage wrong = await stranger.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/join", new SceneJoinRequest("ZZZZZZZZZZ"));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        // 没加入的人拿不到凭据。
        using HttpResponseMessage connection = await stranger.GetAsync($"/api/runs/{instance.RunId}/connection-info");
        Assert.Equal(HttpStatusCode.Forbidden, connection.StatusCode);
    }

    [Fact]
    public async Task 只有创建者能发邀请码_参与者不能自己再发()
    {
        using HttpClient owner = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string guestName = await _factory.ImportStudentAsync("想自己发码的人");
        using HttpClient guest = await _factory.LoginAsync(guestName, "student123");

        SceneInstanceDto instance = await CreateSharedInstanceAsync(owner);
        using HttpResponseMessage inviteResponse = await owner.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/invite", new { });
        SceneInviteDto? invite = await inviteResponse.Content.ReadFromJsonAsync<SceneInviteDto>();
        Assert.NotNull(invite);

        using HttpResponseMessage join = await guest.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/join", new SceneJoinRequest(invite.Code));
        Assert.Equal(HttpStatusCode.OK, join.StatusCode);

        // 参与者不是归属者，不能发码。
        using HttpResponseMessage again = await guest.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/invite", new { });
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task 参与者也能停实例_停了之后大家都没了()
    {
        using HttpClient owner = await _factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string guestName = await _factory.ImportStudentAsync("收摊的人");
        using HttpClient guest = await _factory.LoginAsync(guestName, "student123");

        SceneInstanceDto instance = await CreateSharedInstanceAsync(owner);
        using HttpResponseMessage inviteResponse = await owner.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/invite", new { });
        SceneInviteDto? invite = await inviteResponse.Content.ReadFromJsonAsync<SceneInviteDto>();
        Assert.NotNull(invite);
        using HttpResponseMessage join = await guest.PostAsJsonAsync(
            $"/api/scene-instances/{instance.Id}/join", new SceneJoinRequest(invite.Code));
        Assert.Equal(HttpStatusCode.OK, join.StatusCode);

        using HttpResponseMessage stop = await guest.PostAsync($"/api/runs/{instance.RunId}/stop", null);
        Assert.Equal(HttpStatusCode.NoContent, stop.StatusCode);

        // 实例没了：创建者那边也取不到端点。
        using HttpResponseMessage endpoints = await owner.GetAsync($"/api/runs/{instance.RunId}/endpoints");
        Assert.Equal(HttpStatusCode.NotFound, endpoints.StatusCode);
    }

    private async Task<SceneInstanceDto> CreateSharedInstanceAsync(HttpClient owner)
    {
        using HttpResponseMessage sceneResponse = await owner.PostAsJsonAsync("/api/scenes", new SceneSaveRequest(
            "共享场景", Devices: [new SceneDeviceItemDto("Fan", 1)]));
        Assert.Equal(HttpStatusCode.Created, sceneResponse.StatusCode);
        SceneDto? scene = await sceneResponse.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);

        using HttpResponseMessage instanceResponse = await owner.PostAsJsonAsync(
            $"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest("共享实例", SceneInstanceMode.Shared));
        Assert.Equal(HttpStatusCode.Created, instanceResponse.StatusCode);
        string body = await instanceResponse.Content.ReadAsStringAsync();
        SceneInstanceDto? instance = JsonSerializer.Deserialize<SceneInstanceDto>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(instance);
        Assert.True(instance.Mode == "Shared", $"实例模式不对：{body}");
        return instance;
    }
}
