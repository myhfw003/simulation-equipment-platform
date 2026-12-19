using System.Text.RegularExpressions;

namespace SimYard.Host.IntegrationTests;

/// <summary>
/// 冒烟脚本只在 CI 里跑（需要 docker）；本机只做静态检查，防止地址或破坏性命令写错。
/// </summary>
public sealed class PostgresSmokeScriptTests
{
    private static string ScriptPath
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "scripts", "postgres-smoke.sh")))
            {
                dir = dir.Parent;
            }

            Assert.NotNull(dir);
            return Path.Combine(dir!.FullName, "scripts", "postgres-smoke.sh");
        }
    }

    [Fact]
    public void 只在本机回环暴露端口且不改动宿主库()
    {
        string script = File.ReadAllText(ScriptPath);

        Assert.Contains("127.0.0.1:$PG_PORT:5432", script);
        Assert.DoesNotContain("docker compose down", script);
        Assert.Contains("docker rm -f \"$PG_CONTAINER\"", script);
        Assert.Matches(new Regex("pg_restore -U simyard -d simyard"), script);
        Assert.Contains("--exit-on-error", script);
    }
}
