using System.Buffers.Binary;
using System.Net.Sockets;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>
/// 手写的 Modbus TCP 客户端，用于验证真实报文往返。
/// </summary>
internal sealed class ModbusTestClient : IAsyncDisposable
{
    private readonly TcpClient _client = new();
    private readonly NetworkStream _stream;
    private ushort _transactionId;

    public ModbusTestClient(string host, int port)
    {
        _client.Connect(host, port);
        _stream = _client.GetStream();
    }

    /// <summary>
    /// 发送一帧 PDU 且不等待回包。
    /// </summary>
    /// <remarks>
    /// 从站遇到不属于自己的站号会忽略这一帧，不回任何东西。
    /// 要验证这种行为，就不能等回包——等下去只会等到超时。
    /// </remarks>
    public async Task SendWithoutReplyAsync(byte unitId, byte[] pdu, int timeoutMilliseconds = 2000)
    {
        var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, _transactionId++);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(pdu.Length + 1));
        frame[6] = unitId;
        pdu.CopyTo(frame.AsSpan(7));

        using var timeout = new CancellationTokenSource(timeoutMilliseconds);
        await _stream.WriteAsync(frame, timeout.Token);
        await _stream.FlushAsync(timeout.Token);
    }

    /// <summary>发送一帧 PDU，返回响应 PDU（功能码 + 数据）。</summary>
    public async Task<byte[]> SendAsync(byte unitId, byte[] pdu, int timeoutMilliseconds = 2000)
    {
        // MBAP 头 7 字节：事务号 2 + 协议号 2 + 长度 2 + 单元号 1
        var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, _transactionId++);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(pdu.Length + 1));
        frame[6] = unitId;
        pdu.CopyTo(frame.AsSpan(7));

        using var timeout = new CancellationTokenSource(timeoutMilliseconds);
        await _stream.WriteAsync(frame, timeout.Token);
        await _stream.FlushAsync(timeout.Token);

        var header = new byte[7];
        await ReadExactAsync(header, timeout.Token);

        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        var body = new byte[length - 1];
        await ReadExactAsync(body, timeout.Token);

        return body;
    }

    private async Task ReadExactAsync(byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;

        while (offset < buffer.Length)
        {
            var read = await _stream.ReadAsync(buffer.AsMemory(offset), cancellationToken);
            if (read == 0)
            {
                throw new IOException("连接已被对端关闭。");
            }

            offset += read;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stream.Dispose();
        _client.Dispose();
        await Task.CompletedTask;
    }
}
