using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>
/// 温湿度变送器。按采样周期读取过程量，叠加噪声后写入点位；两次采样之间保持不变。
/// </summary>
/// <remarks>
/// 采样保持是刻意还原真实变送器的行为：学生程序轮询再快，也只能读到采样周期内的保持值。
/// </remarks>
public sealed class TemperatureHumiditySensor : IComponent
{
    private readonly double _sampleSeconds;
    private readonly double _temperatureNoise;
    private readonly double _humidityNoise;
    private readonly double _temperatureCalibration;
    private readonly double _humidityCalibration;
    private readonly DeterministicRandom _random;

    private IComponentContext _context = null!;
    private int _ticksSinceSample;
    private int _ticksPerSample;

    /// <summary>创建温湿度变送器。</summary>
    /// <param name="sampleSeconds">采样周期（秒）。</param>
    /// <param name="temperatureNoise">温度噪声标准差（℃）。</param>
    /// <param name="humidityNoise">湿度噪声标准差（%RH）。</param>
    /// <param name="seed">随机种子，保证可重放。</param>
    /// <param name="temperatureCalibration">温度校准偏差（℃）。同型号个体之间有差别。</param>
    /// <param name="humidityCalibration">湿度校准偏差（%RH）。</param>
    public TemperatureHumiditySensor(
        double sampleSeconds = 1.0,
        double temperatureNoise = 0.1,
        double humidityNoise = 0.5,
        ulong seed = 20260101,
        double temperatureCalibration = 0,
        double humidityCalibration = 0)
    {
        _sampleSeconds = sampleSeconds;
        _temperatureNoise = temperatureNoise;
        _humidityNoise = humidityNoise;
        _temperatureCalibration = temperatureCalibration;
        _humidityCalibration = humidityCalibration;
        _random = new DeterministicRandom(seed);
    }

    /// <inheritdoc />
    public string Id { get; init; } = "th";

    /// <inheritdoc />
    public IReadOnlyList<Port> Ports { get; } =
    [
        new("temperature", PortDirection.In, PortKind.Analog),
        new("humidity", PortDirection.In, PortKind.Analog),
    ];

    /// <inheritdoc />
    public void Initialize(IComponentContext context)
    {
        _context = context;

        _context.DeclareTag(new Tag
        {
            Name = "temperature",
            DisplayName = "温度",
            DataType = DataType.Int16,
            Scale = 0.1,
            InitialQuality = TagQuality.Uncertain,
            Min = -40,
            Max = 80,
            Unit = "℃",
        });

        _context.DeclareTag(new Tag
        {
            Name = "humidity",
            DisplayName = "湿度",
            DataType = DataType.UInt16,
            Scale = 0.1,
            InitialQuality = TagQuality.Uncertain,
            Min = 0,
            Max = 100,
            Unit = "%RH",
        });
    }

    /// <inheritdoc />
    public void ComputeOutputs(double dt)
    {
        // 按步数判定采样时刻：累加秒数会因浮点误差把 1 秒拖成 1.0000000001 秒。
        if (_ticksPerSample == 0)
        {
            _ticksPerSample = Math.Max(1, (int)Math.Round(_sampleSeconds / dt));
        }

        _ticksSinceSample++;
        if (_ticksSinceSample < _ticksPerSample)
        {
            return;
        }

        _ticksSinceSample = 0;

        // 第一步还没有上一轮发布的输入；此时保留 Uncertain，不把缺失输入当成零。
        if (!_context.Inputs.TryGetValue("temperature", out double sourceTemperature)
            || !_context.Inputs.TryGetValue("humidity", out double sourceHumidity))
        {
            return;
        }

        double temperature = sourceTemperature + _temperatureCalibration + _random.NextGaussian(_temperatureNoise);
        double humidity = sourceHumidity + _humidityCalibration + _random.NextGaussian(_humidityNoise);

        _context.WriteTag("temperature", Math.Clamp(temperature, -40, 80));
        _context.WriteTag("humidity", Math.Clamp(humidity, 0, 100));
    }

    /// <inheritdoc />
    public void ApplyState(double dt)
    {
    }
}
