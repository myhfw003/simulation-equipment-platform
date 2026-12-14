using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>
/// 风机。线圈控制启停，转速给定点控制转速，实际转速按爬升时间线性跟随。
/// </summary>
/// <remarks>
/// 转速不是瞬变的：学生上位机写完指令后要等电机跟上来，这也是真实设备要处理的问题。
/// </remarks>
public sealed class Fan : IComponent
{
    private readonly double _rampSeconds;

    private IComponentContext _context = null!;
    private double _actualSpeed;

    /// <summary>创建风机。</summary>
    /// <param name="rampSeconds">从 0 到 100% 所需的爬升时间（秒）。</param>
    public Fan(double rampSeconds = 5.0) => _rampSeconds = rampSeconds;

    /// <inheritdoc />
    public string Id { get; init; } = "fan";

    /// <inheritdoc />
    public IReadOnlyList<Port> Ports { get; } =
    [
        new("speed", PortDirection.Out, PortKind.Analog),
    ];

    /// <summary>当前实际转速（0~100）。</summary>
    public double ActualSpeed => _actualSpeed;

    /// <inheritdoc />
    public void Initialize(IComponentContext context)
    {
        _context = context;

        _context.DeclareTag(new Tag
        {
            Name = "run",
            DisplayName = "风机启停",
            DataType = DataType.Bool,
            Access = TagAccess.Write,
        });

        _context.DeclareTag(new Tag
        {
            Name = "speedSetpoint",
            DisplayName = "转速给定",
            DataType = DataType.UInt16,
            Access = TagAccess.Write,
            Min = 0,
            Max = 100,
            Unit = "%",
        }, 100);

        _context.DeclareTag(new Tag
        {
            Name = "speedActual",
            DisplayName = "实际转速",
            DataType = DataType.UInt16,
            Access = TagAccess.Read,
            Min = 0,
            Max = 100,
            Unit = "%",
        });
    }

    /// <inheritdoc />
    public void ComputeOutputs(double dt)
    {
        var run = _context.TagValues.TryGetValue("run", out var runValue) && runValue != 0;
        var setpoint = _context.TagValues.TryGetValue("speedSetpoint", out var setpointValue)
            ? setpointValue
            : 0;

        var target = run ? Math.Clamp(setpoint, 0, 100) : 0;

        var maxRate = 100.0 / _rampSeconds;
        var delta = Math.Clamp(target - _actualSpeed, -maxRate * dt, maxRate * dt);
        _actualSpeed = Math.Clamp(_actualSpeed + delta, 0, 100);

        _context.WriteTag("speedActual", _actualSpeed);
        _context.WriteOutput("speed", _actualSpeed);
    }

    /// <inheritdoc />
    public void ApplyState(double dt)
    {
    }
}
