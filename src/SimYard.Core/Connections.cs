namespace SimYard.Core;

/// <summary>组件之间的一条连线：把源端口的值送到目标端口。</summary>
/// <param name="SourceComponentId">源组件 Id。</param>
/// <param name="SourcePort">源端口名。</param>
/// <param name="TargetComponentId">目标组件 Id。</param>
/// <param name="TargetPort">目标端口名。</param>
public sealed record Connection(
    string SourceComponentId,
    string SourcePort,
    string TargetComponentId,
    string TargetPort);
