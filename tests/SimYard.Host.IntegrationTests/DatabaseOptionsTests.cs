using Microsoft.Data.Sqlite;
using SimYard.Storage;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 数据库连接串的处理。连接串写错时，报错往往出现在很久以后、甚至换台机器才发作，
/// 所以这里直接把解析结果钉住。
/// </summary>
public sealed class DatabaseOptionsTests
{
    [Fact]
    public void 补忙等待时分隔符用分号_数据源不被吞掉()
    {
        // 原来用空格分隔，解析器会把 "Default Timeout=30" 一起算进 Data Source：
        // 数据库文件顶着这个怪名字建出来，忙等待也没生效。
        string connection = DatabaseOptions.WithBusyTimeout("Data Source=/tmp/simyard.db");

        var builder = new SqliteConnectionStringBuilder(connection);
        Assert.Equal("/tmp/simyard.db", builder.DataSource);
        Assert.Equal(30, builder.DefaultTimeout);
    }

    [Fact]
    public void 已有分号时不再多加分号()
    {
        string connection = DatabaseOptions.WithBusyTimeout("Data Source=/tmp/simyard.db;Pooling=False");

        var builder = new SqliteConnectionStringBuilder(connection);
        Assert.Equal("/tmp/simyard.db", builder.DataSource);
        Assert.Equal(30, builder.DefaultTimeout);
    }

    [Fact]
    public void 已经带忙等待就不重复添加()
    {
        string connection = DatabaseOptions.WithBusyTimeout("Data Source=/tmp/simyard.db;Default Timeout=5");

        var builder = new SqliteConnectionStringBuilder(connection);
        Assert.Equal("/tmp/simyard.db", builder.DataSource);
        Assert.Equal(5, builder.DefaultTimeout);
    }
}
