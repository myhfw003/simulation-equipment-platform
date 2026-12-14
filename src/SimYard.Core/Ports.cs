namespace SimYard.Core;

/// <summary>端口方向。</summary>
public enum PortDirection
{
    /// <summary>输入端口，值来自其他组件的连线。</summary>
    In,

    /// <summary>输出端口，值送给其他组件。</summary>
    Out,
}

/// <summary>端口承载的数据类别。</summary>
public enum PortKind
{
    /// <summary>连续量。</summary>
    Analog,

    /// <summary>布尔量。</summary>
    Digital,

    /// <summary>枚举量。</summary>
    Enum,
}

/// <summary>组件对外暴露的一个输入或输出端口。</summary>
/// <param name="Name">端口名，在组件内唯一。</param>
/// <param name="Direction">方向。</param>
/// <param name="Kind">数据类别。</param>
public sealed record Port(string Name, PortDirection Direction, PortKind Kind);
