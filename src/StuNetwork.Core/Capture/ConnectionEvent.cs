using System.Net;

namespace StuNetwork.Core.Capture;

/// <summary>
/// TCP 连接的建立/断开。任务①只负责原样上报，任务③用它把“流”及时归档
/// （比只靠 60 秒超时要准，FIN/RST 一到就能结算）。
/// 注意：本事件在采集线程上回调，订阅者要快，不要在里面做 IO。
/// </summary>
/// <param name="Timestamp">事件时间，UTC。</param>
/// <param name="PID">连接所属进程 ID。</param>
/// <param name="PName">进程名。</param>
/// <param name="Protocol">目前恒为 TCP（UDP 无连接）。</param>
/// <param name="Established">true = 建立，false = 断开。</param>
/// <param name="LocalAddress">本机地址（ETW 里是 saddr）。</param>
/// <param name="LocalPort">本机端口。</param>
/// <param name="RemoteAddress">对端地址（ETW 里是 daddr）。</param>
/// <param name="RemotePort">对端端口。</param>
/// <param name="ConnId">内核连接 ID，可用来把同一连接的收发事件串起来。</param>
public sealed record ConnectionEvent(
    DateTimeOffset Timestamp,
    int PID,
    string PName,
    string Protocol,
    bool Established,
    IPAddress? LocalAddress,
    int LocalPort,
    IPAddress? RemoteAddress,
    int RemotePort,
    ulong ConnId);
