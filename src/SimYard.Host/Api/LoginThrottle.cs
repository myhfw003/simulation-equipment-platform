using System.Collections.Concurrent;

namespace SimYard.Host.Api;

/// <summary>
/// 登录失败计数与锁定。防止在线撞库，也防止拿同一个账号名反复试口令。
/// </summary>
/// <remarks>
/// <para>
/// 计数在进程内存里，重启即清空：这是防在线暴力破解的闸门，不是防离线爆破的（口令哈希用 PBKDF2，见
/// <see cref="SimYard.Storage.PasswordHasher"/>）。多节点部署时各节点各算各的，单节点够用。
/// </para>
/// <para>
/// 两把尺子一起用：按「账号 + 来源 IP」计失败，也按来源 IP 计失败。前者挡住针对某个账号的撞库，
/// 后者挡住一个来源同时试很多账号。任一把达到阈值即锁定一段时间。
/// </para>
/// </remarks>
public sealed class LoginThrottle
{
    /// <summary>默认允许的连续失败次数；达到即锁定。</summary>
    public const int DefaultMaxAttempts = 5;

    /// <summary>默认的失败计数窗口（秒）。</summary>
    public const int DefaultWindowSeconds = 300;

    /// <summary>默认的锁定时长（秒）。</summary>
    public const int DefaultLockoutSeconds = 60;

    private readonly ConcurrentDictionary<string, Attempt> _byAccount = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Attempt> _byIp = new(StringComparer.Ordinal);
    private readonly int _maxAttempts;
    private readonly TimeSpan _window;
    private readonly TimeSpan _lockout;

    /// <summary>按配置构造限流器。</summary>
    /// <param name="maxAttempts">窗口内允许的失败次数；小于 1 时不启用限流。</param>
    /// <param name="windowSeconds">失败计数窗口（秒）。</param>
    /// <param name="lockoutSeconds">触发限流后的锁定时长（秒）。</param>
    public LoginThrottle(int maxAttempts = DefaultMaxAttempts, int windowSeconds = DefaultWindowSeconds, int lockoutSeconds = DefaultLockoutSeconds)
    {
        _maxAttempts = maxAttempts < 1 ? 0 : maxAttempts;
        _window = TimeSpan.FromSeconds(windowSeconds <= 0 ? DefaultWindowSeconds : windowSeconds);
        _lockout = TimeSpan.FromSeconds(lockoutSeconds < 0 ? 0 : lockoutSeconds);
    }

    /// <summary>限流是否启用。</summary>
    public bool Enabled => _maxAttempts > 0;

    /// <summary>
    /// 该账号与来源 IP 现在是否被锁。锁定期间不再校验口令，直接回 429。
    /// </summary>
    public bool IsLocked(string userName, string sourceIp)
    {
        if (!Enabled)
        {
            return false;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        return LockedUntil(_byAccount, AccountKey(userName, sourceIp), now) is { } accountUntil && accountUntil > now
            || LockedUntil(_byIp, IpKey(sourceIp), now) is { } ipUntil && ipUntil > now;
    }

    /// <summary>锁定剩余秒数；没有锁定时返回 0。</summary>
    public int RetryAfterSeconds(string userName, string sourceIp)
    {
        if (!Enabled)
        {
            return 0;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset? until = LockedUntil(_byAccount, AccountKey(userName, sourceIp), now);
        DateTimeOffset? ipUntil = LockedUntil(_byIp, IpKey(sourceIp), now);
        if (ipUntil is { } value && (until is null || value > until))
        {
            until = value;
        }

        return until is null ? 0 : (int)Math.Ceiling((until.Value - now).TotalSeconds);
    }

    /// <summary>
    /// 记一次失败。达到阈值就锁定，并返回是否因此进入锁定。
    /// </summary>
    /// <param name="userName">尝试登录的账号名。</param>
    /// <param name="sourceIp">来源 IP。</param>
    /// <returns>本次失败是否触发了锁定。</returns>
    public bool RegisterFailure(string userName, string sourceIp)
    {
        if (!Enabled)
        {
            return false;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool accountLocked = Bump(_byAccount, AccountKey(userName, sourceIp), now);
        bool ipLocked = Bump(_byIp, IpKey(sourceIp), now);
        return accountLocked || ipLocked;
    }

    /// <summary>登录成功：清掉这把尺子上的计数。</summary>
    public void RegisterSuccess(string userName, string sourceIp)
    {
        _byAccount.TryRemove(AccountKey(userName, sourceIp), out _);
        _byIp.TryRemove(IpKey(sourceIp), out _);
    }

    /// <summary>
    /// 给一把尺子加一次失败计数；达到阈值就锁定。
    /// </summary>
    /// <returns>本次计数是否达到阈值（达到即已锁定）。</returns>
    private bool Bump(ConcurrentDictionary<string, Attempt> counters, string key, DateTimeOffset now)
    {
        bool reached = false;
        counters.AddOrUpdate(
            key,
            _ =>
            {
                // 第一次失败：计数为 1，达到阈值就锁。
                reached = 1 >= _maxAttempts;
                return reached ? new Attempt(now, 1, now + _lockout) : new Attempt(now, 1, null);
            },
            (_, current) =>
            {
                // 锁定还在生效：计数不再往上加。
                if (current.LockedUntil is { } until && until > now)
                {
                    reached = true;
                    return current;
                }

                // 锁定刚过或窗口已过：重新开始数。
                bool windowExpired = current.FirstFailure is { } first && now - first > _window;
                DateTimeOffset start = windowExpired ? now : current.FirstFailure;
                int count = windowExpired ? 1 : current.Count + 1;
                reached = count >= _maxAttempts;
                return reached
                    ? new Attempt(start, count, now + _lockout)
                    : new Attempt(start, count, null);
            });

        return reached;
    }

    private DateTimeOffset? LockedUntil(ConcurrentDictionary<string, Attempt> counters, string key, DateTimeOffset now)
    {
        if (!counters.TryGetValue(key, out Attempt? attempt) || attempt is null)
        {
            return null;
        }

        return attempt.LockedUntil is { } until && until > now ? until : null;
    }

    private static string AccountKey(string userName, string sourceIp) =>
        $"{userName.Trim().ToLowerInvariant()}|{sourceIp}";

    private static string IpKey(string sourceIp) => sourceIp;

    /// <summary>一把尺子上的计数状态。</summary>
    /// <param name="FirstFailure">窗口内第一次失败的时间。</param>
    /// <param name="Count">窗口内失败次数。</param>
    /// <param name="LockedUntil">锁定到什么时候；没锁定时为 null。</param>
    private sealed record Attempt(DateTimeOffset FirstFailure, int Count, DateTimeOffset? LockedUntil);
}
