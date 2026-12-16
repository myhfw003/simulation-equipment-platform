namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 临时 SQLite 数据库文件的清理。
/// </summary>
/// <remarks>
/// <para>
/// 每次测试宿主建一个库文件，跑完就该删掉。跑一次完整测试套件会建出上千个，
/// 临时目录迟早撑爆，而且那些文件没人知道是干什么的——堆在 /tmp 里像垃圾。
/// </para>
/// <para>
/// SQLite 开着 WAL，除了主库文件还有 <c>-wal</c> 与 <c>-shm</c> 两个附属文件，
/// 一并删：只删主库会留下同样占地方的碎片。
/// </para>
/// </remarks>
public static class TempDatabase
{
    /// <summary>删除一个 SQLite 库及其 WAL 附属文件。文件不存在时不报错。</summary>
    /// <param name="path">数据库文件路径。</param>
    public static void Remove(string path)
    {
        foreach (string candidate in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
        {
            try
            {
                File.Delete(candidate);
            }
            catch (IOException)
            {
                // 文件正被占用或已被别的进程清掉：清理是尽力而为，不能因此让测试失败。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
    }
}
