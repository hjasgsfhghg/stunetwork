namespace StuNetwork.Core.Capture;

/// <summary>
/// 一条 ETW 网络事件（一个报文的一次收发）的扁平化记录。
/// 这是任务①对外唯一的“流量记录”类型：任务③的流表、任务⑤的表格都吃它。
/// 字段含义见 _docx/接口/Capture.md，改动本类型必须同步改文档。
/// </summary>
/// <param name="Timestamp">事件时间，统一 UTC（Offset 恒为 00:00），UI 展示时自行转本地时区。</param>
/// <param name="EventName">ETW 原始事件名，如 TcpIp/Recv、UdpIp/SendIPV6。</param>
/// <param name="PID">产生这次网络动作的进程 ID。</param>
/// <param name="PName">进程名（TraceEvent 解析；短命进程可能是 Process(1234) 这种兜底名）。</param>
/// <param name="Protocol">TCP / UDP。</param>
/// <param name="Direction">Recv（本机收）/ Send（本机发）。</param>
/// <param name="SourceAddress">ETW 报文的源地址原样值，语义随方向变化，别直接当“对端”用。</param>
/// <param name="SourcePort">ETW 报文的源端口原样值。</param>
/// <param name="DestinationAddress">ETW 报文的目的地址原样值。</param>
/// <param name="DestinationPort">ETW 报文的目的端口原样值。</param>
/// <param name="Bytes">本次事件的载荷字节数（不含 TCP/IP 头，也不是线上字节）。</param>
public sealed record LogEntry
(
    DateTimeOffset Timestamp,   // 事件时间（UTC）
    string EventName,           // TcpIp/Recv、UdpIp/Send ...
    int PID,                    // 进程 ID
    string PName,               // 进程名
    string Protocol,            // TCP / UDP
    string Direction,           // Send / Recv
    string SourceAddress,       // 源 IP
    int SourcePort,             // 源端口
    string DestinationAddress,  // 目标 IP
    int DestinationPort,        // 目标端口
    int Bytes                   // 本次事件字节数
)
{
    /// <summary>
    /// true = 本机收（Recv）。ETW 的 Recv 事件里 saddr 才是“对端”，这是最容易踩的坑。
    /// </summary>
    public bool IsReceive => string.Equals(Direction, "Recv", StringComparison.OrdinalIgnoreCase);

    /// <summary>对端地址：Recv 取 SourceAddress，Send 取 DestinationAddress。</summary>
    public string RemoteAddress => IsReceive ? SourceAddress : DestinationAddress;

    /// <summary>本机地址：与 <see cref="RemoteAddress"/> 相反。</summary>
    public string LocalAddress => IsReceive ? DestinationAddress : SourceAddress;

    /// <summary>对端端口。</summary>
    public int RemotePort => IsReceive ? SourcePort : DestinationPort;

    /// <summary>本机端口。</summary>
    public int LocalPort => IsReceive ? DestinationPort : SourcePort;
}
