using System.Buffers.Binary;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp;

/// <summary>预览一次读请求的结果。</summary>
public sealed record ModbusPreviewResult(
    bool Ok,
    string? Error,
    byte FunctionCode,
    int UnitId,
    int StartAddress,
    int Quantity,
    string TransactionRequestHex,
    string TransactionResponseHex,
    ushort[] Words,
    IReadOnlyList<ModbusPreviewValue> Values);

/// <summary>预览里解码出来的一行。</summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="UnitId">站号。</param>
/// <param name="Area">寄存器区。</param>
/// <param name="DisplayAddress">该点位在请求范围内的起始显示地址。</param>
/// <param name="DataType">协议上的数据类型。</param>
/// <param name="Unit">工程单位。</param>
/// <param name="RawValue">解码出的原始值（未乘倍率）。</param>
/// <param name="Value">工程值（原始值 × 倍率 + 偏置）。</param>
/// <param name="WordCount">占用的字数。</param>
/// <param name="ByteOrder">字节序。</param>
public sealed record ModbusPreviewValue(
    string ComponentId,
    string TagName,
    int UnitId,
    string Area,
    int DisplayAddress,
    string DataType,
    string Unit,
    double RawValue,
    double Value,
    int WordCount,
    string ByteOrder);

/// <summary>
/// 把协议帧「预览」出来：不经过网络，直接读引擎当前值，用同一套编码器拼出请求与响应。
/// </summary>
/// <remarks>
/// <para>
/// 预览的帧必须与真从站发出的字节一模一样，所以这里复用从站的编解码（<see cref="RegisterCodec"/>）
/// 与地址索引（<see cref="BindingIndex"/>），不另写一份拼帧逻辑。
/// </para>
/// <para>
/// 只做读：预览不改任何点位，也不改任何寄存器。
/// </para>
/// </remarks>
public static class ModbusPreview
{
    /// <summary>预览一次 Modbus 读取（功能码 03 读保持寄存器 / 01 读线圈）。</summary>
    /// <param name="run">运行上下文。</param>
    /// <param name="area">寄存器区：保持寄存器或线圈。</param>
    /// <param name="startAddress">起始地址（协议里的 0 基地址）。</param>
    /// <param name="quantity">数量。寄存器最多 125 个字，线圈最多 2000 位。</param>
    /// <param name="unitId">站号。为 null 时用实例对外公布的站号。</param>
    /// <param name="transactionId">事务号。预览固定用 1。</param>
    public static ModbusPreviewResult Read(
        RunContext run,
        RegisterArea area,
        int startAddress,
        int quantity,
        int? unitId = null,
        ushort transactionId = 1)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (area is not (RegisterArea.HoldingRegister or RegisterArea.Coil))
        {
            return Fail(area, unitId ?? run.ConnectionInfo.UnitId, startAddress, quantity,
                "预览只支持读保持寄存器（03）与读线圈（01）。");
        }

        int max = area == RegisterArea.Coil ? 2000 : 125;
        if (startAddress < 0 || startAddress > ushort.MaxValue)
        {
            return Fail(area, unitId ?? run.ConnectionInfo.UnitId, startAddress, quantity,
                "起始地址超出范围（0–65535）。");
        }

        if (quantity is < 1 or > 2000 || (area == RegisterArea.HoldingRegister && quantity > 125))
        {
            return Fail(area, unitId ?? run.ConnectionInfo.UnitId, startAddress, quantity,
                area == RegisterArea.Coil
                    ? "数量必须在 1–2000 之间（线圈）。"
                    : "数量必须在 1–125 之间（保持寄存器）。");
        }

        // 默认站号：有分区时是第一个分区（共享端口下它由网关分配），没有分区时是实例默认站号。
        int defaultUnit = run.ModbusPartitions.Count > 0 ? run.ModbusPartitions[0].UnitId : run.ConnectionInfo.UnitId;
        int station = unitId ?? defaultUnit;
        if (station is < 0 or > 255)
        {
            return Fail(area, station, startAddress, quantity, "站号必须在 0–255 之间。");
        }

        RegisterBinding[] bindings = BindingsFor(run, station, out bool writable);
        BindingIndex index;
        try
        {
            index = new BindingIndex(bindings, run.FindTag);
        }
        catch (InvalidOperationException exception)
        {
            return Fail(area, station, startAddress, quantity, exception.Message);
        }

        byte function = area == RegisterArea.Coil ? ModbusFunction.ReadCoils : ModbusFunction.ReadHoldingRegisters;
        byte[] requestPdu = new byte[5];
        requestPdu[0] = function;
        BinaryPrimitives.WriteUInt16BigEndian(requestPdu.AsSpan(1), (ushort)startAddress);
        BinaryPrimitives.WriteUInt16BigEndian(requestPdu.AsSpan(3), (ushort)quantity);
        string tx = FrameHex(transactionId, (byte)station, requestPdu);

        // 逐地址取点位值。地址未映射按 Modbus 规矩抛非法数据地址——预览把它当成错误报出来，
        // 与真从站的行为一致，不悄悄吞掉。
        (string ComponentId, string TagName)[] points = new (string, string)[quantity];
        BindingIndex.Entry[] entries = new BindingIndex.Entry[quantity];
        try
        {
            for (int i = 0; i < quantity; i++)
            {
                BindingIndex.Entry entry = index.GetEntry(area, startAddress + i);
                entries[i] = entry;
                points[i] = (entry.Binding.ComponentId, entry.Binding.TagName);
            }
        }
        catch (ModbusException exception)
        {
            string hex = FrameHex(transactionId, (byte)station, [(byte)(function | 0x80), exception.Code]);
            return new ModbusPreviewResult(false,
                $"地址 {startAddress} 起没有全部映射到点位：协议会返回异常码 {exception.Code}（非法数据地址）。",
                function, station, startAddress, quantity, tx, hex, [], []);
        }

        double[] values = run.Engine.SnapshotValues(points);
        ushort[] words;
        string rx;
        if (area == RegisterArea.Coil)
        {
            words = new ushort[quantity];
            byte[] bits = new byte[(quantity + 7) / 8];
            for (int i = 0; i < quantity; i++)
            {
                words[i] = values[i] != 0 ? (ushort)1 : (ushort)0;
                if (words[i] != 0)
                {
                    bits[i / 8] |= (byte)(1 << (i % 8));
                }
            }

            byte[] responsePdu = new byte[2 + bits.Length];
            responsePdu[0] = function;
            responsePdu[1] = (byte)bits.Length;
            bits.CopyTo(responsePdu, 2);
            rx = FrameHex(transactionId, (byte)station, responsePdu);
        }
        else
        {
            words = new ushort[quantity];
            byte[] data = new byte[quantity * 2];
            for (int i = 0; i < quantity;)
            {
                int address = startAddress + i;
                BindingIndex.Entry entry = entries[i];
                ushort[] encoded = RegisterCodec.EncodeWords(
                    entry.Tag.DataType, TagValueConverter.ToRaw(entry.Tag, values[i]), entry.Binding.ByteOrder);
                for (int word = address - entry.Binding.StartAddress; word < encoded.Length && i < quantity; word++, i++)
                {
                    words[i] = encoded[word];
                    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 2), encoded[word]);
                }
            }

            byte[] responsePdu = new byte[2 + data.Length];
            responsePdu[0] = function;
            responsePdu[1] = (byte)data.Length;
            data.CopyTo(responsePdu, 2);
            rx = FrameHex(transactionId, (byte)station, responsePdu);
        }

        List<ModbusPreviewValue> decoded = Decode(run, area, startAddress, entries, values);
        _ = writable;
        return new ModbusPreviewResult(true, null, function, station, startAddress, quantity, tx, rx, words, decoded);
    }

    /// <summary>
    /// 取这个站号的绑定。有分区时取对应分区；没有分区时全部绑定挂在默认站号下。
    /// </summary>
    private static RegisterBinding[] BindingsFor(RunContext run, int unitId, out bool writable)
    {
        if (run.ModbusPartitions.Count == 0)
        {
            if (unitId != run.ConnectionInfo.UnitId)
            {
                writable = false;
                return [];
            }

            writable = true;
            return [.. run.RegisterBindings];
        }

        ModbusPartition? partition = run.ModbusPartitions.FirstOrDefault(item => item.UnitId == unitId);
        if (partition is null)
        {
            writable = false;
            return [];
        }

        writable = partition.Writable;
        return [.. partition.Bindings];
    }

    private static List<ModbusPreviewValue> Decode(
        RunContext run,
        RegisterArea area,
        int startAddress,
        BindingIndex.Entry[] entries,
        double[] values)
    {
        List<ModbusPreviewValue> decoded = [];
        // 一台设备的点位按顺序列出：同一个点位跨多个地址只出一行（取它第一次出现的位置）。
        HashSet<(string, string)> seen = [];
        for (int i = 0; i < entries.Length; i++)
        {
            BindingIndex.Entry entry = entries[i];
            string key = entry.Binding.ComponentId + "|" + entry.Binding.TagName;
            if (!seen.Add((entry.Binding.ComponentId, entry.Binding.TagName)))
            {
                continue;
            }

            double raw = TagValueConverter.ToRaw(entry.Tag, values[i]);
            decoded.Add(new ModbusPreviewValue(
                entry.Binding.ComponentId,
                entry.Tag.Name,
                run.ConnectionInfo.UnitId,
                area.ToString(),
                entry.Binding.DisplayAddress,
                entry.Tag.DataType.ToString(),
                entry.Tag.Unit,
                raw,
                TagValueConverter.ToEngineering(entry.Tag, raw),
                entry.Span,
                entry.Binding.ByteOrder.ToString()));
        }

        return decoded;
    }

    private static ModbusPreviewResult Fail(RegisterArea area, int unitId, int startAddress, int quantity, string error) =>
        new(false, error,
            area == RegisterArea.Coil ? ModbusFunction.ReadCoils : ModbusFunction.ReadHoldingRegisters,
            unitId, startAddress, quantity, string.Empty, string.Empty, [], []);

    /// <summary>MBAP 头 + PDU 的十六进制。事务号 0x0001、协议号 0。</summary>
    private static string FrameHex(ushort transactionId, byte unitId, byte[] pdu)
    {
        byte[] frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(pdu.Length + 1));
        frame[6] = unitId;
        pdu.CopyTo(frame.AsSpan(7));
        return Convert.ToHexString(frame);
    }
}
