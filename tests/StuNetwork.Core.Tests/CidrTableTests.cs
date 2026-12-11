using System.Net;
using StuNetwork.Core.Classification;

namespace StuNetwork.Core.Tests;

/// <summary>CidrTable：加载、最长前缀匹配、脏数据处理。</summary>
public class CidrTableTests
{
    private static CidrTable Build(params string[] lines) => CidrTable.ParseLines(lines);

    [Fact]
    public void 最长前缀优先()
    {
        var table = Build("10.0.0.0/8", "10.1.0.0/16", "10.1.2.0/24");

        Assert.True(table.TryMatch(IPAddress.Parse("10.1.2.3"), out var match));
        Assert.Equal("10.1.2.0/24", match.ToString());

        Assert.True(table.TryMatch(IPAddress.Parse("10.1.3.3"), out match));
        Assert.Equal("10.1.0.0/16", match.ToString());

        Assert.True(table.TryMatch(IPAddress.Parse("10.9.9.9"), out match));
        Assert.Equal("10.0.0.0/8", match.ToString());
    }

    [Fact]
    public void 不命中返回false()
    {
        var table = Build("10.0.0.0/8");
        Assert.False(table.TryMatch(IPAddress.Parse("8.8.8.8"), out _));
        Assert.False(table.Contains(IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public void 空表不命中()
    {
        var table = new CidrTable();
        Assert.True(table.IsEmpty);
        Assert.Equal(0, table.Count);
        Assert.False(table.TryMatch(IPAddress.Parse("10.0.0.1"), out _));
    }

    [Fact]
    public void 重复行会被忽略()
    {
        var table = Build("10.0.0.0/8", "10.0.0.0/8", "10.1.2.3/8");   // 第三行归一化后也等于 10.0.0.0/8
        Assert.Equal(1, table.Count);
    }

    [Fact]
    public void 忽略空行与三种注释()
    {
        var table = Build(
            "# 校园网公网段",
            "",
            "   ",
            "1.0.1.0/24   # CU 教育网",
            "1.0.2.0/23 // 注释",
            "1.0.4.0/22 ; 分号注释",
            "1.0.8.0/21");

        Assert.Equal(4, table.Count);
        Assert.True(table.Contains(IPAddress.Parse("1.0.1.5")));
    }

    [Fact]
    public void 坏行默认抛异常()
    {
        Assert.Throws<FormatException>(() => Build("10.0.0.0/8", "这不是一个网段"));
    }

    [Fact]
    public void 传入invalidLines时跳过坏行并记录()
    {
        var invalid = new List<string>();
        var table = CidrTable.ParseLines(["10.0.0.0/8", "坏行", "192.168.0.0/16"], invalid);

        Assert.Equal(2, table.Count);
        Assert.Single(invalid);
        Assert.Contains("坏行", invalid[0]);
    }

    [Fact]
    public void IPv4与IPv6共存互不干扰()
    {
        var table = Build("10.0.0.0/8", "2001:db8::/32", "::1/128");

        Assert.True(table.TryMatch(IPAddress.Parse("10.1.1.1"), out var v4));
        Assert.Equal("10.0.0.0/8", v4.ToString());

        Assert.True(table.TryMatch(IPAddress.Parse("2001:db8:abcd::1"), out var v6));
        Assert.Equal("2001:db8::/32", v6.ToString());

        Assert.True(table.TryMatch(IPAddress.Parse("::1"), out var loopback));
        Assert.Equal("::1/128", loopback.ToString());
    }

    [Fact]
    public void 零前缀兜底且更长的前缀仍然优先()
    {
        var table = Build("0.0.0.0/0", "10.0.0.0/8");

        Assert.True(table.TryMatch(IPAddress.Parse("8.8.8.8"), out var wildcard));
        Assert.Equal("0.0.0.0/0", wildcard.ToString());

        Assert.True(table.TryMatch(IPAddress.Parse("10.1.1.1"), out var specific));
        Assert.Equal("10.0.0.0/8", specific.ToString());
    }

    [Fact]
    public void 映射地址能查到IPv4表项()
    {
        var table = Build("10.0.0.0/8");
        Assert.True(table.TryMatch(IPAddress.Parse("::ffff:10.1.2.3"), out var match));
        Assert.Equal("10.0.0.0/8", match.ToString());
    }

    [Fact]
    public void 从文件加载()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "# 表\n10.0.0.0/8\n2001:db8::/32\n");
            var table = CidrTable.Load(path);

            Assert.Equal(2, table.Count);
            Assert.True(table.Contains(IPAddress.Parse("10.9.9.9")));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void 清空后可以重新加载()
    {
        var table = Build("10.0.0.0/8");
        table.Clear();

        Assert.Equal(0, table.Count);
        Assert.False(table.Contains(IPAddress.Parse("10.0.0.1")));

        table.Add(CidrRange.Parse("192.168.0.0/16"));
        Assert.True(table.Contains(IPAddress.Parse("192.168.1.1")));
        Assert.Equal(1, table.Count);
    }

    [Fact]
    public void Ranges保持插入顺序供UI展示()
    {
        var table = Build("10.0.0.0/8", "1.0.1.0/24");
        Assert.Equal(["10.0.0.0/8", "1.0.1.0/24"], table.Ranges.Select(r => r.ToString()));
    }
}
