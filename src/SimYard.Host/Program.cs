using System.Net;
using SimYard.Host.Api;
using SimYard.Host.Contracts;
using SimYard.Host.Hubs;
using SimYard.Host.Simulation;
using SimYard.Protocols.Mqtt;

if (ConsoleSimulation.IsRequested(args))
{
    await ConsoleSimulation.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();
builder.Services.AddEndpointsApiExplorer();

// 平台共用一个 MQTT Broker：隔离靠凭据与主题前缀，不靠端口。
var brokerOptions = new MqttBrokerOptions
{
    Port = builder.Configuration.GetValue<int?>("Mqtt:Port") ?? 1883,
    BoundAddress = IPAddress.Any,
};
builder.Services.AddSingleton(serviceProvider =>
{
    var broker = new MqttBroker(brokerOptions);
    broker.StartAsync().GetAwaiter().GetResult();
    return broker;
});

builder.Services.AddSingleton<PortPool>();
builder.Services.AddSingleton<RunManager>();

var app = builder.Build();

// 退出时停掉 Broker。
app.Lifetime.ApplicationStopping.Register(() =>
{
    var broker = app.Services.GetRequiredService<MqttBroker>();
    broker.StopAsync().GetAwaiter().GetResult();
});

// M0 期间只有骨架路由，M1 起按 docs/02-架构设计.md §7.1 补全。
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.MapRunEndpoints();

app.MapHub<RunHub>("/hubs/run");

app.Run();

/// <summary>供集成测试引用的入口标记。</summary>
public partial class Program;
