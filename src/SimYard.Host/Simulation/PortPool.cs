using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace SimYard.Host.Simulation;

/// <summary>
/// Modbus TCP 端口池。端口是稀缺资源：范围有限，实例多了必然耗尽。
/// </summary>
public sealed class PortPool
{
    private readonly int _start;
    private readonly int _end;
    private readonly HashSet<int> _used = [];
    private readonly object _gate = new();

    /// <summary>创建端口池，范围为 [start, end]。</summary>
    public PortPool(int start = 1502, int end = 1699, IPAddress? boundAddress = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(start, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, IPEndPoint.MaxPort);
        if (start > end)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "端口池起始端口不能大于结束端口");
        }

        _start = start;
        _end = end;
        BoundAddress = boundAddress ?? IPAddress.Loopback;
    }

    /// <summary>探测和正式监听必须使用同一地址。</summary>
    public IPAddress BoundAddress { get; }

    /// <summary>已分配的端口数。</summary>
    public int UsedCount
    {
        get
        {
            lock (_gate)
            {
                return _used.Count;
            }
        }
    }

    /// <summary>尝试分配一个端口。端口池耗尽时返回 false。</summary>
    /// <remarks>
    /// 分配前会真正试绑一下：这个端口有可能被本机其它进程占着，
    /// 只是在池子里没被记过账。只记账不探测的话，等真正监听时才会炸。
    /// </remarks>
    public bool TryAllocate(out int port)
    {
        lock (_gate)
        {
            int count = _end - _start + 1;
            int offset = RandomNumberGenerator.GetInt32(count);
            for (int i = 0; i < count; i++)
            {
                int candidate = _start + ((offset + i) % count);
                if (_used.Contains(candidate) || !IsFree(candidate))
                {
                    continue;
                }

                _used.Add(candidate);
                port = candidate;
                return true;
            }
        }

        port = 0;
        return false;
    }

    /// <summary>端口是否空闲。探一下就释放，探测与真正绑定之间仍有极小的竞争窗口。</summary>
    private bool IsFree(int port)
    {
        try
        {
            var probe = new TcpListener(BoundAddress, port);
            probe.Start();
            probe.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>归还端口。</summary>
    public void Release(int port)
    {
        lock (_gate)
        {
            _used.Remove(port);
        }
    }
}
