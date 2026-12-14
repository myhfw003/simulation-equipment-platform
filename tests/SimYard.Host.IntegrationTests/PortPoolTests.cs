using System.Net;
using System.Net.Sockets;
using SimYard.Host.Simulation;

namespace SimYard.Host.IntegrationTests;

/// <summary>端口池的行为。</summary>
public sealed class PortPoolTests
{
    [Fact]
    public void 分配时跳过已被其它进程占用的端口()
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();

        var taken = ((IPEndPoint)occupied.LocalEndpoint).Port;
        var pool = new PortPool(taken, taken + 5);

        Assert.True(pool.TryAllocate(out var allocated));
        Assert.NotEqual(taken, allocated);
    }

    [Fact]
    public void 归还的端口可以再次分配()
    {
        var start = 20000 + Random.Shared.Next(0, 20000);
        var pool = new PortPool(start, start);

        Assert.True(pool.TryAllocate(out var first));
        Assert.Equal(start, first);

        // 同一个池里，一个端口不能同时给两个实例。
        Assert.False(pool.TryAllocate(out _));

        pool.Release(first);
        Assert.True(pool.TryAllocate(out var again));
        Assert.Equal(start, again);
    }

    [Fact]
    public void 端口池耗尽时返回失败()
    {
        var start = 30000 + Random.Shared.Next(0, 10000);
        var pool = new PortPool(start, start);

        Assert.True(pool.TryAllocate(out _));
        Assert.False(pool.TryAllocate(out _));
    }
}
