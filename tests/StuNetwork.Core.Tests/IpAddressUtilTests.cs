using System.Net;
using StuNetwork.Core.Classification;

namespace StuNetwork.Core.Tests;

/// <summary>IpAddressUtil：回环/组播/链路本地/私网的判定。</summary>
public class IpAddressUtilTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void 回环地址(string text)
        => Assert.True(IpAddressUtil.IsLoopback(IPAddress.Parse(text)));

    [Theory]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.250")]   // SSDP，抓包样本里那条 udpr
    [InlineData("ff02::1")]
    public void 组播地址(string text)
        => Assert.True(IpAddressUtil.IsMulticast(IPAddress.Parse(text)));

    [Fact]
    public void 广播地址()
    {
        Assert.True(IpAddressUtil.IsBroadcast(IPAddress.Parse("255.255.255.255")));
        Assert.False(IpAddressUtil.IsBroadcast(IPAddress.Parse("255.255.255.254")));
    }

    [Theory]
    [InlineData("169.254.1.1")]
    [InlineData("fe80::1")]
    public void 链路本地地址(string text)
        => Assert.True(IpAddressUtil.IsLinkLocal(IPAddress.Parse(text)));

    [Theory]
    [InlineData("10.0.0.1", true)]
    [InlineData("10.141.46.5", true)]     // 校园网内网真实地址
    [InlineData("172.16.5.5", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("192.168.1.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.169.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2001:4860::8888", false)]
    public void 私网判定(string text, bool expected)
        => Assert.Equal(expected, IpAddressUtil.IsPrivate(IPAddress.Parse(text)));

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("239.255.255.250", true)]
    [InlineData("169.254.1.1", true)]
    [InlineData("255.255.255.255", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("::", true)]
    [InlineData("10.0.0.1", false)]
    [InlineData("8.8.8.8", false)]
    public void 噪音判定(string text, bool expected)
        => Assert.Equal(expected, IpAddressUtil.IsNoise(IPAddress.Parse(text)));
}
