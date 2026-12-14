using Microsoft.EntityFrameworkCore;

namespace SimYard.Storage;

/// <summary>用户的角色。</summary>
public enum UserRole
{
    /// <summary>管理员：全部权限。</summary>
    Admin,

    /// <summary>教师：管理场景模板、查看全部运行实例、导入学生账号。</summary>
    Teacher,

    /// <summary>学生：只能操作自己的运行实例。</summary>
    Student,
}

/// <summary>账号。</summary>
public sealed class UserAccount
{
    /// <summary>主键。</summary>
    public int Id { get; set; }

    /// <summary>登录名，全局唯一。</summary>
    public required string UserName { get; set; }

    /// <summary>显示名。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>密码哈希。格式见 <see cref="PasswordHasher"/>。</summary>
    public required string PasswordHash { get; set; }

    /// <summary>角色。</summary>
    public UserRole Role { get; set; } = UserRole.Student;

    /// <summary>是否启用。停用后不能登录，但数据保留。</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>来源，如「导入」或「初始化」。</summary>
    public string Source { get; set; } = "手工";
}

/// <summary>
/// 平台数据库。账号与场景模板等需要长期保存的数据都在这里。
/// </summary>
/// <remarks>
/// 仿真内核与协议层不碰数据库：它们只认内存里的对象。
/// </remarks>
public class AppDbContext(DbContextOptions options) : DbContext(options)
{
    /// <summary>账号。</summary>
    public DbSet<UserAccount> Users => Set<UserAccount>();

    /// <summary>场景模板。</summary>
    public DbSet<SceneTemplateRecord> SceneTemplates => Set<SceneTemplateRecord>();

    /// <summary>审计记录。</summary>
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder) => ConfigureModel(modelBuilder);

    /// <summary>
    /// 模型定义。抽成静态方法，PostgreSQL 上下文复用同一份定义，
    /// 保证两个 provider 的模型一致。
    /// </summary>
    public static void ConfigureModel(ModelBuilder modelBuilder)
    {
        var user = modelBuilder.Entity<UserAccount>();
        user.HasKey(item => item.Id);
        user.HasIndex(item => item.UserName).IsUnique();
        user.Property(item => item.UserName).HasMaxLength(64);
        user.Property(item => item.DisplayName).HasMaxLength(64);
        user.Property(item => item.PasswordHash).HasMaxLength(256);
        user.Property(item => item.Role).HasConversion<int>();
        user.Property(item => item.Source).HasMaxLength(32);

        var template = modelBuilder.Entity<SceneTemplateRecord>();
        template.HasKey(item => item.Id);
        template.Property(item => item.Name).HasMaxLength(128);
        template.Property(item => item.Json).HasColumnType("TEXT");
        template.Property(item => item.OwnerId).HasMaxLength(64);
        template.HasIndex(item => item.Name);

        var audit = modelBuilder.Entity<AuditEntry>();
        audit.HasKey(item => item.Id);
        audit.Property(item => item.UserId).HasMaxLength(64);
        audit.Property(item => item.Action).HasMaxLength(64);
        audit.Property(item => item.TargetType).HasMaxLength(32);
        audit.Property(item => item.TargetId).HasMaxLength(128);
        audit.Property(item => item.Detail).HasMaxLength(512);
        audit.Property(item => item.IpAddress).HasMaxLength(64);
        audit.HasIndex(item => item.OccurredAt);
    }
}
