namespace SimYard.Core.Engine;

/// <summary>已提交步上的一次真实状态转换；StepCount 从 1 开始，SimTime 为该步结束时刻。</summary>
public sealed record SimulationEvent(
    string EventId,
    string ComponentId,
    string TagName,
    long StepCount,
    DateTimeOffset SimTime);
