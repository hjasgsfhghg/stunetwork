using System.Net;
using StuNetwork.Core.Classification;

namespace StuNetwork.Core.Tests;

/// <summary>网卡级校园网判定：IPv6 地址要跟着所在网卡一起继承“校园网”属性。</summary>
public class LocalNetworkProbeTests
{
    private static CidrTable CampusInternal() => CidrTable.ParseLines(["172.29.0.0/16"]);

    [Fact]
    public void 网卡上任意一个地址命中校园网段_整块网卡都算校园网()
    {
        var addresses = new[]
        {
            IPAddress.Parse("172.29.30.130"),                    // 校园网 IPv4
            IPAddress.Parse("2001:250:3003:aa29::d2c7")          // 同一块网卡的校园网 IPv6
        };

        Assert.True(LocalNetworkProbe.ResolveIsCampusNic(addresses, null, CampusInternal()));
    }

    [Fact]
    public void 只有IPv6且不在表里时算非校园网()
    {
        // 这是修复前的行为：IPv6 地址不匹配 IPv4 表 → 整块网卡被判成非校园网
        var addresses = new[] { IPAddress.Parse("2001:250:3003:aa29::d2c7") };

        Assert.False(LocalNetworkProbe.ResolveIsCampusNic(addresses, null, CampusInternal()));
    }

    [Fact]
    public void 都不命中的网卡是非校园网()
    {
        var addresses = new[] { IPAddress.Parse("192.168.1.10") };

        Assert.False(LocalNetworkProbe.ResolveIsCampusNic(addresses, null, CampusInternal()));
    }

    [Fact]
    public void 人工指定优先于自动判定()
    {
        var addresses = new[] { IPAddress.Parse("192.168.1.10") };

        Assert.True(LocalNetworkProbe.ResolveIsCampusNic(addresses, null, CampusInternal(), manualOverride: true));
        Assert.False(LocalNetworkProbe.ResolveIsCampusNic(
            [IPAddress.Parse("172.29.30.130")], null, CampusInternal(), manualOverride: false));
    }

    [Fact]
    public void 空地址列表是非校园网()
    {
        Assert.False(LocalNetworkProbe.ResolveIsCampusNic([], null, CampusInternal()));
    }

    [Fact]
    public void 公网段表也能识别校园网网卡()
    {
        var campusPublic = CidrTable.ParseLines(["202.192.159.0/24"]);
        var addresses = new[] { IPAddress.Parse("202.192.159.2") };

        Assert.True(LocalNetworkProbe.ResolveIsCampusNic(addresses, campusPublic, null));
    }
}
