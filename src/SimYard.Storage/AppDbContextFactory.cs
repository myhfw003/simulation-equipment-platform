using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SimYard.Storage;

/// <summary>
/// 设计时上下文工厂。迁移生成与工具调用需要它——最小 API 的宿主没有
/// 传统的 <c>CreateHostBuilder</c>，EF 无法自己拼出上下文。
/// </summary>
public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    /// <inheritdoc />
    public AppDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseSqlite("Data Source=simyard-design.db");
        return new AppDbContext(builder.Options);
    }
}
