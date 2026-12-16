using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>
/// 环境传感器的共同行为：按采样周期把过程量写进点位，两次采样之间保持不变；
/// 叠加一阶滞后（真实仪表不会瞬间跟上变化）与高斯噪声；读数超出量程时封顶。
/// </summary>
/// <remarks>
/// <para>
/// 采样保持是刻意还原真实变送器的行为：学生程序轮询再快，也只能读到采样周期内的保持值。
/// </para>
/// <para>
/// 组件 Id 由具体传感器声明（<see cref="IComponent.Id"/>）：基类不重复声明，
/// 否则派生类的同名成员会把接口实现遮蔽掉，引擎里注册的就是基类的默认值。
/// </para>
/// <para>
/// 停测、漂移、噪声等故障由内核统一施加（见 <c>SimYard.Core.FaultRule</c>），
/// 本类只负责测量本身。质量点若声明为镜像点，其数值由内核随测量点同步。
/// </para>
/// </remarks>
public abstract class EnvironmentSensor : IComponent
{
    private readonly double _sampleSeconds;
    private readonly double _responseSeconds;
    private readonly double _noiseSigma;
    private readonly DeterministicRandom _random;

    private IComponentContext _context = null!;
    private int _ticksSinceSample;
    private int _ticksPerSample;
    private double _response;
    private double _reading;
    private bool _hasReading;

    /// <summary>创建环境传感器。</summary>
    /// <param name="sampleSeconds">采样周期（秒）。</param>
    /// <param name="responseSeconds">响应时间（秒），一阶滞后的时间常数。</param>
    /// <param name="noiseSigma">噪声标准差。</param>
    /// <param name="seed">随机种子，保证可重放。</param>
    protected EnvironmentSensor(double sampleSeconds, double responseSeconds, double noiseSigma, ulong seed)
    {
        _sampleSeconds = sampleSeconds;
        _responseSeconds = responseSeconds;
        _noiseSigma = noiseSigma;
        _random = new DeterministicRandom(seed);
        // 端口名是常量表达式，取自具体传感器，因此在基类构造时确定是安全的。
        Ports = [new(PortName, PortDirection.In, PortKind.Analog)];
    }

    /// <inheritdoc />
    public abstract string Id { get; init; }

    /// <summary>是否声明质量镜像点。寄存器客户端需要一个数值点才知道仪表停测了。</summary>
    public bool ExposeQualityPoint { get; init; }

    /// <summary>输入端口名，与过程组件的输出端口同名。</summary>
    protected abstract string PortName { get; }

    /// <summary>测量点位名。</summary>
    protected abstract string TagName { get; }

    /// <summary>测量点位的中文显示名。</summary>
    protected abstract string TagDisplayName { get; }

    /// <summary>工程单位。</summary>
    protected abstract string Unit { get; }

    /// <summary>寄存器里的存储类型。</summary>
    protected abstract DataType StorageType { get; }

    /// <summary>工程值 = 原始值 × Scale + Offset 中的倍率。</summary>
    protected abstract double Scale { get; }

    /// <summary>量程上限。读数超过它就封顶，与真实仪表一致。</summary>
    protected abstract double FullScale { get; }

    /// <inheritdoc />
    public IReadOnlyList<Port> Ports { get; }

    /// <inheritdoc />
    public void Initialize(IComponentContext context)
    {
        _context = context;

        // 输入端口由具体传感器声明；这里只登记点位。
        _context.DeclareTag(new Tag
        {
            Name = TagName,
            DisplayName = TagDisplayName,
            DataType = StorageType,
            Scale = Scale,
            Min = 0,
            Max = FullScale,
            Unit = Unit,
            InitialQuality = TagQuality.Uncertain,
        });

        // 用独立数值点让寄存器客户端识别停测。数值由内核随测量点同步，设备自己不写。
        if (ExposeQualityPoint)
        {
            _context.DeclareTag(new Tag
            {
                Name = "quality",
                DisplayName = TagDisplayName + "质量（0 正常、1 停测、2 未就绪）",
                DataType = DataType.UInt16,
                Min = 0,
                Max = 2,
                Semantic = TagSemantic.Quality,
                QualityMirrorOf = TagName,
            }, (int)TagQuality.Uncertain);
        }
    }

    /// <inheritdoc />
    public void ComputeOutputs(double dt)
    {
        // 按步数判定采样时刻：累加秒数会因浮点误差把 1 秒拖成 1.0000000001 秒。
        if (_ticksPerSample == 0)
        {
            _ticksPerSample = Math.Max(1, (int)Math.Round(_sampleSeconds / dt));
        }

        // 滞后每步都在算：仪表的机械与光学响应是连续的，与采样周期无关。
        if (!_context.Inputs.TryGetValue(PortName, out double source))
        {
            // 第一步还没有上一轮发布的输入；此时保留 Uncertain，不把缺失输入当成零。
            return;
        }

        if (!_hasReading)
        {
            _reading = source;
            _hasReading = true;
            _response = 1 - Math.Exp(-dt / _responseSeconds);
        }
        else
        {
            _reading += (source - _reading) * _response;
        }

        _ticksSinceSample++;
        if (_ticksSinceSample < _ticksPerSample)
        {
            return;
        }

        _ticksSinceSample = 0;

        double measurement = _reading + _random.NextGaussian(_noiseSigma);
        measurement = Math.Clamp(measurement, 0, FullScale);
        if (!double.IsFinite(measurement))
        {
            // 数值无效时先置坏质量：quality 标签必须与引擎里的质量一致，
            // 否则寄存器说「正常」、引擎说「坏」，两路协议会打架。
            _context.MarkUnavailable(TagName);
            return;
        }

        _context.WriteTag(TagName, measurement);
    }

    /// <inheritdoc />
    public void ApplyState(double dt)
    {
    }
}
