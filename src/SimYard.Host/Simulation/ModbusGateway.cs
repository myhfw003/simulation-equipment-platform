using System.Net;
using System.Net.Sockets;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;

namespace SimYard.Host.Simulation;

/// <summary>
/// Modbus 网关端口：少数几个共享监听端口，每个端口按站号挂多个实例，一个端口最多 247 个站号（1–247）。
/// 实例创建时预留「端口 + 站号」槽位，激活时把站号挂到这个槽位，撤销就摘掉，槽位留到实例停止再还。
/// 端口在第一次有实例激活时才起监听。
/// </summary>
/// <remarks>
/// 准入（来源 IP）仍由实例判定：网关只按站号把请求路由到实例，
/// 未登记或来源不获准的帧不回任何字节、连接保持（由从站实现）。
/// </remarks>
public sealed class ModbusGateway : IAsyncDisposable
{
    private const int MinPortCount = 1;
    private const int FirstUnitId = 1;
    private const int LastUnitId = 247;
    private const int ReserveSoftMin = 1500;

    private readonly int _portStart;
    private readonly int _portEnd;
    private readonly IPAddress _boundAddress;
    private readonly object _gate = new();
    private readonly Dictionary<int, PortSlot> _ports = [];
    private readonly Dictionary<string, Reservation> _byRun = new(StringComparer.Ordinal);

    public ModbusGateway(int portStart, int portEnd, IPAddress boundAddress)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(portStart, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(portEnd, IPEndPoint.MaxPort);
        if (portStart > portEnd)
        {
            throw new ArgumentOutOfRangeException(nameof(portStart), "端口池起始端口不能大于结束端口");
        }

        _portStart = portStart;
        _portEnd = portEnd;
        _boundAddress = boundAddress;
    }

    /// <summary>网关端口池大小。理论容量 = 端口数 × 247。</summary>
    public int PortCount => _portEnd - _portStart + 1;

    /// <summary>理论实例容量。</summary>
    public int Capacity => PortCount * (LastUnitId - FirstUnitId + 1);

    /// <summary>已预留槽位的实例数。</summary>
    public int ReservedCount
    {
        get
        {
            lock (_gate)
            {
                return _byRun.Count;
            }
        }
    }

    /// <summary>正在监听的端口数。</summary>
    public int ListeningPortCount
    {
        get
        {
            lock (_gate)
            {
                int count = 0;
                foreach (PortSlot slot in _ports.Values)
                {
                    if (slot.Armed)
                    {
                        count++;
                    }
                }

                return count;
            }
        }
    }

    /// <summary>给新实例预留（端口，站号）槽位。站号从 1 起按端口排，满 247 个再开下一个端口。容量用尽返回 false。</summary>
    public bool TryReserve(string runId, out int port, out int unitId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        lock (_gate)
        {
            if (_byRun.ContainsKey(runId))
            {
                throw new InvalidOperationException($"实例 {runId} 已预留过槽位。");
            }

            for (int candidate = _portStart; candidate <= _portEnd; candidate++)
            {
                if (_ports.TryGetValue(candidate, out PortSlot? slot))
                {
                    // 这个端口已经是网关自己的监听端口：直接在同一端口上要下一个空闲站号。
                    if (slot.TryReserve(runId, out unitId))
                    {
                        port = candidate;
                        _byRun[runId] = new Reservation(candidate, unitId);
                        return true;
                    }

                    continue;
                }

                // 该端口已被别的进程占用就跳过，不留给激活时才发现。
                if (!PortSlot.IsFree(candidate))
                {
                    continue;
                }

                var created = new PortSlot(candidate, _boundAddress, id => Resolve(candidate, id));
                if (!created.TryArm())
                {
                    continue;
                }

                if (!created.TryReserve(runId, out unitId))
                {
                    continue;
                }

                port = candidate;
                _ports[candidate] = created;
                _byRun[runId] = new Reservation(candidate, unitId);
                return true;
            }

            port = 0;
            unitId = 0;
            return false;
        }
    }

    /// <summary>实例当前预留的端口与站号；未预留返回 false。</summary>
    public bool TryGetReservation(string runId, out int port, out int unitId)
    {
        lock (_gate)
        {
            if (_byRun.TryGetValue(runId, out Reservation? value))
            {
                port = value.Port;
                unitId = value.UnitId;
                return true;
            }
        }

        port = 0;
        unitId = 0;
        return false;
    }

    /// <summary>
    /// 激活：把实例的站号挂到它预留的槽位上（多设备组时主站号之外顺延到空站号）。第一次激活时端口才起监听。
    /// 端口起不来时抛 <see cref="InvalidOperationException"/>。
    /// </summary>
    /// <param name="runId">实例 Id。</param>
    /// <param name="stations">本实例要登记的站号（与它的分区一一对应）。数组可能被替换首项站号，调用方据此更新自己的站号。</param>
    public void Register(string runId, IList<ModbusStation> stations)
    {
        ArgumentNullException.ThrowIfNull(stations);
        if (stations.Count == 0)
        {
            throw new ArgumentException("至少需要一个站号。", nameof(stations));
        }

        PortSlot slot;
        lock (_gate)
        {
            if (!_byRun.TryGetValue(runId, out Reservation? reservation))
            {
                throw new InvalidOperationException($"实例 {runId} 没有预留的 Modbus 槽位。");
            }

            slot = _ports[reservation.Port];
            if (!slot.Armed)
            {
                try
                {
                    slot.Arm();
                }
                catch (SocketException exception)
                {
                    throw new InvalidOperationException(
                        $"Modbus 端口 {reservation.Port} 暂时不可用（{exception.SocketErrorCode}），请稍后重试或联系管理员。", exception);
                }
            }

            // 站号以预留为准（同端口不撞号）：把主站号换成预留的站号。
            stations[0] = new ModbusStation { UnitId = reservation.UnitId, Run = stations[0].Run, Access = stations[0].Access };
            slot.Register(runId, stations);
        }
    }

    /// <summary>撤销激活：摘掉站号，槽位保留。</summary>
    public void Unregister(string runId, IReadOnlyList<ModbusStation> stations)
    {
        lock (_gate)
        {
            if (_byRun.TryGetValue(runId, out Reservation? reservation) && _ports.TryGetValue(reservation.Port, out PortSlot? slot))
            {
                slot.Unregister(runId, stations);
            }
        }
    }

    /// <summary>实例停止：摘站号并归还槽位（站号可以再次分配）。</summary>
    public void Release(string runId)
    {
        lock (_gate)
        {
            if (_byRun.Remove(runId, out Reservation? reservation) && _ports.TryGetValue(reservation.Port, out PortSlot? slot))
            {
                slot.Release(runId, reservation.UnitId);
            }
        }
    }

    private ModbusStation? Resolve(int port, int unitId)
    {
        lock (_gate)
        {
            return _ports.TryGetValue(port, out PortSlot? slot) ? slot.Resolve(unitId) : null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<PortSlot> slots;
        lock (_gate)
        {
            slots = [.. _ports.Values];
        }

        foreach (PortSlot slot in slots)
        {
            await slot.DisposeAsync();
        }
    }

    private sealed record Reservation(int Port, int UnitId);

    /// <summary>一个网关端口：已预留站号、已挂实例的站号表与共享从站。</summary>
    private sealed class PortSlot
    {
        private readonly int _port;
        private readonly IPAddress _boundAddress;
        private readonly Func<int, ModbusStation?> _resolve;
        private readonly object _gate = new();
        private readonly Dictionary<int, ModbusStation> _stations = [];
        private readonly Dictionary<int, string> _ownerByUnit = [];
        private readonly Dictionary<string, List<int>> _unitsByRun = new(StringComparer.Ordinal);
        private ModbusTcpAdapter? _adapter;

        public PortSlot(int port, IPAddress boundAddress, Func<int, ModbusStation?> resolve)
        {
            _port = port;
            _boundAddress = boundAddress;
            _resolve = resolve;
        }

        // 已预留、尚未激活的站号：实例 Id → 站号。
        private readonly Dictionary<string, int> _reservedByRun = new(StringComparer.Ordinal);

        /// <summary>给实例预留本端口的下一个空闲站号（1–247，跳过已登记与已预留的）。满了返回 false。</summary>
        public bool TryReserve(string runId, out int unitId)
        {
            lock (_gate)
            {
                for (int unit = FirstUnitId; unit <= LastUnitId; unit++)
                {
                    if (_stations.ContainsKey(unit) || _reservedByRun.ContainsValue(unit))
                    {
                        continue;
                    }

                    _reservedByRun[runId] = unit;
                    unitId = unit;
                    return true;
                }
            }

            unitId = 0;
            return false;
        }

        public bool Armed => _adapter is not null;

        /// <summary>起监听。端口被占抛 SocketException。</summary>
        public void Arm()
        {
            if (_adapter is not null)
            {
                return;
            }

            ModbusTcpAdapter adapter = ModbusTcpAdapter.CreateShared(
                new ModbusTcpOptions { BoundAddress = _boundAddress },
                unitId => _resolve(unitId));
            adapter.StartSharedAsync(_port, CancellationToken.None).GetAwaiter().GetResult();
            _adapter = adapter;
        }

        /// <summary>起监听，端口被占时返回 false（不抛）。</summary>
        public bool TryArm()
        {
            try
            {
                Arm();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        /// <summary>端口此刻能否绑定。</summary>
        public static bool IsFree(int port)
        {
            try
            {
                var probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start();
                probe.Stop();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        public void Register(string runId, IList<ModbusStation> stations)
        {
            lock (_gate)
            {
                List<int> units = [];
                for (int i = 0; i < stations.Count; i++)
                {
                    ModbusStation station = stations[i];
                    int unitId = station.UnitId;
                    if (i > 0)
                    {
                        // 额外分区顺延到本端口尚未使用、也未预留的站号。
                        unitId = NextFreeUnit(i);
                        if (unitId == 0)
                        {
                            throw new InvalidOperationException($"Modbus 端口 {_port} 站号已满，无法登记额外设备组。");
                        }

                        stations[i] = new ModbusStation { UnitId = unitId, Run = station.Run, Access = station.Access };
                    }

                    _stations[unitId] = stations[i];
                    _ownerByUnit[unitId] = runId;
                    units.Add(unitId);
                    _adapter?.Register(stations[i]);
                }

                _unitsByRun[runId] = units;
            }
        }

        public void Unregister(string runId, IReadOnlyList<ModbusStation> stations)
        {
            lock (_gate)
            {
                if (!_unitsByRun.Remove(runId, out List<int>? units))
                {
                    return;
                }

                foreach (int unitId in units)
                {
                    if (_stations.Remove(unitId, out ModbusStation? station))
                    {
                        _ownerByUnit.Remove(unitId);
                        _adapter?.Unregister(unitId, station.Run);
                    }
                }
            }
        }

        public void Release(string runId, int reservedUnit)
        {
            lock (_gate)
            {
                if (_reservedByRun.TryGetValue(runId, out int unit) && unit == reservedUnit)
                {
                    _reservedByRun.Remove(runId);
                }

                if (_unitsByRun.TryGetValue(runId, out List<int>? units))
                {
                    foreach (int unitId in units)
                    {
                        // 只有仍属本实例的才释放：已被下一次预留的站号不动。
                        if (_stations.Remove(unitId, out ModbusStation? station))
                        {
                            _adapter?.Unregister(unitId, station.Run);
                        }
                    }

                    _unitsByRun.Remove(runId);
                }
            }
        }

        public ModbusStation? Resolve(int unitId)
        {
            lock (_gate)
            {
                return _stations.GetValueOrDefault(unitId);
            }
        }

        private int NextFreeUnit(int startAt)
        {
            for (int unit = FirstUnitId + startAt; unit <= LastUnitId; unit++)
            {
                if (!_stations.ContainsKey(unit) && !_reservedByRun.ContainsValue(unit))
                {
                    return unit;
                }
            }

            return 0;
        }

        public async ValueTask DisposeAsync()
        {
            ModbusTcpAdapter? adapter = _adapter;
            _adapter = null;
            if (adapter is not null)
            {
                await adapter.DisposeAsync();
            }
        }
    }
}
