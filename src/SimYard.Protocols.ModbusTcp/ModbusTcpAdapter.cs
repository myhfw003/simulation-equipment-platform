using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp;

/// <summary>
/// Modbus TCP 从站适配器。平台作为从站（Slave），学生程序作为主站（Master）。
/// </summary>
/// <remarks>
/// <para>实现的功能码：01 / 02 / 03 / 04 / 05 / 06 / 0F / 10。</para>
/// <para>寄存器不落一份内存副本，按需从点位现算，因此写入外部程序后不需要额外同步。</para>
/// <para>写入立即生效（读回即为新值，符合 Modbus 语义），设备的行为反应在下一个仿真步。</para>
/// </remarks>
public sealed class ModbusTcpAdapter : IProtocolAdapter
{
    private const int MaxPduLength = 253;

    private readonly ModbusTcpOptions _options;
    private readonly object _lifecycle = new();
    private Task? _shutdown;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private readonly HashSet<Task> _connections = [];
    private Dictionary<int, Partition> _partitions = [];
    private Partition? _fallback;
    private RunContext? _run;

    // 组合（共享端口）模式：站号注册表。为 null 表示单实例模式（StartAsync）。
    private readonly bool _stationMode;
    private readonly object _stationsGate = new();
    private readonly Dictionary<int, ActiveStation> _stations = [];

    /// <summary>创建单实例适配器。</summary>
    public ModbusTcpAdapter(ModbusTcpOptions? options = null) : this(options, stationMode: false)
    {
    }

    private ModbusTcpAdapter(ModbusTcpOptions? options, bool stationMode)
    {
        _options = options ?? new ModbusTcpOptions();
        _stationMode = stationMode;
    }

    /// <summary>
    /// 创建一个共享端口从站（网关端口模式）：不绑定单一实例，站号由 <see cref="Register"/> 在运行中增删。
    /// 不调用 <see cref="StartAsync"/>，而是 <see cref="StartSharedAsync"/>。
    /// </summary>
    /// <param name="options">监听地址与端口（端口取 <c>BoundPort</c> 或端口池分配后设置）。</param>
    /// <param name="resolveStation">按站号找当前登记的站号对象；该站号此刻没有实例挂上来时返回 null。</param>
    public static ModbusTcpAdapter CreateShared(ModbusTcpOptions options, Func<int, ModbusStation?> resolveStation) =>
        new(options, stationMode: true) { _resolveStation = resolveStation };

    // 只按站号查：共享端口的站号表由网关维护，准入由站号自己的 Access 判定。
    private Func<int, ModbusStation?>? _resolveStation;

    /// <inheritdoc />
    public string ProtocolId => "modbus-tcp";

    /// <summary>实际绑定的端口。连接信息里端口为 0 时由系统分配，可从这里读到。</summary>
    public int? BoundPort { get; private set; }

    /// <inheritdoc />
    public Task StartAsync(RunContext run, CancellationToken cancellationToken)
    {
        lock (_lifecycle)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_cts is not null || _shutdown is { IsCompleted: false })
            {
                throw new InvalidOperationException("Modbus 从站已启动。");
            }

            _shutdown = null;
            Start(run, cancellationToken);
            return Task.CompletedTask;
        }
    }

    /// <summary>启动共享端口从站。站号用 <see cref="Register"/> 注册后才可访问。</summary>
    public Task StartSharedAsync(int port, CancellationToken cancellationToken)
    {
        lock (_lifecycle)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_stationMode)
            {
                throw new InvalidOperationException("只有共享端口从站可以调用 StartSharedAsync。");
            }

            if (_cts is not null || _shutdown is { IsCompleted: false })
            {
                throw new InvalidOperationException("Modbus 从站已启动。");
            }

            _shutdown = null;
            _listener = new TcpListener(_options.BoundAddress, port);
            try
            {
                _listener.Start();
            }
            catch
            {
                _listener.Stop();
                throw;
            }

            BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _acceptLoop = AcceptLoopAsync(_cts.Token);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 共享端口上注册一个站号。站号不变时只换掉站号背后的实例（同一端口槽位复用），不重挂监听。
    /// 站号重复且属于别的实例、或超出 1–247 时抛异常。
    /// </summary>
    public void Register(ModbusStation station)
    {
        ArgumentNullException.ThrowIfNull(station);
        if (station.UnitId is < 1 or > 247)
        {
            throw new ArgumentOutOfRangeException(nameof(station), $"站号必须在 1–247 之间：{station.UnitId}");
        }

        Partition partition = BuildPartition(station.Run) with { Access = station.Access, Context = station.Run };
        lock (_stationsGate)
        {
            _stations[station.UnitId] = new ActiveStation(station, partition, station.Run);
        }
    }

    /// <summary>共享端口上注销一个站号。已是另一个实例占用时不动它。</summary>
    public bool Unregister(int unitId, RunContext run)
    {
        lock (_stationsGate)
        {
            if (_stations.TryGetValue(unitId, out ActiveStation? active) && ReferenceEquals(active.Station.Run, run))
            {
                _stations.Remove(unitId);
                return true;
            }

            return false;
        }
    }

    private static Partition BuildPartition(RunContext run) =>
        run.ModbusPartitions.Count > 0
            ? new Partition(new BindingIndex(run.ModbusPartitions[0].Bindings, run.FindTag), run.ModbusPartitions[0].Writable)
            : new Partition(new BindingIndex(run.RegisterBindings, run.FindTag), true);

    private void Start(RunContext run, CancellationToken cancellationToken)
    {
        _run = run;
        _partitions = BuildPartitions(run, _options, out _fallback);

        _listener = new TcpListener(_options.BoundAddress, run.ConnectionInfo.Port);
        try
        {
            _listener.Start();
        }
        catch
        {
            _listener.Stop();
            throw;
        }

        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _acceptLoop = AcceptLoopAsync(_cts.Token);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_lifecycle)
        {
            return (_shutdown ??= StopCoreAsync()).WaitAsync(cancellationToken);
        }
    }

    private async Task StopCoreAsync()
    {
        if (_cts is null)
        {
            return;
        }

        try
        {
            await _cts.CancelAsync();
            _listener?.Stop();
            BoundPort = null;
            if (_acceptLoop is not null)
            {
                await _acceptLoop;
            }

            // 等待所有已准入连接的断开通知，再允许宿主释放端口。
            Task[] remaining;
            lock (_connections)
            {
                remaining = _connections.ToArray();
            }

            // RemoveWhenCompletedAsync 已经记录单条连接的异常，不阻塞其它连接的清理。
            await Task.WhenAll(remaining).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        finally
        {
            // 即使清理过程出错也要复位，否则从站会永远停在「已启动」，再也起不来。
            _cts.Dispose();
            _cts = null;
            _acceptLoop = null;
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        var listener = _listener;
        if (listener is null)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            // 准入回调与首帧解析放到线程池：慢客户端不能挡住 accept 循环，
            // 否则它会拖住其它连接的接受与响应。
            Task connection = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
            lock (_connections)
            {
                _connections.Add(connection);
            }

            _ = RemoveWhenCompletedAsync(connection);
        }
    }

    private async Task RemoveWhenCompletedAsync(Task connection)
    {
        try
        {
            await connection;
        }
        catch (Exception exception)
        {
            _run!.Log("Error", $"Modbus 连接处理失败：{exception.GetType().Name}");
        }
        finally
        {
            lock (_connections)
            {
                _connections.Remove(connection);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            if (_stationMode)
            {
                await HandleStationClientAsync(client, cancellationToken);
                return;
            }

            // 来源 IP 不在允许名单里：立刻断开，不做任何响应。
            var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
            if (_options.AuthorizeClient is not null && !_options.AuthorizeClient(remote))
            {
                return;
            }

            try
            {
                _options.OnClientConnected?.Invoke(remote);
                var stream = client.GetStream();
                var header = new byte[7];

                while (!cancellationToken.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(stream, header, cancellationToken))
                    {
                        return;
                    }

                    var transactionId = BinaryPrimitives.ReadUInt16BigEndian(header);
                    var protocolId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
                    var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
                    var unitId = header[6];

                    // 非 Modbus 帧：丢弃连接。
                    if (protocolId != 0)
                    {
                        return;
                    }

                    if (length < 2 || length > MaxPduLength + 1)
                    {
                        return;
                    }

                    var pdu = new byte[length - 1];
                    if (!await ReadExactAsync(stream, pdu, cancellationToken))
                    {
                        return;
                    }

                    // 站号没有对应的分区：按真实从站的行为忽略这一帧，连接保持。
                    // 开了「响应所有站号」时，改用默认分区应答——不少真实网关就是这样。
                    if (!_partitions.TryGetValue(unitId, out Partition? partition))
                    {
                        if (_fallback is null)
                        {
                            continue;
                        }

                        partition = _fallback;
                    }

                    var response = await HandleRequestAsync(transactionId, unitId, pdu, partition, cancellationToken);
                    if (response is null)
                    {
                        return;
                    }

                    await stream.WriteAsync(response, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            finally
            {
                foreach (IModbusStationAccess access in _admittedAccesses)
                {
                    access.OnClosed();
                }

                _admittedAccesses.Clear();
                _options.OnClientDisconnected?.Invoke(remote);
            }
        }
    }

    private readonly List<IModbusStationAccess> _admittedAccesses = [];

    /// <summary>共享端口模式：按站号找实例。没有对应站号或来源不获准的帧一律不回，连接保持。</summary>
    private async Task HandleStationClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
        List<IModbusStationAccess> admitted = [];
        try
        {
            var stream = client.GetStream();
            var header = new byte[7];
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!await ReadExactAsync(stream, header, cancellationToken))
                {
                    return;
                }

                var transactionId = BinaryPrimitives.ReadUInt16BigEndian(header);
                var protocolId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
                var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
                var unitId = header[6];

                if (protocolId != 0)
                {
                    return;
                }

                if (length < 2 || length > MaxPduLength + 1)
                {
                    return;
                }

                var pdu = new byte[length - 1];
                if (!await ReadExactAsync(stream, pdu, cancellationToken))
                {
                    return;
                }

                // 共享端口：站号可以随时被别的实例复用，先问外部查找函数，再查本适配器自己的登记表。
                ModbusStation? station = _resolveStation is not null ? _resolveStation(unitId) : null;
                ActiveStation? active;
                lock (_stationsGate)
                {
                    _stations.TryGetValue(unitId, out active);
                }

                if (station is not null)
                {
                    active = new ActiveStation(station, active?.Partition ?? BuildPartition(station.Run) with { Access = station.Access, Context = station.Run }, station.Run);
                }

                if (active is null || !active.Station.Access.IsAllowed(remote))
                {
                    // 站号未注册或来源不获准：不回任何字节，连接保持（与未知站号一致）。
                    continue;
                }

                if (!admitted.Contains(active.Station.Access))
                {
                    admitted.Add(active.Station.Access);
                }

                active.Station.Access.OnRequest();
                var response = await HandleRequestAsync(transactionId, unitId, pdu, active.Station.Run, active.Partition, cancellationToken);
                if (response is null)
                {
                    return;
                }

                await stream.WriteAsync(response, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }
        finally
        {
            foreach (IModbusStationAccess access in admitted)
            {
                access.OnClosed();
            }
        }
    }

    private sealed record ActiveStation(ModbusStation Station, Partition Partition, RunContext Run);

    private Task<byte[]?> HandleRequestAsync(
        ushort transactionId,
        byte unitId,
        byte[] pdu,
        Partition partition,
        CancellationToken cancellationToken) =>
        HandleRequestAsync(transactionId, unitId, pdu, _run!, partition, cancellationToken);

    private async Task<byte[]?> HandleRequestAsync(
        ushort transactionId,
        byte unitId,
        byte[] pdu,
        RunContext run,
        Partition partition,
        CancellationToken cancellationToken)
    {
        var function = pdu[0];

        var injector = _options.FaultInjector;
        if (injector is not null)
        {
            if (injector.ShouldDrop(function))
            {
                return null;
            }

            var forced = injector.GetExceptionCode(function);
            if (forced is not null)
            {
                return BuildException(transactionId, unitId, function, forced.Value);
            }

            var delay = injector.GetDelayMilliseconds(function);
            if (delay > 0)
            {
                await Task.Delay(delay, cancellationToken);
            }
        }

        try
        {
            switch (function)
            {
                case ModbusFunction.ReadCoils:
                    RequireLength(pdu, 5);
                    return ReadBits(transactionId, unitId, function, pdu, RegisterArea.Coil, partition, run);

                case ModbusFunction.ReadDiscreteInputs:
                    RequireLength(pdu, 5);
                    return ReadBits(transactionId, unitId, function, pdu, RegisterArea.DiscreteInput, partition, run);

                case ModbusFunction.ReadHoldingRegisters:
                    RequireLength(pdu, 5);
                    return ReadRegisters(transactionId, unitId, function, pdu, RegisterArea.HoldingRegister, partition, run);

                case ModbusFunction.ReadInputRegisters:
                    RequireLength(pdu, 5);
                    return ReadRegisters(transactionId, unitId, function, pdu, RegisterArea.InputRegister, partition, run);

                case ModbusFunction.WriteSingleCoil:
                    RequireLength(pdu, 5);
                    return WriteSingleCoil(transactionId, unitId, pdu, partition, run);

                case ModbusFunction.WriteSingleRegister:
                    RequireLength(pdu, 5);
                    return WriteSingleRegister(transactionId, unitId, pdu, partition, run);

                case ModbusFunction.WriteMultipleCoils:
                    RequireLength(pdu, 6);
                    return WriteMultipleCoils(transactionId, unitId, pdu, partition, run);

                case ModbusFunction.WriteMultipleRegisters:
                    RequireLength(pdu, 6);
                    return WriteMultipleRegisters(transactionId, unitId, pdu, partition, run);

                default:
                    throw new ModbusException(ModbusExceptionCode.IllegalFunction);
            }
        }
        catch (ModbusException exception)
        {
            return BuildException(transactionId, unitId, function, exception.Code);
        }
    }

    private byte[] ReadBits(
        ushort transactionId,
        byte unitId,
        byte function,
        byte[] pdu,
        RegisterArea area,
        Partition partition, RunContext run)
    {
        var startAddress = ReadUInt16(pdu, 1);
        var quantity = ReadUInt16(pdu, 3);

        if (quantity is 0 or > 2000)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        var byteCount = (quantity + 7) / 8;
        var response = new byte[2 + byteCount];
        response[0] = function;
        response[1] = (byte)byteCount;

        double[] values = ReadBlock(area, startAddress, quantity, partition, run);
        for (var i = 0; i < quantity; i++)
        {
            if (values[i] != 0)
            {
                response[2 + (i / 8)] |= (byte)(1 << (i % 8));
            }
        }

        return BuildResponse(transactionId, unitId, response);
    }

    private byte[] ReadRegisters(
        ushort transactionId,
        byte unitId,
        byte function,
        byte[] pdu,
        RegisterArea area,
        Partition partition,
        RunContext run)
    {
        var startAddress = ReadUInt16(pdu, 1);
        var quantity = ReadUInt16(pdu, 3);

        if (quantity is 0 or > 125)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        var response = new byte[2 + (quantity * 2)];
        response[0] = function;
        response[1] = (byte)(quantity * 2);

        double[] values = ReadBlock(area, startAddress, quantity, partition, run);
        for (var i = 0; i < quantity;)
        {
            var address = startAddress + i;
            var entry = partition.Index.GetEntry(area, address);
            ushort[] words = EncodeCurrent(entry, values[i]);
            for (int word = address - entry.Binding.StartAddress; word < words.Length && i < quantity; word++, i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2 + (i * 2)), words[word]);
            }
        }

        return BuildResponse(transactionId, unitId, response);
    }

    // 每个请求地址保留一个位置，多字点和别名可重复出现，保证从低字起读时仍按地址对齐。
    // SnapshotValues 与仿真推进共用 SimulationEngine._gate，只在锁内复制本帧所需的值。
    // 同帧的温度和质量来自同一步；拆成多帧轮询则不保证跨帧一致。
    private static double[] ReadBlock(RegisterArea area, int startAddress, int quantity, Partition partition, RunContext run)
    {
        (string ComponentId, string TagName)[] points = new (string, string)[quantity];
        for (int i = 0; i < quantity; i++)
        {
            RegisterBinding binding = partition.Index.GetEntry(area, startAddress + i).Binding;
            points[i] = (binding.ComponentId, binding.TagName);
        }

        return run.Engine.SnapshotValues(points);
    }

    private byte[] WriteSingleCoil(ushort transactionId, byte unitId, byte[] pdu, Partition partition, RunContext run)
    {
        var address = ReadUInt16(pdu, 1);
        var value = ReadUInt16(pdu, 3);

        if (value is not (0x0000 or 0xFF00))
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        ApplyCoilWrite(address, 1, [(byte)(value == 0xFF00 ? 1 : 0)], partition, run);

        return BuildResponse(transactionId, unitId, pdu);
    }

    private byte[] WriteSingleRegister(ushort transactionId, byte unitId, byte[] pdu, Partition partition, RunContext run)
    {
        var address = ReadUInt16(pdu, 1);
        var value = ReadUInt16(pdu, 3);

        ApplyRegisterWrite(RegisterArea.HoldingRegister, address, [value], partition, run);

        return BuildResponse(transactionId, unitId, pdu);
    }

    private byte[] WriteMultipleCoils(ushort transactionId, byte unitId, byte[] pdu, Partition partition, RunContext run)
    {
        var startAddress = ReadUInt16(pdu, 1);
        var quantity = ReadUInt16(pdu, 3);
        var byteCount = pdu[5];

        if (quantity is 0 or > 1968)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        if (byteCount != (quantity + 7) / 8 || pdu.Length != 6 + byteCount)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        ApplyCoilWrite(startAddress, quantity, pdu.AsSpan(6), partition, run);
        return BuildResponse(transactionId, unitId, pdu[..5]);
    }

    private byte[] WriteMultipleRegisters(ushort transactionId, byte unitId, byte[] pdu, Partition partition, RunContext run)
    {
        var startAddress = ReadUInt16(pdu, 1);
        var quantity = ReadUInt16(pdu, 3);
        var byteCount = pdu[5];

        if (quantity is 0 or > 123)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        if (byteCount != quantity * 2 || pdu.Length != 6 + byteCount)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        var words = new ushort[quantity];
        for (var i = 0; i < quantity; i++)
        {
            words[i] = ReadUInt16(pdu, 6 + (i * 2));
        }

        ApplyRegisterWrite(RegisterArea.HoldingRegister, startAddress, words, partition, run);

        return BuildResponse(transactionId, unitId, pdu[..5]);
    }

    private void ApplyCoilWrite(int startAddress, int quantity, ReadOnlySpan<byte> bits, Partition partition, RunContext run)
    {
        RequireWritable(partition);
        List<TagWriteCommand> commands = [];
        for (int i = 0; i < quantity; i++)
        {
            BindingIndex.Entry entry = partition.Index.GetEntry(RegisterArea.Coil, startAddress + i);
            if (IsWritable(entry, run))
            {
                int bit = (bits[i / 8] >> (i % 8)) & 1;
                commands.Add(Command(entry, bit, run));
            }
        }

        if (commands.Count > 0 && !run.Engine.TryWriteBatch(commands))
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }
    }

    /// <summary>先核对整段映射，再在引擎的同一把锁内完成多字点位的读改写。</summary>
    private void ApplyRegisterWrite(RegisterArea area, int startAddress, ushort[] words, Partition partition, RunContext run)
    {
        RequireWritable(partition);
        List<(BindingIndex.Entry Entry, int Source, int Offset, int Length)> parts = [];
        for (int i = 0; i < words.Length;)
        {
            BindingIndex.Entry entry = partition.Index.GetEntry(area, startAddress + i);
            int offset = startAddress + i - entry.Binding.StartAddress;
            int length = Math.Min(words.Length - i, entry.Span - offset);
            if (IsWritable(entry, run))
            {
                parts.Add((entry, i, offset, length));
            }

            i += length;
        }

        if (parts.Count == 0)
        {
            return;
        }

        bool committed = run.Engine.TryWriteBatch(snapshot =>
        {
            Dictionary<(string, string), double> values = snapshot
                .ToDictionary(state => (state.ComponentId, state.TagName), state => state.Value);
            List<TagWriteCommand> commands = [];
            foreach (var (entry, source, offset, length) in parts)
            {
                ushort[] current = EncodeCurrent(entry, values[(entry.Binding.ComponentId, entry.Binding.TagName)]);
                Array.Copy(words, source, current, offset, length);
                double raw = RegisterCodec.DecodeWords(entry.Tag.DataType, current, entry.Binding.ByteOrder);
                commands.Add(Command(entry, raw, run));
            }

            return commands;
        });

        if (!committed)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }
    }

    // 保持已公布的仪表行为：只读测量点忽略写入，不影响本次的可写点。
    private static bool IsWritable(BindingIndex.Entry entry, RunContext run)
    {
        if (entry.Tag.Access != TagAccess.Read)
        {
            return true;
        }

        run.Log("Warn", $"忽略只读点位写入：{entry.Binding.ComponentId}.{entry.Binding.TagName}");
        return false;
    }

    /// <summary>
    /// 只读分区与只读实例拒写。共享设备占用只读站号，服务端必须自己挡住写入，
    /// 不能只靠界面不显示按钮。实例级写开关关掉时同样拒写。
    /// </summary>
    private void RequireWritable(Partition partition)
    {
        if (!partition.Writable || (partition.Context ?? _run)?.WriteAllowed != true)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataAddress);
        }
    }

    private static TagWriteCommand Command(BindingIndex.Entry entry, double raw, RunContext run) =>
        new(entry.Binding.ComponentId, entry.Binding.TagName, TagValueConverter.ToEngineering(entry.Tag, raw), "modbus-tcp");

    private static ushort[] EncodeCurrent(BindingIndex.Entry entry, double value)
    {
        double raw = TagValueConverter.ToRaw(entry.Tag, value);
        return RegisterCodec.EncodeWords(entry.Tag.DataType, raw, entry.Binding.ByteOrder);
    }

    private static void RequireLength(byte[] pdu, int required)
    {
        if (pdu.Length < required)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }
    }

    private static ushort ReadUInt16(byte[] buffer, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(offset));

    private static byte[] BuildResponse(ushort transactionId, byte unitId, byte[] pdu)
    {
        // MBAP 头 7 字节：事务号 2 + 协议号 2 + 长度 2 + 单元号 1
        var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(pdu.Length + 1));
        frame[6] = unitId;
        pdu.CopyTo(frame.AsSpan(7));
        return frame;
    }

    private static byte[] BuildException(ushort transactionId, byte unitId, byte function, byte code) =>
        BuildResponse(transactionId, unitId, [(byte)(function | 0x80), code]);

    /// <summary>一个站号下的绑定索引与写权限。</summary>
    private sealed record Partition(BindingIndex Index, bool Writable, RunContext? Run = null, IModbusStationAccess? Access = null)
    {
        /// <summary>本次请求所属的运行上下文：单实例模式取适配器的实例，共享端口模式取站号所属实例。</summary>
        public RunContext? Context { get; init; }
    }

    /// <summary>
    /// 建立站号到分区的对照。
    /// </summary>
    /// <remarks>
    /// 实例没有配置分区时，退回「单一站号 + 全部绑定 + 可写」的老行为：
    /// 既有场景模板与既有集成测试都按这个行为工作，不能因为加了分区就变了。
    /// </remarks>
    private static Dictionary<int, Partition> BuildPartitions(
        RunContext run,
        ModbusTcpOptions options,
        out Partition? fallback)
    {
        Dictionary<int, Partition> partitions = [];
        fallback = null;
        if (run.ModbusPartitions.Count == 0)
        {
            Partition legacy = new(new BindingIndex(run.RegisterBindings, run.FindTag), true);
            partitions[options.UnitId] = legacy;
            if (options.RespondToAllUnitIds)
            {
                fallback = legacy;
            }

            return partitions;
        }

        foreach (ModbusPartition partition in run.ModbusPartitions)
        {
            if (partitions.ContainsKey(partition.UnitId))
            {
                throw new InvalidOperationException($"Modbus 站号重复：{partition.UnitId}。");
            }

            partitions[partition.UnitId] = new(
                new BindingIndex(partition.Bindings, run.FindTag), partition.Writable);
        }

        if (options.RespondToAllUnitIds && partitions.TryGetValue(options.UnitId, out Partition? primary))
        {
            fallback = primary;
        }

        return partitions;
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;

        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }
}
