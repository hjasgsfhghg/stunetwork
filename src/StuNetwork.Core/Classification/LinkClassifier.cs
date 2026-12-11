using System.Net;
using StuNetwork.Core.Capture;

namespace StuNetwork.Core.Classification;

/// <summary>
/// 链路分类器（任务②的核心）：给一条流量的本机/对端地址，判定它属于四类链路里的哪一类。
///
/// 判定顺序（与设计文档 10.30 的四类一一对应）：
///   1. 对端是回环/组播/广播/链路本地/本机地址 → Noise（噪音，不计费）
///   2. 本机网卡不是校园网网卡 → NonCampusExternal（另外计费）
///   3. 本机网卡是校园网网卡，且对端是私网/校内段 → CampusInternal（不计费）
///   4. 本机网卡是校园网网卡，对端是公网       → CampusExternal（计费）
///
/// 分类结果直接影响计费，所以这里不抛异常给热路径，解析失败用 TryClassify 返回 false。
/// 线程安全：构建后只读，可并发调用。
/// </summary>
public sealed class LinkClassifier
{
    private readonly CidrTable _campusCidr;
    private readonly CidrTable? _campusInternalCidr;
    private readonly LocalEndpointMap _localEndpoints;
    private readonly LinkClassifierOptions _options;

    /// <param name="campusCidr">校园网公网段表（必需，可为空表）。</param>
    /// <param name="campusInternalCidr">校园网内网段表（如校园网在用的 10.x 私网段）。</param>
    /// <param name="localEndpoints">本机网卡映射；不给的话按 CIDR 表推断，推断不出就当非校园网网卡。</param>
    /// <param name="options">口径开关，不传用默认。</param>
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

    /// <summary>核心判定：这条流量属于哪一类。</summary>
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

    /// <summary>直接吃任务①的 LogEntry（自带方向语义），解析失败返回 false。</summary>
    public bool TryClassify(LogEntry entry, out LinkCategory category)
    {
        ArgumentNullException.ThrowIfNull(entry);

        category = LinkCategory.NonCampusExternal;
        if (!IPAddress.TryParse(entry.LocalAddress, out var local)) return false;
        if (!IPAddress.TryParse(entry.RemoteAddress, out var remote)) return false;

        category = Classify(local, remote);
        return true;
    }

    /// <summary>本机地址这块网卡是不是校园网网卡。</summary>
    private bool IsCampusNic(IPAddress localAddress)
    {
        if (_localEndpoints.TryFind(localAddress, out var endpoint)) return endpoint.IsCampusNic;

        // 映射里没有：用“这个本机地址自己是不是校园网段”来推断
        if (_campusCidr.Contains(localAddress)) return true;
        if (_campusInternalCidr is not null && _campusInternalCidr.Contains(localAddress)) return true;

        return _options.UnknownNicIsCampus;
    }

    /// <summary>对端算不算“内网”（校内/局域网）。</summary>
    private bool IsInternalPeer(IPAddress remoteAddress)
    {
        if (IpAddressUtil.IsPrivate(remoteAddress)) return true;                                  // 私网一律算内网
        if (_campusInternalCidr is not null && _campusInternalCidr.Contains(remoteAddress)) return true;
        return _options.TreatCampusCidrAsInternal && _campusCidr.Contains(remoteAddress);          // 校内公网段
    }

    private static IPAddress Normalize(IPAddress address)
        => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
