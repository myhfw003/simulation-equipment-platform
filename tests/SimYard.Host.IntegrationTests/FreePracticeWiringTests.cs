using System.Net;
using System.Net.Http.Json;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 自由练习实例（不属于任何课次）的点表与端点。
/// </summary>
/// <remarks>
/// 学生自己开的练习实例同样要能接线采集：点表、端点与凭据都只给归属者，
/// 但不能因为「不是课次」就不给——那样自由练习只能看网页上的值。
/// </remarks>
public sealed class FreePracticeWiringTests : IClassFixture<TestHostFactory>
{
    private readonly TestHostFactory _factory;

    public FreePracticeWiringTests(TestHostFactory factory) => _factory = factory;

    [Fact]
    public async Task 归属者能取到自由练习实例的点表与端点()
    {
        string userName = await _factory.ImportStudentAsync("练习的同学");
        using var client = await _factory.LoginAsync(userName, "student123");

        var created = await client.PostAsJsonAsync("/api/runs", new { name = "自由练习" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        // 点表：没有课次，但映射照常给出。
        var sheet = await client.GetFromJsonAsync<WiringSheet>($"/api/runs/{detail.Id}/wiring");
        Assert.NotNull(sheet);
        Assert.Null(sheet.LessonId);
        Assert.NotEmpty(sheet.Rows);

        // 端点：Modbus 与 MQTT 的地址、端口与主题前缀。
        var endpoints = await client.GetFromJsonAsync<RunEndpointsDto>($"/api/runs/{detail.Id}/endpoints");
        Assert.NotNull(endpoints);
        Assert.InRange(endpoints.Port, _factory.ModbusPortStart, _factory.ModbusPortStart + 99);
        Assert.False(string.IsNullOrWhiteSpace(endpoints.MqttTopicPrefix));

        await client.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }

    [Fact]
    public async Task 别人的自由练习实例拿不到点表()
    {
        string owner = await _factory.ImportStudentAsync("实例主人");
        string other = await _factory.ImportStudentAsync("另一人");
        using var ownerClient = await _factory.LoginAsync(owner, "student123");
        using var otherClient = await _factory.LoginAsync(other, "student123");

        var created = await ownerClient.PostAsJsonAsync("/api/runs", new { name = "别人的练习" });
        var detail = await created.Content.ReadFromJsonAsync<RunDetail>();
        Assert.NotNull(detail);

        var wiring = await otherClient.GetAsync($"/api/runs/{detail.Id}/wiring");
        Assert.Equal(HttpStatusCode.Forbidden, wiring.StatusCode);

        var endpoints = await otherClient.GetAsync($"/api/runs/{detail.Id}/endpoints");
        Assert.Equal(HttpStatusCode.Forbidden, endpoints.StatusCode);

        await ownerClient.PostAsync($"/api/runs/{detail.Id}/stop", null);
    }
}
