using StuNetwork.Core.Capture;
using StuNetwork.Core.Classification;

namespace StuNetwork.Core.Flows;

public readonly record struct FlowKey(
    int Pid,
    string Protocol,
    string LocalAddress,
    int LocalPort,
    string RemoteAddress,
    int RemotePort,
    ulong ConnId)
{
    public static FlowKey FromEntry(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return new FlowKey(
            entry.PID,
            entry.Protocol,
            entry.LocalAddress,
            entry.LocalPort,
            entry.RemoteAddress,
            entry.RemotePort,
            entry.ConnId);
    }

    public override string ToString()
        => $"{Protocol} {LocalAddress}:{LocalPort} → {RemoteAddress}:{RemotePort} (PID {Pid}{(ConnId == 0 ? string.Empty : $", conn 0x{ConnId:X}")})";
}

public sealed record FlowSnapshot(
    FlowKey Key,
    LinkCategory Category,
    string ProcessName,
    long BytesIn,
    long BytesOut,
    long PacketsIn,
    long PacketsOut,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    DateTimeOffset? ClosedAt)
{
    public long PayloadBytes => BytesIn + BytesOut;

    public TimeSpan Duration => LastSeen - FirstSeen;

    public bool IsClosed => ClosedAt is not null;

    public bool IsBillable => Category.IsBillable();
}

public sealed class FlowTableOptions
{
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public int MaxFlows { get; init; } = 20_000;

    public int MaxCompleted { get; init; } = 10_000;

    public int EvictBatch { get; init; } = 512;

    public static FlowTableOptions Default { get; } = new();
}

public readonly record struct FlowTableStats(
    long Accepted,
    long Archived,
    long Evicted,
    long DroppedArchived,
    int Active,
    int PendingCompleted);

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
    private LinkClassifier _classifier; // 去掉readonly，支持替换

    private long _accepted;
    private long _archived;
    private long _evicted;
    private long _droppedArchived;

    public FlowAggregator(LinkClassifier classifier, FlowTableOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(classifier);

        _classifier = classifier;
        _options = options ?? FlowTableOptions.Default;
    }

    /// <summary>
    /// 【新增】热重载网段分类器，仅后续新建流使用新规则；已经存在的流分类保持不变
    /// </summary>
    public void ReplaceClassifier(LinkClassifier classifier)
    {
        ArgumentNullException.ThrowIfNull(classifier);
        lock (_gate)
        {
            _classifier = classifier;
        }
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

    public IReadOnlyList<FlowSnapshot> Snapshot() => Snapshot(DateTimeOffset.UtcNow);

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
