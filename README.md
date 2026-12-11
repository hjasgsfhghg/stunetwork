# stunetwork

基于 Windows 的**校园网流量监控 / 计费工具**：用 ETW 抓内核网络事件，按四类链路（校园网内网、校园网外网、非校园网外网、回环组播）分别统计与计费。

设计文档在 [_docx/设计.md](_docx/设计.md)，ETW 抓包字段字典在 [_docx/ETW.md](_docx/ETW.md)。

## 目录结构

```
stunetwork.slnx                  仓库级解决方案（用这个打开/构建）
src/StuNetwork.Core/             核心算法库（net10.0，不依赖 UI）
  Capture/                       任务①：ETW 采集
  Classification/                任务②：CIDR 匹配与四类链路判定
src/StuNetwork.APP/              WPF 界面（任务⑤）
tests/StuNetwork.Core.Tests/     单元测试（xUnit）
tools/StuNetwork.Smoke/          冒烟工具：采 N 秒真实流量并打印结果
_docx/接口/                      接口文档（每个任务一份，组长要求）
```

## 环境

- Windows 10/11
- .NET SDK 10（`dotnet --version` 应为 `10.x`）
- **运行采集需要管理员权限**（ETW 内核事件），`src/StuNetwork.APP/app.manifest` 已声明 `requireAdministrator`。

## 构建与测试

```powershell
dotnet build stunetwork.slnx      # 期望：0 警告 0 错误
dotnet test                       # 期望：全部通过
```

## 跑起来看看（需要管理员）

```powershell
# 采 10 秒，按四类和进程打印（不带 CIDR 表时全部按“非校园网”算）
dotnet run --project tools/StuNetwork.Smoke -- --seconds 10

# 带上校园网 CIDR 表
dotnet run --project tools/StuNetwork.Smoke -- --seconds 10 --cidr campus.txt --internal-cidr campus-internal.txt
```

WPF 界面：用管理员身份运行 `src/StuNetwork.APP/bin/Debug/net10.0-windows/StuNetwork.APP.exe`
（当前仍是登录页 demo，等任务⑤接上数据）。

## 接口文档

| 文档 | 内容 |
| :--- | :--- |
| [_docx/接口/README.md](_docx/接口/README.md) | 索引 + 全组通用约定（项目边界 / UTC / 热路径不抛异常 / 线程模型） |
| [_docx/接口/Capture.md](_docx/接口/Capture.md) | 任务①：`ICaptureService`、`LogEntry` 字段与方向语义、错误与生命周期、已知限制 |
| [_docx/接口/Classify.md](_docx/接口/Classify.md) | 任务②：四类判定优先级、`CidrTable` API 与文件格式、待拍板口径 |

## 任务进度

| # | 任务 | 代码 | 接口文档 |
| :--- | :--- | :--- | :--- |
| ① | ETW 采集 | ✅ 完成（含 IPv6、连接事件、统计与错误上报） | ✅ `Capture.md` |
| ② | CIDR 匹配与分类 | ✅ 完成（Trie 最长前缀匹配 + 四类判定 + 单测） | ✅ `Classify.md` |
| ③ | 流表聚合与计费 | ⬜ 待认领 | ⬜ |
| ④ | 持久化（SQLite） | ⬜ 待认领 | ⬜ |
| ⑤ | WPF UI | ⬜ 待认领（当前是登录 demo） | ⬜ |

## 已知限制

见 [_docx/接口/Capture.md](_docx/接口/Capture.md) 第 8 节与 [_docx/接口/Classify.md](_docx/接口/Classify.md) 第 8 节。
最要紧的两条：**代理（Clash）流量归属会丢失**、**校园网 CIDR 表必须人工填本校网段**。
