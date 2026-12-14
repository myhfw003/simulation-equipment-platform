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
    public PortPool(int start = 1502, int end = 1699)
    {
        if (start > end)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "端口池起始端口不能大于结束端口");
        }

        _start = start;
        _end = end;
    }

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
    public bool TryAllocate(out int port)
    {
        lock (_gate)
        {
            for (var candidate = _start; candidate <= _end; candidate++)
            {
                if (_used.Add(candidate))
                {
                    port = candidate;
                    return true;
                }
            }
        }

        port = 0;
        return false;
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
