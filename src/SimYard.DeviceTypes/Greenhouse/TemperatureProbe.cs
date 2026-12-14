using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>
/// 单点温感：在所在温区的温度上叠加局部混风和光照，模拟探头热惯性、校准及独立噪声。
/// 只在采样时刷新点位，无独立时钟。局部气流不反写温区的整体热平衡。
/// </summary>
public sealed class TemperatureProbe : IComponent
{
    private IComponentContext _context = null!;
    private DeterministicRandom _noise = null!;
    private int _untilSample;
    private double _response;
    private double? _sensingTemperature;

    public required string Id { get; init; }
    public required int SampleSteps { get; init; }
    public int PhaseSteps { get; init; }
    public double ResponseSeconds { get; init; } = 3;
    public double OutdoorFraction { get; init; }
    public double FanFraction { get; init; }
    public double SolarRise { get; init; }
    public double Calibration { get; init; }
    public double NoiseSigma { get; init; }
    public ulong Seed { get; init; }

    public IReadOnlyList<Port> Ports { get; } =
    [
        new("temperature", PortDirection.In, PortKind.Analog),
        new("outside", PortDirection.In, PortKind.Analog),
        new("light", PortDirection.In, PortKind.Analog),
        new("fanSpeed", PortDirection.In, PortKind.Analog),
    ];

    public void Initialize(IComponentContext context)
    {
        _context = context;
        _noise = new DeterministicRandom(Seed);
        _untilSample = PhaseSteps == 0 ? SampleSteps : PhaseSteps;
        _context.DeclareTag(new Tag
        {
            Name = "temperature", DisplayName = "温度", Unit = "℃",
            DataType = DataType.Int16, Scale = 0.1, Min = -40, Max = 80,
            InitialQuality = TagQuality.Uncertain,
        });
    }

    public void ComputeOutputs(double dt)
    {
        bool sample = --_untilSample == 0;
        if (sample)
        {
            _untilSample = SampleSteps;
        }

        IReadOnlyDictionary<string, double> inputs = _context.Inputs;
        if (!inputs.TryGetValue("temperature", out double air)
            || !inputs.TryGetValue("outside", out double outside)
            || !inputs.TryGetValue("light", out double light))
        {
            return;
        }

        // 60000 lux 为默认日照基准。风机影响来自实际转速而非启停命令。
        double speed = Math.Clamp(inputs.GetValueOrDefault("fanSpeed") / 100, 0, 1);
        double mixture = OutdoorFraction + speed * FanFraction;
        double local = air + (outside - air) * mixture + SolarRise * (light / 60000);
        if (!_sensingTemperature.HasValue)
        {
            _sensingTemperature = local;
            _response = 1 - Math.Exp(-dt / ResponseSeconds);
        }
        else
        {
            _sensingTemperature += (local - _sensingTemperature.Value) * _response;
        }

        if (sample)
        {
            double measurement = _sensingTemperature.Value + Calibration + _noise.NextGaussian(NoiseSigma);
            _context.WriteTag("temperature", Math.Clamp(measurement, -40, 80));
        }
    }

    public void ApplyState(double dt)
    {
    }
}
