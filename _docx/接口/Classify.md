# 分类模块 `StuNetwork.Core.Classification`（任务②）

## 1. 职责与边界

**做**：维护校园网 CIDR 表、做最长前缀匹配，把一条流量判定成设计文档里的四类链路之一。

**不做**：不采集（①）、不聚合字节（③）、不落库（④）。

## 2. 四类链路

| 枚举值 | 展示名 | 计费 | 判定含义 |
| :--- | :--- | :--- | :--- |
| `LinkCategory.Noise` | 本地回环/组播 | 否 | 回环、组播、广播、链路本地、本机地址互连 |
| `LinkCategory.CampusInternal` | 校园网网卡-内网 | **否** | 走校园网网卡，对端在校内/局域网 |
| `LinkCategory.CampusExternal` | 校园网网卡-外网 | **是** | 走校园网网卡，对端在外面 |
| `LinkCategory.NonCampusExternal` | 非校园网网卡-外网 | **是（另计）** | 走手机热点/家里宽带等非校园网网卡 |

```csharp
category.IsBillable()    // 是否计费
category.DisplayName()   // 中文展示名，UI 直接用，别各写一套
```

枚举的**数值不要改**（会被任务④写进数据库）。

## 3. 判定优先级（代码里的顺序，不可调换）

1. 对端是噪音（回环/组播/广播/链路本地/未指定）→ `Noise`
2. 对端等于本机另一块网卡的地址（自己连自己）→ `Noise`
3. 本机地址这块网卡**不是**校园网网卡 → `NonCampusExternal`
4. 是校园网网卡：对端是私网 / 校园网内网段 / （默认）校园网 CIDR → `CampusInternal`
5. 是校园网网卡：其余公网 → `CampusExternal`

“本机网卡是不是校园网网卡”的判断顺序：显式网卡映射 → 本机地址是否落在校园网表/内网段 → `Options.UnknownNicIsCampus` 兜底（默认 `false`）。

⚠ **判定粒度是“网卡”，不是“地址”**：一块网卡上只要有任意一个地址命中校园网段，这块网卡上的**所有**地址都算校园网网卡。
原因很实际：校园网 IPv4 是 `172.29.0.0/16`，而同一块网卡上的 IPv6 是 `2001:250:...::/64`，
按地址判会把 IPv6 判成非校园网，导致 IPv6 流量被错算到“非校园网-外网”。
（`LocalNetworkProbe.ResolveIsCampusNic` 就是这个规则，可直接单测。）

⚠ **别把 `192.168.0.0/16` 整段塞进内网段表**：很多学校内部站点用 192.168.x，
但 `192.168/16` 同时被 VMware 的 VMnet1/VMnet8 占用，整段加进来会把虚拟网卡误判成校园网网卡。
私网对端本来就走“内网”分支，不需要靠这张表。

## 4. 最小用法

### 4.1 手工指定网卡（推荐，最可控）

```csharp
using System.Net;
using StuNetwork.Core.Classification;

var campusCidr = CidrTable.Load(@"配置\campus.txt");                 // 校园网公网段
var campusInternal = CidrTable.Load(@"配置\campus-internal.txt");    // 校园网在用的私网段，如 10.141.0.0/16

var endpoints = new LocalEndpointMap()
    .Add(IPAddress.Parse("10.141.46.5"), isCampusNic: true, "校园网")
    .Add(IPAddress.Parse("192.168.1.10"), isCampusNic: false, "手机热点");

var classifier = new LinkClassifier(campusCidr, campusInternal, endpoints);

var category = classifier.Classify(
    local: IPAddress.Parse("10.141.46.5"),
    remote: IPAddress.Parse("103.4.13.33"));    // → CampusExternal
```

### 4.2 自动探测网卡

```csharp
var endpoints = LocalNetworkProbe.Snapshot(campusCidr, campusInternal);
// 判定粒度是网卡：某块网卡任意一个地址命中校园网段，整块网卡都算校园网（IPv6 因此能继承）
// 想人工点名（比如 Clash 的 TUN 网卡不算校园网）：
var endpoints2 = LocalNetworkProbe.Snapshot(campusCidr, campusInternal,
    adapter => adapter.Name.Contains("WLAN") ? true : null);   // 返回 null = 按 CIDR 自动判
```

### 4.3 直接吃任务①的记录

```csharp
await foreach (var entry in capture.Logs.ReadAllAsync(ct))
{
    if (!classifier.TryClassify(entry, out var category)) continue;   // 地址解析失败
    totals[category] += entry.Bytes;
}
```

## 5. `CidrTable` API

| 成员 | 说明 |
| :--- | :--- |
| `CidrTable.Load(path)` | 从文件加载，坏行直接抛 `FormatException`（自己维护的表用这个） |
| `CidrTable.ParseLines(lines, invalidLines)` | 传 `invalidLines` 则坏行记进去并跳过（公开脏表用这个） |
| `Add(CidrRange)` | 加一条，重复加同一网段会被忽略 |
| `TryMatch(IPAddress, out CidrRange)` | **最长前缀**匹配，嵌套时返回更长的那个 |
| `Contains(IPAddress)` | `TryMatch` 的简化版 |
| `Ranges` / `Count` / `IsEmpty` | 给 UI 展示用 |
| `Clear()` | 清空后可重新加载 |

### 表文件格式

```
# 注释用 #、//、; 都行
1.0.1.0/24        # CU 教育网
1.0.2.0/23
2001:db8::/32
10.141.0.0/16 校园网内网段
```
- 空行、注释行、行尾备注都忽略；也接受不带前缀的裸 IP（按 `/32`、`/128`）。
- 主机位非零会**自动清零**（`10.1.2.3/8` → `10.0.0.0/8`），不报错。

### 性能

- 二进制 Trie：查询 **O(32 / 128)**，命中路径**零分配**（`CidrRange.Contains` 用 `stackalloc`）。
- 内存量级：5000 条 IPv4 前缀 ≈ 几万个节点，几十 MB 以内；够用，不用做压缩。
- 构建完成后只读，可多线程并发查询；**不要边查边 `Add`**。

## 6. 边界行为（都有单测覆盖）

- `/0` 能匹配同族所有地址；`/32`、`/128` 精确匹配。
- `::ffff:10.1.2.3` 这种 IPv4 映射地址会按 IPv4 处理。
- 跨地址族不匹配（IPv4 表不会命中 IPv6 地址）。
- 重复行幂等；`invalidLines` 里的消息带行号。

## 7. 待组长拍板的口径（现在用的是默认值）

| 口径 | 当前默认 | 影响 |
| :--- | :--- | :--- |
| 校园网 CIDR 表来源 | 调用方传文件；冒烟工具默认找 `config/campus.txt`，找不到回落到 `config/campus.example.txt`（示例，会告警） | 不提供就是空表，全部按“非校园网”算 |
| 对端命中校园网 CIDR 算内网还是外网 | **内网（不计费）**，`TreatCampusCidrAsInternal = true` | 要改成“命中即计费”，把它设 `false` |
| 代理/虚拟网卡（Clash TUN、VMware、vEthernet） | 按普通网卡处理；`198.18.0.0/15` 这类地址会落到“外网” | 会虚增计费流量，建议人工在 `LocalEndpointMap` 里点名 |

### 网段表的落地约定

```
config/campus.example.txt           模板（进 git），RFC5737 占位地址 + 格式说明
config/campus-internal.example.txt  模板（进 git），10.141.46.0/24（来自我们自己的抓包样本）
config/campus.txt                   真表（.gitignore，人工填本校网段）
config/campus-internal.txt          真表（.gitignore）
```

填数据的人只需要复制模板、改数字，不用读懂代码；`CidrTable` 的格式规则见第 5 节。

### 本项目（汕头大学）的已确认值

| 表 | 内容 | 依据 |
| :--- | :--- | :--- |
| `campus.txt` | `202.192.144.0/20` | IP 归属库标注 STU-CN，范围 202.192.144.0–202.192.159.255；校内站点 `202.192.144.20`、`202.192.149.x`、`202.192.159.2`（dns1.stu.edu.cn）全部落在段内 |
| `campus.txt` | `2001:250:3003::/48` | **APNIC RDAP 登记名 `STU6-CERNET`**（注册局直接确认） |
| `campus-internal.txt` | `172.29.0.0/16` | 本机 `172.29.30.130/16` + 网关 `172.29.255.254` + 网络配置文件 `stu.edu.cn` |

反例：`202.104.245.186` 也出现在学校域名的 DNS 应答里，但它属于 `CHINET-GD`（中国电信），**不能**当校园网段加进去。

### 网段表的定期维护

`tools/update-cidr.ps1` 负责维护这两张表，不需要管理员权限：

```powershell
pwsh -File tools/update-cidr.ps1 -Mode Verify       # 校验表里的网段是否仍登记在校园网/CERNET 名下
pwsh -File tools/update-cidr.ps1 -Mode FetchCernet  # 拉 AS4538 当前宣告前缀，生成 config/cernet.reference.txt
pwsh -File tools/update-cidr.ps1 -Mode Write        # 按已知网段重新生成 config/campus.txt（先备份为 .bak）
pwsh -File tools/update-cidr.ps1 -Mode All          # Verify + FetchCernet
```

退出码：`0` 正常、`1` 校验未通过、`2` 数据源不可用。

能力边界：
- IPv6 由注册局直接登记到校（`STU6-CERNET`），`Verify` 能精确确认；
- IPv4 的 `/20` 是 CERNET 内部的再分配，RDAP 只登记到 `202.192.0.0/13`，
  所以 `Verify` 的结论是“仍在 CERNET 分配内”，**无法从注册局确认到校**；
- `cernet.reference.txt` 只作对照，**不要**直接当校园网表——CERNET 覆盖全国高校。

定期执行建议：Windows 任务计划程序按周运行 `-Mode Verify` 即可（网段变化极少，
`FetchCernet` 只在需要对照时手动跑一次），失败时退出码非 0 便于监控。

## 8. 已知限制（设计级，不是 bug）

1. **代理双计**：本机开 Clash 时，`Chrome → 127.0.0.1:7890` 和 `Clash → 103.4.13.33` 是两段独立流量。
   回环那段被归为 `Noise`，于是计费只能算到 `MyClashCore` 头上，**Chrome 的归属丢失**。
   ETW 层没有“原始 socket 归属”信息，做不到 100% 还原。可选策略（需组长定）：
   ① 忽略回环、只算代理进程；② 尽力把回环两端 PID 关联回原程序（近似归属）；③ 两段都算并提示可能双计。
2. **“校园网 CIDR”不等于 CERNET**：`cernet.txt` 是全国教育网全量段，
   拿它判“是否走我校计费出口”会把别的学校也算进来。**必须有人把本校实际网段填进来**。
3. **校园网内网段只能人工维护**：设备测不出学校在用哪段私网地址（样本里是 `10.141.x`），
   所以 `campus-internal.txt` 要人填；不填则校内私网对端只能靠 RFC1918 判成“内网”，
   若该网卡是校园网网卡，结果仍然正确——但网卡归属判断会退化。

## 9. 给下游的对接

- **任务③**：`FlowStat` 里必须存一份 `LinkCategory`（流建立时判一次即可，之后不变），
  聚合时按 `category` 累加；否则改口径要全表重算。
- **任务④**：`LinkCategory` 按 `int` 存，枚举数值固定。
- **任务⑤**：排行表按 `category` 分组，`IsBillable()` 决定是否进“计费总额”。

## 10. 变更记录

| 日期 | 内容 |
| :--- | :--- |
| 12.11 | 新建：`CidrRange` / `CidrTable`（Trie）/ `IpAddressUtil` / `LocalEndpointMap` / `LocalNetworkProbe` / `LinkClassifier` / `LinkClassifierOptions`，第 6 节所有边界均有单测（全仓 101 个用例全绿） |
