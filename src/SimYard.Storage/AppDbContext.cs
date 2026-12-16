using Microsoft.EntityFrameworkCore;

namespace SimYard.Storage;

/// <summary>用户的角色。</summary>
public enum UserRole
{
    /// <summary>管理员：全部权限。</summary>
    Admin,

    /// <summary>教师：管理自己的场景模板、发布实验、导入学生账号。</summary>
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

    /// <summary>设备实例。平台库存里的具体设备。</summary>
    public DbSet<DeviceInstanceRow> Devices => Set<DeviceInstanceRow>();

    /// <summary>设备配方。「类型 × 数量」的批量定义。</summary>
    public DbSet<DeviceRecipeRow> DeviceRecipes => Set<DeviceRecipeRow>();

    /// <summary>设备指派。母本分给某个学生。</summary>
    public DbSet<DeviceAssignmentRow> DeviceAssignments => Set<DeviceAssignmentRow>();

    /// <summary>场景。过程底座加设备清单。</summary>
    public DbSet<SceneRow> Scenes => Set<SceneRow>();

    /// <summary>场景实例。一次展开的记录。</summary>
    public DbSet<SceneInstanceRow> SceneInstances => Set<SceneInstanceRow>();

    // 发布版本只通过 LessonPublicationService 追加和按归属读取，不向宿主暴露可修改的实体。
    internal DbSet<LessonPublicationRow> LessonPublications => Set<LessonPublicationRow>();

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

        var lesson = modelBuilder.Entity<LessonPublicationRow>();
        lesson.ToTable("LessonPublications");
        lesson.HasKey(item => item.Id);
        lesson.Property(item => item.Title).HasMaxLength(128);
        lesson.Property(item => item.Instructions).HasMaxLength(4096);
        lesson.Property(item => item.SnapshotJson).HasColumnType("TEXT");
        lesson.Property(item => item.SnapshotHash).HasMaxLength(64);
        lesson.Property(item => item.ExperimentKind).HasMaxLength(32);
        lesson.HasOne(item => item.Owner).WithMany()
            .HasForeignKey(item => item.OwnerAccountId).OnDelete(DeleteBehavior.Restrict);

        var recipient = modelBuilder.Entity<LessonRecipient>();
        recipient.ToTable("LessonRecipients");
        recipient.HasKey(item => new { item.PublicationId, item.StudentAccountId });
        recipient.HasIndex(item => new { item.StudentAccountId, item.PublicationId });
        recipient.HasOne(item => item.Publication).WithMany(item => item.Recipients)
            .HasForeignKey(item => item.PublicationId).OnDelete(DeleteBehavior.Cascade);
        recipient.HasOne(item => item.Student).WithMany()
            .HasForeignKey(item => item.StudentAccountId).OnDelete(DeleteBehavior.Restrict);

        var attempt = modelBuilder.Entity<ExperimentAttemptRow>();
        attempt.ToTable("ExperimentAttempts");
        attempt.HasKey(item => item.RunId);
        attempt.Property(item => item.RunId).HasMaxLength(64);
        attempt.Property(item => item.StudentUserName).HasMaxLength(64);
        // 两个独立外键只能证明课和账号各自存在。复合外键还保证该账号在本版名单内，
        // 并阻止删除名单时级联抹掉已有尝试。重领只换 RunId，仍指向同一份名单。
        attempt.HasOne(item => item.Recipient).WithMany()
            .HasForeignKey(item => new { item.LessonId, item.StudentAccountId }).OnDelete(DeleteBehavior.Restrict);

        var signal = modelBuilder.Entity<ExperimentSignalRow>();
        signal.ToTable("ExperimentSignals");
        signal.HasKey(item => new { item.RunId, item.Sequence });
        signal.Property(item => item.RunId).HasMaxLength(64);
        signal.Property(item => item.Kind).HasMaxLength(32);
        signal.Property(item => item.TagId).HasMaxLength(128);
        signal.HasOne<ExperimentAttemptRow>().WithMany(item => item.Signals)
            .HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Restrict);

        var audit = modelBuilder.Entity<AuditEntry>();
        audit.HasKey(item => item.Id);
        audit.Property(item => item.UserId).HasMaxLength(64);
        audit.Property(item => item.Action).HasMaxLength(64);
        audit.Property(item => item.TargetType).HasMaxLength(32);
        audit.Property(item => item.TargetId).HasMaxLength(128);
        audit.Property(item => item.Detail).HasMaxLength(512);
        audit.Property(item => item.IpAddress).HasMaxLength(64);
        audit.HasIndex(item => item.OccurredAt);

        var device = modelBuilder.Entity<DeviceInstanceRow>();
        device.ToTable("Devices");
        device.HasKey(item => item.Id);
        device.Property(item => item.Type).HasMaxLength(64);
        device.Property(item => item.DisplayName).HasMaxLength(128);
        device.Property(item => item.SerialNumber).HasMaxLength(64);
        device.Property(item => item.Manufacturer).HasMaxLength(64);
        device.Property(item => item.Model).HasMaxLength(64);
        device.Property(item => item.CalibrationJson).HasColumnType("TEXT");
        device.Property(item => item.ParametersJson).HasColumnType("TEXT");
        device.Property(item => item.OwnerId).HasMaxLength(64);
        device.Property(item => item.State).HasMaxLength(16);
        // 序列号是设备的唯一身份，必须全局唯一：派发的副本、导出的点表都靠它认设备。
        device.HasIndex(item => item.SerialNumber).IsUnique();
        device.HasIndex(item => new { item.Type, item.State });
        device.HasOne<DeviceRecipeRow>().WithMany()
            .HasForeignKey(item => item.RecipeId).OnDelete(DeleteBehavior.SetNull);

        var assignment = modelBuilder.Entity<DeviceAssignmentRow>();
        assignment.ToTable("DeviceAssignments");
        assignment.HasKey(item => item.Id);
        assignment.Property(item => item.AssigneeUserName).HasMaxLength(64);
        // 一台设备同时只能指派给一个人：唯一索引兜住重复指派。
        assignment.HasIndex(item => item.InstanceId).IsUnique();
        assignment.HasIndex(item => item.AssigneeUserName);
        assignment.HasOne(item => item.Instance).WithMany()
            .HasForeignKey(item => item.InstanceId).OnDelete(DeleteBehavior.Cascade);

        var recipe = modelBuilder.Entity<DeviceRecipeRow>();
        recipe.ToTable("DeviceRecipes");
        recipe.HasKey(item => item.Id);
        recipe.Property(item => item.Name).HasMaxLength(128);
        recipe.Property(item => item.ItemsJson).HasColumnType("TEXT");
        recipe.Property(item => item.OwnerId).HasMaxLength(64);
        recipe.HasIndex(item => item.Name);

        var scene = modelBuilder.Entity<SceneRow>();
        scene.ToTable("Scenes");
        scene.HasKey(item => item.Id);
        scene.Property(item => item.Name).HasMaxLength(128);
        scene.Property(item => item.Description).HasMaxLength(512);
        scene.Property(item => item.OwnerId).HasMaxLength(64);
        scene.Property(item => item.ProcessType).HasMaxLength(64);
        scene.Property(item => item.ProcessJson).HasColumnType("TEXT");
        scene.Property(item => item.DevicesJson).HasColumnType("TEXT");
        scene.Property(item => item.StartTime).HasMaxLength(16);
        scene.HasIndex(item => item.OwnerId);

        var sceneInstance = modelBuilder.Entity<SceneInstanceRow>();
        sceneInstance.ToTable("SceneInstances");
        sceneInstance.HasKey(item => item.Id);
        sceneInstance.Property(item => item.Name).HasMaxLength(128);
        sceneInstance.Property(item => item.OwnerId).HasMaxLength(64);
        sceneInstance.Property(item => item.Mode).HasMaxLength(16);
        sceneInstance.Property(item => item.RunId).HasMaxLength(64);
        sceneInstance.Property(item => item.DevicesJson).HasColumnType("TEXT");
        sceneInstance.HasIndex(item => item.OwnerId);
    }
}
