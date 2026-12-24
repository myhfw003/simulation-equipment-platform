using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 启动期的两个易错点：SQLite 库目录不存在时自建，以及端口被占用时给出能照着改的提示。
/// </summary>
public sealed class StartupResilienceTests
{
    [Fact]
    public async Task SQLite_库目录不存在时自动创建并能登录()
    {
        string root = Path.Combine(Path.GetTempPath(), "simyard-boot-" + Guid.NewGuid().ToString("N"));
        string dataDirectory = Path.Combine(root, "nested", "data");
        string dbPath = Path.Combine(dataDirectory, "simyard.db");
        Assert.False(Directory.Exists(dataDirectory));

        using WebApplicationFactory<Program> host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:Provider"] = "Sqlite",
                    ["ConnectionStrings:SimYard"] = $"Data Source={dbPath}",
                    ["Database:AdminPassword"] = TestHostFactory.AdminPassword,
                })));

        using HttpClient client = host.CreateClient();

        // 目录自建，库也就建起来了，登录可用。
        Assert.True(Directory.Exists(dataDirectory));
        using HttpResponseMessage login = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("admin", TestHostFactory.AdminPassword));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        Directory.Delete(root, true);
    }

    [Fact]
    public void 端口占用的异常能识别并给出可读提示()
    {
        SocketException socketConflict = new((int)SocketError.AddressAlreadyInUse);
        Assert.True(StartupDiagnostics.IsPortConflict(socketConflict));

        IOException ioConflict = new("Failed to bind to address: address already in use");
        Assert.True(StartupDiagnostics.IsPortConflict(ioConflict));

        AggregateException wrapped = new(new SocketException((int)SocketError.AddressAlreadyInUse));
        Assert.True(StartupDiagnostics.IsPortConflict(wrapped));

        Assert.False(StartupDiagnostics.IsPortConflict(new InvalidOperationException("别的毛病")));
        Assert.Contains("端口", StartupDiagnostics.PortConflictMessage);
        Assert.Contains("Modbus:PortStart", StartupDiagnostics.PortConflictMessage);
        Assert.Contains("Mqtt:Port", StartupDiagnostics.PortConflictMessage);
    }
}
