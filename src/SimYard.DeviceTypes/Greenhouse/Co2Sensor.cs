using SimYard.Core;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>
/// 二氧化碳传感器：测量温室内的 CO₂ 浓度（ppm）。
/// </summary>
/// <remarks>
/// <para>
/// 浓度用 16 位无符号数存，1 ppm/LSB，与需求规格 §7.4 的 M2 点表草案一致。
/// </para>
/// <para>
/// 采样周期默认 2 秒、响应时间默认 5 秒：CO₂ 分析仪比温湿度变送器慢得多，
/// 学生程序读到的是几分钟前的浓度。把响应时间调小可以让曲线更贴近过程量，
/// 这本身就是一个值得在课堂上讨论的取舍。
/// </para>
/// </remarks>
public sealed class Co2Sensor : EnvironmentSensor
{
    /// <summary>创建二氧化碳传感器。</summary>
    /// <param name="sampleSeconds">采样周期（秒）。</param>
    /// <param name="responseSeconds">响应时间（秒）。</param>
    /// <param name="noiseSigma">噪声标准差（ppm）。</param>
    /// <param name="fullScale">量程上限（ppm）。</param>
    /// <param name="seed">随机种子，保证可重放。</param>
    public Co2Sensor(
        double sampleSeconds = 2.0,
        double responseSeconds = 5.0,
        double noiseSigma = 5,
        double fullScale = 5000,
        ulong seed = 20260101)
        : base(sampleSeconds, responseSeconds, noiseSigma, seed)
    {
        FullScale = fullScale;
    }

    /// <inheritdoc />
    public override string Id { get; init; } = "co2";

    /// <inheritdoc />
    protected override string PortName => "co2";

    /// <inheritdoc />
    protected override string TagName => "co2";

    /// <inheritdoc />
    protected override string TagDisplayName => "二氧化碳浓度";

    /// <inheritdoc />
    protected override string Unit => "ppm";

    /// <inheritdoc />
    protected override DataType StorageType => DataType.UInt16;

    /// <inheritdoc />
    protected override double Scale => 1;

    /// <inheritdoc />
    protected override double FullScale { get; }
}
