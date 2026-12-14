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
    private readonly DeterministicRandom _random;

    private IComponentContext _context = null!;
    private int _ticksSinceSample;
    private int _ticksPerSample;

    /// <summary>创建温湿度变送器。</summary>
    /// <param name="sampleSeconds">采样周期（秒）。</param>
    /// <param name="temperatureNoise">温度噪声标准差（℃）。</param>
    /// <param name="humidityNoise">湿度噪声标准差（%RH）。</param>
    /// <param name="seed">随机种子，保证可重放。</param>
    public TemperatureHumiditySensor(
        double sampleSeconds = 1.0,
        double temperatureNoise = 0.1,
        double humidityNoise = 0.5,
        ulong seed = 20260101)
    {
        _sampleSeconds = sampleSeconds;
        _temperatureNoise = temperatureNoise;
        _humidityNoise = humidityNoise;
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

        var temperature = Read("temperature") + _random.NextGaussian(_temperatureNoise);
        var humidity = Read("humidity") + _random.NextGaussian(_humidityNoise);

        _context.WriteTag("temperature", Math.Clamp(temperature, -40, 80));
        _context.WriteTag("humidity", Math.Clamp(humidity, 0, 100));
    }

    /// <inheritdoc />
    public void ApplyState(double dt)
    {
    }

    private double Read(string portName) =>
        _context.Inputs.TryGetValue(portName, out var value) ? value : 0;
}
