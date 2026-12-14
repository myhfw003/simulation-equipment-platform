using SimYard.Host.Contracts;
using SimYard.Host.Hubs;
using SimYard.Host.Simulation;

if (ConsoleSimulation.IsRequested(args))
{
    await ConsoleSimulation.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();
builder.Services.AddEndpointsApiExplorer();

var app = builder.Build();

// M0 期间只有骨架路由，M1 起按 docs/02-架构设计.md §7.1 补全。
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.MapGet("/api/runs", () => Results.Ok(Array.Empty<RunSummary>()));

app.MapHub<RunHub>("/hubs/run");

app.Run();

/// <summary>供集成测试引用的入口标记。</summary>
public partial class Program;
