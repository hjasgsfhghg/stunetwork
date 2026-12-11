using StuNetwork.Core.Classification;

namespace StuNetwork.Core.Flows;

/// <summary>
/// 一条流的只读快照。UI（⑤）和持久化（④）都只接触这个类型，不接触聚合器的内部状态。
///
/// 计费口径刻意不存在这里：收/发/重传是三个独立字段，
/// 上层用 <see cref="PayloadBytes"/> 或 <see cref="PayloadWithRetransmit"/> 或自己组合都行，
/// 所以将来改口径不需要重新采集数据。
/// </summary>
/// <param name="Key">流身份。</param>
/// <param name="Category">四类链路判定结果（流创建时定一次，之后不变）。</param>
/// <param name="ProcessName">进程展示名；可能短暂是 "PID 1234" 这种占位。</param>
/// <param name="BytesIn">下行载荷字节（本机收到的）。</param>
/// <param name="BytesOut">上行载荷字节（本机发出的）。</param>
/// <param name="PacketsIn">下行事件条数。</param>
/// <param name="PacketsOut">上行事件条数。</param>
/// <param name="FirstSeen">首次出现时间（UTC）。</param>
/// <param name="LastSeen">最后一次出现时间（UTC）。</param>
/// <param name="ClosedAt">归档时间；仍活跃时为 null。</param>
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
    /// <summary>载荷字节 = 收 + 发。这是本模块给出的唯一原始口径（不含重传、不含协议头）。</summary>
    public long PayloadBytes => BytesIn + BytesOut;

    public TimeSpan Duration => LastSeen - FirstSeen;

    /// <summary>是否已归档（归档后不会再有新数据）。</summary>
    public bool IsClosed => ClosedAt is not null;

    /// <summary>是否计入计费（沿用任务②的四类口径）。</summary>
    public bool IsBillable => Category.IsBillable();
}
