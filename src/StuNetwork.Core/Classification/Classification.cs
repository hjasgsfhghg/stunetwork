using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net;
using System.Runtime.InteropServices;
using StuNetwork.Core.Capture;

namespace StuNetwork.Core.Classification;

public enum LinkCategory
{
    Noise = 0,

    CampusInternal = 1,

    CampusExternal = 2,

    NonCampusExternal = 3
}

public static class LinkCategoryInfo
{
    public static string DisplayName(this LinkCategory category) => category switch
    {
        LinkCategory.Noise => "本地回环/组播",
        LinkCategory.CampusInternal => "校园网网卡-内网",
        LinkCategory.CampusExternal => "校园网网卡-外网",
        LinkCategory.NonCampusExternal => "非校园网网卡-外网",
        _ => category.ToString()
    };

    public static bool IsBillable(this LinkCategory category)
        => category is LinkCategory.CampusExternal or LinkCategory.NonCampusExternal;
}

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

    public IPAddress Network { get; }

    public int PrefixLength { get; }

    public System.Net.Sockets.AddressFamily Family => Network.AddressFamily;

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
        if (bits == 0) return false;                 // 非 IPv4/IPv6
        if (prefixLength < 0 || prefixLength > bits) return false;

        range = new CidrRange(address, prefixLength);
        return true;
    }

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

    public static bool IsLoopback(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return IPAddress.IsLoopback(address);
    }

    public static bool IsMulticast(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.IsIPv6Multicast || Matches(MulticastRanges, address);
    }

    public static bool IsBroadcast(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;

        Span<byte> bytes = stackalloc byte[4];
        return address.TryWriteBytes(bytes, out _) && bytes.IndexOfAnyExcept((byte)0xFF) < 0;
    }

    public static bool IsLinkLocal(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return Matches(LinkLocalRanges, address);
    }

    public static bool IsPrivate(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return Matches(PrivateRanges, address);
    }

    public static bool IsUnspecified(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
    }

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

public sealed class CidrTable
{
    private static readonly string[] CommentTokens = ["#", "//", ";"];
    private static readonly char[] TokenSeparators = [' ', '\t', ','];

    private struct Node
    {
        public int Zero;    // 0 分支，-1 = 没有
        public int One;     // 1 分支，-1 = 没有
        public int Range;   // 命中到第几个 CIDR，-1 = 该节点不是前缀的终点
    }

    private readonly List<CidrRange> _ranges = [];
    private readonly List<Node> _nodes = [];
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly int _rootV4;
    private readonly int _rootV6;

    public CidrTable()
    {
        _rootV4 = NewNode();
        _rootV6 = NewNode();
    }

    public int Count => _ranges.Count;

    public bool IsEmpty => _ranges.Count == 0;

    // ================= 构建 =================

    public void Add(CidrRange range)
    {
        if (!_keys.Add(range.ToString())) return;

        var rangeIndex = _ranges.Count;
        _ranges.Add(range);

        var current = range.Family == AddressFamily.InterNetwork ? _rootV4 : _rootV6;
        var bytes = range.Network.GetAddressBytes();

        for (var i = 0; i < range.PrefixLength; i++)
        {
            var bit = (bytes[i >> 3] >> (7 - (i & 7))) & 1;
            var next = GetChild(current, bit);

            if (next < 0)
            {
                // NewNode 可能让 _nodes 扩容，所以先取新索引再回写父节点，别持有旧的 Span
                next = NewNode();
                SetChild(current, bit, next);
            }

            current = next;
        }

        SetRange(current, rangeIndex);
    }

    // ================= 查询 =================

    public bool TryMatch(IPAddress address, out CidrRange match)
    {
        ArgumentNullException.ThrowIfNull(address);

        match = default;
        if (_ranges.Count == 0) return false;

        var target = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var isV4 = target.AddressFamily == AddressFamily.InterNetwork;
        if (!isV4 && target.AddressFamily != AddressFamily.InterNetworkV6) return false;

        var bytes = target.GetAddressBytes();
        var current = isV4 ? _rootV4 : _rootV6;
        var best = -1;

        var nodes = CollectionsMarshal.AsSpan(_nodes);
        if (nodes[current].Range >= 0) best = nodes[current].Range;   // /0 前缀

        for (var i = 0; i < bytes.Length * 8; i++)
        {
            var bit = (bytes[i >> 3] >> (7 - (i & 7))) & 1;
            var next = bit == 0 ? nodes[current].Zero : nodes[current].One;
            if (next < 0) break;

            current = next;
            if (nodes[current].Range >= 0) best = nodes[current].Range;
        }

        if (best < 0) return false;

        match = _ranges[best];
        return true;
    }

    public bool Contains(IPAddress address) => TryMatch(address, out _);

    // ================= 加载 =================

    public static CidrTable Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var reader = new StreamReader(path, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return ParseLines(lines);
    }

    public static CidrTable ParseLines(IEnumerable<string> lines, ICollection<string>? invalidLines = null)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var table = new CidrTable();
        var lineNumber = 0;

        foreach (var raw in lines)
        {
            lineNumber++;
            var text = StripComment(raw);
            if (text.Length == 0) continue;

            if (!CidrRange.TryParse(text, out var range))
            {
                var message = $"第 {lineNumber} 行无法解析为 CIDR: \"{raw}\"";
                if (invalidLines is null) throw new FormatException(message);
                invalidLines.Add(message);
                continue;
            }

            table.Add(range);
        }

        return table;
    }

    private static string StripComment(string line)
    {
        var text = line;

        foreach (var token in CommentTokens)
        {
            var at = text.IndexOf(token, StringComparison.Ordinal);
            if (at >= 0) text = text[..at];
        }

        text = text.Trim();
        var separator = text.IndexOfAny(TokenSeparators);
        return separator >= 0 ? text[..separator].Trim() : text;
    }

    // ================= Trie 内部 =================

    private int NewNode()
    {
        _nodes.Add(new Node { Zero = -1, One = -1, Range = -1 });
        return _nodes.Count - 1;
    }

    private int GetChild(int node, int bit)
    {
        var nodes = CollectionsMarshal.AsSpan(_nodes);
        return bit == 0 ? nodes[node].Zero : nodes[node].One;
    }

    private void SetChild(int node, int bit, int child)
    {
        var nodes = CollectionsMarshal.AsSpan(_nodes);
        if (bit == 0) nodes[node].Zero = child;
        else nodes[node].One = child;
    }

    private void SetRange(int node, int range)
    {
        var nodes = CollectionsMarshal.AsSpan(_nodes);
        nodes[node].Range = range;
    }
}

public sealed class LinkClassifierOptions
{
    public bool TreatCampusCidrAsInternal { get; init; } = true;

    public bool UnknownNicIsCampus { get; init; }

    public static LinkClassifierOptions Default { get; } = new();
}

public sealed record LocalEndpoint(IPAddress Address, bool IsCampusNic, string? AdapterName = null);

public sealed class LocalEndpointMap
{
    private readonly Dictionary<IPAddress, LocalEndpoint> _endpoints = [];

    public int Count => _endpoints.Count;

    public IReadOnlyCollection<LocalEndpoint> Endpoints => _endpoints.Values;

    public LocalEndpointMap Add(LocalEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var address = Normalize(endpoint.Address);
        _endpoints[address] = endpoint with { Address = address };
        return this;
    }

    public LocalEndpointMap Add(IPAddress address, bool isCampusNic, string? adapterName = null)
        => Add(new LocalEndpoint(address, isCampusNic, adapterName));

    public bool TryFind(IPAddress address, out LocalEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(address);
        return _endpoints.TryGetValue(Normalize(address), out endpoint!);
    }

    public bool IsLocalAddress(IPAddress address) => TryFind(address, out _);

    private static IPAddress Normalize(IPAddress address)
        => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}

public static class LocalNetworkProbe
{
    public static LocalEndpointMap Snapshot(
        CidrTable? campusCidr = null,
        CidrTable? campusInternalCidr = null,
        Func<NetworkInterface, bool?>? isCampusAdapter = null)
    {
        var map = new LocalEndpointMap();

        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up) continue;
            if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var manual = isCampusAdapter?.Invoke(adapter);
            UnicastIPAddressInformationCollection unicastAddresses;

            try { unicastAddresses = adapter.GetIPProperties().UnicastAddresses; }
            catch { continue; }   // 某些虚拟网卡在读属性时会抛异常，跳过即可

            var isCampusNic = ResolveIsCampusNic(
                unicastAddresses.Select(item => item.Address),
                campusCidr,
                campusInternalCidr,
                manual);

            foreach (var item in unicastAddresses)
            {
                var address = item.Address;

                // 链路本地 IPv6 是噪音，不进映射，免得污染“本机地址”判定
                if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv6LinkLocal) continue;

                map.Add(address, isCampusNic, adapter.Name);
            }
        }

        return map;
    }

    public static bool ResolveIsCampusNic(
        IEnumerable<IPAddress> addresses,
        CidrTable? campusCidr,
        CidrTable? campusInternalCidr,
        bool? manualOverride = null)
    {
        ArgumentNullException.ThrowIfNull(addresses);

        if (manualOverride is { } manual) return manual;

        foreach (var address in addresses)
        {
            if (Matches(campusCidr, address) || Matches(campusInternalCidr, address)) return true;
        }

        return false;
    }

    private static bool Matches(CidrTable? table, IPAddress address)
        => table is not null && table.Contains(address);
}

public sealed class LinkClassifier
{
    // ============ 新增：全局静态实例，给热重载使用 ============
    public static LinkClassifier? Instance { get; private set; }

    /// <summary>
    /// 校验CIDR字符串是否合法（给网段配置弹窗调用）
    /// </summary>
    public static bool TryParseCidr(string cidrText, out CidrRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(cidrText))
            return false;
        return CidrRange.TryParse(cidrText, out range);
    }

    /// <summary>
    /// 热加载网段文件，重新构建分类器实例，替换 Instance
    /// </summary>
    public static void ReloadCidrFiles(string campusPath = "campus.txt", string campusInternalPath = "campus-internal.txt")
    {
        CidrTable campusTable;
        CidrTable? internalTable = null;

        if (File.Exists(campusPath))
            campusTable = CidrTable.Load(campusPath);
        else
            campusTable = new CidrTable();

        if (File.Exists(campusInternalPath))
            internalTable = CidrTable.Load(campusInternalPath);

        var localMap = LocalNetworkProbe.Snapshot(campusTable, internalTable);
        Instance = new LinkClassifier(campusTable, internalTable, localMap);
    }
    // ==========================================================

    private readonly CidrTable _campusCidr;
    private readonly CidrTable? _campusInternalCidr;
    private readonly LocalEndpointMap _localEndpoints;
    private readonly LinkClassifierOptions _options;

    public LinkClassifier(
        CidrTable campusCidr,
        CidrTable? campusInternalCidr = null,
        LocalEndpointMap? localEndpoints = null,
        LinkClassifierOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(campusCidr);

        _campusCidr = campusCidr;
        _campusInternalCidr = campusInternalCidr;
        _localEndpoints = localEndpoints ?? new LocalEndpointMap();
        _options = options ?? LinkClassifierOptions.Default;
    }

    public LinkCategory Classify(IPAddress local, IPAddress remote)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(remote);

        var localAddress = Normalize(local);
        var remoteAddress = Normalize(remote);

        // 1. 噪音：对端是回环/组播/广播/链路本地，或者根本就是自己
        if (IpAddressUtil.IsNoise(remoteAddress)) return LinkCategory.Noise;
        if (localAddress.Equals(remoteAddress)) return LinkCategory.Noise;
        if (_localEndpoints.IsLocalAddress(remoteAddress)) return LinkCategory.Noise;

        // 2. 非校园网网卡：不管对端是谁，都算“非校园网-外网”（对端是内网时其实也不出网，但按四类只能归这里）
        if (!IsCampusNic(localAddress)) return LinkCategory.NonCampusExternal;

        // 3/4. 校园网网卡：看对端在内还是在外面
        return IsInternalPeer(remoteAddress) ? LinkCategory.CampusInternal : LinkCategory.CampusExternal;
    }

    public bool TryClassify(LogEntry entry, out LinkCategory category)
    {
        ArgumentNullException.ThrowIfNull(entry);

        category = LinkCategory.NonCampusExternal;
        if (!IPAddress.TryParse(entry.LocalAddress, out var local)) return false;
        if (!IPAddress.TryParse(entry.RemoteAddress, out var remote)) return false;

        category = Classify(local, remote);
        return true;
    }

    private bool IsCampusNic(IPAddress localAddress)
    {
        if (_localEndpoints.TryFind(localAddress, out var endpoint)) return endpoint.IsCampusNic;

        // 映射里没有：用“这个本机地址自己是不是校园网段”来推断
        if (_campusCidr.Contains(localAddress)) return true;
        if (_campusInternalCidr is not null && _campusInternalCidr.Contains(localAddress)) return true;

        return _options.UnknownNicIsCampus;
    }

    private bool IsInternalPeer(IPAddress remoteAddress)
    {
        if (IpAddressUtil.IsPrivate(remoteAddress)) return true;                      // 私网一律算内网
        if (_campusInternalCidr is not null && _campusInternalCidr.Contains(remoteAddress)) return true;
        return _options.TreatCampusCidrAsInternal && _campusCidr.Contains(remoteAddress);   // 校内公网段
    }

    private static IPAddress Normalize(IPAddress address)
        => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
