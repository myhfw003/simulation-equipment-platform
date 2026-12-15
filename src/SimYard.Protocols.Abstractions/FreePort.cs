using System.Net;
using System.Net.Sockets;

namespace SimYard.Protocols.Abstractions;

/// <summary>端口辅助。</summary>
public static class FreePort
{
    /// <summary>
    /// 找一个空闲端口并返回它。
    /// </summary>
    /// <remarks>
    /// <para>做法是随机挑一个端口尝试绑定，绑上就说明它空闲，随即释放。</para>
    /// <para>不用「绑端口 0 让系统分配」：那样每次拿到的往往是同一个端口，
    /// 并行启动多个实例时它们会撞在一起。随机挑选加上绑定失败重试更稳。</para>
    /// </remarks>
    public static int Allocate() => Allocate(IPAddress.Any);

    /// <summary>只在目标监听地址上分配，避免回环实例临时监听其它网卡。</summary>
    public static int Allocate(IPAddress address)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var candidate = Random.Shared.Next(20000, 60000);

            try
            {
                using var probe = new TcpListener(address, candidate);
                probe.Start();
                probe.Stop();
                return candidate;
            }
            catch (SocketException)
            {
                // 端口被占，换一个再试。
            }
        }

        // 极端情况下退回系统分配。
        var listener = new TcpListener(address, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }
}
