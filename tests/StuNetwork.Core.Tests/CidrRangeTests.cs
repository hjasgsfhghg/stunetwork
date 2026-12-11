using System.Net;
using StuNetwork.Core.Classification;

namespace StuNetwork.Core.Tests;

/// <summary>CidrRange：解析与包含判定（任务②的地基，边界全在这里钉死）。</summary>
public class CidrRangeTests
{
    [Theory]
    [InlineData("10.0.0.0/8", "10.0.0.0", 8)]
    [InlineData("192.168.1.0/24", "192.168.1.0", 24)]
    [InlineData("0.0.0.0/0", "0.0.0.0", 0)]
    [InlineData("8.8.8.8/32", "8.8.8.8", 32)]
    [InlineData("2001:db8::/32", "2001:db8::", 32)]
    [InlineData("::1/128", "::1", 128)]
    public void 能解析规范写法(string text, string network, int prefixLength)
    {
        Assert.True(CidrRange.TryParse(text, out var range));
        Assert.Equal(IPAddress.Parse(network), range.Network);
        Assert.Equal(prefixLength, range.PrefixLength);
        Assert.Equal(text, range.ToString());
    }

    [Fact]
    public void 裸IP按主机前缀处理()
    {
        Assert.True(CidrRange.TryParse("1.2.3.4", out var v4));
        Assert.Equal(32, v4.PrefixLength);
        Assert.Equal("1.2.3.4/32", v4.ToString());

        Assert.True(CidrRange.TryParse("2001:db8::1", out var v6));
        Assert.Equal(128, v6.PrefixLength);
    }

    [Fact]
    public void 主机位会被清零()
    {
        // 公开表里经常有这种不规范的写法，必须自动纠正而不是报错
        Assert.True(CidrRange.TryParse("10.1.2.3/8", out var range));
        Assert.Equal(IPAddress.Parse("10.0.0.0"), range.Network);
        Assert.Equal("10.0.0.0/8", range.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("300.1.1.1/8")]
    [InlineData("10.0.0.0/33")]
    [InlineData("10.0.0.0/-1")]
    [InlineData("10.0.0.0/abc")]
    [InlineData("10.0.0.0/8/8")]
    [InlineData("2001:db8::/129")]
    public void 非法输入返回false而不抛异常(string? text)
    {
        Assert.False(CidrRange.TryParse(text, out _));
    }

    [Fact]
    public void 包含判定的边界()
    {
        var range = CidrRange.Parse("10.0.0.0/8");

        Assert.True(range.Contains(IPAddress.Parse("10.0.0.0")));
        Assert.True(range.Contains(IPAddress.Parse("10.255.255.255")));
        Assert.True(range.Contains(IPAddress.Parse("10.141.46.17")));   // 真实抓包样本里的校园网内网地址
        Assert.False(range.Contains(IPAddress.Parse("11.0.0.0")));
        Assert.False(range.Contains(IPAddress.Parse("9.255.255.255")));
    }

    [Fact]
    public void 跨地址族不匹配()
    {
        var v4 = CidrRange.Parse("0.0.0.0/0");
        Assert.False(v4.Contains(IPAddress.IPv6Any));

        var v6 = CidrRange.Parse("::/0");
        Assert.False(v6.Contains(IPAddress.Any));
    }

    [Fact]
    public void 零前缀匹配同族所有地址()
    {
        var v4 = CidrRange.Parse("0.0.0.0/0");
        Assert.True(v4.Contains(IPAddress.Parse("8.8.8.8")));
        Assert.True(v4.Contains(IPAddress.Parse("255.255.255.255")));

        var v6 = CidrRange.Parse("::/0");
        Assert.True(v6.Contains(IPAddress.Parse("2001:db8::1")));
    }

    [Fact]
    public void 非整字节前缀也能正确匹配()
    {
        var range = CidrRange.Parse("192.168.0.0/22");   // 192.168.0.0 - 192.168.3.255

        Assert.True(range.Contains(IPAddress.Parse("192.168.0.1")));
        Assert.True(range.Contains(IPAddress.Parse("192.168.3.255")));
        Assert.False(range.Contains(IPAddress.Parse("192.168.4.0")));
        Assert.False(range.Contains(IPAddress.Parse("192.167.255.255")));
    }

    [Fact]
    public void IPv4映射地址会被当成IPv4处理()
    {
        var range = CidrRange.Parse("10.0.0.0/8");
        Assert.True(range.Contains(IPAddress.Parse("::ffff:10.1.2.3")));
    }

    [Fact]
    public void 相等性按网络地址加前缀判定()
    {
        Assert.Equal(CidrRange.Parse("10.0.0.0/8"), CidrRange.Parse("10.1.2.3/8"));
        Assert.NotEqual(CidrRange.Parse("10.0.0.0/8"), CidrRange.Parse("10.0.0.0/9"));
        Assert.True(CidrRange.Parse("10.0.0.0/8") == CidrRange.Parse("10.1.2.3/8"));
    }

    [Fact]
    public void 前缀超范围构造会抛异常()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CidrRange(IPAddress.Parse("10.0.0.0"), 33));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CidrRange(IPAddress.Parse("::1"), -1));
        Assert.Throws<ArgumentNullException>(() => new CidrRange(null!, 8));
    }
}
