# 采集模块 `StuNetwork.Core.Capture`（任务①）

## 1. 职责与边界

**做**：把 ETW 内核网络事件（TCP/UDP 收发的五元组、字节数、PID、进程名）变成 `LogEntry`，
通过一个有界通道交给上层；顺带上报 TCP 连接的建立/断开。

**不做**：不聚合、不分类、不落库、不做 UI。排序/计费在③，CIDR 判定在②，存储④，展示⑤。

## 2. 前置条件

- **必须是管理员**：`EnableKernelProvider(NetworkTCPIP)` 需要 `SeSystemProfilePrivilege`。
  项目已加 `app.manifest`（`requireAdministrator`），双击 exe 会直接弹 UAC。
  非管理员调 `StartAsync()` 会抛 `InvalidOperationException`，消息里写明原因。
- **同名会话全局唯一**：固定会话名 `StuNetwork-KernelNetwork`。上次异常退出留下的残留会话，
  `StartAsync` 会自动清掉后再新建，不需要手工 `logman stop`。

## 3. 最小用法

```csharp
using StuNetwork.Core.Capture;

await using var capture = new CaptureService();          // 容量 10 万条、ETW 缓冲 64MB
capture.ErrorOccurred += (_, message) => Console.WriteLine($"[采集错误] {message}");   // 必须订阅
capture.ConnectionChanged += (_, connection) => { /* 建连/断连，可忽略 */ };

await capture.StartAsync();                              // 非管理员会在这一行抛异常

await foreach (var entry in capture.Logs.ReadAllAsync(ct))   // ct 取消即结束
{
    // entry.RemoteAddress 才是“对端”；entry.LocalAddress 是本机
}

await capture.StopAsync();                                // 幂等，可重复调用
```

**读通道必须用 `ReadAllAsync()`**：`ChannelReader<T>` 本身没有 `GetAsyncEnumerator`，
写 `await foreach (var e in capture.Logs)` 会编译失败。

## 4. `LogEntry` 字段

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `Timestamp` | `DateTimeOffset` | **UTC**，`Offset` 恒为 `00:00` |
| `EventName` | `string` | ETW 原名，如 `TcpIp/Recv`、`UdpIp/SendIPV6` |
| `PID` / `PName` | `int` / `string` | 进程；短命进程的名字可能是 `Process(1234)` 兜底值 |
| `Protocol` | `string` | `TCP` / `UDP` |
| `Direction` | `string` | `Recv`（本机收）/ `Send`（本机发） |
| `Bytes` | `int` | **载荷字节**，不含 TCP/IP 头，也不是线上字节 |
| `SourceAddress` / `SourcePort` | `string` / `int` | ETW 原始 saddr/sport，**语义随方向变化** |
| `DestinationAddress` / `DestinationPort` | `string` / `int` | ETW 原始 daddr/dport |

### 地址语义（这里有真机踩出来的坑，务必看）

**对外契约：`SourceAddress` 恒为本机、`DestinationAddress` 恒为对端，与方向无关。**
方向（`Recv/Send`）只表示"这条数据是本机收还是发"。

之所以要专门归一化，是因为内核给 TCP 和 UDP 的地址方向**不一致**（真机实测）：

| 事件 | 内核给的 saddr | 处理 |
| :--- | :--- | :--- |
| `TcpIp/Recv` | **本机**（socket 元组视角） | 原样 |
| `TcpIp/Send` | 本机 | 原样 |
| `UdpIp/Recv` | **对端**（报文方向视角） | **在采集源头翻转**，使 saddr 变成本机 |
| `UdpIp/Send` | 本机 | 原样 |

所以每条 `LogEntry` 都满足：`LocalAddress == SourceAddress`、`RemoteAddress == DestinationAddress`。
直接用派生属性，别再自己按方向判断：

```csharp
entry.LocalAddress    // 本机 IP（恒等于 SourceAddress）
entry.RemoteAddress   // 对端 IP（恒等于 DestinationAddress）
entry.RemotePort / entry.LocalPort
entry.IsReceive       // true = Recv，仅表示方向
```

⚠ 踩过的事故：曾按"Recv 时 saddr 是对端"归一化，结果微信的入向流量被判成
"本机自己连自己"→ 落进"噪音"桶 → **真实计费流量被少算**。修好后同类异常归零，
冒烟工具里保留了"噪音桶出现非回环流量就报警"的诊断。

## 5. 错误与生命周期

| 场景 | 行为 |
| :--- | :--- |
| 非管理员 `StartAsync()` | 抛 `InvalidOperationException` |
| 采集线程内异常（如会话被抢占） | 不抛给调用方；写 `LastError` 并触发 `ErrorOccurred`，`IsRunning` 变 `false` |
| 单条事件解析失败 | 跳过并累加 `Stats.ParseErrors`，不影响后续采集 |
| 通道满 | 丢最旧一条，累加 `Stats.Dropped`（见下节说明） |
| `StopAsync()` 重复调用 | 安全，直接返回 |
| `DisposeAsync()` 之后 `StartAsync()` | 抛 `ObjectDisposedException` |
| `DisposeAsync()` | 停采集并 `Complete` 通道，消费者的 `await foreach` 会自然结束 |

`Stats`（`CaptureStats`）随时可读，不需要停采集：

```csharp
var stats = capture.Stats;
// stats.Written / Dropped / ParseErrors / LastError / Running
```

> **`Dropped` 是近似值**：通道用 `DropOldest`，`TryWrite` 永远返回 `true`，
> 只能靠“写后队列仍满”判断刚丢了最旧一条。单写者（ETW 线程）下误差极小。
> **计费场景必须把这个值展示给用户**：丢了就是少算流量。

## 6. 性能与容量

- 构造函数：`new CaptureService(capacity, bufferSizeMB)`，默认 `100_000` / `64`。
  高流量机器优先加大 `bufferSizeMB`（ETW 侧缓冲），比加大 `capacity` 更有效。
- 每个事件分配一个 `LogEntry`（record 是引用类型）。几十万事件/秒时是持续的 GC 压力，
  所以**③应该在采集侧就聚合**，不要真的把每包都送到 UI。
- 通道是 `SingleReader = true`：**只能有一个消费者**，否则行为未定义。

## 7. 已订阅的 ETW 事件（改动前必读）

| 事件 | 回调类型 |
| :--- | :--- |
| `TcpIpRecv` / `TcpIpRecvIPV6` | `TcpIpTraceData` / `TcpIpV6TraceData` |
| `TcpIpSend` / `TcpIpSendIPV6` | `TcpIpSendTraceData` / `TcpIpV6SendTraceData` |
| `UdpIpRecv` / `UdpIpSend` | `UdpIpTraceData` |
| `UdpIpRecvIPV6` / `UdpIpSendIPV6` | `UpdIpV6TraceData`（库里 `Upd` 是微软的笔误） |
| `TcpIpConnect` / `TcpIpDisconnect`（含 IPV6） | `TcpIpConnectTraceData` / `TcpIpTraceData` |

⚠️ **`TcpIpSendTraceData` 不继承 `TcpIpTraceData`**（两者都直接继承 `TraceEvent`）。
老代码用 `if (data is TcpIpTraceData tcp)` 分发，结果**所有 TCP 发送事件被静默丢弃**，
等于流量少算一半。已改为按每个事件显式取字段，别再改回去。

⚠️ IPv6 是**独立事件**（`TcpIpRecvIPV6` 等），不单独订阅就永远抓不到 `::1` 和 IPv6 流量。

## 8. 已知限制（不要以为已经解决）

1. **`Bytes` 是载荷字节**：TCP 重传统计为多次收发，且不含头部。计费口径要组长拍板。
2. **回环流量双计**：`127.0.0.1` 上一次传输会产生 Send + Recv 两条记录（两个方向各算一次）。
   四类里回环归“噪音”不计费，所以对账不影响，但看“总流量”时要知道。
3. **代理流量归属丢失**：本机跑 Clash 之类时，`app → 代理(127.0.0.1)` 和 `代理 → 外网` 是两段独立流量，
   ETW 层拿不到“这段原本属于哪个 app”。这是设计级限制，见 `Classify.md` 第 8 节。
4. **进程名可能缺失**：内核不保证进程还活着，取不到时回落成 `PID 1234` / `Process(1234)`。
5. **会话名固定**：同一台机器同时只能跑一个 StuNetwork 采集，第二个实例会清掉第一个的残留。
6. **自发的组播会被报成 Recv**：本机发出的 mDNS 查询（`224.0.0.251:5353`）常会收到一条 Recv 事件，
   其 `saddr` 仍是本机，翻转后 `SourceAddress` 会变成组播组地址。这类流量本来就归“噪音”不计费，
   但流表里可能出现 `local=224.0.0.251` 这种键，看明细时别奇怪。

## 9. 给下游的对接

- **任务②**：`LinkClassifier.TryClassify(entry, out var category)` 直接吃 `LogEntry`，见 `Classify.md`。
- **任务③**：建议 `FlowKey = (PID, Protocol, LocalAddress, LocalPort, RemoteAddress, RemotePort)`，
  `RemoteAddress` 用派生属性而不是 `DestinationAddress`；`ConnectionEvent` 用来及时归档流。
  ⚠ **聚合键必须用 `PID`，不要用 `PName`**：同一进程的前几条事件可能解析不到进程名（实测会同时出现
  `Weixin (31264)` 和 `PID 31264 (31264)` 两行），按名字聚合会把一个进程拆成两条流。
  `ProcessNameCache` 已经会把后出现的名字补到后续事件上，但**已经发出去的记录改不了**，
  所以“名字”只用来展示，不用来当键。
- **任务⑤**：UI 不要直接逐条渲染 `LogEntry`，等③的快照；`Stats.Dropped` 要在界面上提示。

## 10. 变更记录

| 日期 | 内容 |
| :--- | :--- |
| 12.11 | 修复 TCP Send 全丢（类型判断错误）；补 IPv6 四组事件；时间戳统一 UTC（不再信任 `TraceEvent.TimeStamp` 的 Kind）；新增 `Stats`/`LastError`/`ConnectionEvent`；状态机化 `Start/Stop`（可重入、可重启）；`app.manifest` 提权；新增 `SessionClock`（可单测）；新增 `ProcessNameCache`（进程名后补，避免按名字拆流）；真机验证：回环发 5 MB → 抓包统计 10.0 MB（收发各一次）、338 条事件 / 0 丢弃 / 0 解析失败 |
| 12.11 | **修正地址语义**：内核的 `TcpIp/*` 是 socket 元组视角（saddr=本机），`UdpIp/Recv` 是报文视角（saddr=对端）。统一在源头归一化，对外恒为 "saddr=本机"。此前按"Recv 的 saddr 是对端"处理，导致入向真实流量被误判为噪音、计费少算 |
| 12.11 | **移除重传采集**：`TcpIp/Retransmit` 不区分方向（saddr 可能是对端），硬按 Send 处理会把对端重传记到本机，宁缺毋滥 |
