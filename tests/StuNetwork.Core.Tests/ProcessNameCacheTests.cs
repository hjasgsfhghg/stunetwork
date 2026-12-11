using StuNetwork.Core.Capture;

namespace StuNetwork.Core.Tests;

/// <summary>ProcessNameCache：ETW 偶尔拿不到进程名时，别把同一个进程拆成两条流。</summary>
public class ProcessNameCacheTests
{
    [Fact]
    public void 首次拿到名字后缓存起来()
    {
        var cache = new ProcessNameCache();

        Assert.Equal("Weixin", cache.Resolve(31264, "Weixin"));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void 拿不到名字时用缓存里的旧值()
    {
        var cache = new ProcessNameCache();
        cache.Resolve(31264, "Weixin");

        Assert.Equal("Weixin", cache.Resolve(31264, null));
        Assert.Equal("Weixin", cache.Resolve(31264, ""));
        Assert.Equal("Weixin", cache.Resolve(31264, "   "));
    }

    [Fact]
    public void 完全没见过时回落成PID()
    {
        var cache = new ProcessNameCache();
        Assert.Equal("PID 4242", cache.Resolve(4242, null));
    }

    [Fact]
    public void 新名字会覆盖旧名字()
    {
        var cache = new ProcessNameCache();
        cache.Resolve(100, "旧名");

        Assert.Equal("新名", cache.Resolve(100, "新名"));
        Assert.Equal("新名", cache.Resolve(100, null));
    }

    [Fact]
    public void 不同PID互不干扰()
    {
        var cache = new ProcessNameCache();
        cache.Resolve(1, "chrome");
        cache.Resolve(2, "msedge");

        Assert.Equal("chrome", cache.Resolve(1, null));
        Assert.Equal("msedge", cache.Resolve(2, null));
        Assert.Equal("PID 3", cache.Resolve(3, null));
    }

    [Fact]
    public void 可以清空()
    {
        var cache = new ProcessNameCache();
        cache.Resolve(1, "chrome");
        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Equal("PID 1", cache.Resolve(1, null));
    }
}
