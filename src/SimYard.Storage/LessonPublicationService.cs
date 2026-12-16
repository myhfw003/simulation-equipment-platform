using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace SimYard.Storage;

/// <summary>已存场景不能通过发布摘要校验，不能再据此创建实验实例。</summary>
public sealed class LessonSnapshotException() : InvalidOperationException("实验快照与发布摘要不一致。");

/// <summary>每次发布生成新 Id。摘要标识场景和点表内容，不包含任务说明、名单或运行信息。</summary>
public sealed record LessonPublicationSummary(
    int Id, string Title, string OwnerId, string Instructions, string SnapshotHash, DateTimeOffset PublishedAt,
    string? ExperimentKind = null);

/// <summary>领取使用的不可变快照。OwnerId 是发布者登录名，与现有模板接口一致。</summary>
public sealed record LessonPublication(
    int Id, string Title, string OwnerId, string Instructions, string SnapshotHash, DateTimeOffset PublishedAt,
    string SnapshotJson, string? ExperimentKind = null);

/// <summary>课堂总览里的一个课次：标题、版本与名单。</summary>
/// <param name="Id">课次 Id。</param>
/// <param name="Title">标题。</param>
/// <param name="SnapshotHash">场景版本摘要。</param>
/// <param name="PublishedAt">发布时间。</param>
/// <param name="ExperimentKind">实验类型标识。普通课次为 null。</param>
/// <param name="Students">名单里的学生登录名。</param>
public sealed record ClassroomLesson(
    int Id, string Title, string SnapshotHash, DateTimeOffset PublishedAt, string? ExperimentKind,
    IReadOnlyList<string> Students);

internal sealed class LessonPublicationRow
{
    public int Id { get; private set; }
    public required int OwnerAccountId { get; init; }
    public UserAccount Owner { get; private set; } = null!;
    public required string Title { get; init; }
    public required string Instructions { get; init; }
    public required string SnapshotJson { get; init; }
    public required string SnapshotHash { get; init; }
    public required DateTimeOffset PublishedAt { get; init; }
    // 旧版课次和普通接线练习为 null。是否建账以发布时的声明为准，不从设备名或场景内容猜测。
    public string? ExperimentKind { get; init; }
    public List<LessonRecipient> Recipients { get; } = [];
}

internal sealed class LessonRecipient
{
    public int PublicationId { get; private set; }
    public LessonPublicationRow Publication { get; private set; } = null!;
    public required int StudentAccountId { get; init; }
    public UserAccount Student { get; private set; } = null!;
}

/// <summary>发布实验及其名单；学生领取后的运行实例、端口和凭据不入库。</summary>
public sealed class LessonPublicationService(AppDbContext database)
{
    public Task<LessonPublication> PublishAsync(
        string owner,
        string title,
        string snapshotJson,
        IReadOnlyCollection<string> studentUserNames,
        string instructions,
        CancellationToken cancellationToken = default) =>
        PublishAsync(owner, title, snapshotJson, studentUserNames, instructions, null, cancellationToken);

    /// <summary>
    /// 快照由宿主使用场景构建器预检并重新序列化。快照和名单一次提交，
    /// 不引用可编辑的源模板；外层可与发布审计共用同一事务。
    /// </summary>
    public async Task<LessonPublication> PublishAsync(
        string owner,
        string title,
        string snapshotJson,
        IReadOnlyCollection<string> studentUserNames,
        string instructions,
        string? experimentKind,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotJson);
        ArgumentNullException.ThrowIfNull(studentUserNames);
        if (experimentKind is not null && !ExperimentLedger.IsToken(experimentKind))
        {
            throw new ArgumentException("实验类型标识无效。", nameof(experimentKind));
        }
        title = title.Trim();
        instructions = instructions?.Trim() ?? string.Empty;
        if (title.Length > 128 || instructions.Length > 4096)
        {
            throw new ArgumentException("标题最多 128 个字符，任务说明最多 4096 个字符。");
        }

        // 账号入库时已去首尾空格。按登录时的精确大小写查找，不按可重名的显示名匹配。
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (string name in studentUserNames)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64 || !names.Add(name.Trim()))
            {
                throw new ArgumentException("请检查名单中空白、超长或重复的学生登录名。");
            }
        }

        if (names.Count == 0)
        {
            throw new ArgumentException("至少指定一位学生。");
        }

        var publisher = await database.Users
            .Where(user => user.UserName == owner && user.IsActive
                && (user.Role == UserRole.Teacher || user.Role == UserRole.Admin))
            .Select(user => new { user.Id, user.UserName })
            .SingleOrDefaultAsync(cancellationToken);
        if (publisher is null || publisher.UserName != owner)
        {
            throw new ArgumentException("需要已启用的教师或管理员账号。");
        }

        string[] requested = names.ToArray();
        var students = await database.Users
            .Where(user => user.IsActive && user.Role == UserRole.Student && requested.Contains(user.UserName))
            .Select(user => new { user.Id, user.UserName })
            .ToListAsync(cancellationToken);
        if (students.Count != requested.Length || !names.SetEquals(students.Select(user => user.UserName)))
        {
            throw new ArgumentException("名单中存在不可用的学生账号，请核对登录名和大小写。");
        }

        LessonPublicationRow row = new()
        {
            OwnerAccountId = publisher.Id,
            Title = title,
            Instructions = instructions,
            SnapshotJson = snapshotJson,
            SnapshotHash = HashSnapshot(snapshotJson),
            PublishedAt = DateTimeOffset.UtcNow,
            ExperimentKind = experimentKind,
        };
        row.Recipients.AddRange(students.Select(user => new LessonRecipient { StudentAccountId = user.Id }));
        database.LessonPublications.Add(row);
        await database.SaveChangesAsync(cancellationToken);
        return new LessonPublication(row.Id, title, owner, instructions, row.SnapshotHash, row.PublishedAt, snapshotJson,
            experimentKind);
    }

    public async Task<IReadOnlyList<LessonPublicationSummary>> ListForAsync(
        string userName, CancellationToken cancellationToken = default) =>
        await VisibleTo(userName, claimOnly: false)
            .OrderByDescending(row => row.Id)
            .Select(row => new LessonPublicationSummary(
                row.Id, row.Title, row.Owner.UserName, row.Instructions, row.SnapshotHash, row.PublishedAt, row.ExperimentKind))
            .ToListAsync(cancellationToken);

    /// <summary>课堂总览：发布者自己的课次与每课次的名单。</summary>
    public async Task<IReadOnlyList<ClassroomLesson>> ListClassroomAsync(
        string owner, CancellationToken cancellationToken = default)
    {
        var lessons = await database.LessonPublications.AsNoTracking()
            .Where(row => row.Owner.UserName == owner && row.Owner.IsActive
                && (row.Owner.Role == UserRole.Teacher || row.Owner.Role == UserRole.Admin))
            .OrderByDescending(row => row.Id)
            .Select(row => new { row.Id, row.Title, row.SnapshotHash, row.PublishedAt, row.ExperimentKind })
            .ToListAsync(cancellationToken);

        if (lessons.Count == 0)
        {
            return [];
        }

        int[] ids = lessons.Select(item => item.Id).ToArray();
        var recipients = await database.Set<LessonRecipient>().AsNoTracking()
            .Where(item => ids.Contains(item.PublicationId))
            .Select(item => new { item.PublicationId, item.Student.UserName })
            .ToListAsync(cancellationToken);

        return lessons.Select(item => new ClassroomLesson(
            item.Id, item.Title, item.SnapshotHash, item.PublishedAt, item.ExperimentKind,
            recipients.Where(recipient => recipient.PublicationId == item.Id)
                .Select(recipient => recipient.UserName).OrderBy(name => name, StringComparer.Ordinal).ToList()))
            .ToList();
    }

    public Task<LessonPublication?> FindAsync(
        int id, string userName, CancellationToken cancellationToken = default) =>
        ReadAsync(id, userName, claimOnly: false, cancellationToken);

    public Task<LessonPublication?> FindForClaimAsync(
        int id, string userName, CancellationToken cancellationToken = default) =>
        ReadAsync(id, userName, claimOnly: true, cancellationToken);

    private IQueryable<LessonPublicationRow> VisibleTo(string userName, bool claimOnly) =>
        database.LessonPublications.AsNoTracking().Where(row =>
            (!claimOnly && row.Owner.UserName == userName && row.Owner.IsActive
                && (row.Owner.Role == UserRole.Teacher || row.Owner.Role == UserRole.Admin))
            || row.Recipients.Any(item => item.Student.UserName == userName
                && item.Student.IsActive && item.Student.Role == UserRole.Student));

    private async Task<LessonPublication?> ReadAsync(
        int id, string userName, bool claimOnly, CancellationToken cancellationToken)
    {
        LessonPublication? result = await VisibleTo(userName, claimOnly)
            .Where(row => row.Id == id)
            .Select(row => new LessonPublication(row.Id, row.Title, row.Owner.UserName, row.Instructions,
                row.SnapshotHash, row.PublishedAt, row.SnapshotJson, row.ExperimentKind))
            .SingleOrDefaultAsync(cancellationToken);
        if (result is not null && result.SnapshotHash != HashSnapshot(result.SnapshotJson))
        {
            throw new LessonSnapshotException();
        }

        return result;
    }

    /// <summary>快照摘要。内容变了摘要就变：改场景快照时必须一并重算。</summary>
    internal static string HashSnapshot(string json) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
}
