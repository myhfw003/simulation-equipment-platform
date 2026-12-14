using System.Security.Cryptography;
using System.Text;

namespace SimYard.Storage;

/// <summary>
/// 密码哈希。PBKDF2-HMAC-SHA256，格式 <c>pbkdf2$sha256$&lt;迭代&gt;$&lt;salt&gt;$&lt;hash&gt;</c>。
/// </summary>
/// <remarks>
/// 没有采用 ASP.NET Core Identity 的 PasswordHasher：为了三行功能引入 Identity
/// 全家桶（用户表、登录管理器、账号锁定策略）不划算，而这里只需要「校验密码」。
/// 格式带版本号，将来要换成 Identity 的哈希可以按前缀平滑迁移。
/// </remarks>
public static class PasswordHasher
{
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int DefaultIterations = 210_000;

    /// <summary>计算密码哈希。</summary>
    public static string Hash(string password, int iterations = DefaultIterations)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            HashSize);

        return $"pbkdf2$sha256${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>校验密码。哈希格式不认识或参数不对时返回 false，不抛异常。</summary>
    public static bool Verify(string password, string encoded)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(encoded))
        {
            return false;
        }

        var parts = encoded.Split('$');
        if (parts.Length != 5 || parts[0] != "pbkdf2" || parts[1] != "sha256")
        {
            return false;
        }

        if (!int.TryParse(parts[2], out var iterations) || iterations <= 0)
        {
            return false;
        }

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[3]);
            expected = Convert.FromBase64String(parts[4]);
        }
        catch (FormatException)
        {
            return false;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            expected.Length);

        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
