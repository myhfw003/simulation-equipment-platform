using SimYard.Core;
using SimYard.Scenes;

namespace SimYard.Host.Simulation;

/// <summary>发布时显式选择的诊断方案。场景由 Scenes 创建，点位必须存在于本次冻结运行。</summary>
internal sealed record ExperimentProfile(
    string Kind, Func<SceneTemplate> CreateScene, IReadOnlyList<string> ObservationKinds, Func<Tag, bool> IsTarget)
{
    // 新方案在 Scenes 定义场景，在此登记唯一 Kind、工厂、观察动作和点位规则。
    // 发布时调用工厂，领取时只按 Kind 找规则、从冻结快照建场景。规则不兼容时另用新 Kind，
    // 否则旧课重跑会套用新判据。真值事件由场景组件发出，不在此登记发生时间。
    private static readonly ExperimentProfile[] Registered =
    [
        new("heat", () => GreenhouseTemplate.CreateHeatLesson(), ["overheat", "offline", "recovery"],
            tag => tag.Name == "temperature" && tag.Access != TagAccess.Write),
    ];

    public static ExperimentProfile? Find(string? kind) =>
        Registered.SingleOrDefault(profile => profile.Kind == kind);

    public bool Accepts(IReadOnlyDictionary<string, Tag> tags, string kind, string tagId) =>
        ObservationKinds.Contains(kind, StringComparer.Ordinal)
        && !string.IsNullOrWhiteSpace(tagId)
        && tags.TryGetValue(tagId, out Tag? tag)
        && IsTarget(tag);
}
