using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>加热器。开关加功率给定，实际功率按热惯性跟随。</summary>
public sealed class Heater : IComponent
{
    private readonly double _rampSeconds;

    private IComponentContext _context = null!;
    private double _actualPower;

    /// <summary>创建加热器。</summary>
    /// <param name="rampSeconds">功率跟随时间常数（秒）。</param>
    /// <param name="ratedPower">额定功率（W）。</param>
    public Heater(double rampSeconds = 10.0, double ratedPower = 800)
    {
        _rampSeconds = rampSeconds;
        RatedPower = ratedPower;
    }

    /// <summary>额定功率（W）。</summary>
    public double RatedPower { get; }

    /// <inheritdoc />
    public string Id { get; init; } = "heater";

    /// <inheritdoc />
    public IReadOnlyList<Port> Ports { get; } =
    [
        new("power", PortDirection.Out, PortKind.Analog),
    ];

    /// <summary>当前实际功率（W）。</summary>
    public double ActualPower => _actualPower;

    /// <inheritdoc />
    public void Initialize(IComponentContext context)
    {
        _context = context;

        _context.DeclareTag(new Tag
        {
            Name = "run",
            DisplayName = "加热器启停",
            DataType = DataType.Bool,
            Access = TagAccess.Write,
        });

        _context.DeclareTag(new Tag
        {
            Name = "powerSetpoint",
            DisplayName = "功率给定",
            DataType = DataType.UInt16,
            Access = TagAccess.Write,
            Min = 0,
            Max = RatedPower,
            Unit = "W",
        });

        _context.DeclareTag(new Tag
        {
            Name = "powerActual",
            DisplayName = "实际功率",
            DataType = DataType.UInt16,
            Access = TagAccess.Read,
            Min = 0,
            Max = RatedPower,
            Unit = "W",
        });
    }

    /// <inheritdoc />
    public void ComputeOutputs(double dt)
    {
        var run = _context.TagValues.TryGetValue("run", out var runValue) && runValue != 0;
        var setpoint = _context.TagValues.TryGetValue("powerSetpoint", out var setpointValue)
            ? setpointValue
            : 0;

        var target = run ? Math.Clamp(setpoint, 0, RatedPower) : 0;

        var maxRate = RatedPower / _rampSeconds;
        var delta = Math.Clamp(target - _actualPower, -maxRate * dt, maxRate * dt);
        _actualPower = Math.Clamp(_actualPower + delta, 0, RatedPower);

        _context.WriteTag("powerActual", _actualPower);
        _context.WriteOutput("power", _actualPower);
    }

    /// <inheritdoc />
    public void ApplyState(double dt)
    {
    }
}
