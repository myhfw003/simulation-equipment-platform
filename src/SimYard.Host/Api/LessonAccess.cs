using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>角色只决定入口。具体课次的发布归属和领取名单由存储查询再约束。</summary>
public static class LessonAccess
{
    public static bool CanPublish(UserRole role) => role is UserRole.Teacher or UserRole.Admin;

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
