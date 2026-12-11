using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace StuNetwork.Core.Classification;

/// <summary>本机的一个地址，以及它挂在哪块网卡上、是不是校园网网卡。</summary>
/// <param name="Address">本机地址。</param>
/// <param name="IsCampusNic">true = 校园网网卡（走它出去的流量才算“校园网-外网”）。</param>
/// <param name="AdapterName">网卡名，仅用于展示与排查。</param>
public sealed record LocalEndpoint(IPAddress Address, bool IsCampusNic, string? AdapterName = null);

/// <summary>
/// 本机地址 → 网卡归属 的映射。
/// 四类链路里“校园网网卡”和“非校园网网卡”必须靠它区分，光看 IP 是不够的。
/// </summary>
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

    /// <summary>这个地址是不是本机的（用来识别“自己连自己”的回环流量）。</summary>
    public bool IsLocalAddress(IPAddress address) => TryFind(address, out _);

    private static IPAddress Normalize(IPAddress address)
        => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}

/// <summary>
/// 自动探测本机网卡，生成 <see cref="LocalEndpointMap"/>。
/// 这是“免手工配置”的入口，但不保证对：Clash/vEthernet 这类虚拟网卡是否算“校园网”需要人点名。
/// </summary>
public static class LocalNetworkProbe
{
    /// <summary>
    /// 枚举本机已启用的网卡地址，并按校园网 CIDR 标记哪块是校园网网卡。
    /// </summary>
    /// <param name="campusCidr">校园网公网段表（可空）。</param>
    /// <param name="campusInternalCidr">校园网内网私网段表（如 10.141.0.0/16，可空）。</param>
    /// <param name="isCampusAdapter">人工指定：给网卡对象，返回它是不是校园网网卡；返回 null 表示按 CIDR 自动判。</param>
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

    /// <summary>
    /// 判定一块网卡是不是校园网网卡：**只要网卡上有任意一个地址落在校园网段里，整块网卡都算**。
    /// “校园网”是网卡属性，不是地址属性——否则同一块网卡上的 IPv6 地址（如校园网 2001:250:...::/64）
    /// 会被判成非校园网，IPv6 流量就被错算到“非校园网-外网”。
    /// 抽成公开静态方法是为了能直接单测（读真实网卡的那层没法在单测里稳定复现）。
    /// </summary>
    /// <param name="addresses">这块网卡上的所有地址。</param>
    /// <param name="campusCidr">校园网公网段表。</param>
    /// <param name="campusInternalCidr">校园网内网段表。</param>
    /// <param name="manualOverride">人工指定（true/false），null = 按 CIDR 自动判。</param>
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
