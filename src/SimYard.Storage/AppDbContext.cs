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

    /// <summary>单独给这个账号设定的运行实例上限（覆盖全局 <c>Runs:MaxPerUser</c>）。为空表示沿用全局默认。</summary>
    public int? RunQuota { get; set; }
}

/// <summary>声明式恢复记录：宿主重启后按它从场景重新展开实例（历史与仿真进度不恢复）。</summary>
public sealed class RunDeclarationRow
{
    /// <summary>主键。</summary>
    public long Id { get; set; }

    /// <summary>从哪个场景展开。</summary>
    public int SceneId { get; set; }

    /// <summary>实例名称（批量展开时带序号）。</summary>
    public required string Name { get; set; }

    /// <summary>归属用户。</summary>
    public required string OwnerId { get; set; }

    /// <summary>使用方式：Independent 或 Shared。</summary>
    public string Mode { get; set; } = "Independent";

    /// <summary>创建时刻（原样保留，恢复的实例时间线不跳）。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>当前运行实例 Id；恢复时写回新 Id。空串表示已停止。</summary>
    public string RunId { get; set; } = string.Empty;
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

    /// <summary>声明式恢复记录：重启后按它从场景重新展开的实例。</summary>
    public DbSet<RunDeclarationRow> RunDeclarations => Set<RunDeclarationRow>();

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
        scene.Property(item => item.OutdoorJson).HasColumnType("TEXT");
        scene.Property(item => item.FaultsJson).HasColumnType("TEXT");
        scene.Property(item => item.StartTime).HasMaxLength(16);
        scene.HasIndex(item => item.OwnerId);
        // 公开场景进场景库：按可见性查时要走索引。
        scene.HasIndex(item => item.IsPublic);

        var sceneInstance = modelBuilder.Entity<SceneInstanceRow>();
        sceneInstance.ToTable("SceneInstances");
        sceneInstance.HasKey(item => item.Id);
        sceneInstance.Property(item => item.Name).HasMaxLength(128);
        sceneInstance.Property(item => item.OwnerId).HasMaxLength(64);
        sceneInstance.Property(item => item.Mode).HasMaxLength(16);
        sceneInstance.Property(item => item.RunId).HasMaxLength(64);
        sceneInstance.Property(item => item.DevicesJson).HasColumnType("TEXT");
        sceneInstance.Property(item => item.ExpansionJson).HasColumnType("TEXT");
        sceneInstance.Property(item => item.ParticipantsJson).HasColumnType("TEXT");
        sceneInstance.Property(item => item.InviteCodeHash).HasMaxLength(64);
        sceneInstance.HasIndex(item => item.OwnerId);
    }
}
