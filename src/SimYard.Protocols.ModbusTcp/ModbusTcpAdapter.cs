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

    /// <summary>创建适配器。</summary>
    public ModbusTcpAdapter(ModbusTcpOptions? options = null) => _options = options ?? new ModbusTcpOptions();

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
                _options.OnClientDisconnected?.Invoke(remote);
            }
        }
    }

    private async Task<byte[]?> HandleRequestAsync(
        ushort transactionId,
        byte unitId,
        byte[] pdu,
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
                    return ReadBits(transactionId, unitId, function, pdu, RegisterArea.Coil, partition);

                case ModbusFunction.ReadDiscreteInputs:
                    RequireLength(pdu, 5);
                    return ReadBits(transactionId, unitId, function, pdu, RegisterArea.DiscreteInput, partition);

                case ModbusFunction.ReadHoldingRegisters:
                    RequireLength(pdu, 5);
                    return ReadRegisters(transactionId, unitId, function, pdu, RegisterArea.HoldingRegister, partition);

                case ModbusFunction.ReadInputRegisters:
                    RequireLength(pdu, 5);
                    return ReadRegisters(transactionId, unitId, function, pdu, RegisterArea.InputRegister, partition);

                case ModbusFunction.WriteSingleCoil:
                    RequireLength(pdu, 5);
                    return WriteSingleCoil(transactionId, unitId, pdu, partition);

                case ModbusFunction.WriteSingleRegister:
                    RequireLength(pdu, 5);
                    return WriteSingleRegister(transactionId, unitId, pdu, partition);

                case ModbusFunction.WriteMultipleCoils:
                    RequireLength(pdu, 6);
                    return WriteMultipleCoils(transactionId, unitId, pdu, partition);

                case ModbusFunction.WriteMultipleRegisters:
                    RequireLength(pdu, 6);
                    return WriteMultipleRegisters(transactionId, unitId, pdu, partition);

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
        Partition partition)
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

        double[] values = ReadBlock(area, startAddress, quantity, partition);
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
        Partition partition)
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

        double[] values = ReadBlock(area, startAddress, quantity, partition);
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
    private double[] ReadBlock(RegisterArea area, int startAddress, int quantity, Partition partition)
    {
        (string ComponentId, string TagName)[] points = new (string, string)[quantity];
        for (int i = 0; i < quantity; i++)
        {
            RegisterBinding binding = partition.Index.GetEntry(area, startAddress + i).Binding;
            points[i] = (binding.ComponentId, binding.TagName);
        }

        return _run!.Engine.SnapshotValues(points);
    }

    private byte[] WriteSingleCoil(ushort transactionId, byte unitId, byte[] pdu, Partition partition)
    {
        var address = ReadUInt16(pdu, 1);
        var value = ReadUInt16(pdu, 3);

        if (value is not (0x0000 or 0xFF00))
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        ApplyCoilWrite(address, 1, [(byte)(value == 0xFF00 ? 1 : 0)], partition);

        return BuildResponse(transactionId, unitId, pdu);
    }

    private byte[] WriteSingleRegister(ushort transactionId, byte unitId, byte[] pdu, Partition partition)
    {
        var address = ReadUInt16(pdu, 1);
        var value = ReadUInt16(pdu, 3);

        ApplyRegisterWrite(RegisterArea.HoldingRegister, address, [value], partition);

        return BuildResponse(transactionId, unitId, pdu);
    }

    private byte[] WriteMultipleCoils(ushort transactionId, byte unitId, byte[] pdu, Partition partition)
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

        ApplyCoilWrite(startAddress, quantity, pdu.AsSpan(6), partition);
        return BuildResponse(transactionId, unitId, pdu[..5]);
    }

    private byte[] WriteMultipleRegisters(ushort transactionId, byte unitId, byte[] pdu, Partition partition)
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

        ApplyRegisterWrite(RegisterArea.HoldingRegister, startAddress, words, partition);

        return BuildResponse(transactionId, unitId, pdu[..5]);
    }

    private void ApplyCoilWrite(int startAddress, int quantity, ReadOnlySpan<byte> bits, Partition partition)
    {
        RequireWritable(partition);
        List<TagWriteCommand> commands = [];
        for (int i = 0; i < quantity; i++)
        {
            BindingIndex.Entry entry = partition.Index.GetEntry(RegisterArea.Coil, startAddress + i);
            if (IsWritable(entry))
            {
                int bit = (bits[i / 8] >> (i % 8)) & 1;
                commands.Add(Command(entry, bit));
            }
        }

        if (commands.Count > 0 && !_run!.Engine.TryWriteBatch(commands))
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }
    }

    /// <summary>先核对整段映射，再在引擎的同一把锁内完成多字点位的读改写。</summary>
    private void ApplyRegisterWrite(RegisterArea area, int startAddress, ushort[] words, Partition partition)
    {
        RequireWritable(partition);
        List<(BindingIndex.Entry Entry, int Source, int Offset, int Length)> parts = [];
        for (int i = 0; i < words.Length;)
        {
            BindingIndex.Entry entry = partition.Index.GetEntry(area, startAddress + i);
            int offset = startAddress + i - entry.Binding.StartAddress;
            int length = Math.Min(words.Length - i, entry.Span - offset);
            if (IsWritable(entry))
            {
                parts.Add((entry, i, offset, length));
            }

            i += length;
        }

        if (parts.Count == 0)
        {
            return;
        }

        bool committed = _run!.Engine.TryWriteBatch(snapshot =>
        {
            Dictionary<(string, string), double> values = snapshot
                .ToDictionary(state => (state.ComponentId, state.TagName), state => state.Value);
            List<TagWriteCommand> commands = [];
            foreach (var (entry, source, offset, length) in parts)
            {
                ushort[] current = EncodeCurrent(entry, values[(entry.Binding.ComponentId, entry.Binding.TagName)]);
                Array.Copy(words, source, current, offset, length);
                double raw = RegisterCodec.DecodeWords(entry.Tag.DataType, current, entry.Binding.ByteOrder);
                commands.Add(Command(entry, raw));
            }

            return commands;
        });

        if (!committed)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }
    }

    // 保持已公布的仪表行为：只读测量点忽略写入，不影响本次的可写点。
    private bool IsWritable(BindingIndex.Entry entry)
    {
        if (entry.Tag.Access != TagAccess.Read)
        {
            return true;
        }

        _run!.Log("Warn", $"忽略只读点位写入：{entry.Binding.ComponentId}.{entry.Binding.TagName}");
        return false;
    }

    /// <summary>
    /// 只读分区与只读实例拒写。共享设备占用只读站号，服务端必须自己挡住写入，
    /// 不能只靠界面不显示按钮。实例级写开关关掉时同样拒写。
    /// </summary>
    private void RequireWritable(Partition partition)
    {
        if (!partition.Writable || !_run!.WriteAllowed)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataAddress);
        }
    }

    private TagWriteCommand Command(BindingIndex.Entry entry, double raw) =>
        new(entry.Binding.ComponentId, entry.Binding.TagName, TagValueConverter.ToEngineering(entry.Tag, raw), ProtocolId);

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
    private sealed record Partition(BindingIndex Index, bool Writable);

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
