using System.Security.Cryptography;
using System.Text;

namespace SimYard.Host.Simulation;

/// <summary>
/// 连接令牌：证明「我被允许连这台虚拟设备」的凭证。
/// </summary>
/// <remarks>
/// <para>
/// 令牌明文只在生成时给一次，服务端只留哈希——和共享实例的邀请码一个路子。
/// </para>
/// <para>
/// 令牌不随 Modbus 报文走（协议里没有放它的位置），而是用来换准入：
/// 出示令牌后，服务端把调用方的来源地址放进该实例的准入名单，
/// 那台机器之后的 Modbus 连接就通了。
/// </para>
/// </remarks>
public static class ConnectionToken
{
    /// <summary>去掉容易混淆的字符（I、O、0、1），抄写时不至于认错。</summary>
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>令牌长度。32 个字符选 16 位，约 80 位熵，猜不出来。</summary>
    public const int Length = 16;

    /// <summary>生成一个新令牌。</summary>
    public static string New()
    {
        Span<char> token = stackalloc char[Length];
        for (int index = 0; index < token.Length; index++)
        {
            token[index] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return new string(token);
    }

    /// <summary>令牌哈希。存这个，不存明文。</summary>
    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim())));

    /// <summary>比对令牌与存下来的哈希。用定长比较，避免按字节提前退出。</summary>
    public static bool Matches(string storedHash, string token)
    {
        if (string.IsNullOrWhiteSpace(storedHash) || string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        byte[] expected = Encoding.UTF8.GetBytes(storedHash);
        byte[] actual = Encoding.UTF8.GetBytes(Hash(token));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}
