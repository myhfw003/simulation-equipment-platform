using System.Net;
using System.Net.Sockets;

namespace SimYard.Host.Simulation;

/// <summary>
/// 信任网段：这些网段里的机器可以直接连 Modbus 从站，不必先出示连接令牌。
/// </summary>
/// <remarks>
/// <para>
/// 用途是教学场景：机房里的机器都在一个网段上，学生装了程序就能连，
/// 不用每个人先到网页上点一次「激活」。
/// </para>
/// <para>
/// 网段由部署方配置：<c>Modbus:TrustedCidrs</c> 里显式写的那些，
/// 加上按 <c>Modbus:PublicHost</c> 自动推出来的 /24。
/// 独立实例默认不开这个口子（见 <see cref="RunInstance.SameSubnetAllowed"/>），
/// 否则同机房的学生能连上彼此的设备。
/// </para>
/// </remarks>
public sealed class TrustedNetworks
{
    private readonly Ipv4Range[] _ranges;

    private TrustedNetworks(Ipv4Range[] ranges) => _ranges = ranges;

    /// <summary>空集合：没有网段被信任。</summary>
    public static TrustedNetworks Empty { get; } = new([]);

    /// <summary>
    /// 按 CIDR 列表构造。写错格式就抛异常——配置错了要在启动时就炸，
    /// 不能等到课堂上连不上才发现。
    /// </summary>
    /// <param name="cidrs">形如 <c>172.16.90.0/24</c> 的网段；不带前缀时按单个地址处理。</param>
    public static TrustedNetworks FromCidrs(IEnumerable<string> cidrs)
    {
        ArgumentNullException.ThrowIfNull(cidrs);
        List<Ipv4Range> ranges = [];
        foreach (string text in cidrs)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            string trimmed = text.Trim();
            if (!Ipv4Range.TryParse(trimmed, out Ipv4Range range))
            {
                throw new InvalidOperationException($"受信任网段写法不对：{trimmed}。形如 172.16.90.0/24。");
            }

            ranges.Add(range);
        }

        return new TrustedNetworks([.. ranges]);
    }

    /// <summary>
    /// 从配置构造受信任网段：配置里显式写的那些，加上按对外地址自动推出来的 /24。
    /// </summary>
    /// <param name="cidrs">配置项里的网段列表，逗号分隔的字符串已由调用方拆好。</param>
    /// <param name="publicHost">返回给学生的对外地址。写成 IPv4 时自动信任它所在的 /24。</param>
    public static TrustedNetworks FromConfiguration(IEnumerable<string> cidrs, string publicHost)
    {
        TrustedNetworks networks = FromCidrs(cidrs);
        return networks.WithSubnetOf(publicHost);
    }

    /// <summary>这个来源地址是否落在受信任的网段里。</summary>
    public bool Contains(string ipAddress)
    {
        if (!TryParseAddress(ipAddress, out uint value))
        {
            return false;
        }

        foreach (Ipv4Range range in _ranges)
        {
            if (range.Contains(value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>受信任网段的可读清单，界面上展示用。</summary>
    public IReadOnlyList<string> Describe() =>
        _ranges.Select(range => range.ToString()).ToArray();

    /// <summary>把 <c>PublicHost</c> 所在的 /24 追加进来。主机名给不出网段，此时不加。</summary>
    public TrustedNetworks WithSubnetOf(string publicHost) =>
        Ipv4Range.TryParse(publicHost + "/24", out Ipv4Range range)
            ? new TrustedNetworks([.. _ranges, range])
            : this;

    // 只认 IPv4：部署目标是 IPv4 地址，IPv4 映射的 IPv6 地址也按 IPv4 处理。
    private static bool TryParseAddress(string ipAddress, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(ipAddress)
            || !IPAddress.TryParse(ipAddress.Trim(), out IPAddress? address))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        byte[] bytes = address.GetAddressBytes();
        value = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
        return true;
    }

    /// <summary>一个 IPv4 网段。</summary>
    private readonly struct Ipv4Range(uint network, int prefixLength)
    {
        private readonly uint _mask = prefixLength == 0 ? 0u : uint.MaxValue << (32 - prefixLength);

        public bool Contains(uint value) => (value & _mask) == (network & _mask);

        public override string ToString() =>
            $"{new IPAddress(ToBytes(network & _mask))}/{prefixLength}";

        /// <summary>解析 <c>地址/前缀长度</c> 或单个地址。</summary>
        public static bool TryParse(string text, out Ipv4Range range)
        {
            range = default;
            int slash = text.IndexOf('/');
            string addressPart = slash < 0 ? text : text[..slash];
            if (!IPAddress.TryParse(addressPart, out IPAddress? address)
                || address.AddressFamily != AddressFamily.InterNetwork)
            {
                return false;
            }

            int prefix = 32;
            if (slash >= 0)
            {
                if (!int.TryParse(text[(slash + 1)..], out prefix) || prefix < 0 || prefix > 32)
                {
                    return false;
                }
            }

            byte[] bytes = address.GetAddressBytes();
            uint value = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
            range = new Ipv4Range(value, prefix);
            return true;
        }

        private static byte[] ToBytes(uint value) =>
        [
            (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value,
        ];
    }
}
