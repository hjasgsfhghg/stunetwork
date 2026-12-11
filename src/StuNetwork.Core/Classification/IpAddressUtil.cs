using System.Net;
using System.Net.Sockets;

namespace StuNetwork.Core.Classification;

/// <summary>
/// IP 地址的性质判定。分类算法（LinkClassifier）和 UI 都会用到，统一放这里免得各写一套。
/// </summary>
public static class IpAddressUtil
{
    private static readonly CidrRange[] LoopbackRanges = [CidrRange.Parse("127.0.0.0/8"), CidrRange.Parse("::1/128")];
    private static readonly CidrRange[] MulticastRanges = [CidrRange.Parse("224.0.0.0/4"), CidrRange.Parse("ff00::/8")];
    private static readonly CidrRange[] LinkLocalRanges = [CidrRange.Parse("169.254.0.0/16"), CidrRange.Parse("fe80::/10")];

    // 私有段：RFC1918 + 运营商级 NAT(100.64/10) + IPv6 ULA(fc00::/7)
    private static readonly CidrRange[] PrivateRanges =
    [
        CidrRange.Parse("10.0.0.0/8"),
        CidrRange.Parse("172.16.0.0/12"),
        CidrRange.Parse("192.168.0.0/16"),
        CidrRange.Parse("100.64.0.0/10"),
        CidrRange.Parse("fc00::/7")
    ];

    /// <summary>127.0.0.1、::1（也认得 ::ffff:127.0.0.1 这种映射写法）。</summary>
    public static bool IsLoopback(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return IPAddress.IsLoopback(address);
    }

    /// <summary>224.0.0.0/4、ff00::/8。SSDP 的 239.255.255.250 就在这里面。</summary>
    public static bool IsMulticast(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.IsIPv6Multicast || Matches(MulticastRanges, address);
    }

    /// <summary>255.255.255.255 全网广播。</summary>
    public static bool IsBroadcast(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;

        Span<byte> bytes = stackalloc byte[4];
        return address.TryWriteBytes(bytes, out _) && bytes.IndexOfAnyExcept((byte)0xFF) < 0;
    }

    /// <summary>169.254.0.0/16、fe80::/10（没拿到 DHCP 时的自分配地址）。</summary>
    public static bool IsLinkLocal(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return Matches(LinkLocalRanges, address);
    }

    /// <summary>私有/内网地址（RFC1918、CGNAT、IPv6 ULA）。这类对端一律算“内网”。</summary>
    public static bool IsPrivate(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return Matches(PrivateRanges, address);
    }

    /// <summary>0.0.0.0 / ::。</summary>
    public static bool IsUnspecified(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
    }

    /// <summary>噪音流量：回环、组播、广播、链路本地、未指定地址。这些不参与计费也不该出现在排行里。</summary>
    public static bool IsNoise(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return IsLoopback(address) || IsMulticast(address) || IsBroadcast(address) || IsLinkLocal(address) || IsUnspecified(address);
    }

    private static bool Matches(CidrRange[] ranges, IPAddress address)
    {
        foreach (var range in ranges)
        {
            if (range.Contains(address)) return true;
        }

        return false;
    }
}
