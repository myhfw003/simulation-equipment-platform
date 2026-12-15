using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>角色只决定入口。具体课次的发布归属和领取名单由存储查询再约束。</summary>
public static class LessonAccess
{
    public static bool CanPublish(UserRole role) => role is UserRole.Teacher or UserRole.Admin;

    /// <summary>
    /// 教师与管理员可以巡视全部运行实例（需求规格 §3 的教师主路径含「巡视各组状态」）。
    /// 这只是查看权：连接凭据、接线单、激活与写入仍只对归属者开放。
    /// </summary>
    public static bool CanViewAllInstances(UserRole role) => role is UserRole.Teacher or UserRole.Admin;

    public static bool CanClaim(UserRole role) => role == UserRole.Student;

    public static bool CanUseTemplate(string userName, SceneTemplateRecord template) =>
        template.IsPublic || template.OwnerId.Equals(userName, StringComparison.Ordinal);

    public static bool CanReadWiring(string userName, string ownerId) =>
        !string.IsNullOrWhiteSpace(userName) && userName.Equals(ownerId, StringComparison.Ordinal);

    public static bool CanReviewExperiment(UserRole role, string viewer, string publisher) =>
        CanPublish(role) && !string.IsNullOrWhiteSpace(viewer) && viewer == publisher;

    public static bool CanReportObservation(UserRole role, string viewer, string owner) =>
        CanClaim(role) && !string.IsNullOrWhiteSpace(viewer) && viewer == owner;
}
