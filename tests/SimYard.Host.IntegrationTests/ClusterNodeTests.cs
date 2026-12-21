using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>多节点打底：节点号写入实例 Id、节点信息接口返回容量。</summary>
public sealed class ClusterNodeTests
{
    private sealed class NodeFactory(int nodeId) : TestHostFactory(new Dictionary<string, string?>
    {
        ["Cluster:NodeId"] = nodeId.ToString(),
        ["Cluster:PublicUrl"] = $"http://node{nodeId}.example.test",
    });

    [Fact]
    public async Task 节点号写入实例Id_节点信息返回节点号与容量()
    {
        using var factory = new NodeFactory(3);
        string userName = await factory.ImportStudentAsync("节点同学");
        using HttpClient user = await factory.LoginAsync(userName, "student123");
        RunDetail run = await factory.CreateRunAsync(user, "节点实例");

        Assert.StartsWith("run-n3-", run.Id, StringComparison.Ordinal);
        Assert.Equal(15, run.Id.Length);

        NodeInfoDto? info = await user.GetFromJsonAsync<NodeInfoDto>("/api/cluster/node");
        Assert.NotNull(info);
        Assert.Equal(3, info!.NodeId);
        Assert.Equal("http://node3.example.test", info.PublicUrl);
        Assert.Equal(1, info.PublishedInstances);
        Assert.Equal(20, info.ModbusPortCount);
        Assert.Equal(20 * 247, info.ModbusCapacity);
        Assert.Equal(1000, info.MaxTotalRuns);
    }

    [Fact]
    public async Task 未配置节点号_实例Id不带节点段()
    {
        using var factory = new TestHostFactory();
        string userName = await factory.ImportStudentAsync("单节点同学");
        using HttpClient user = await factory.LoginAsync(userName, "student123");
        RunDetail run = await factory.CreateRunAsync(user, "单节点实例");

        Assert.StartsWith("run-", run.Id, StringComparison.Ordinal);
        Assert.False(run.Id.StartsWith("run-n", StringComparison.Ordinal));
        NodeInfoDto? info = await user.GetFromJsonAsync<NodeInfoDto>("/api/cluster/node");
        Assert.NotNull(info);
        Assert.Equal(0, info!.NodeId);
    }

    [Fact]
    public async Task 实例详情与连接信息带节点号_节点信息列出对端()
    {
        using var factory = new NodeFactory(4);
        string userName = await factory.ImportStudentAsync("节点详情同学");
        using HttpClient user = await factory.LoginAsync(userName, "student123");
        RunDetail run = await factory.CreateRunAsync(user, "节点详情实例");
        Assert.Equal(4, run.NodeId);

        ConnectionInfoDto? info = await user.GetFromJsonAsync<ConnectionInfoDto>($"/api/runs/{run.Id}/connection-info");
        Assert.NotNull(info);
        Assert.Equal(4, info!.NodeId);

        NodeInfoDto? node = await user.GetFromJsonAsync<NodeInfoDto>("/api/cluster/node");
        Assert.NotNull(node);
        Assert.NotNull(node!.Peers);
    }
}
