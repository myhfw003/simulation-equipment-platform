using SimYard.Core;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>
/// 光照传感器：测量温室内的光照度（lux）。
/// </summary>
/// <remarks>
/// <para>
/// 照度用 32 位无符号数存（2 个寄存器），1 lux/LSB：日照加上补光灯常会超过
/// 单个 16 位寄存器的量程，这是照度仪表的常规做法。
/// </para>
/// <para>
/// 量程默认 100000 lux（与过程模型的日照基准同量级）。补光灯全开叠加上日照会
/// 超出量程，此时读数封顶——这正是真实仪表的行为，也是「读数封顶不等于
/// 光照没有变化」这个教学点。
/// </para>
/// </remarks>
public sealed class LightSensor : EnvironmentSensor
{
    /// <summary>创建光照传感器。</summary>
    /// <param name="sampleSeconds">采样周期（秒）。</param>
    /// <param name="responseSeconds">响应时间（秒）。</param>
    /// <param name="noiseSigma">噪声标准差（lux）。</param>
    /// <param name="fullScale">量程上限（lux）。</param>
    /// <param name="seed">随机种子，保证可重放。</param>
    public LightSensor(
        double sampleSeconds = 1.0,
        double responseSeconds = 0.5,
        double noiseSigma = 200,
        double fullScale = 100000,
        ulong seed = 20260101)
        : base(sampleSeconds, responseSeconds, noiseSigma, seed)
    {
        FullScale = fullScale;
    }

    /// <inheritdoc />
    public override string Id { get; init; } = "light";

    /// <inheritdoc />
    protected override string PortName => "light";

    /// <inheritdoc />
    protected override string TagName => "light";

    /// <inheritdoc />
    protected override string TagDisplayName => "光照";

    /// <inheritdoc />
    protected override string Unit => "lx";

    /// <inheritdoc />
    protected override DataType StorageType => DataType.UInt32;

    /// <inheritdoc />
    protected override double Scale => 1;

    /// <inheritdoc />
    protected override double FullScale { get; }
}
