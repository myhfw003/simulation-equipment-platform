using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>补光灯。开关加功率给定，开到位立即生效。</summary>
public sealed class GrowLight : IComponent
{
    private IComponentContext _context = null!;

    /// <summary>补光灯最大给定功率（W）；未指定额定功率时保留原 UInt16 量程。</summary>
    public double RatedPower { get; init; } = ushort.MaxValue;

    /// <inheritdoc />
    public string Id { get; init; } = "lamp";

    /// <inheritdoc />
    public IReadOnlyList<Port> Ports { get; } =
    [
        new("power", PortDirection.Out, PortKind.Analog),
    ];

    /// <inheritdoc />
    public void Initialize(IComponentContext context)
    {
        _context = context;

        _context.DeclareTag(new Tag
        {
            Name = "on",
            DisplayName = "补光灯开关",
            DataType = DataType.Bool,
            Access = TagAccess.Write,
        });

        _context.DeclareTag(new Tag
        {
            Name = "power",
            DisplayName = "补光功率",
            DataType = DataType.UInt16,
            Access = TagAccess.Write,
            Min = 0,
            Max = RatedPower,
            Unit = "W",
        });
    }

    /// <inheritdoc />
    public void ComputeOutputs(double dt)
    {
        var on = _context.TagValues.TryGetValue("on", out var onValue) && onValue != 0;
        var power = _context.TagValues.TryGetValue("power", out var powerValue) ? powerValue : 0;

        _context.WriteOutput("power", on ? Math.Max(0, power) : 0);
    }

    /// <inheritdoc />
    public void ApplyState(double dt)
    {
    }
}
