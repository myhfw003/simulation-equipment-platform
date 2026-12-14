using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using SimYard.Core;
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

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private BindingIndex? _index;
    private RunContext? _run;

    /// <summary>创建适配器。</summary>
    public ModbusTcpAdapter(ModbusTcpOptions? options = null) => _options = options ?? new ModbusTcpOptions();

    /// <inheritdoc />
    public string ProtocolId => "modbus-tcp";

    /// <summary>实际绑定的端口。连接信息里端口为 0 时由系统分配，可从这里读到。</summary>
    public int? BoundPort { get; private set; }

    /// <inheritdoc />
    public async Task StartAsync(RunContext run, CancellationToken cancellationToken)
    {
        _run = run;
        _index = new BindingIndex(run.RegisterBindings, run.FindTag);

        _listener = new TcpListener(IPAddress.Any, run.ConnectionInfo.Port);
        _listener.Start();
        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
        }

        _listener?.Stop();
        BoundPort = null;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
            _cts.Dispose();
        }

        _listener?.Stop();
        BoundPort = null;
    }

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

            var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
            _options.OnClientConnected?.Invoke(remote);

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            // 来源 IP 不在允许名单里：立刻断开，不做任何响应。
            if (_options.AuthorizeClient is not null)
            {
                var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
                if (!_options.AuthorizeClient(remote))
                {
                    return;
                }
            }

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

                    // 单元号不匹配：按真实从站的行为忽略这一帧，连接保持。
                    if (!_options.RespondToAllUnitIds && unitId != _options.UnitId)
                    {
                        continue;
                    }

                    var response = await HandleRequestAsync(transactionId, unitId, pdu, cancellationToken);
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
        }
    }

    private async Task<byte[]?> HandleRequestAsync(
        ushort transactionId,
        byte unitId,
        byte[] pdu,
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
                    return ReadBits(transactionId, unitId, function, pdu, RegisterArea.Coil);

                case ModbusFunction.ReadDiscreteInputs:
                    RequireLength(pdu, 5);
                    return ReadBits(transactionId, unitId, function, pdu, RegisterArea.DiscreteInput);

                case ModbusFunction.ReadHoldingRegisters:
                    RequireLength(pdu, 5);
                    return ReadRegisters(transactionId, unitId, function, pdu, RegisterArea.HoldingRegister);

                case ModbusFunction.ReadInputRegisters:
                    RequireLength(pdu, 5);
                    return ReadRegisters(transactionId, unitId, function, pdu, RegisterArea.InputRegister);

                case ModbusFunction.WriteSingleCoil:
                    RequireLength(pdu, 5);
                    return WriteSingleCoil(transactionId, unitId, pdu);

                case ModbusFunction.WriteSingleRegister:
                    RequireLength(pdu, 5);
                    return WriteSingleRegister(transactionId, unitId, pdu);

                case ModbusFunction.WriteMultipleCoils:
                    RequireLength(pdu, 6);
                    return WriteMultipleCoils(transactionId, unitId, pdu);

                case ModbusFunction.WriteMultipleRegisters:
                    RequireLength(pdu, 6);
                    return WriteMultipleRegisters(transactionId, unitId, pdu);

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
        RegisterArea area)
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

        for (var i = 0; i < quantity; i++)
        {
            var entry = _index!.GetEntry(area, startAddress + i);
            if (GetEngineeringValue(entry) != 0)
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
        RegisterArea area)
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

        for (var i = 0; i < quantity; i++)
        {
            var address = startAddress + i;
            var entry = _index!.GetEntry(area, address);
            var tag = entry.Tag;

            var raw = TagValueConverter.ToRaw(tag, GetEngineeringValue(entry));
            var words = RegisterCodec.EncodeWords(tag.DataType, raw, entry.Binding.ByteOrder);
            var word = words[address - entry.Binding.StartAddress];

            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2 + (i * 2)), word);
        }

        return BuildResponse(transactionId, unitId, response);
    }

    private byte[] WriteSingleCoil(ushort transactionId, byte unitId, byte[] pdu)
    {
        var address = ReadUInt16(pdu, 1);
        var value = ReadUInt16(pdu, 3);

        if (value is not (0x0000 or 0xFF00))
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        var entry = _index!.GetEntry(RegisterArea.Coil, address);
        EnqueueWrite(entry, TagValueConverter.ToEngineering(entry.Tag, value == 0xFF00 ? 1 : 0));

        return BuildResponse(transactionId, unitId, pdu);
    }

    private byte[] WriteSingleRegister(ushort transactionId, byte unitId, byte[] pdu)
    {
        var address = ReadUInt16(pdu, 1);
        var value = ReadUInt16(pdu, 3);

        ApplyRegisterWrite(RegisterArea.HoldingRegister, address, [value]);

        return BuildResponse(transactionId, unitId, pdu);
    }

    private byte[] WriteMultipleCoils(ushort transactionId, byte unitId, byte[] pdu)
    {
        var startAddress = ReadUInt16(pdu, 1);
        var quantity = ReadUInt16(pdu, 3);
        var byteCount = pdu[5];

        if (quantity is 0 or > 1968)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        if (byteCount != (quantity + 7) / 8)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        for (var i = 0; i < quantity; i++)
        {
            var bit = (pdu[6 + (i / 8)] >> (i % 8)) & 1;
            var entry = _index!.GetEntry(RegisterArea.Coil, startAddress + i);
            EnqueueWrite(entry, TagValueConverter.ToEngineering(entry.Tag, bit));
        }

        return BuildResponse(transactionId, unitId, pdu);
    }

    private byte[] WriteMultipleRegisters(ushort transactionId, byte unitId, byte[] pdu)
    {
        var startAddress = ReadUInt16(pdu, 1);
        var quantity = ReadUInt16(pdu, 3);
        var byteCount = pdu[5];

        if (quantity is 0 or > 123)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        if (byteCount != quantity * 2)
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataValue);
        }

        var words = new ushort[quantity];
        for (var i = 0; i < quantity; i++)
        {
            words[i] = ReadUInt16(pdu, 6 + (i * 2));
        }

        ApplyRegisterWrite(RegisterArea.HoldingRegister, startAddress, words);

        return BuildResponse(transactionId, unitId, pdu);
    }

    /// <summary>
    /// 应用一次寄存器写入。多寄存器点位被部分写入时，先读出当前值再改写对应字。
    /// </summary>
    private void ApplyRegisterWrite(RegisterArea area, int startAddress, ushort[] words)
    {
        var groups = new Dictionary<(string ComponentId, string TagName), List<(int Index, ushort Word)>>();
        var entries = new Dictionary<(string ComponentId, string TagName), BindingIndex.Entry>();

        for (var i = 0; i < words.Length; i++)
        {
            var address = startAddress + i;
            var entry = _index!.GetEntry(area, address);
            var key = (entry.Binding.ComponentId, entry.Binding.TagName);

            if (!groups.TryGetValue(key, out var items))
            {
                items = [];
                groups[key] = items;
                entries[key] = entry;
            }

            items.Add((i, words[i]));
        }

        foreach (var (key, items) in groups)
        {
            var entry = entries[key];
            var tag = entry.Tag;

            var raw = TagValueConverter.ToRaw(tag, GetEngineeringValue(entry));
            var currentWords = RegisterCodec.EncodeWords(tag.DataType, raw, entry.Binding.ByteOrder);

            foreach (var (index, word) in items)
            {
                var address = startAddress + index;
                currentWords[address - entry.Binding.StartAddress] = word;
            }

            var newRaw = RegisterCodec.DecodeWords(tag.DataType, currentWords, entry.Binding.ByteOrder);
            EnqueueWrite(entry, TagValueConverter.ToEngineering(tag, newRaw));
        }
    }

    private double GetEngineeringValue(BindingIndex.Entry entry) =>
        _run!.TryGetTagValue(entry.Binding.ComponentId, entry.Binding.TagName, out var value) ? value : 0;

    private void EnqueueWrite(BindingIndex.Entry entry, double engineeringValue) =>
        _run!.EnqueueWrite(entry.Binding.ComponentId, entry.Binding.TagName, engineeringValue, ProtocolId);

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
