using System.Net;
using StuNetwork.Core.Capture;
using StuNetwork.Core.Classification;
using StuNetwork.Core.Flows;

namespace StuNetwork.Core.Tests;

/// <summary>FlowAggregator：流身份、收发累加、重传单列、超时/断连/容量三种归档。</summary>
public class FlowAggregatorTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);

    private static LinkClassifier CreateClassifier()
    {
        var campusCidr = CidrTable.ParseLines(["1.0.1.0/24"]);
        var campusInternal = CidrTable.ParseLines(["10.141.0.0/16"]);
        var endpoints = new LocalEndpointMap().Add(IPAddress.Parse("10.141.46.5"), isCampusNic: true, "校园网");

        return new LinkClassifier(campusCidr, campusInternal, endpoints);
    }

    private static FlowAggregator Create(int maxFlows = 20_000, TimeSpan? idleTimeout = null, int evictBatch = 512)
        => new(CreateClassifier(), new FlowTableOptions
        {
            MaxFlows = maxFlows,
            IdleTimeout = idleTimeout ?? TimeSpan.FromSeconds(60),
            EvictBatch = evictBatch
        });

    // 测试固定用 Base 附近的时间取快照：不能用 Snapshot() 的默认 UtcNow，
    // 否则测试数据（08:00Z）会被当成过期数据直接归档，误判成“聚合没生效”
    private static IReadOnlyList<FlowSnapshot> Active(FlowAggregator aggregator)
        => aggregator.Snapshot(Base.AddSeconds(30), sweepExpired: false);

    // local = 本机，remote = 对端；方向决定 ETW 的 saddr/daddr 怎么排
    private static LogEntry Entry(
        string direction,
        string local = "10.141.46.5",
        int localPort = 6265,
        string remote = "103.4.13.33",
        int remotePort = 443,
        int bytes = 100,
        int pid = 100,
        string protocol = "TCP",
        ulong connId = 0,
        string name = "chrome",
        DateTimeOffset? at = null)
    {
        // 实际事件语义：saddr 恒为本机、daddr 恒为对端，收方向也一样
        return new LogEntry(
            at ?? Base,
            $"TcpIp/{direction}",
            pid,
            name,
            protocol,
            direction,
            local,
            localPort,
            remote,
            remotePort,
            bytes,
            connId);
    }

    [Fact]
    public void 同一流的收发分别累加()
    {
        var aggregator = Create();

        aggregator.Accept(Entry("Recv", bytes: 400));
        aggregator.Accept(Entry("Send", bytes: 100));
        aggregator.Accept(Entry("Recv", bytes: 600));

        var flow = Assert.Single(Active(aggregator));

        Assert.Equal(1000, flow.BytesIn);
        Assert.Equal(100, flow.BytesOut);
        Assert.Equal(2, flow.PacketsIn);
        Assert.Equal(1, flow.PacketsOut);
        Assert.Equal(1100, flow.PayloadBytes);
    }

    [Fact]
    public void 不同PID是不同的流()
    {
        var aggregator = Create();

        aggregator.Accept(Entry("Send", pid: 100));
        aggregator.Accept(Entry("Send", pid: 200));

        Assert.Equal(2, aggregator.ActiveCount);
    }

    [Fact]
    public void 不同connid是不同的流_端口复用也不会混()
    {
        var aggregator = Create();

        aggregator.Accept(Entry("Send", connId: 0x1111, bytes: 10));
        aggregator.Accept(Entry("Send", connId: 0x2222, bytes: 20));

        var flows = Active(aggregator);

        Assert.Equal(2, flows.Count);
        Assert.Equal(10, flows.Single(f => f.Key.ConnId == 0x1111).BytesOut);
        Assert.Equal(20, flows.Single(f => f.Key.ConnId == 0x2222).BytesOut);
    }

    [Fact]
    public void 分类只在建流时做一次并且跟随流()
    {
        var aggregator = Create();

        aggregator.Accept(Entry("Send", remote: "10.141.46.17", remotePort: 8080));   // 校内私网 → 内网
        aggregator.Accept(Entry("Send", remote: "103.4.13.33"));                      // 公网 → 计费外网

        var flows = Active(aggregator);

        Assert.Equal(LinkCategory.CampusInternal, flows.Single(f => f.Key.RemoteAddress == "10.141.46.17").Category);
        Assert.Equal(LinkCategory.CampusExternal, flows.Single(f => f.Key.RemoteAddress == "103.4.13.33").Category);
    }

    [Fact]
    public void 进程名占位不会覆盖真名_真名后到会补上()
    {
        var aggregator = Create();

        aggregator.Accept(Entry("Send", name: "PID 100"));
        Assert.Equal("PID 100", Assert.Single(Active(aggregator)).ProcessName);

        aggregator.Accept(Entry("Send", name: "chrome"));
        Assert.Equal("chrome", Assert.Single(Active(aggregator)).ProcessName);

        aggregator.Accept(Entry("Send", name: "PID 100"));
        Assert.Equal("chrome", Assert.Single(Active(aggregator)).ProcessName);
    }

    [Fact]
    public void 超时后归档并从活跃表移除()
    {
        var aggregator = Create(idleTimeout: TimeSpan.FromSeconds(60));

        aggregator.Accept(Entry("Send"));
        Assert.Equal(1, aggregator.ActiveCount);

        var archived = aggregator.Sweep(Base.AddSeconds(61));

        Assert.Equal(1, archived);
        Assert.Equal(0, aggregator.ActiveCount);

        var completed = aggregator.DrainCompleted();
        Assert.Single(completed);
        Assert.True(completed[0].IsClosed);
        Assert.NotNull(completed[0].ClosedAt);
    }

    [Fact]
    public void 没超时的流不会被归档()
    {
        var aggregator = Create(idleTimeout: TimeSpan.FromSeconds(60));

        aggregator.Accept(Entry("Send"));

        Assert.Equal(0, aggregator.Sweep(Base.AddSeconds(59)));
        Assert.Equal(1, aggregator.ActiveCount);
    }

    [Fact]
    public void 断连立即归档对应流()
    {
        var aggregator = Create();

        aggregator.Accept(Entry("Send", connId: 0xABC));
        aggregator.Accept(Entry("Recv", connId: 0xABC));

        var connection = new ConnectionEvent(
            Base.AddSeconds(5), 100, "chrome", "TCP", false,
            IPAddress.Parse("10.141.46.5"), 6265, IPAddress.Parse("103.4.13.33"), 443, 0xABC);

        Assert.Equal(1, aggregator.CloseConnection(connection));
        Assert.Equal(0, aggregator.ActiveCount);

        var completed = aggregator.DrainCompleted();
        Assert.Single(completed);
        Assert.Equal(200, completed[0].PayloadBytes);   // 一条 Send + 一条 Recv，各 100 字节
    }

    [Fact]
    public void 断连找不到流时返回0()
    {
        var aggregator = Create();
        var connection = new ConnectionEvent(
            Base, 999, "x", "TCP", false,
            IPAddress.Parse("10.0.0.1"), 1, IPAddress.Parse("8.8.8.8"), 2, 0);

        Assert.Equal(0, aggregator.CloseConnection(connection));
    }

    [Fact]
    public void 超过容量淘汰最旧的流()
    {
        var aggregator = Create(maxFlows: 2, evictBatch: 1);

        aggregator.Accept(Entry("Send", remotePort: 1, at: Base));
        aggregator.Accept(Entry("Send", remotePort: 2, at: Base.AddSeconds(1)));
        aggregator.Accept(Entry("Send", remotePort: 3, at: Base.AddSeconds(2)));

        var stats = aggregator.Stats;

        Assert.Equal(1, stats.Evicted);
        Assert.True(stats.Active <= 2);

        var activePorts = Active(aggregator).Select(f => f.Key.RemotePort).ToList();
        Assert.Contains(3, activePorts);        // 最新的那条一定还在
    }

    [Fact]
    public void 快照是只读副本_后续聚合不影响已取到的值()
    {
        var aggregator = Create();

        aggregator.Accept(Entry("Send", bytes: 100));
        var snapshot = Assert.Single(Active(aggregator));

        aggregator.Accept(Entry("Send", bytes: 900));

        Assert.Equal(100, snapshot.BytesOut);
        Assert.Equal(1000, Assert.Single(Active(aggregator)).BytesOut);
    }

    [Fact]
    public void DrainCompleted取走即清空()
    {
        var aggregator = Create(idleTimeout: TimeSpan.FromSeconds(1));

        aggregator.Accept(Entry("Send"));
        aggregator.Sweep(Base.AddSeconds(2));

        Assert.Single(aggregator.DrainCompleted());
        Assert.Empty(aggregator.DrainCompleted());
    }

    [Fact]
    public void 地址解析失败时仍然聚合_分类回落到非校园网()
    {
        var aggregator = Create();

        var broken = new LogEntry(Base, "TcpIp/Send", 100, "chrome", "TCP", "Send", "坏地址", 1, "103.4.13.33", 443, 10);
        aggregator.Accept(broken);

        var flow = Assert.Single(Active(aggregator));
        Assert.Equal(LinkCategory.NonCampusExternal, flow.Category);
        Assert.Equal(10, flow.BytesOut);
    }

    [Fact]
    public void 乱序时间戳不会让FirstSeen变晚()
    {
        var aggregator = Create();

        aggregator.Accept(Entry("Send", at: Base.AddSeconds(10)));
        aggregator.Accept(Entry("Send", at: Base));

        var flow = Assert.Single(Active(aggregator));

        Assert.Equal(Base, flow.FirstSeen);
        Assert.Equal(Base.AddSeconds(10), flow.LastSeen);
    }

    [Fact]
    public void 统计计数正确()
    {
        var aggregator = Create(idleTimeout: TimeSpan.FromSeconds(1));

        aggregator.Accept(Entry("Send"));
        aggregator.Accept(Entry("Recv"));
        aggregator.Sweep(Base.AddSeconds(2));

        var stats = aggregator.Stats;

        Assert.Equal(2, stats.Accepted);
        Assert.Equal(1, stats.Archived);
        Assert.Equal(0, stats.Active);
        Assert.Equal(1, stats.PendingCompleted);
    }

    [Fact]
    public void Reset会清空全部状态()
    {
        var aggregator = Create(idleTimeout: TimeSpan.FromSeconds(1));

        aggregator.Accept(Entry("Send"));
        aggregator.Sweep(Base.AddSeconds(2));
        aggregator.Reset();

        Assert.Equal(0, aggregator.ActiveCount);
        Assert.Equal(0, aggregator.PendingCompletedCount);
        Assert.Empty(aggregator.DrainCompleted());
        Assert.Equal(0, aggregator.Stats.Accepted);
    }

    [Fact]
    public void 空闲60秒的默认口径()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), FlowTableOptions.Default.IdleTimeout);
    }

    [Fact]
    public void 构造时传空分类器会抛异常()
    {
        Assert.Throws<ArgumentNullException>(() => new FlowAggregator(null!));
    }

    [Fact]
    public void 并发写入不会丢数据()
    {
        var aggregator = Create();
        const int threads = 4;
        const int perThread = 500;

        Parallel.For(0, threads, thread =>
        {
            for (var i = 0; i < perThread; i++)
            {
                aggregator.Accept(Entry("Send", remotePort: 443 + thread, bytes: 1, pid: 100));
            }
        });

        Assert.Equal(threads * perThread, aggregator.Stats.Accepted);
        Assert.Equal(threads * perThread, Active(aggregator).Sum(f => f.BytesOut));
    }
}
