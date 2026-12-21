using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Host.Contracts;

namespace SimYard.Host.IntegrationTests;

/// <summary>多节点汇总：本节点 + 其它节点的实例列表合并；不可达节点在 errors 里说明。</summary>
public sealed class ClusterAggregateTests
{
    private sealed class NodeFactory(int nodeId, string peers, string secret, string publicUrl) : TestHostFactory(new Dictionary<string, string?>
    {
        ["Cluster:NodeId"] = nodeId.ToString(),
        ["Cluster:Peers"] = peers,
        ["Cluster:SharedSecret"] = secret,
        ["Cluster:PublicUrl"] = publicUrl,
    });

    [Fact]
    public async Task 跨节点汇总_两个节点实例合并_学生只看自己的_不可达节点进errors()
    {
        const string sharedSecret = "cluster-test-secret-2026";
        using var nodeB = new NodeFactory(2, string.Empty, sharedSecret, "http://node2.test");
        await using var peerServer = new PeerServer(nodeB);
        using var nodeA = new NodeFactory(1, $"2={peerServer.Url}", sharedSecret, "http://node1.test");

        string student = await nodeA.ImportStudentAsync("汇总学生");
        // 两节点共用同一个库时账号才相同；测试宿主各自独立建库，这里在 nodeB 上另建同名账号。
        await ImportStudentNamedAsync(nodeB, student, "汇总学生");
        using HttpClient userA = await nodeA.LoginAsync(student, "student123");
        using HttpClient userB = await nodeB.LoginAsync(student, "student123");
        using HttpClient adminA = await nodeA.LoginAsync("admin", TestHostFactory.AdminPassword);

        RunDetail runA = await nodeA.CreateRunAsync(userA, "节点一实例");
        RunDetail runB = await nodeB.CreateRunAsync(userB, "节点二实例");
        Assert.StartsWith("run-n1-", runA.Id, StringComparison.Ordinal);
        Assert.StartsWith("run-n2-", runB.Id, StringComparison.Ordinal);

        ClusterRunsDto? page = await adminA.GetFromJsonAsync<ClusterRunsDto>("/api/runs/cluster");
        Assert.NotNull(page);
        Assert.Equal(1, page!.LocalNodeId);
        Assert.Empty(page.Errors);
        Assert.Contains(page.Items, item => item.RunId == runA.Id && item.NodeId == 1);
        Assert.Contains(page.Items, item => item.RunId == runB.Id && item.NodeId == 2 && item.Name == "节点二实例");

        // 学生只看到自己的实例（两个节点上都是本人开的）。
        ClusterRunsDto? mine = await userA.GetFromJsonAsync<ClusterRunsDto>("/api/runs/cluster");
        Assert.NotNull(mine);
        Assert.All(mine!.Items, item => Assert.Equal(student, item.OwnerId));
        Assert.Contains(mine.Items, item => item.RunId == runB.Id);

        // 另一个学生看不到汇总学生的实例。
        string other = await nodeA.ImportStudentAsync("别的学生");
        using HttpClient otherClient = await nodeA.LoginAsync(other, "student123");
        ClusterRunsDto? otherView = await otherClient.GetFromJsonAsync<ClusterRunsDto>("/api/runs/cluster");
        Assert.NotNull(otherView);
        Assert.DoesNotContain(otherView!.Items, item => item.RunId == runA.Id || item.RunId == runB.Id);
    }

    [Fact]
    public async Task 节点不可达_汇总返回其余节点并把错误放进errors()
    {
        using var node = new NodeFactory(1, "2=http://127.0.0.1:1", "secret", "http://node1.test");
        string student = await node.ImportStudentAsync("断网学生");
        using HttpClient user = await node.LoginAsync(student, "student123");
        RunDetail run = await node.CreateRunAsync(user, "本节点实例");

        ClusterRunsDto? page = await user.GetFromJsonAsync<ClusterRunsDto>("/api/runs/cluster");
        Assert.NotNull(page);
        Assert.Contains(page!.Items, item => item.RunId == run.Id);
        Assert.Single(page.Errors);
        Assert.Equal(2, page.Errors[0].NodeId);
    }

    [Fact]
    public async Task 节点间取数接口_口令不对返回403_对则200()
    {
        using var node = new NodeFactory(1, string.Empty, "right-secret", "http://node1.test");
        using HttpClient client = node.CreateClient();
        using HttpResponseMessage denied = await client.GetAsync("/api/runs/cluster/remote");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        client.DefaultRequestHeaders.Add("X-SimYard-Cluster", "wrong-secret");
        using HttpResponseMessage wrong = await client.GetAsync("/api/runs/cluster/remote");
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);

        client.DefaultRequestHeaders.Remove("X-SimYard-Cluster");
        client.DefaultRequestHeaders.Add("X-SimYard-Cluster", "right-secret");
        using HttpResponseMessage allowed = await client.GetAsync("/api/runs/cluster/remote");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    private static async Task ImportStudentNamedAsync(TestHostFactory factory, string userName, string displayName)
    {
        using HttpClient admin = await factory.LoginAsync("admin", TestHostFactory.AdminPassword);
        string csv = $"用户名,显示名,初始密码,角色\n{userName},{displayName},student123,student\n";
        using HttpResponseMessage response = await admin.PostAsync("/api/admin/users/import", new StringContent(csv));
        response.EnsureSuccessStatusCode();
    }

    /// <summary>用真实 Kestrel 把 <see cref="NodeFactory"/> 的内存 Host 暴露成一个回环端口，供另一节点的 HttpClient 访问（只转发 /api/）。</summary>
    private sealed class PeerServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        public PeerServer(NodeFactory node)
        {
            int port = FreePort();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
            _app = builder.Build();
            _app.Map("/api/{**path}", async context =>
            {
                using HttpMessageHandler handler = node.Server.CreateHandler();
                using var forward = new HttpClient(handler, disposeHandler: false)
                {
                    BaseAddress = node.Server.BaseAddress,
                };
                using HttpRequestMessage request = new(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
                foreach (string header in new[] { "X-SimYard-Cluster", "Cookie" })
                {
                    if (context.Request.Headers.TryGetValue(header, out var value))
                    {
                        request.Headers.TryAddWithoutValidation(header, value.ToString());
                    }
                }

                using HttpResponseMessage response = await forward.SendAsync(request, context.RequestAborted);
                context.Response.StatusCode = (int)response.StatusCode;
                if (response.Content.Headers.ContentType is { } contentType)
                {
                    context.Response.ContentType = contentType.ToString();
                }

                await response.Content.CopyToAsync(context.Response.Body);
            });
            _app.StartAsync().GetAwaiter().GetResult();
            Url = $"http://127.0.0.1:{port}";
        }

        public string Url { get; }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();

        private static int FreePort()
        {
            using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
    }
}
