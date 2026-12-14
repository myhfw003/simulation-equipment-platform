using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>喷淋阀。开到位立即生效。</summary>
public sealed class IrrigationValve : IComponent
{
    private IComponentContext _context = null!;

    /// <inheritdoc />
    public string Id { get; init; } = "valve";

    /// <inheritdoc />
    public IReadOnlyList<Port> Ports { get; } =
    [
        new("flow", PortDirection.Out, PortKind.Digital),
    ];

    /// <inheritdoc />
    public void Initialize(IComponentContext context)
    {
        _context = context;

        _context.DeclareTag(new Tag
        {
            Name = "open",
            DisplayName = "阀门开度",
            DataType = DataType.Bool,
            Access = TagAccess.Write,
        });
    }

    /// <inheritdoc />
    public void ComputeOutputs(double dt)
    {
        var open = _context.TagValues.TryGetValue("open", out var value) && value != 0;
        _context.WriteOutput("flow", open ? 1 : 0);
    }

    /// <inheritdoc />
    public void ApplyState(double dt)
    {
    }
}
