using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace SimYard.Storage;

/// <summary>
/// 设备改名后的存量数据订正。
/// </summary>
/// <remarks>
/// <para>
/// 组件类型名是模板 JSON 的一部分。改了名，库里存着旧名字的模板与课次快照就构建不了：
/// 课次快照是冻结的，改不了；模板能改，但要有人记得改。
/// </para>
/// <para>
/// 留着旧名继续注册也不是办法：名字统一了却挂着个旧尾巴，后面每次看到都要想一遍这是什么。
/// 所以旧名不再注册，存量数据在启动时统一改过来。改名对照由设备注册表声明
/// （见 <c>GreenhouseTemplate.TypeRenames</c>），避免两处各记一份而走偏。
/// </para>
/// <para>
/// 订正幂等：改过的行不会再被改动。课次摘要就是快照内容的哈希，快照变了摘要要跟着重算，
/// 否则读课次时会因摘要不一致而报错。
/// </para>
/// </remarks>
public sealed class SceneTypeRenameService(AppDbContext database, ILogger<SceneTypeRenameService> logger)
{
    /// <summary>
    /// 订正存量数据里的组件类型名。
    /// </summary>
    /// <param name="renames">旧名到新名的对照。空对照表示没有要改的。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>改动的行数（模板与课次快照合计）。</returns>
    public async Task<int> ApplyAsync(
        IReadOnlyList<(string OldType, string NewType)> renames,
        CancellationToken cancellationToken = default)
    {
        int changed = 0;
        foreach ((string oldType, string newType) in renames)
        {
            changed += await RenameTemplatesAsync(oldType, newType, cancellationToken);
            changed += await RenameLessonsAsync(oldType, newType, cancellationToken);
        }

        return changed;
    }

    private async Task<int> RenameTemplatesAsync(string oldType, string newType, CancellationToken cancellationToken)
    {
        List<SceneTemplateRecord> templates = await database.SceneTemplates
            .Where(template => template.Json.Contains(oldType))
            .ToListAsync(cancellationToken);

        int changed = 0;
        foreach (SceneTemplateRecord template in templates)
        {
            string? updated = Rewrite(template.Json, oldType, newType);
            if (updated is null)
            {
                logger.LogWarning(
                    "模板 {Id} 里含有旧类型名 {OldType}，但没能改写，跳过。", template.Id, oldType);
                continue;
            }

            template.Json = updated;
            changed++;
        }

        if (changed > 0)
        {
            await database.SaveChangesAsync(cancellationToken);
        }

        return changed;
    }

    private async Task<int> RenameLessonsAsync(string oldType, string newType, CancellationToken cancellationToken)
    {
        List<LessonPublicationRow> lessons = await database.Set<LessonPublicationRow>()
            .Where(lesson => lesson.SnapshotJson.Contains(oldType))
            .ToListAsync(cancellationToken);

        int changed = 0;
        foreach (LessonPublicationRow lesson in lessons)
        {
            string? updated = Rewrite(lesson.SnapshotJson, oldType, newType);
            if (updated is null)
            {
                logger.LogWarning(
                    "课次 {Id} 里含有旧类型名 {OldType}，但没能改写，跳过。", lesson.Id, oldType);
                continue;
            }

            // 摘要就是快照内容的哈希：快照变了，摘要必须跟着重算。
            string hash = LessonPublicationService.HashSnapshot(updated);
            await database.Set<LessonPublicationRow>()
                .Where(item => item.Id == lesson.Id)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(item => item.SnapshotJson, updated)
                    .SetProperty(item => item.SnapshotHash, hash), cancellationToken);
            changed++;
        }

        return changed;
    }

    /// <summary>
    /// 把 JSON 里组件的类型名换成新名。没改到就返回 <c>null</c>。
    /// </summary>
    /// <remarks>
    /// 用 JSON 节点改而不是字符串替换：只有 <c>components[].type</c> 该动，
    /// 模板正文里别处出现的同名文字不受影响。
    /// </remarks>
    private static string? Rewrite(string json, string oldType, string newType)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (root?["components"] is not JsonArray components)
        {
            return null;
        }

        bool changed = false;
        foreach (JsonNode? component in components)
        {
            if (component?["type"] is JsonValue value
                && value.TryGetValue<string>(out string? type)
                && string.Equals(type, oldType, StringComparison.Ordinal))
            {
                component["type"] = newType;
                changed = true;
            }
        }

        return changed
            ? root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })
            : null;
    }
}
