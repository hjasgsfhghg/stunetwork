namespace StuNetwork.Core.Flows;

/// <summary>
/// 流表的容量与超时参数。默认值就是设计文档 11.15 给的"60 秒无数据视为结束"。
/// </summary>
public sealed class FlowTableOptions
{
    /// <summary>空闲多久算结束（默认 60 秒）。有 FIN/RST 时会提前归档，这个只是兜底。</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>活跃流上限。超了按 LastSeen 最旧淘汰，防止长跑把内存吃满。</summary>
    public int MaxFlows { get; init; } = 20_000;

    /// <summary>已归档但④还没取走的上限，超了丢最旧（并计入 DroppedArchived）。</summary>
    public int MaxCompleted { get; init; } = 10_000;

    /// <summary>触发容量淘汰时一次淘汰多少条，避免每次只踢一条导致频繁排序。</summary>
    public int EvictBatch { get; init; } = 512;

    public static FlowTableOptions Default { get; } = new();
}

/// <summary>流表的运行计数快照。</summary>
/// <param name="Accepted">累计喂进来的流量记录条数。</param>
/// <param name="Archived">累计归档的流数（超时 + 断连 + 淘汰）。</param>
/// <param name="Evicted">其中因容量上限被淘汰的流数。</param>
/// <param name="DroppedArchived">已归档但没人取走、被挤掉的流数（④ 跟不上时会涨）。</param>
/// <param name="Active">当前活跃流数。</param>
/// <param name="PendingCompleted">待④取走的归档流数。</param>
public readonly record struct FlowTableStats(
    long Accepted,
    long Archived,
    long Evicted,
    long DroppedArchived,
    int Active,
    int PendingCompleted);
