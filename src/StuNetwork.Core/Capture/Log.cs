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
/// <param name="ConnId">内核 TCP 连接 ID；UDP 或取不到时为 0。任务③用它区分“端口复用后的两条连接”。</param>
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
    int Bytes,                  // 本次事件字节数
    ulong ConnId = 0            // 内核连接 ID（TCP 才有）
)
{
    /// <summary>
    /// true = 本机收（Recv）。
    /// 注意：方向只表示“这条数据是收还是发”，**不影响地址语义**：
    /// ETW 内核网络事件的 saddr 恒为本机、daddr 恒为对端，收方向也一样。
    /// 实测反例：TcpIp/Recv 的 saddr 是 172.29.30.130（本机），daddr 才是 20.50.88.245（对端）。
    /// </summary>
    public bool IsReceive => string.Equals(Direction, "Recv", StringComparison.OrdinalIgnoreCase);

    /// <summary>本机地址：恒等于 <see cref="SourceAddress"/>（与方向无关）。</summary>
    public string LocalAddress => SourceAddress;

    /// <summary>对端地址：恒等于 <see cref="DestinationAddress"/>。</summary>
    public string RemoteAddress => DestinationAddress;

    /// <summary>本机端口。</summary>
    public int LocalPort => SourcePort;

    /// <summary>对端端口。</summary>
    public int RemotePort => DestinationPort;
}
