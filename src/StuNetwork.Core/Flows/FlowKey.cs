using StuNetwork.Core.Capture;

namespace StuNetwork.Core.Flows;

/// <summary>
/// 一条流（会话）的身份。
/// TCP 用五元组 + <c>ConnId</c>（同一个端口被复用后能区分出两条连接）；
/// UDP 没有连接，<c>ConnId</c> 恒为 0，退化成五元组。
///
/// 约定：本机/对端已经按方向归一化过（来自 <see cref="LogEntry.LocalAddress"/> 等派生属性），
/// 所以 <paramref name="LocalAddress"/> 永远是本机侧，<paramref name="RemoteAddress"/> 永远是对端。
/// </summary>
/// <param name="Pid">进程 ID。聚合键必须用它，不能用进程名（见 Capture.md）。</param>
/// <param name="Protocol">TCP / UDP。</param>
/// <param name="LocalAddress">本机地址。</param>
/// <param name="LocalPort">本机端口。</param>
/// <param name="RemoteAddress">对端地址。</param>
/// <param name="RemotePort">对端端口。</param>
/// <param name="ConnId">内核连接 ID，UDP 或取不到时为 0。</param>
public readonly record struct FlowKey(
    int Pid,
    string Protocol,
    string LocalAddress,
    int LocalPort,
    string RemoteAddress,
    int RemotePort,
    ulong ConnId)
{
    /// <summary>从一条流量记录构造（方向已归一化，直接用派生属性）。</summary>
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

    /// <summary>从连接事件构造（断连时用来立即归档对应的流）。</summary>
    public static FlowKey FromConnection(ConnectionEvent connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        return new FlowKey(
            connection.PID,
            connection.Protocol,
            connection.LocalAddress?.ToString() ?? string.Empty,
            connection.LocalPort,
            connection.RemoteAddress?.ToString() ?? string.Empty,
            connection.RemotePort,
            connection.ConnId);
    }

    public override string ToString()
        => $"{Protocol} {LocalAddress}:{LocalPort} → {RemoteAddress}:{RemotePort} (PID {Pid}{(ConnId == 0 ? string.Empty : $", conn 0x{ConnId:X}")})";
}
