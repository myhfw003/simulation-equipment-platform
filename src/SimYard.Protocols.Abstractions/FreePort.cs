using System.Net;
using System.Net.Sockets;

namespace SimYard.Protocols.Abstractions;

/// <summary>端口辅助。</summary>
public static class FreePort
{
    /// <summary>
    /// 让系统分配一个空闲端口并返回它。
    /// </summary>
    /// <remarks>
    /// 做法是先绑定端口 0 拿到端口号再释放。存在极小的竞争窗口，
    /// 仅用于测试与「未指定端口」的部署场景；正式分配走端口池。
    /// </remarks>
    public static int Allocate()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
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
