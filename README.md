# stunetwork

基于 Windows 的**校园网流量监控 / 计费工具**：用 ETW 抓取内核网络事件，按四类链路（本地回环/组播、校园网内网、校园网外网、非校园网外网）统计流量，并提供按进程聚合的实时列表、历史记录查询和托盘运行能力。

设计文档在 [_docx/设计.md](_docx/设计.md)，ETW 抓包字段字典在 [_docx/ETW.md](_docx/ETW.md)。

## 功能概览

- 基于 ETW 采集 IPv4/IPv6 的 TCP、UDP 收发事件，统一 UTC 时间戳。
- 按校园网 CIDR 表、本机网卡归属做四类链路判定。
- 按“PID + 协议 + 五元组 + ConnId”聚合流，按方向累计字节和包数。
- SQLite 持久化，**按本地日期分库**：`yyyy‑MM‑dd.db`。
- WPF 实时监控：按进程名聚合，行首可展开查看详细连接，行背景显示占当前活跃流量的百分比。
- 历史记录页：按日期查询，同样按进程聚合，并显示占当日流量的百分比。
- 设置窗口：自由选择 PID、类别、协议、本机端口、对端、下行、上行、合计等列的显示，设置自动保存。
- 最小化/隐藏到托盘；托盘状态下停止界面刷新、清空界面列表并释放托管内存，采集与落库继续运行。
- 网段配置校验提示：加载示例网段模板文件时，底部状态栏持续提醒用户，当前网段为示例，流量分类结果可能不准确。

## 目录结构

```
src/StuNetwork.Core/                  核心库（net10.0，不依赖界面）
  Capture/Capture.cs                  任务①：ETW 采集
  Classification/Classification.cs    任务②：CIDR 匹配与四类判定
  Flows/Flows.cs                      任务③：流表聚合与归档
  Persistence/SqliteFlowStore.cs      任务④：按日 SQLite 持久化
src/StuNetwork.APP/                   WPF 界面（任务⑤）
  MainWindow.xaml / .cs               主窗口、实时/历史页、托盘
  SettingsWindow.xaml / .cs           列显示设置窗口
  Controls/ProcessTableView.xaml      进程聚合列表控件
  ViewModels/                         MainViewModel、ProcessGroupRow、AppSettings 等
config/                               网段表；*.example.txt 是模板，真实 campus.txt 不进 git
_docx/另外一个接口/                   当前接口与调用方式文档
_docx/接口/                           早期版本的接口文档（历史参考，部分 API 已废弃）
```

## 环境

- Windows 10 / 11
- .NET SDK 10（`global.json` 已锁定 10.0.100 / latestFeature）
- **运行采集需要管理员权限**（ETW 内核事件），`src/StuNetwork.APP/app.manifest` 已声明 `requireAdministrator`。

## 构建与运行

```powershell
# 构建（Release）
dotnet build src/StuNetwork.APP/StuNetwork.APP.csproj -c Release

# 运行（需要管理员权限，会弹 UAC）
src/StuNetwork.APP/bin/Release/net10.0‑windows/StuNetwork.APP.exe
```

当前仓库不再包含单独的单测工程和冒烟工具。历史版本中的 `tools/update‑cidr.ps1`、`tools/verify‑capture.ps1` 和冒烟工具已移出仓库。

## 校园网网段配置

四类链路判定依赖校园网 CIDR 表。地址段属于站点本地信息，无法自动探测，需要人工配置：

```powershell
cd config
copy campus.example.txt campus.txt                    # 公网段
copy campus‑internal.example.txt campus‑internal.txt  # 校内私网段
```

- `campus.txt` / `campus‑internal.txt` 已在 `.gitignore` 中，不纳入版本控制。
- 仓库只保留 `*.example.txt` 模板。
- 未配置时表为空，全部流量会按“非校园网‑外网”统计，界面底部会显示当前使用的是示例表。
- 程序会从可执行文件目录和当前目录向上查找 `config` 下的这两个文件。

## 数据位置

- 历史数据库：`%LOCALAPPDATA%\StuNetwork\data\yyyy‑MM‑dd.db`
- 界面设置：`%LOCALAPPDATA%\StuNetwork\settings.json`
- 旧版本单文件数据库 `%LOCALAPPDATA%\StuNetwork\stunetwork.db` 不会自动迁移，仍保留在原位置。
- 流的日期按 `ClosedAt`（没有则 `LastSeen`）的本地日期确定。

## 接口文档

| 文档 | 内容 |
| :--- | :--- |
| [_docx/另外一个接口/任务间接口与调用方式.md](_docx/另外一个接口/任务间接口与调用方式.md) | 任务一至任务五之间的接口与调用方式 |
| [_docx/另外一个接口/任务一‑采集.md](_docx/另外一个接口/任务一‑采集.md) | 任务①：`CaptureService`、`LogEntry`、采集统计 |
| [_docx/另外一个接口/任务二‑分类.md](_docx/另外一个接口/任务二‑分类.md) | 任务②：`CidrTable`、`LinkClassifier`、四类判定 |
| [_docx/另外一个接口/任务三‑流表.md](_docx/另外一个接口/任务三‑流表.md) | 任务③：`FlowKey`、`FlowSnapshot`、`FlowAggregator` |
| [_docx/另外一个接口/任务四‑持久化.md](_docx/另外一个接口/任务四‑持久化.md) | 任务④：`SqliteFlowStore`、按日分库与查询 |
| [_docx/另外一个接口/任务五‑界面.md](_docx/另外一个接口/任务五‑界面.md) | 任务⑤：主窗口、ViewModel、托盘、设置与历史页 |

> `_docx/接口/` 下的 `Capture.md`、`Classify.md`、`Flow.md` 是早期版本的历史文档，其中关于 `ConnectionEvent`、`ProcessNameCache`、`CloseConnection` 等内容已经不再对应当前代码。
> ⚠️注意：`_docx/接口/` 目录为历史废弃文档，请勿参考，以`_docx/另外一个接口/`目录文档为准。

## 任务进度

| # | 任务 | 代码 | 文档 |
| :--- | :--- | :--- | :--- |
| ① | ETW 采集 | 完成（IPv4/IPv6 TCP/UDP 收发、统计与错误上报；当前不采集 TCP 建连/断连事件） | 完成 `任务一‑采集.md` |
| ② | CIDR 匹配与分类 | 完成（Trie 最长前缀匹配 + 四类判定） | 完成 `任务二‑分类.md` |
| ③ | 流表聚合 | 完成（按 PID + 五元组 + ConnId 聚合，空闲超时/容量淘汰归档） | 完成 `任务三‑流表.md` |
| ④ | 持久化（SQLite） | 完成（按日分库、批量写入、按日查询） | 完成 `任务四‑持久化.md` |
| ⑤ | WPF UI | 完成（实时聚合、历史查询、列设置、托盘与内存释放） | 完成 `任务五‑界面.md` |

## 冒烟测试结论
版本：main 分支
冒烟测试用例共7项，已于2026-12-18全部手动执行，全部通过。
核心采集、分类、持久化、托盘UI功能均可正常运行，版本可交付评审。
测试清单详见仓库根目录 [smoke-test.md](smoke-test.md)。

## 内存与已知限制
- 托盘后内存不会完全回到启动值：采集、流表仍需要运行；当前实现在隐藏时停止界面刷新、清空界面列表并触发一次强制 GC。
- 默认采集上限已调低：通道容量 20,000、ETW 缓冲 16 MB、活跃流 5,000、待落库 2,000；若出现较多丢弃，可适当调大。
- 只持久化已归档的流；**不仅仅程序崩溃会丢失未归档活跃流，程序正常关闭退出时，内存中还没有达到60s空闲超时的活跃流，同样不会写入数据库，会丢失最近约60秒流量。**
- 历史页加载某个日期时会把当天数据读入内存再聚合；数据量很大时可能占用较多内存。
- **代理（Clash 等）流量的原始程序归属无法还原**：`app → 代理` 与 `代理 → 外网` 会显示为两条独立流量。
- 校园网 CIDR 表需要人工配置为本校实际网段。

## 故障排查
1. 点击开始采集无反应：程序未使用管理员身份启动，ETW内核采集需要管理员权限。
2. dotnet build 编译失败：本地未安装对应版本 .NET 10 SDK。
3. 状态栏持续提示示例网段：未在 config 目录创建 campus.txt / campus-internal.txt 真实网段配置文件。
4. 历史记录查不到流量：流量还未达到归档超时、或者程序异常关闭，未写入SQLite数据库。
5. 代理软件流量分类混乱：属于已知限制，代理转发流量无法还原原始应用PID。