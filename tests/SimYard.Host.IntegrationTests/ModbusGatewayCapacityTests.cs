using System.Net;
using System.Net.Sockets;
using SimYard.Host.Simulation;

namespace SimYard.Host.IntegrationTests;

/// <summary>网关端口容量：每个端口最多 247 个站号，满后顺延到下个端口。</summary>
public sealed class ModbusGatewayCapacityTests
{
    [Fact]
    public async Task 单端口容量247_站号从1排到247_满了顺延下个端口()
    {
        int basePort = FindFreePort();
        await using ModbusGateway gateway = new(basePort, basePort + 1, IPAddress.Loopback);
        Assert.Equal(494, gateway.Capacity);

        HashSet<int> units = [];
        for (int i = 1; i <= 247; i++)
        {
            Assert.True(gateway.TryReserve($"run-{i}", out int port, out int unitId));
            Assert.Equal(basePort, port);
            Assert.Equal(i, unitId);
            Assert.True(units.Add(unitId));
        }

        // 第 248 个实例落到下一个端口，站号重新从 1 开始。
        Assert.True(gateway.TryReserve("run-248", out int nextPort, out int nextUnit));
        Assert.Equal(basePort + 1, nextPort);
        Assert.Equal(1, nextUnit);
        Assert.Equal(248, gateway.ReservedCount);
        Assert.Equal(2, gateway.ListeningPortCount);
    }

    private static int FindFreePort()
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            if (port > 0 && port < 65000)
            {
                return port;
            }
        }

        throw new InvalidOperationException("找不到空闲端口。");
    }
}
