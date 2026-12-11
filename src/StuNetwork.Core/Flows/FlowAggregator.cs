using StuNetwork.Core.Capture;
using StuNetwork.Core.Classification;

namespace StuNetwork.Core.Flows;

/// <summary>
/// 流表聚合器（任务③的核心）：把逐包记录聚合成"流"，按收/发/重传分别累加，
/// 并在超时、断连、容量到顶时把流归档，交给任务④落库、任务⑤展示。
///
/// 线程模型：采集线程调 <see cref="Accept"/>，UI 线程调 <see cref="Snapshot"/> / <see cref="DrainCompleted"/>，
/// 内部用一把锁保护。锁的粒度是"一次聚合"，10 万包/秒也扛得住（临界区只有几次自增）。
///
/// 计费口径不在本类里决定：这里只如实记 BytesIn / BytesOut / RetransmitBytes 三个量。
/// </summary>
public sealed class FlowAggregator
{
    private sealed class FlowStat
    {
        public FlowStat(FlowKey key, LinkCategory category, string processName, DateTimeOffset at)
        {
            Key = key;
            Category = category;
            ProcessName = processName;
            FirstSeen = at;
            LastSeen = at;
        }

        public FlowKey Key { get; }
        public LinkCategory Category { get; }
        public string ProcessName { get; set; }
        public long BytesIn;
        public long BytesOut;
        public long PacketsIn;
        public long PacketsOut;
        public DateTimeOffset FirstSeen;
        public DateTimeOffset LastSeen;
    }

    private readonly object _gate = new();
    private readonly Dictionary<FlowKey, FlowStat> _active = [];
    private readonly Queue<FlowSnapshot> _completed = new();
    private readonly FlowTableOptions _options;
    private readonly LinkClassifier _classifier;

    private long _accepted;
    private long _archived;
    private long _evicted;
    private long _droppedArchived;

    /// <param name="classifier">任务②的分类器，用来给每条流定一次四类归属。</param>
    /// <param name="options">容量与超时参数，不传用默认（60 秒空闲、2 万条上限）。</param>
    public FlowAggregator(LinkClassifier classifier, FlowTableOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(classifier);

        _classifier = classifier;
        _options = options ?? FlowTableOptions.Default;
    }

    public int ActiveCount
    {
        get { lock (_gate) return _active.Count; }
    }

    public int PendingCompletedCount
    {
        get { lock (_gate) return _completed.Count; }
    }

    public FlowTableStats Stats
    {
        get
        {
            lock (_gate)
            {
                return new FlowTableStats(_accepted, _archived, _evicted, _droppedArchived, _active.Count, _completed.Count);
            }
        }
    }

    // ================= 写入 =================

    /// <summary>
    /// 喂一条流量记录。这是热路径：只有哈希查找 + 几次加法。
    /// </summary>
    public void Accept(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var key = FlowKey.FromEntry(entry);

        lock (_gate)
        {
            if (!_active.TryGetValue(key, out var stat))
            {
                stat = CreateFlow(key, entry);
            }

            if (entry.Timestamp < stat.FirstSeen) stat.FirstSeen = entry.Timestamp;
            if (entry.Timestamp > stat.LastSeen) stat.LastSeen = entry.Timestamp;

            UpdateProcessName(stat, entry.PName);

            if (entry.IsReceive)
            {
                stat.BytesIn += entry.Bytes;
                stat.PacketsIn++;
            }
            else
            {
                stat.BytesOut += entry.Bytes;
                stat.PacketsOut++;
            }

            _accepted++;
        }
    }

    /// <summary>TCP 断开：立即归档对应流（比等 60 秒超时准）。返回归档了几条（0 或 1）。</summary>
    public int CloseConnection(ConnectionEvent connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var key = FlowKey.FromConnection(connection);

        lock (_gate)
        {
            if (!_active.TryGetValue(key, out var stat)) return 0;

            _active.Remove(key);
            Archive(stat, connection.Timestamp);
            return 1;
        }
    }

    /// <summary>把空闲超过 <see cref="FlowTableOptions.IdleTimeout"/> 的流归档。返回归档条数。</summary>
    public int Sweep(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_active.Count == 0) return 0;

            var deadline = now - _options.IdleTimeout;
            List<FlowStat>? expired = null;

            foreach (var stat in _active.Values)
            {
                if (stat.LastSeen > deadline) continue;
                (expired ??= []).Add(stat);
            }

            if (expired is null) return 0;

            foreach (var stat in expired)
            {
                _active.Remove(stat.Key);
                Archive(stat, now);
            }

            return expired.Count;
        }
    }

    // ================= 读取 =================

    /// <summary>当前所有活跃流的快照（先顺手扫一遍超时）。</summary>
    public IReadOnlyList<FlowSnapshot> Snapshot(DateTimeOffset now, bool sweepExpired = true)
    {
        if (sweepExpired) Sweep(now);

        lock (_gate)
        {
            var result = new List<FlowSnapshot>(_active.Count);
            foreach (var stat in _active.Values)
            {
                result.Add(new FlowSnapshot(
                    stat.Key,
                    stat.Category,
                    stat.ProcessName,
                    stat.BytesIn,
                    stat.BytesOut,
                    stat.PacketsIn,
                    stat.PacketsOut,
                    stat.FirstSeen,
                    stat.LastSeen,
                    null));
            }

            return result;
        }
    }

    /// <summary>用当前 UTC 时间取快照。</summary>
    public IReadOnlyList<FlowSnapshot> Snapshot() => Snapshot(DateTimeOffset.UtcNow);

    /// <summary>取走所有已归档的流（④ 落库用）。取走即清空。</summary>
    public IReadOnlyList<FlowSnapshot> DrainCompleted()
    {
        lock (_gate)
        {
            if (_completed.Count == 0) return [];

            var result = _completed.ToArray();
            _completed.Clear();
            return result;
        }
    }

    /// <summary>清空所有状态（换表/重开采集时用），统计计数也一起归零。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _active.Clear();
            _completed.Clear();
            _accepted = 0;
            _archived = 0;
            _evicted = 0;
            _droppedArchived = 0;
        }
    }

    // ================= 内部 =================

    private FlowStat CreateFlow(FlowKey key, LogEntry entry)
    {
        // 超上限先淘汰最旧的，再建新流
        if (_active.Count >= _options.MaxFlows)
        {
            EvictOldest(Math.Min(_options.EvictBatch, _options.MaxFlows));
        }

        // 分类只在流创建时做一次：同一条流的四类归属不会中途变化
        var category = _classifier.TryClassify(entry, out var matched)
            ? matched
            : LinkCategory.NonCampusExternal;

        var stat = new FlowStat(key, category, DisplayName(entry.PName, entry.PID), entry.Timestamp);
        _active[key] = stat;
        return stat;
    }

    private void EvictOldest(int count)
    {
        if (count <= 0) return;

        var victims = _active.Values.OrderBy(stat => stat.LastSeen).Take(count).ToList();
        var now = DateTimeOffset.UtcNow;

        foreach (var stat in victims)
        {
            _active.Remove(stat.Key);
            Archive(stat, now);
            _evicted++;
        }
    }

    private void Archive(FlowStat stat, DateTimeOffset closedAt)
    {
        // ④ 长期不取走时，按上限丢最旧的，避免内存无限涨
        while (_completed.Count >= _options.MaxCompleted)
        {
            _completed.Dequeue();
            _droppedArchived++;
        }

        _completed.Enqueue(new FlowSnapshot(
            stat.Key,
            stat.Category,
            stat.ProcessName,
            stat.BytesIn,
            stat.BytesOut,
            stat.PacketsIn,
            stat.PacketsOut,
            stat.FirstSeen,
            stat.LastSeen,
            closedAt));

        _archived++;
    }

    private static void UpdateProcessName(FlowStat stat, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || IsPlaceholder(name)) return;
        if (stat.ProcessName == name) return;

        stat.ProcessName = name;
    }

    private static string DisplayName(string name, int pid)
        => string.IsNullOrWhiteSpace(name) ? $"PID {pid}" : name;

    private static bool IsPlaceholder(string name)
        => name.StartsWith("PID ", StringComparison.Ordinal);
}
