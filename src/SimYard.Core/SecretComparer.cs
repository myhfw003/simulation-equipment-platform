using System.Security.Cryptography;
using System.Text;

namespace SimYard.Core;

/// <summary>
/// 口令与共享密钥的定长比较。
/// </summary>
/// <remarks>
/// 普通字符串比较会在第一个不同的字节上返回，比较耗时会随「匹配了多长的前缀」变化，
/// 攻击者据此可以逐字节推出密钥。定长比较把时间固定住。
/// </remarks>
public static class SecretComparer
{
    /// <summary>
    /// 比对两个密钥。任一为空、长度不同或内容不同都返回 false。
    /// </summary>
    /// <param name="expected">服务端保存的密钥。</param>
    /// <param name="provided">调用方提供的密钥。</param>
    public static bool Matches(string? expected, string? provided)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(provided))
        {
            return false;
        }

        byte[] left = Encoding.UTF8.GetBytes(expected);
        byte[] right = Encoding.UTF8.GetBytes(provided);

        // 长度不同必须直接返回 false：FixedTimeEquals 要求等长。
        // 长度本身不是秘密（密钥长度通常已知），泄露长度不构成实质风险。
        if (left.Length != right.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(left, right);
    }
}
