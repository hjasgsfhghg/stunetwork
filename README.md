# stunetwork

基于 Windows 的**校园网流量监控 / 计费工具**：用 ETW 抓内核网络事件，按四类链路（校园网内网、校园网外网、非校园网外网、回环组播）分别统计与计费。

设计文档在 [_docx/设计.md](_docx/设计.md)，ETW 抓包字段字典在 [_docx/ETW.md](_docx/ETW.md)。

## 目录结构

```
stunetwork.slnx                  仓库级解决方案（用这个打开/构建）
src/StuNetwork.Core/             核心算法库（net10.0，不依赖 UI）
  Capture/                       任务①：ETW 采集
  Classification/                任务②：CIDR 匹配与四类链路判定
  Flows/                         任务③：流表聚合与归档
src/StuNetwork.APP/              WPF 界面（任务⑤）
tests/StuNetwork.Core.Tests/     单元测试（xUnit）
tools/StuNetwork.Smoke/          冒烟工具：采 N 秒真实流量并打印结果
config/                          网段表：*.example.txt 是模板，真文件 campus.txt 不进 git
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

## 运行（需管理员权限）

```powershell
# 采 10 秒，按四类和进程打印。不用带参数：工具会自动找 config/campus.txt
dotnet run --project tools/StuNetwork.Smoke -- --seconds 10

# 带字节自检：通过回环发 5 MB 已知流量，核对“抓到的字节数”准不准（不依赖外网）
dotnet run --project tools/StuNetwork.Smoke -- --seconds 10 --probe-mb 5

# 一键验证（自动提权、采 10 秒 + 5 MB 自检、结果写 %TEMP%\stunetwork-capture-verify.log）
pwsh -NoProfile -ExecutionPolicy Bypass -File tools\verify-capture.ps1
```

## 校园网网段配置

四类链路判定依赖校园网 CIDR 表。地址段属于站点本地信息，无法自动探测，需要人工配置：

```powershell
cd config
copy campus.example.txt campus.txt                    # 公网段：替换示例行，填入本校网段
copy campus-internal.example.txt campus-internal.txt  # 内网段：校内私网地址（如 10.141.x）
```

- `campus.txt` / `campus-internal.txt` 已在 `.gitignore` 中，不纳入版本控制（网段属于本地网络信息，各环境不同）。
- 仓库只保留 `*.example.txt` 模板，新环境从模板复制后按实际网段修改即可。
- 未配置时：表为空，全部流量按“非校园网-外网”统计，工具输出会提示“不具备计费意义”。

### 网段维护

```powershell
pwsh -File tools/update-cidr.ps1 -Mode Verify       # 校验网段登记归属（走 APNIC RDAP）
pwsh -File tools/update-cidr.ps1 -Mode FetchCernet  # 拉 CERNET(AS4538) 前缀作参考，不参与判定
pwsh -File tools/update-cidr.ps1 -Mode Write        # 重新生成 campus.txt（原文件备份为 .bak）
```

`-Mode Verify` 建议每周执行一次（可由任务计划程序调度）；退出码非 0 表示网段登记有变化或网络不可达。

WPF 界面：以管理员身份运行 `src/StuNetwork.APP/bin/Debug/net10.0-windows/StuNetwork.APP.exe`。
界面当前仍是登录页示例，尚未接入采集与流表数据。

## 接口文档

| 文档 | 内容 |
| :--- | :--- |
| [_docx/接口/README.md](_docx/接口/README.md) | 索引 + 全组通用约定（项目边界 / UTC / 热路径不抛异常 / 线程模型） |
| [_docx/接口/Capture.md](_docx/接口/Capture.md) | 任务①：`ICaptureService`、`LogEntry` 字段与方向语义、错误与生命周期、已知限制 |
| [_docx/接口/Classify.md](_docx/接口/Classify.md) | 任务②：四类判定优先级、`CidrTable` API 与文件格式、待拍板口径 |
| [_docx/接口/Flow.md](_docx/接口/Flow.md) | 任务③：`FlowKey`、收/发/包数原始量、三种归档时机、容量与并发、已知限制 |

## 任务进度

| # | 任务 | 代码 | 接口文档 |
| :--- | :--- | :--- | :--- |
| ① | ETW 采集 | 完成（含 IPv6、连接事件、统计与错误上报） | 完成 `Capture.md` |
| ② | CIDR 匹配与分类 | 完成（Trie 最长前缀匹配 + 四类判定 + 单测） | 完成 `Classify.md` |
| ③ | 流表聚合与计费 | 完成（流表 + 三种归档 + 容量淘汰 + 单测） | 完成 `Flow.md` |
| ④ | 持久化（SQLite） | 待认领 | 待补 |
| ⑤ | WPF UI | 待认领（当前是登录 demo） | 待补 |

## 已知限制

见 [_docx/接口/Capture.md](_docx/接口/Capture.md) 第 8 节与 [_docx/接口/Classify.md](_docx/接口/Classify.md) 第 8 节。
最要紧的两条：**代理（Clash）类流量的原始归属无法还原**、**校园网 CIDR 表需人工配置为本校网段**。
