using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>遮阳帘。开度给定 0~100，实际开度按行程时间线性移动，两端限位。</summary>
public sealed class Shade : IComponent
{
    private readonly double _travelSeconds;

    private IComponentContext _context = null!;
    private double _actualPosition;

    /// <summary>创建遮阳帘。</summary>
    /// <param name="travelSeconds">全程行程时间（秒）。</param>
    public Shade(double travelSeconds = 30.0) => _travelSeconds = travelSeconds;

    /// <inheritdoc />
    public string Id { get; init; } = "shade";

    /// <inheritdoc />
    public IReadOnlyList<Port> Ports { get; } =
    [
        new("position", PortDirection.Out, PortKind.Analog),
    ];

    /// <summary>当前实际开度（0~100）。</summary>
    public double ActualPosition => _actualPosition;

    /// <inheritdoc />
    public void Initialize(IComponentContext context)
    {
        _context = context;

        _context.DeclareTag(new Tag
        {
            Name = "position",
            DisplayName = "开度给定",
            DataType = DataType.UInt16,
            Access = TagAccess.Write,
            Min = 0,
            Max = 100,
            Unit = "%",
        });

        _context.DeclareTag(new Tag
        {
            Name = "positionActual",
            DisplayName = "实际开度",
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
        var target = _context.TagValues.TryGetValue("position", out var setpoint)
            ? Math.Clamp(setpoint, 0, 100)
            : 0;

        var maxRate = 100.0 / _travelSeconds;
        var delta = Math.Clamp(target - _actualPosition, -maxRate * dt, maxRate * dt);
        _actualPosition = Math.Clamp(_actualPosition + delta, 0, 100);

        _context.WriteTag("positionActual", _actualPosition);
        _context.WriteOutput("position", _actualPosition);
    }

    /// <inheritdoc />
    public void ApplyState(double dt)
    {
    }
}
