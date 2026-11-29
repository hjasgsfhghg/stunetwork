using System;
using System.Collections.Generic;
using System.Text;

namespace StuNetwork.Core.Capture;

public sealed record LogEntry
(
    DateTimeOffset Timestamp,   // 事件时间
    string EventName,           // TcpIp/Recv、UdpIp/Send ...
    int PID,                    // 进程 ID
    string PName,         // 进程名
    string Protocol,            // TCP / UDP
    string Direction,           // Send / Recv
    string SourceAddress,       // 源 IP
    int SourcePort,             // 源端口
    string DestinationAddress,  // 目标 IP
    int DestinationPort,        // 目标端口
    int Bytes                   // 本次事件字节数
);


