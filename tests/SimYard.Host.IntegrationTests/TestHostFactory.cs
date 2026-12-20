using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 测试宿主。每个实例一个独立的 SQLite 文件与随机端口，环境设为 Production
/// （使用真实认证与测试专用初始账号）。
/// </summary>
public class TestHostFactory : WebApplicationFactory<Program>
{
    /// <summary>初始管理员密码。</summary>
    public const string AdminPassword = "测试管理员口令-2026";

    /// <summary>每个用户同时可开的运行实例数。测试里固定住，免得默认值一改配额用例就失效。</summary>
    public const int MaxRunsPerUser = 5;

    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"simyard-test-{Guid.NewGuid():N}.db");

    // 并行运行的测试各自用一段不同的 Modbus 网关端口（每段 20 个端口 × 247 站号），避免互相抢端口。
    // 静态计数器保证同一进程内各测试类的端口段不重叠。
    private static int _nextPortBase = Random.Shared.Next(10000, 14000);

    private readonly int _modbusPortStart = Interlocked.Add(ref _nextPortBase, 20);

    private readonly IReadOnlyDictionary<string, string?> _extraConfiguration;

    /// <summary>标准测试宿主。</summary>
    public TestHostFactory() : this(new Dictionary<string, string?>())
    {
    }

    /// <summary>带额外配置项的测试宿主（如 Demo:Enabled）。</summary>
    internal TestHostFactory(IReadOnlyDictionary<string, string?> extraConfiguration)
    {
        _extraConfiguration = extraConfiguration;
    }

    public int ModbusPortStart => _modbusPortStart;

    /// <summary>激活后多久没连接就自动撤销。默认两小时。</summary>
    protected virtual int ActivationTimeoutMinutes => 120;

    /// <summary>本次宿主使用的数据库文件路径。释放时删掉它。</summary>
    protected virtual string DatabasePath => _databasePath;

    /// <summary>释放宿主并删掉临时库文件。</summary>
    /// <remarks>
    /// 每次宿主建一个独立库文件，跑完不删的话，一次完整测试套件会在临时目录里
    /// 堆出上千个库文件——既占地方，也没人知道那些是干什么的。
    /// </remarks>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            TempDatabase.Remove(DatabasePath);
        }
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["Logging:LogLevel:Default"] = "Warning",
                ["Mqtt:Port"] = "0",
                ["Mqtt:BindAddress"] = "127.0.0.1",
                ["Modbus:BindAddress"] = "127.0.0.1",
                ["SimYard:PublicHost"] = "classroom.example.test",
                ["Mqtt:PublicHost"] = "broker.example.test",
                ["Database:Provider"] = "Sqlite",
                ["Database:AdminPassword"] = AdminPassword,
                ["ConnectionStrings:SimYard"] = $"Data Source={_databasePath};Pooling=False",
                ["Modbus:PortStart"] = _modbusPortStart.ToString(),
                ["Modbus:PortEnd"] = (_modbusPortStart + 19).ToString(),
                ["Modbus:ActivationTimeoutMinutes"] = ActivationTimeoutMinutes.ToString(),
                ["Modbus:ActivationCheckSeconds"] = "1",
                // 固定每人同时可开的实例数，配额相关的测试才不受默认值变动影响。
                ["Runs:MaxPerUser"] = MaxRunsPerUser.ToString(),
            };
            foreach ((string key, string? value) in _extraConfiguration)
            {
                settings[key] = value;
            }

            configuration.AddInMemoryCollection(settings);
        });
    }

    /// <summary>登录并返回一个带 Cookie 的客户端。</summary>
    public async Task<HttpClient> LoginAsync(string userName, string password)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false,
            AllowAutoRedirect = false,
        });

        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(userName, password));
        response.EnsureSuccessStatusCode();

        var cookie = response.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    /// <summary>尝试登录并返回响应。登录失败也是要断言的结果，所以这里不抛异常。</summary>
    public async Task<HttpResponseMessage> TryLoginAsync(string userName, string password)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false,
            AllowAutoRedirect = false,
        });

        return await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(userName, password));
    }

    /// <summary>登录并返回会话 Cookie。给 SignalR 客户端用：它不走 HttpClient 的 Cookie 容器。</summary>
    public async Task<string> LoginCookieAsync(string userName, string password)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false,
            AllowAutoRedirect = false,
        });

        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(userName, password));
        response.EnsureSuccessStatusCode();
        return response.Headers.GetValues("Set-Cookie").First().Split(';')[0];
    }

    /// <summary>
    /// 建一个场景并展开成运行实例，返回实例详情。
    /// </summary>
    /// <param name="client">已登录的客户端。</param>
    /// <param name="name">实例名称。</param>
    /// <param name="devices">场景的设备清单。留空用一支温湿度变送器。</param>
    /// <remarks>
    /// 主线只有一条：建场景 → 开实例。测试里的「建一个实例」也走这条路，
    /// 免得测试与实际用法两套。
    /// </remarks>
    public async Task<RunDetail> CreateRunAsync(
        HttpClient client,
        string name = "测试实例",
        IReadOnlyList<SceneDeviceItemDto>? devices = null)
    {
        using HttpResponseMessage instanceResponse = await ExpandSceneAsync(client, name, devices);
        instanceResponse.EnsureSuccessStatusCode();
        SceneInstanceDto? instance = await instanceResponse.Content.ReadFromJsonAsync<SceneInstanceDto>();
        Assert.NotNull(instance);

        RunDetail? detail = await client.GetFromJsonAsync<RunDetail>($"/api/runs/{instance.RunId}");
        Assert.NotNull(detail);
        return detail;
    }

    /// <summary>
    /// 建一个场景并展开成实例，返回展开接口的响应。
    /// </summary>
    /// <remarks>
    /// 配额这类「要断言失败」的用例用它：失败也带出状态码。
    /// </remarks>
    public async Task<HttpResponseMessage> ExpandSceneAsync(
        HttpClient client,
        string name = "测试实例",
        IReadOnlyList<SceneDeviceItemDto>? devices = null)
    {
        using HttpResponseMessage sceneResponse = await client.PostAsJsonAsync(
            "/api/scenes",
            new SceneSaveRequest(
                name,
                Devices: devices ?? [new SceneDeviceItemDto("TempHumiditySensor", 1)]));
        sceneResponse.EnsureSuccessStatusCode();
        SceneDto? scene = await sceneResponse.Content.ReadFromJsonAsync<SceneDto>();
        Assert.NotNull(scene);

        return await client.PostAsJsonAsync($"/api/scenes/{scene.Id}/instances", new InstantiateSceneRequest(name));
    }

    /// <summary>以管理员身份导入一个学生账号，返回登录名。</summary>
    public Task<string> ImportStudentAsync(string displayName = "学生", string password = "student123") =>
        ImportUserAsync(displayName, password, "student");

    /// <summary>以管理员身份导入一个指定角色的账号，返回登录名。</summary>
    public async Task<string> ImportUserAsync(string displayName, string password, string role)
    {
        using var admin = await LoginAsync("admin", AdminPassword);
        var userName = $"u-{Guid.NewGuid():N}";

        var csv = $"用户名,显示名,初始密码,角色\n{userName},{displayName},{password},{role}\n";
        var response = await admin.PostAsync("/api/admin/users/import", new StringContent(csv));
        response.EnsureSuccessStatusCode();

        return userName;
    }
}
