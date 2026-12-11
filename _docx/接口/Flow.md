# 流表聚合 `StuNetwork.Core.Flows`（任务③）

## 1. 职责与边界

**做**：把任务①的逐包 `LogEntry` 聚合成"流"，按收/发分别累加字节与包数，给每条流定一次四类归属，
在超时/断连/容量到顶三种情况下把流归档，交给任务④落库、任务⑤展示。

**不做**：不采集（①）、不判定四类规则本身（②）、不落库（④）、不画界面（⑤）、**不决定计费口径**。

## 2. `FlowKey`：一条流的身份

```csharp
public readonly record struct FlowKey(
    int Pid, string Protocol,
    string LocalAddress, int LocalPort,
    string RemoteAddress, int RemotePort,
    ulong ConnId);
```

| 字段 | 为什么需要 |
| :--- | :--- |
| `Pid` | 同一目标端口被多个程序访问时必须分开；**聚合键必须是 PID，不能用进程名**（见 Capture.md 第 9 节） |
| 五元组（归一化后） | 本机/对端已按方向归一化，`LocalAddress` 恒为本机侧 |
| `ConnId` | 内核连接 ID。端口复用（TIME_WAIT 后重用）时，同一个五元组可能是两条不同的连接 |

UDP 的 `ConnId` 恒为 0，退化成五元组——UDP 无连接，这是能拿到的最好粒度。

## 3. 计费口径：这里只给原始量，不写死口径

`FlowSnapshot` 只暴露两个字节字段 + 一个派生属性：

| 成员 | 含义 |
| :--- | :--- |
| `BytesIn` | 下行载荷字节（本机收到） |
| `BytesOut` | 上行载荷字节（本机发出） |
| `PayloadBytes` | `BytesIn + BytesOut`（派生，方便直接用） |
| `PacketsIn` / `PacketsOut` | 事件条数，可用来算平均包长 |

所以"上下行是否分开""收哪个方向计费"这类口径问题，**改读取方式即可，不用重新采集、不用改表结构**。

三种常见口径的读法：

```csharp
var 双向总量   = flow.PayloadBytes;                       // 默认
var 仅下行     = flow.BytesIn;
var 仅上行     = flow.BytesOut;
var 计费类合计 = flows.Where(f => f.IsBillable).Sum(f => f.PayloadBytes);
```

⚠ **重传不在其中**：ETW 的 `TcpIp/Retransmit` 事件不区分方向（实测 saddr 可能是对端），
硬按 Send 处理会把对端重传记到本机、还会被判成"本地回环"（真机上实测到过）。
所以任务①**刻意不订阅重传**，`BytesIn/BytesOut` 是纯载荷口径。详见第 7 节。

## 4. 最小用法

```csharp
using StuNetwork.Core.Flows;

var flows = new FlowAggregator(classifier);        // classifier 来自任务②

// 采集线程里：每来一条记录喂一次（热路径，只有哈希查找 + 加法）
await foreach (var entry in capture.Logs.ReadAllAsync(ct))
    flows.Accept(entry);

// 断连事件一到就归档（比等 60 秒超时准）
capture.ConnectionChanged += (_, connection) => flows.CloseConnection(connection);

// UI / 定时任务：1 Hz 取活跃流快照
var snapshot = flows.Snapshot();                   // IReadOnlyList<FlowSnapshot>

// 落库：取走已归档的流（取走即清空）
foreach (var closed in flows.DrainCompleted())
    await store.SaveAsync(closed);
```

`Snapshot()` 是**只读副本**，取到之后继续 `Accept` 不会改它。

## 5. 三种归档时机

| 时机 | 触发 | 说明 |
| :--- | :--- | :--- |
| 断连 | `CloseConnection(ConnectionEvent)` | 最准。FIN/RST 一到就结算，`ClosedAt` = 断连时间 |
| 超时 | `Sweep(now)` / `Snapshot(now)` 内部调用 | 兜底。默认 60 秒无新数据视为结束 |
| 容量 | `Accept` 时活跃流超过 `MaxFlows` | 按 `LastSeen` 淘汰最旧的 `EvictBatch` 条，计入 `Evicted` |

参数见 [FlowTableOptions](../src/StuNetwork.Core/Flows/FlowTableOptions.cs)，默认值：

| 参数 | 默认 | 用途 |
| :--- | :--- | :--- |
| `IdleTimeout` | 60 秒 | 空闲多久算结束（设计文档 11.15 的口径） |
| `MaxFlows` | 20 000 | 活跃流上限 |
| `MaxCompleted` | 10 000 | 待④取走的上限，超了丢最旧并计入 `DroppedArchived` |
| `EvictBatch` | 512 | 一次淘汰多少条，避免每条都排序 |

## 6. 性能与并发

- 聚合：**每个包一次字典查找 + 两三次自增**，`FlowStat` 是引用类型、只在建流时分配。
- 锁：内部一把 `lock`，临界区只有几次加法。实测 4 线程 × 500 条并发写入不丢数据（有单测）。
- 快照：每次 `Snapshot()` 复制一份列表，20 000 条流约 1~2 MB，1 Hz 调用无压力。
- 归档队列：`Queue<FlowSnapshot>`，④ 不取走时按 `MaxCompleted` 丢最旧。

## 7. 已知限制（都是实测或原理决定的，不是没想到）

1. **重传未采集**：见第 3 节。要做的话，必须先用本机地址表判定 `TcpIp/Retransmit` 的方向，
   再决定并入哪个方向——这是下一步，不是遗漏。
2. **UDP 没有连接概念**：`ConnId` 恒 0，同一对端端口的多个 DNS 查询会合并成一条流。
3. **丢包会少算**：① 的通道满时丢最旧（`CaptureStats.Dropped`），流表无从知道丢了什么。
4. **代理仍无法还原归属**：Clash 类场景下 `app→127.0.0.1` 与 `代理→外网` 是两段独立流量，
   流表只能各自统计，还原不到原始程序（设计级限制）。
5. **回环流的键可能拆成两条**：回环两端是同一个 IP，方向只由端口区分，
   所以 5 MB 的回环传输在这种口径下会表现为 `A→B` 与 `B→A` 两条流。回环归噪音不计费，不影响账。

## 8. 给下游的对接

**任务④（持久化）**
- 用 `DrainCompleted()` 拿已归档的流，不要自己从活跃表里删。
- 表结构建议：`flows(pid, protocol, laddr, lport, raddr, rport, connid, category, bytes_in, bytes_out, packets_in, packets_out, first_seen, last_seen, closed_at)`。
- `FirstSeen/LastSeen/ClosedAt` 都是 UTC；`category` 按 `int` 存（枚举数值固定）。
- 别忘了定期 `Snapshot()` 存"进行中的流"，否则进程崩溃会丢掉正在跑的长连接。

**任务⑤（UI）**
- 1 Hz 调 `Snapshot()`，按 `Category` 分组、按 `PayloadBytes` 排序；不要逐包渲染。
- `FlowTableStats` 适合放在状态栏：`Active` / `PendingCompleted` / `Evicted`。
- 进程名可能短暂是 `PID 1234` 占位（`ProcessName` 会被后续事件修正），UI 要做"名字会变"的心理准备。

## 9. 变更记录

| 日期 | 内容 |
| :--- | :--- |
| 12.11 | 新建：`FlowKey`（含 connid）/ `FlowSnapshot` / `FlowTableOptions` / `FlowTableStats` / `FlowAggregator`（三种归档 + 容量淘汰 + 并发安全）；20 条单测；真机验证：校园网内网 1.2 KB、校园网外网 4.2 KB、回环 10.0 MB、非校园网 0 B，与自检一致 |
| 12.11 | 移除重传采集：真机发现 `TcpIp/Retransmit` 方向不可靠，会把对端重传记成本机流量，宁缺毋滥 |
