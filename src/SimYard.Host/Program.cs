using System.Net;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using SimYard.Host.Api;
using SimYard.Host.Contracts;
using SimYard.Host.Hubs;
using SimYard.Host.Simulation;
using SimYard.Protocols.Mqtt;
using SimYard.Storage;

if (ConsoleSimulation.IsRequested(args))
{
    await ConsoleSimulation.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);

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

builder.Services.AddSignalR();
builder.Services.AddEndpointsApiExplorer();

// 配置在服务解析时才读：顶层直接读 builder.Configuration 会漏掉宿主启动后
// 才追加的配置源（集成测试就是通过 ConfigureAppConfiguration 注入的）。
builder.Services.AddSingleton(serviceProvider =>
{
    var configuration = serviceProvider.GetRequiredService<IConfiguration>();
    var options = new MqttBrokerOptions
    {
        Port = configuration.GetValue<int?>("Mqtt:Port") ?? 1883,
        BoundAddress = IPAddress.Any,
    };

    var broker = new MqttBroker(options);
    broker.StartAsync().GetAwaiter().GetResult();
    return broker;
});

// Modbus 端口池。端口范围可配置，便于在测试或多实例部署中避开冲突。
builder.Services.AddSingleton(serviceProvider =>
{
    var configuration = serviceProvider.GetRequiredService<IConfiguration>();
    return new PortPool(
        configuration.GetValue<int?>("Modbus:PortStart") ?? 1502,
        configuration.GetValue<int?>("Modbus:PortEnd") ?? 1699);
});
builder.Services.AddSingleton(serviceProvider => new RunManager(
    serviceProvider.GetRequiredService<MqttBroker>(),
    serviceProvider.GetRequiredService<IServiceScopeFactory>())
{
    ActivationTimeoutMinutes = builder.Configuration.GetValue<int?>("Modbus:ActivationTimeoutMinutes") ?? 120,
    ActivationCheckSeconds = builder.Configuration.GetValue<int?>("Modbus:ActivationCheckSeconds") ?? 30,
});

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

// 退出时停掉 Broker。
app.Lifetime.ApplicationStopping.Register(() =>
{
    var broker = app.Services.GetRequiredService<MqttBroker>();
    broker.StopAsync().GetAwaiter().GetResult();
});

// 建库并准备初始账号。
await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await database.Database.MigrateAsync();

    await SeedAdminAsync(scope.ServiceProvider, builder.Configuration);
}

// M0 期间只有骨架路由，M1 起按 docs/02-架构设计.md §7.1 补全。
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.MapAuthEndpoints();
app.MapSceneTemplateEndpoints();
app.MapRunEndpoints();

app.MapHub<RunHub>("/hubs/run");

app.Run();

// 第一个管理员账号。
static async Task SeedAdminAsync(IServiceProvider services, IConfiguration configuration)
{
    var accounts = services.GetRequiredService<AccountService>();
    if (await accounts.CountAsync() > 0)
    {
        return;
    }

    var password = configuration["Database:AdminPassword"] ?? "admin123";
    await accounts.CreateAsync("admin", "平台管理员", password, UserRole.Admin, "初始化");

    Console.WriteLine("已创建初始管理员账号：admin");
    Console.WriteLine(configuration["Database:AdminPassword"] is null
        ? "初始密码是默认的 admin123，请立即用配置项 Database:AdminPassword 覆盖并重启。"
        : "初始密码来自配置项 Database:AdminPassword。");
}

/// <summary>供集成测试引用的入口标记。</summary>
public partial class Program;
