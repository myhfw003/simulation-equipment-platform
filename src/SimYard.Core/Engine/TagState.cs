namespace SimYard.Core.Engine;

/// <summary>点位的运行期状态。不可变，读者拿到的一定是一致快照。</summary>
/// <param name="ComponentId">所属组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="Value">工程值。</param>
/// <param name="Quality">质量戳。</param>
/// <param name="Timestamp">仿真时刻。</param>
public sealed record TagState(
    string ComponentId,
    string TagName,
    double Value,
    TagQuality Quality,
    DateTimeOffset Timestamp);
