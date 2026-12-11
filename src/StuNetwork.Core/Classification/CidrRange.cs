using System.Net;

namespace StuNetwork.Core.Classification;

/// <summary>
/// 一个 CIDR 段（网络地址已按前缀清零）。不可变值类型，可安全跨线程共享。
/// </summary>
public readonly struct CidrRange : IEquatable<CidrRange>
{
    public CidrRange(IPAddress network, int prefixLength)
    {
        ArgumentNullException.ThrowIfNull(network);

        var address = Normalize(network);
        if (address.AddressFamily is not (System.Net.Sockets.AddressFamily.InterNetwork or System.Net.Sockets.AddressFamily.InterNetworkV6))
        {
            throw new ArgumentException("只支持 IPv4 / IPv6 地址", nameof(network));
        }

        var bits = BitCountOf(address);
        if (prefixLength < 0 || prefixLength > bits)
        {
            throw new ArgumentOutOfRangeException(nameof(prefixLength), $"{address} 的前缀长度必须在 0~{bits} 之间");
        }

        Network = Mask(address, prefixLength);
        PrefixLength = prefixLength;
    }

    /// <summary>网络地址（主机位已清零），例如 10.0.0.0。</summary>
    public IPAddress Network { get; }

    /// <summary>前缀长度，IPv4 是 0~32，IPv6 是 0~128。</summary>
    public int PrefixLength { get; }

    public System.Net.Sockets.AddressFamily Family => Network.AddressFamily;

    /// <summary>
    /// 该地址是否落在这个段里。零分配（stackalloc），可以在每条流量的热路径上调用。
    /// </summary>
    public bool Contains(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        var target = Normalize(address);
        if (target.AddressFamily != Network.AddressFamily) return false;

        Span<byte> targetBytes = stackalloc byte[16];
        Span<byte> networkBytes = stackalloc byte[16];
        if (!target.TryWriteBytes(targetBytes, out var targetLength)) return false;
        if (!Network.TryWriteBytes(networkBytes, out var networkLength)) return false;
        if (targetLength != networkLength) return false;

        var fullBytes = PrefixLength / 8;
        var restBits = PrefixLength % 8;

        for (var i = 0; i < fullBytes; i++)
        {
            if (targetBytes[i] != networkBytes[i]) return false;
        }

        if (restBits == 0) return true;

        var mask = (byte)(0xFF << (8 - restBits));
        return (targetBytes[fullBytes] & mask) == (networkBytes[fullBytes] & mask);
    }

    /// <summary>解析 "1.2.3.0/24"、"2001:db8::/32"，也接受不带前缀的裸地址（按 /32、/128 处理）。</summary>
    public static bool TryParse(string? text, out CidrRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var value = text.Trim();
        var slash = value.IndexOf('/');

        IPAddress? address;
        int prefixLength;

        if (slash < 0)
        {
            if (!IPAddress.TryParse(value, out address)) return false;
            prefixLength = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        }
        else
        {
            if (!IPAddress.TryParse(value[..slash].Trim(), out address)) return false;
            if (!int.TryParse(value[(slash + 1)..].Trim(), out prefixLength)) return false;
        }

        address = Normalize(address);
        var bits = BitCountOf(address);
        if (bits == 0) return false;                                  // 非 IPv4/IPv6
        if (prefixLength < 0 || prefixLength > bits) return false;

        range = new CidrRange(address, prefixLength);
        return true;
    }

    /// <summary>解析失败直接抛异常，适合已知合法的配置表。</summary>
    public static CidrRange Parse(string text)
        => TryParse(text, out var range) ? range : throw new FormatException($"无法解析为 CIDR: \"{text}\"");

    public bool Equals(CidrRange other)
        => PrefixLength == other.PrefixLength && Network.Equals(other.Network);

    public override bool Equals(object? obj) => obj is CidrRange other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Network, PrefixLength);

    public override string ToString() => $"{Network}/{PrefixLength}";

    public static bool operator ==(CidrRange left, CidrRange right) => left.Equals(right);

    public static bool operator !=(CidrRange left, CidrRange right) => !left.Equals(right);

    private static IPAddress Normalize(IPAddress address)
        => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static int BitCountOf(IPAddress address) => address.AddressFamily switch
    {
        System.Net.Sockets.AddressFamily.InterNetwork => 32,
        System.Net.Sockets.AddressFamily.InterNetworkV6 => 128,
        _ => 0
    };

    private static IPAddress Mask(IPAddress address, int prefixLength)
    {
        var bytes = address.GetAddressBytes();
        var fullBytes = prefixLength / 8;
        var restBits = prefixLength % 8;

        if (restBits > 0) bytes[fullBytes] &= (byte)(0xFF << (8 - restBits));
        for (var i = fullBytes + (restBits > 0 ? 1 : 0); i < bytes.Length; i++) bytes[i] = 0;

        return new IPAddress(bytes);
    }
}
