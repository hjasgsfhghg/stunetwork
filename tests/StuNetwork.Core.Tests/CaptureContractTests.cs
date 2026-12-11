using System.Net;
using StuNetwork.Core.Capture;

namespace StuNetwork.Core.Tests;

/// <summary>
/// 任务①的对外契约测试：方向语义、时间戳 UTC、生命周期。
/// 这些不依赖管理员权限和真实流量，所以能进 CI。
/// </summary>
public class CaptureContractTests
{
    private static readonly DateTimeOffset FixedTimestamp = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);

    private static LogEntry Entry(string direction, string source, string destination, int sourcePort = 1000, int destinationPort = 443)
        => new(FixedTimestamp, $"TcpIp/{direction}", 1234, "test", "TCP", direction, source, sourcePort, destination, destinationPort, 100);

    [Fact]
    public void Recv时源地址才是对端()
    {
        var entry = Entry("Recv", source: "103.4.13.33", destination: "10.141.46.5", sourcePort: 443, destinationPort: 6265);

        Assert.True(entry.IsReceive);
        Assert.Equal("103.4.13.33", entry.RemoteAddress);
        Assert.Equal("10.141.46.5", entry.LocalAddress);
        Assert.Equal(443, entry.RemotePort);
        Assert.Equal(6265, entry.LocalPort);
    }

    [Fact]
    public void Send时目的地址才是对端()
    {
        var entry = Entry("Send", source: "10.141.46.5", destination: "103.4.13.33", sourcePort: 6265, destinationPort: 443);

        Assert.False(entry.IsReceive);
        Assert.Equal("103.4.13.33", entry.RemoteAddress);
        Assert.Equal("10.141.46.5", entry.LocalAddress);
        Assert.Equal(443, entry.RemotePort);
        Assert.Equal(6265, entry.LocalPort);
    }

    [Fact]
    public void 记录相等性按值比较()
    {
        var a = Entry("Send", "10.0.0.1", "8.8.8.8");
        var b = Entry("Send", "10.0.0.1", "8.8.8.8");
        Assert.Equal(a, b);
    }

    [Fact]
    public void 时间戳是UTC瞬时()
    {
        var timestamp = new DateTimeOffset(2026, 12, 11, 7, 30, 0, TimeSpan.Zero);
        var entry = new LogEntry(timestamp, "TcpIp/Recv", 1, "x", "TCP", "Recv", "1.1.1.1", 1, "2.2.2.2", 2, 3);

        Assert.Equal(TimeSpan.Zero, entry.Timestamp.Offset);
        Assert.Equal(timestamp.UtcDateTime, entry.Timestamp.UtcDateTime);
    }

    [Fact]
    public void SessionClock按锚点换算相对毫秒()
    {
        var clock = new SessionClock();
        var anchor = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        clock.Anchor(anchor);

        Assert.Equal(anchor, clock.ToTimestamp(0));
        Assert.Equal(anchor.AddSeconds(1.5), clock.ToTimestamp(1500));
        Assert.Equal(TimeSpan.Zero, clock.ToTimestamp(42).Offset);
    }

    [Fact]
    public void SessionClock未锚定时也不会返回1970年()
    {
        var clock = new SessionClock();
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var timestamp = clock.ToTimestamp(0);

        Assert.InRange(timestamp, before, DateTimeOffset.UtcNow.AddSeconds(1));
    }

    [Fact]
    public void SessionClock锚定后不会漂移()
    {
        var clock = new SessionClock();
        var anchor = DateTimeOffset.UtcNow;
        clock.Anchor(anchor);

        Assert.Equal(clock.ToTimestamp(1000), clock.ToTimestamp(1000));
    }

    [Fact]
    public void 参数非法会在构造时就报错()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureService(capacity: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureService(capacity: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureService(capacity: 10, bufferSizeMB: 0));
    }

    [Fact]
    public void 刚创建时未运行且计数为零()
    {
        var service = new CaptureService(capacity: 16);

        Assert.False(service.IsRunning);
        Assert.Null(service.LastError);

        var stats = service.Stats;
        Assert.False(stats.Running);
        Assert.Equal(0, stats.Written);
        Assert.Equal(0, stats.Dropped);
        Assert.Equal(0, stats.ParseErrors);
        Assert.Null(stats.LastError);
    }

    [Fact]
    public async Task 释放后通道结束_消费者能自然退出()
    {
        var service = new CaptureService(capacity: 8);
        await service.DisposeAsync();

        var count = 0;
        await foreach (var _ in service.Logs.ReadAllAsync()) count++;

        Assert.Equal(0, count);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task 重复释放不会抛异常()
    {
        var service = new CaptureService(capacity: 8);
        await service.DisposeAsync();
        await service.DisposeAsync();

        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task 释放后再启动抛ObjectDisposedException()
    {
        var service = new CaptureService(capacity: 8);
        await service.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.StartAsync());
    }

    [Fact]
    public async Task 未启动时停止是安全的()
    {
        var service = new CaptureService(capacity: 8);
        await service.StopAsync();
        Assert.False(service.IsRunning);
    }

    [Fact]
    public void CaptureStats是值类型快照()
    {
        var stats = new CaptureStats(true, 10, 2, 1, "err");

        Assert.True(stats.Running);
        Assert.Equal(10, stats.Written);
        Assert.Equal(2, stats.Dropped);
        Assert.Equal(1, stats.ParseErrors);
        Assert.Equal("err", stats.LastError);
    }

    [Fact]
    public void ConnectionEvent记录两个方向()
    {
        var closed = new ConnectionEvent(
            DateTimeOffset.UtcNow, 150804, "MyClashCore", "TCP", false,
            IPAddress.Parse("10.141.46.5"), 60440, IPAddress.Parse("103.4.13.33"), 24812, 0x26_0002_4D14);

        Assert.False(closed.Established);
        Assert.Equal(IPAddress.Parse("103.4.13.33"), closed.RemoteAddress);
        Assert.Equal(0x26_0002_4D14UL, closed.ConnId);
    }

    [Fact]
    public async Task 非管理员启动采集会给出明确错误()
    {
        // 提权环境下这条不成立（会真的开抓），直接放过
        if (Microsoft.Diagnostics.Tracing.Session.TraceEventSession.IsElevated() == true) return;

        await using var service = new CaptureService(capacity: 16);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync());

        Assert.Contains("管理员", exception.Message);
        Assert.False(service.IsRunning);
    }
}
