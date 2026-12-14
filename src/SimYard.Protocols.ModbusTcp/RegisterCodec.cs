using System.Buffers.Binary;
using SimYard.Core;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp;

/// <summary>
/// 点位原始值与 Modbus 寄存器字之间的编解码。
/// </summary>
internal static class RegisterCodec
{
    /// <summary>该数据类型占用的寄存器字数。</summary>
    public static int WordCount(DataType type) => type switch
    {
        DataType.Bool or DataType.Int16 or DataType.UInt16 => 1,
        DataType.Int32 or DataType.UInt32 or DataType.Float32 => 2,
        DataType.Float64 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>把原始值编码成按字节序排好的寄存器字。</summary>
    public static ushort[] EncodeWords(DataType type, double rawValue, ByteOrder order)
    {
        var bytes = EncodeBytes(type, rawValue);
        return order switch
        {
            ByteOrder.ABCD => ToWordsBigEndian(bytes),
            ByteOrder.BADC => ToWordsByteSwapped(bytes),
            ByteOrder.CDAB => Reverse(ToWordsBigEndian(bytes)),
            ByteOrder.DCBA => Reverse(ToWordsByteSwapped(bytes)),
            _ => throw new ArgumentOutOfRangeException(nameof(order)),
        };
    }

    /// <summary>把按字节序排好的寄存器字解码回原始值。</summary>
    public static double DecodeWords(DataType type, ushort[] words, ByteOrder order)
    {
        // 逆变换的顺序要与编码对称：字序交换要先还原字序，再还原字节序。
        var bytes = order switch
        {
            ByteOrder.ABCD => FromWordsBigEndian(words),
            ByteOrder.BADC => FromWordsByteSwapped(words),
            ByteOrder.CDAB => FromWordsBigEndian(Reverse(words)),
            ByteOrder.DCBA => FromWordsByteSwapped(Reverse(words)),
            _ => throw new ArgumentOutOfRangeException(nameof(order)),
        };

        return DecodeBytes(type, bytes);
    }

    private static byte[] EncodeBytes(DataType type, double rawValue) => type switch
    {
        DataType.Bool => BigEndian(BitConverter.GetBytes(rawValue != 0 ? (ushort)1 : (ushort)0)),
        DataType.Int16 => BigEndian(BitConverter.GetBytes((short)Math.Round(rawValue))),
        DataType.UInt16 => BigEndian(BitConverter.GetBytes((ushort)Math.Round(rawValue))),
        DataType.Int32 => BigEndian(BitConverter.GetBytes((int)Math.Round(rawValue))),
        DataType.UInt32 => BigEndian(BitConverter.GetBytes((uint)Math.Round(rawValue))),
        DataType.Float32 => BigEndian(BitConverter.GetBytes((float)rawValue)),
        DataType.Float64 => BigEndian(BitConverter.GetBytes(rawValue)),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static double DecodeBytes(DataType type, byte[] bytes) => type switch
    {
        DataType.Bool => bytes[^1] != 0 ? 1 : 0,
        DataType.Int16 => BinaryPrimitives.ReadInt16BigEndian(bytes),
        DataType.UInt16 => BinaryPrimitives.ReadUInt16BigEndian(bytes),
        DataType.Int32 => BinaryPrimitives.ReadInt32BigEndian(bytes),
        DataType.UInt32 => BinaryPrimitives.ReadUInt32BigEndian(bytes),
        DataType.Float32 => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(bytes)),
        DataType.Float64 => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(bytes)),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static byte[] BigEndian(byte[] bytes)
    {
        if (!BitConverter.IsLittleEndian)
        {
            return bytes;
        }

        var result = new byte[bytes.Length];
        Array.Reverse(bytes);
        bytes.CopyTo(result, 0);
        return result;
    }

    private static ushort[] ToWordsBigEndian(byte[] bytes)
    {
        var words = new ushort[bytes.Length / 2];
        for (var i = 0; i < words.Length; i++)
        {
            words[i] = (ushort)((bytes[i * 2] << 8) | bytes[(i * 2) + 1]);
        }

        return words;
    }

    private static ushort[] ToWordsByteSwapped(byte[] bytes)
    {
        var words = new ushort[bytes.Length / 2];
        for (var i = 0; i < words.Length; i++)
        {
            words[i] = (ushort)((bytes[(i * 2) + 1] << 8) | bytes[i * 2]);
        }

        return words;
    }

    private static byte[] FromWordsBigEndian(ushort[] words)
    {
        var bytes = new byte[words.Length * 2];
        for (var i = 0; i < words.Length; i++)
        {
            bytes[i * 2] = (byte)(words[i] >> 8);
            bytes[(i * 2) + 1] = (byte)(words[i] & 0xFF);
        }

        return bytes;
    }

    private static byte[] FromWordsByteSwapped(ushort[] words)
    {
        var bytes = new byte[words.Length * 2];
        for (var i = 0; i < words.Length; i++)
        {
            bytes[i * 2] = (byte)(words[i] & 0xFF);
            bytes[(i * 2) + 1] = (byte)(words[i] >> 8);
        }

        return bytes;
    }

    private static ushort[] Reverse(ushort[] words)
    {
        var result = new ushort[words.Length];
        for (var i = 0; i < words.Length; i++)
        {
            result[i] = words[words.Length - 1 - i];
        }

        return result;
    }
}
