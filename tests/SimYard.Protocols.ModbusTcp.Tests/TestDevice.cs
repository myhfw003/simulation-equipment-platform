using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.Protocols.ModbusTcp.Tests;

/// <summary>
/// 测试用设备：声明温湿度测量值、风机给定值与一个 32 位累计量。
/// </summary>
internal sealed class TestDevice : IComponent
{
    private IComponentContext _context = null!;

    public string Id { get; } = "device";

    public IReadOnlyList<Port> Ports { get; } = [];

    public void Initialize(IComponentContext context)
    {
        _context = context;

        // 测量值：设备写、外部读。
        _context.DeclareTag(new Tag
        {
            Name = "temperature",
            DisplayName = "温度",
            DataType = DataType.Int16,
            Scale = 0.1,
            Unit = "℃",
        });

        _context.DeclareTag(new Tag
        {
            Name = "humidity",
            DisplayName = "湿度",
            DataType = DataType.UInt16,
            Scale = 0.1,
            Unit = "%RH",
        });

        // 累计量：双向可写，测试里用外部写入设置初值。
        _context.DeclareTag(new Tag
        {
            Name = "energy",
            DisplayName = "累计量",
            DataType = DataType.Int32,
            Access = TagAccess.ReadWrite,
        });

        // 给定值：外部写、设备读。
        _context.DeclareTag(new Tag { Name = "fanRun", DisplayName = "风机启停", DataType = DataType.Bool, Access = TagAccess.Write });
        _context.DeclareTag(new Tag { Name = "pumpRun", DisplayName = "水泵启停", DataType = DataType.Bool, Access = TagAccess.Write });
        _context.DeclareTag(new Tag { Name = "fanSpeed", DisplayName = "风机转速", DataType = DataType.UInt16, Access = TagAccess.Write });

        _context.WriteTag("temperature", 25.3);
        _context.WriteTag("humidity", 60.1);
    }

    public void ComputeOutputs(double dt)
    {
    }

    public void ApplyState(double dt)
    {
    }
}
