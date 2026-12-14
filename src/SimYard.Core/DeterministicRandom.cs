namespace SimYard.Core;

/// <summary>
/// 可重放的伪随机数发生器（xorshift64*）。
/// </summary>
/// <remarks>
/// 不用 <see cref="System.Random"/>：它的算法在不同 .NET 版本间可能变化，
/// 而仿真结果需要跨版本、跨平台逐位一致。
/// </remarks>
public sealed class DeterministicRandom
{
    private const ulong GoldenGamma = 0x9E3779B97F4A7C15UL;
    private const ulong Multiplier = 0x2545F4914F6CDD1DUL;

    private ulong _state;

    /// <summary>用种子创建发生器。</summary>
    public DeterministicRandom(ulong seed) => _state = seed == 0 ? GoldenGamma : seed;

    /// <summary>下一个 64 位随机数。</summary>
    public ulong NextUInt64()
    {
        _state ^= _state >> 12;
        _state ^= _state << 25;
        _state ^= _state >> 27;
        return _state * Multiplier;
    }

    /// <summary>下一个 [0, 1) 之间的随机数。</summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);

    /// <summary>下一个标准正态分布样本（Box-Muller 变换）。</summary>
    public double NextGaussian(double sigma = 1.0)
    {
        var u1 = 1.0 - NextDouble();
        var u2 = NextDouble();
        return sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
