using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using SimYard.Host;
using SimYard.Host.Api;
using SimYard.Host.Contracts;
using SimYard.Host.Devices;
using SimYard.Host.Middleware;
using SimYard.Host.Scenes;
using SimYard.Host.Hubs;
using SimYard.Host.Simulation;
using SimYard.Protocols.Mqtt;
using SimYard.Scenes;
using SimYard.Storage;

if (ConsoleSimulation.IsRequested(args))
{
    await ConsoleSimulation.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
{
    builder.WebHost.UseUrls("http://127.0.0.1:8080");
}

// provider 在注册时就要定下来（迁移按 provider 生成），连接串在服务解析时才读。
var databaseProvider = builder.Configuration["Database:Provider"] ?? "Sqlite";
var usePostgreSql = new DatabaseOptions { Provider = databaseProvider }.UsePostgreSql;

builder.Services.AddSimYardStorage(usePostgreSql);

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "simyard.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnValidatePrincipal = AuthApi.ValidateSessionAsync;

        // API 要的是状态码，不是登录页跳转。
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };

        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization();

// 读请求体时不区分大小写：前端发 camelCase，.NET 客户端默认发 PascalCase，
// 两种都得能绑上，否则 Mode 之类的可选参数会静默变成默认值。
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.PropertyNameCaseInsensitive = true);

builder.Services.AddSignalR();
builder.Services.AddEndpointsApiExplorer();

// 配置在服务解析时才读，以便测试宿主注入独立的回环地址和端口段。
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(services =>
{
    IConfiguration config = services.GetRequiredService<IConfiguration>();
    return new MqttBroker(new MqttBrokerOptions
    {
        Port = config.GetValue<int?>("Mqtt:Port") ?? 1883,
        BoundAddress = BindAddress(config, "Mqtt"),
    });
});

// Modbus 网关端口：默认 1502–1699 共 198 个端口 × 247 站号，容量约 4.9 万个实例槽位。
builder.Services.AddSingleton(services =>
{
    IConfiguration config = services.GetRequiredService<IConfiguration>();
    return new ModbusGateway(
        config.GetValue<int?>("Modbus:PortStart") ?? 1502,
        config.GetValue<int?>("Modbus:PortEnd") ?? 1699,
        BindAddress(config, "Modbus"));
});
// 设备侧 MQTT 连接方式：默认每实例一条连接（Mqtt:Transport=ClientSingle / ClientPerDevice / ServerInject）。
builder.Services.AddSingleton(services =>
{
    IConfiguration config = services.GetRequiredService<IConfiguration>();
    MqttAdapterOptions options = config.GetSection("Mqtt").Get<MqttAdapterOptions>() ?? new MqttAdapterOptions();
    if (string.IsNullOrEmpty(config["Mqtt:Transport"]))
    {
        options = options with { Transport = MqttDeviceTransport.ClientSingle };
    }

    return options.Transport == MqttDeviceTransport.ServerInject
        ? options with { Injector = services.GetRequiredService<MqttBroker>() }
        : options;
});
builder.Services.AddSingleton(services => new SimulationScheduler(services.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(services =>
{
    IConfiguration config = services.GetRequiredService<IConfiguration>();
    return new RunManager(
        services.GetRequiredService<MqttBroker>(),
        services.GetRequiredService<IServiceScopeFactory>(),
        services.GetRequiredService<ModbusGateway>(),
        services.GetRequiredService<SimulationScheduler>(),
        services.GetRequiredService<MqttAdapterOptions>(),
        services.GetRequiredService<ILogger<RunManager>>(),
        services.GetRequiredService<TimeProvider>())
    {
        ModbusPublicHost = PublicHost(config, "Modbus"),
        MqttPublicHost = PublicHost(config, "Mqtt"),
        NodeId = config.GetValue<int?>("Cluster:NodeId") ?? 0,
        PublicApiUrl = config["Cluster:PublicUrl"] ?? string.Empty,
        // 受信任网段：配置里写的那些，加上对外地址所在的 /24。
        // 网段写错要在启动时就炸，不能等到课堂上连不上才发现。
        Trusted = TrustedNetworks.FromConfiguration(
            (config["Modbus:TrustedCidrs"] ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            PublicHost(config, "Modbus")),
        // 配额：0 表示不限。总上限按人数与节点算（见 docs/20 §4.5）。
        MaxRunsPerUser = config.GetValue<int?>("Runs:MaxPerUser") ?? 20,
        MaxTotalRuns = config.GetValue<int?>("Runs:MaxTotal") ?? 1000,
        MaxDurationMinutes = config.GetValue<int?>("Runs:MaxDurationMinutes") ?? 240,
        StaffMaxDurationMinutes = config.GetValue<int?>("Runs:StaffMaxDurationMinutes") ?? 0,
        ActivationTimeoutMinutes = config.GetValue<int?>("Modbus:ActivationTimeoutMinutes") ?? 120,
        ActivationCheckSeconds = config.GetValue<int?>("Modbus:ActivationCheckSeconds") ?? 30,
        HistoryCapacitySeconds = config.GetValue<int?>("Runs:HistorySeconds") ?? RunHistory.DefaultCapacitySeconds,
        HistoryBudgetMegabytes = config.GetValue<int?>("Runs:HistoryBudgetMB") ?? 512,
    };
});
// 声明式恢复：用场景展开的同一套路径重建，保留原名称与归属，仿真从起点重跑。
builder.Services.AddHostedService(services =>
{
    RunManager manager = services.GetRequiredService<RunManager>();
    manager.Declarations ??= services.GetRequiredService<RunDeclarationStore>();
    manager.DeclarationRestorer ??= async (row, token) =>
    {
        using IServiceScope scope = services.CreateScope();
        SceneService sceneService = scope.ServiceProvider.GetRequiredService<SceneService>();
        return await sceneService.RestoreFromDeclarationAsync(row, token);
    };
    return manager;
});

// 实时推送：订阅中的实例才挂引擎事件，没有订阅者时没有推送开销。
builder.Services.AddSingleton<RunBroadcaster>();

// 登录限流：失败太多次锁一会儿，防在线撞库。阈值 0 表示不启用。
builder.Services.AddSingleton(services =>
{
    IConfiguration config = services.GetRequiredService<IConfiguration>();
    return new LoginThrottle(
        config.GetValue("Security:LoginMaxAttempts", LoginThrottle.DefaultMaxAttempts),
        config.GetValue("Security:LoginWindowSeconds", LoginThrottle.DefaultWindowSeconds),
        config.GetValue("Security:LoginLockoutSeconds", LoginThrottle.DefaultLockoutSeconds));
});

// 设备库：把「类型 × 数量」展开成一批具体的设备。
builder.Services.AddScoped<DeviceLibraryService>();
builder.Services.AddScoped<DeviceDistributionService>();
builder.Services.AddScoped<DeviceGroupService>();
builder.Services.AddScoped<DevicePointTableService>();
builder.Services.AddScoped<ConnectionGuideService>();

// 场景：过程底座加若干种设备，展开成可连接的运行实例。
builder.Services.AddScoped<SceneService>();
builder.Services.AddSingleton<RunDeclarationStore>();
builder.Services.AddSingleton(services =>
{
    IConfiguration config = services.GetRequiredService<IConfiguration>();
    List<ClusterPeer> peers = [];
    foreach (string entry in (config["Cluster:Peers"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        // 格式：节点号=URL，如 2=http://10.0.0.12:8080
        int split = entry.IndexOf('=');
        if (split > 0 && int.TryParse(entry[..split], out int peerId) && Uri.TryCreate(entry[(split + 1)..], UriKind.Absolute, out Uri? uri))
        {
            peers.Add(new ClusterPeer(peerId, uri.ToString().TrimEnd('/')));
        }
    }

    return new ClusterOptions(
        config.GetValue<int?>("Cluster:NodeId") ?? 0,
        config["Cluster:PublicUrl"] ?? string.Empty,
        config["Cluster:SharedSecret"] ?? string.Empty,
        peers);
});

// 设备类型元数据：前端画布与参数表单据此渲染，不在前端硬编码设备清单。
builder.Services.AddSingleton(_ => GreenhouseTemplate.CreateBuilder().DescribeTypes());

// 还原代理转来的真实来源 IP：Modbus 按激活时的来源 IP 准入，
// 本机开发服务器代理之后 Host 看到的是回环地址，学生机自己的程序就接不上。
//
// 只信可信代理来源的转发头，默认只有回环。学生机直连服务时来源 IP 本身就是
// 真实地址，转发头被忽略；能从回环发请求的只有本机进程，风险面没有扩大。
// ForwardLimit 取 1：代理把真实 IP 追加在最后，取最右一条，
// 客户端自己塞的前缀伪造值排在左边，不算数。
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);

    // 部署在反向代理后面时，代理的地址要显式登记，否则真实来源 IP 认不出来。
    foreach (string proxy in (builder.Configuration["Web:TrustedProxyAddresses"] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (IPAddress.TryParse(proxy, out IPAddress? address))
        {
            options.KnownProxies.Add(address);
        }
        else
        {
            throw new InvalidOperationException(
                $"Web:TrustedProxyAddresses 里的 {proxy} 不是合法 IP 地址。");
        }
    }
});

var app = builder.Build();
bool hasFrontend = app.Environment.WebRootFileProvider.GetFileInfo("index.html").Exists;

// 安全响应头先挂上：静态资源与首页也要带策略。
app.UseSecurityHeaders();

if (hasFrontend)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

app.UseForwardedHeaders();

app.UseAuthentication();
app.UseAuthorization();

// 建库并准备初始账号。
await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    // SQLite 的库文件所在的目录必须先存在，否则连接会报「unable to open database file」，
    // 报错信息里看不出是目录缺失。systemd 的 StateDirectory 只建到 simyard 这一层，
    // data 子目录要在这里补上。
    if (!usePostgreSql)
    {
        EnsureSqliteDirectory(builder.Configuration);
    }

    // SQLite 用 WAL：读写不互相阻塞，多人同时发布或导入时不会整表锁死。
    if (!usePostgreSql)
    {
        await database.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
    }

    await database.Database.MigrateAsync();

    await AdminBootstrap.InitializeAsync(scope.ServiceProvider, builder.Configuration, app.Environment);
    await DemoAccounts.EnsureAsync(scope.ServiceProvider, builder.Configuration,
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(DemoAccounts)));
}

// 健康检查要能区分「进程活着」和「服务能用」：数据库连不上时返回 503，
// 让 Docker、systemd 或运维脚本知道这个实例暂时不可用。
app.MapGet("/healthz", async (AppDbContext database, CancellationToken cancellationToken) =>
{
    bool databaseReady;
    try
    {
        databaseReady = await database.Database.CanConnectAsync(cancellationToken);
    }
    catch (Exception)
    {
        databaseReady = false;
    }

    return databaseReady
        ? Results.Ok(new { status = "ok", database = "ok" })
        : Results.Json(new { status = "degraded", database = "unreachable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.MapAuthEndpoints();
app.MapRunEndpoints();
app.MapDeviceEndpoints();
app.MapSceneEndpoints();
app.MapConnectionEndpoints();

app.MapHub<RunHub>("/hubs/run");
// 多节点部署：每个节点的实时通道也挂一个带节点号的路径，前端按实例 Id 里的节点号直连归属节点。
app.MapHub<RunHub>("/hubs/run/n{node:int}");

if (hasFrontend)
{
    // 未匹配的服务端路由不能落到 SPA 首页。
    app.MapFallback("/api/{**path}", () => Results.NotFound());
    app.MapFallback("/hubs/{**path}", () => Results.NotFound());
    app.MapFallbackToFile("index.html");
}

try
{
    app.Run();
}
catch (Exception exception) when (StartupDiagnostics.IsPortConflict(exception))
{
    // 端口被占用是最常见的部署问题，给一句能直接照着改的话，别只丢一坨堆栈。
    Console.Error.WriteLine(StartupDiagnostics.PortConflictMessage);
    Environment.Exit(2);
}

static IPAddress BindAddress(IConfiguration config, string protocol)
{
    string address = config[$"{protocol}:BindAddress"] ?? "127.0.0.1";
    if (IPAddress.TryParse(address, out IPAddress? parsed)
        && parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
    {
        return parsed;
    }

    throw new InvalidOperationException($"{protocol}:BindAddress 必须是本机 IPv4 监听地址。");
}

// 公开地址由部署方配置，既不信任请求 Host，也不影响模拟设备连接本机 Broker。
static string PublicHost(IConfiguration config, string protocol)
{
    string host = config[$"{protocol}:PublicHost"] ?? config["SimYard:PublicHost"] ?? "127.0.0.1";
    if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4) || host == "0.0.0.0")
    {
        throw new InvalidOperationException($"{protocol}:PublicHost 必须是可用的主机名或 IPv4 地址。");
    }

    return host;
}

/// <summary>
/// 建出 SQLite 库文件所在的目录。目录已存在时什么都不做。
/// </summary>
/// <param name="configuration">配置。</param>
static void EnsureSqliteDirectory(IConfiguration configuration)
{
    string dataSource = configuration.GetConnectionString("SimYard") ?? "Data Source=simyard.db";
    string? path = null;
    foreach (string part in dataSource.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (part.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase))
        {
            path = part["Data Source=".Length..].Trim();
            break;
        }
    }

    if (string.IsNullOrWhiteSpace(path))
    {
        return;
    }

    string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
    if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
    {
        Directory.CreateDirectory(directory);
    }
}

/// <summary>供集成测试引用的入口标记。</summary>
public partial class Program;
