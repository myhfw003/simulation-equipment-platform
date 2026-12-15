using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>
/// 单点温感：在所在温区的温度上叠加局部混风和光照，模拟探头热惯性、校准及独立噪声。
/// 只在采样时刷新点位，无独立时钟。局部气流不反写温区的整体热平衡。
/// </summary>
/// <remarks>
/// 停测、漂移、噪声等故障由内核统一施加（见 <c>SimYard.Core.FaultRule</c>），
/// 本类只负责测量本身。质量点若声明为镜像点，其数值由内核随目标点位同步。
/// </remarks>
public sealed class TemperatureProbe : IComponent
{
    private IComponentContext _context = null!;
    private DeterministicRandom _noise = null!;
    private int _untilSample;
    private double _response;
    private double? _sensingTemperature;
    private bool _heatActive;
    private bool _overheatReported;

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
    public double? OverheatCelsius { get; init; }

    /// <summary>是否声明质量镜像点。寄存器客户端需要一个数值点才知道探头停测了。</summary>
    public bool ExposeQualityPoint { get; init; }

    public IReadOnlyList<Port> Ports { get; } =
    [
        new("temperature", PortDirection.In, PortKind.Analog),
        new("outside", PortDirection.In, PortKind.Analog),
        new("light", PortDirection.In, PortKind.Analog),
        new("fanSpeed", PortDirection.In, PortKind.Analog),
        new("heatActive", PortDirection.In, PortKind.Digital),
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

        // 用独立数值点让寄存器客户端识别停测。它描述温度读数，不代表设备的网络连接状态。
        // 数值由内核随 temperature 的质量同步，设备自己不写。
        if (ExposeQualityPoint)
        {
            _context.DeclareTag(new Tag
            {
                Name = "quality", DisplayName = "温度质量（0 正常、1 停测、2 未就绪）",
                DataType = DataType.UInt16, Min = 0, Max = 2,
                Semantic = TagSemantic.Quality,
                QualityMirrorOf = "temperature",
            }, (int)TagQuality.Uncertain);
        }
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

        if (!sample)
        {
            return;
        }

        double measurement = _sensingTemperature.Value + Calibration + _noise.NextGaussian(NoiseSigma);
        measurement = Math.Clamp(measurement, -40, 80);
        if (OverheatCelsius.HasValue)
        {
            // 报警课程使用与 0.1℃ 寄存器相同的显示分辨率，避免两路协议在临界值处产生分歧。
            measurement = Math.Round(measurement * 10) / 10;
        }

        if (!double.IsFinite(measurement))
        {
            // 数值无效时先置坏质量：quality 标签必须与引擎里的质量一致，
            // 否则寄存器说「正常」、引擎说「坏」，两路协议会打架。
            _context.MarkUnavailable("temperature");
            return;
        }

        _context.WriteTag("temperature", measurement);

        // 一次运行只记录首次达标的有效读数。热源启动不保证越阈，临界值附近抖动也不重复计入。
        if (!_overheatReported && OverheatCelsius is double threshold && measurement >= threshold)
        {
            _overheatReported = true;
            _context.RecordEvent("overheat", "temperature");
        }
    }

    public void ApplyState(double dt)
    {
        // 读双缓冲刚提交的实际热源输出，而非据预定时刻倒推。
        if (OverheatCelsius.HasValue && _context.Inputs.TryGetValue("heatActive", out double power)
            && _heatActive != (power != 0))
        {
            _heatActive = power != 0;
            _context.RecordEvent(_heatActive ? "heat.on" : "heat.off", "temperature");
        }
    }
}
