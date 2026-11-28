
ETW仅订阅NetworkTCPIP关键字；

该关键字下包含以下事件（仅列出部分用到）：
- TcpIpRecv
- TcpIpSend
- UdpIpRecv
- UdpIpSend

以下是实际抓包的格式：

tcpr
- <\Event MSec= "2618.6741" PID="145888" PName="msedgewebview2" TID=  "-1" EventName="TcpIp/Recv" daddr="127.0.0.1" saddr="127.0.0.1" dport="7,877" sport="6,265" size="475" connid="0x00000000" seqnum="0"/>

tcps
- <\Event MSec= "26612.2027" PID="150804" PName="MyClashCore" TID=  "-1" EventName="TcpIp/Send" size="179" daddr="127.0.0.1" saddr="127.0.0.1" dport="6,350" sport="7,877" startime="99,502,736" endtime="99,502,736" seqnum="0" connid="0x00000000"/>

udpr
- <\Event MSec= "23330.0337" PID="10932" PName= "svchost" TID=  "-1" EventName="UdpIp/Recv" context="0x000000AA00002AB4" saddr="10.141.46.17" sport="62,492" size="170" daddr="239.255.255.250" dport="1,900" dsize="0"/>

udps
- <\Event MSec= "30319.7098" PID="150804" PName="MyClashCore" TID=  "-1" EventName="UdpIp/Send" context="0x0000002600024D14" saddr="10.141.46.5" sport="60,440" size="38" daddr="103.4.13.33" dport="24,812" dsize="0"/>

### 🟢 四种事件共有的参数（基础与网络通用）

| 参数名 | 示例值 | 含义 | 说明 |
| :--- | :--- | :--- | :--- |
| `MSec` | `2618.6741` | **时间戳** | 事件发生的毫秒级时间，用于计算网络延迟或对齐时间线。 |
| `PID` | `145888` | **进程 ID** | 产生此网络动作的进程号。用于过滤特定程序。 |
| `PName` | `msedgewebview2` | **进程名** | PID 对应的进程名称，由 TraceEvent 库自动映射。 |
| `TID` | `-1` | **线程 ID** | 样本中均为 `-1`，通常表示此网络动作发生在系统底层或异步线程，不绑定到特定用户态线程。 |
| `EventName` | `TcpIp/Recv` | **事件名称** | 标识这个事件的类型（如 TcpIp/Recv 或 UdpIp/Send）。 |
| `saddr` | `127.0.0.1` | **源 IP 地址** | 数据的发送方 IP。 |
| `daddr` | `127.0.0.1` | **目标 IP 地址** | 数据的接收方 IP。 |
| `sport` | `6,265` | **源端口** | 数据的发送方端口（注意：数据里用逗号 `,` 做了千位分隔，实际代码中是整数）。 |
| `dport` | `7,877` | **目标端口** | 数据的接收方端口。 |
| `size` | `475` | **数据包大小** | 此事件中有效载荷（Payload）的字节数。 |

---

### 🔵 TCP 特有的参数（面向连接的标志）

| 参数名 | 示例值 | 含义 | 说明 |
| :--- | :--- | :--- | :--- |
| `connid` | `0x00000000` | **连接 ID** | 系统层面分配给这个 TCP 连接的唯一标识。（注：你抓的本地回环 127.0.0.1 显示为0，在某些系统环境下可能不分配具体句柄，或者只在首次连接时分配） |
| `seqnum` | `0` | **TCP 序列号** | 用于保证数据包按顺序重组。在网络拥堵或丢包时，这个序列号对排查重传问题非常关键。 |
| `startime`<br>`endime` | `99,502,736` | **起止时间** | 仅在你的 `tcps` (发送) 样本中出现。这表示这个 TCP 报文在协议栈底层的处理起始和结束时间（通常用于计算内核态耗时）。 |

---

### 🟡 UDP 特有的参数（无连接的标志）

| 参数名 | 示例值 | 含义 | 说明 |
| :--- | :--- | :--- | :--- |
| `context` | `0x000000AA...` | **上下文标识** | 类似于 TCP 的 connid，但 UDP 没有连接，这是底层分配的一个上下文句柄，用于关联相关的 UDP 数据报（例如属于同一个 Socket 的流量）。 |
| `dsize` | `0` | **目标/数据大小** | 在你的样本中都是 0。在某些底层网络抓包中，这代表额外的数据长度或头部附加信息。 |