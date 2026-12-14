namespace SimYard.Core.Engine;

/// <summary>来自外部（协议或界面）的点位写入请求。</summary>
/// <param name="ComponentId">目标组件 Id。</param>
/// <param name="TagName">目标点位名。</param>
/// <param name="Value">工程值。</param>
/// <param name="Source">来源标识，用于审计。</param>
public sealed record TagWriteCommand(
    string ComponentId,
    string TagName,
    double Value,
    string Source);
