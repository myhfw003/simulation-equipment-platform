using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Host.Contracts;

namespace SimYard.Host.Simulation;

/// <summary>
/// 运行实例快照的构造。REST 的 <c>GET /api/runs/{id}/snapshot</c> 与实时推送的
/// <c>Snapshot</c> 消息共用这一份，免得两处对不上。
/// </summary>
public static class RunSnapshots
{
    /// <summary>按实例当前的引擎状态构造快照。</summary>
    public static RunSnapshotDto Build(RunInstance run)
    {
        IReadOnlyList<ComponentDto> components = run.Engine.Components
            .OrderBy(component => component.Id, StringComparer.Ordinal)
            .Select(component =>
            {
                string type = run.ComponentTypes.GetValueOrDefault(component.Id, "Component");
                return new ComponentDto(component.Id, type, type);
            })
            .ToList();

        IReadOnlyDictionary<string, Tag> definitions = run.Context.Tags;
        IReadOnlyList<SnapshotTagDto> tags = run.Engine.Snapshot()
            .OrderBy(state => state.ComponentId, StringComparer.Ordinal)
            .ThenBy(state => state.TagName, StringComparer.Ordinal)
            .Select(state =>
            {
                definitions.TryGetValue(state.ComponentId + "." + state.TagName, out Tag? definition);
                return new SnapshotTagDto(
                    state.ComponentId, state.TagName,
                    definition?.DisplayName ?? state.TagName,
                    definition?.Unit ?? string.Empty,
                    definition?.Access.ToString() ?? "Read",
                    // 语义角色决定哪些点位能承载故障：界面据此给注入目标，不按点位名猜。
                    definition?.EffectiveSemantic.ToString() ?? "Measurement",
                    state.Value, state.Quality.ToString(),
                    definition?.Min ?? double.MinValue,
                    definition?.Max ?? double.MaxValue,
                    state.Timestamp);
            })
            .ToList();

        return new RunSnapshotDto(
            run.Id, run.State.ToString(), run.Speed, run.IsPaused, run.ElapsedSeconds,
            run.Engine.SimTime, run.Engine.StepSeconds, components, tags);
    }
}
