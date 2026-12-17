using SimYard.Host.Simulation;

namespace SimYard.Host.IntegrationTests;

/// <summary>受信任网段与连接令牌的单元测试。</summary>
public sealed class TrustedNetworksTests
{
    [Fact]
    public void 网段按前缀判断归属()
    {
        TrustedNetworks networks = TrustedNetworks.FromCidrs(["172.16.90.0/24"]);

        Assert.True(networks.Contains("172.16.90.247"));
        Assert.True(networks.Contains("172.16.90.1"));
        Assert.False(networks.Contains("172.16.91.5"));
        Assert.False(networks.Contains("10.0.0.1"));
    }

    [Fact]
    public void 网段写法不对要当场报错()
    {
        Assert.Throws<InvalidOperationException>(() => TrustedNetworks.FromCidrs(["不是网段"]));
        Assert.Throws<InvalidOperationException>(() => TrustedNetworks.FromCidrs(["172.16.90.0/33"]));
    }

    [Fact]
    public void 按对外地址自动推出所在网段()
    {
        TrustedNetworks networks = TrustedNetworks.FromConfiguration([], "172.16.90.247");

        Assert.True(networks.Contains("172.16.90.10"));
        Assert.False(networks.Contains("172.16.91.10"));
        Assert.Contains("172.16.90.0/24", networks.Describe());
    }

    [Fact]
    public void 对外地址是主机名时给不出网段()
    {
        TrustedNetworks networks = TrustedNetworks.FromConfiguration([], "classroom.example.test");

        Assert.Empty(networks.Describe());
        Assert.False(networks.Contains("172.16.90.10"));
    }

    [Fact]
    public void 映射成IPv4的IPv6地址按IPv4算()
    {
        TrustedNetworks networks = TrustedNetworks.FromCidrs(["172.16.90.0/24"]);

        Assert.True(networks.Contains("::ffff:172.16.90.10"));
        Assert.False(networks.Contains("::ffff:172.16.91.10"));
    }

    [Fact]
    public void 连接令牌每次都不同且只靠哈希比对()
    {
        string first = ConnectionToken.New();
        string second = ConnectionToken.New();

        Assert.NotEqual(first, second);
        Assert.Equal(ConnectionToken.Length, first.Length);

        string hash = ConnectionToken.Hash(first);
        Assert.NotEqual(first, hash);
        Assert.True(ConnectionToken.Matches(hash, first));
        Assert.False(ConnectionToken.Matches(hash, second));
        // 抄写时多带空格不算错号。
        Assert.True(ConnectionToken.Matches(hash, " " + first + " "));
        Assert.False(ConnectionToken.Matches(hash, string.Empty));
    }
}
