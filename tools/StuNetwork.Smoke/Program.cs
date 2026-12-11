// 任务①②的冒烟工具：采 N 秒真实流量，按四类链路和进程直接打出结果。
// 设计文档 11.15 要求的“Console 证明能抓到某程序的 IP 和流量”，就是它。
// 必须管理员运行（ETW 内核事件需要提权），否则会打印明确的错误并退出。
//
// 用法：
//   StuNetwork.Smoke.exe [--seconds 10] [--cidr campus.txt] [--internal-cidr campus-internal.txt]
//
// 不给 --cidr / --internal-cidr 时，会自动往上找 config/campus.txt、config/campus-internal.txt；
// 找不到真文件就回落到同目录的 .example 模板，并打印警告（示例数据不能用于计费）。

using StuNetwork.Core.Capture;
using StuNetwork.Core.Classification;

var seconds = 10;
string? campusCidrPath = null;
string? campusInternalCidrPath = null;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--seconds" when i + 1 < args.Length:
            seconds = int.Parse(args[++i]);
            break;
        case "--cidr" when i + 1 < args.Length:
            campusCidrPath = args[++i];
            break;
        case "--internal-cidr" when i + 1 < args.Length:
            campusInternalCidrPath = args[++i];
            break;
        case "-h":
        case "--help":
            Console.WriteLine("用法: StuNetwork.Smoke [--seconds N] [--cidr 校园网公网段.txt] [--internal-cidr 校园网内网段.txt]");
            Console.WriteLine("      不给参数时自动查找 config/campus.txt 与 config/campus-internal.txt");
            return 0;
        default:
            Console.WriteLine($"未知参数: {args[i]}");
            return 1;
    }
}

if (seconds <= 0)
{
    Console.WriteLine("--seconds 必须大于 0");
    return 1;
}

// 显式参数优先；否则先找真实配置，最后回落到示例模板
var campusFile = campusCidrPath;
var campusIsExample = false;
if (campusFile is null)
{
    (campusFile, campusIsExample) = ResolveConfigFile("campus.txt", "campus.example.txt");
}

var internalFile = campusInternalCidrPath;
var internalIsExample = false;
if (internalFile is null)
{
    (internalFile, internalIsExample) = ResolveConfigFile("campus-internal.txt", "campus-internal.example.txt");
}

var campusCidr = campusFile is null ? new CidrTable() : CidrTable.Load(campusFile);
var campusInternalCidr = internalFile is null ? null : CidrTable.Load(internalFile);

var endpoints = LocalNetworkProbe.Snapshot(campusCidr, campusInternalCidr);
var classifier = new LinkClassifier(campusCidr, campusInternalCidr, endpoints);

Console.WriteLine($"采集 {seconds} 秒……");
Console.WriteLine($"  校园网公网段: {campusCidr.Count,3} 条  ← {Describe(campusFile, campusIsExample, "未找到配置文件")}");
Console.WriteLine($"  校园网内网段: {campusInternalCidr?.Count ?? 0,3} 条  ← {Describe(internalFile, internalIsExample, "未找到配置文件")}");
Console.WriteLine($"  本机地址    : {endpoints.Count} 个，其中校园网网卡 {endpoints.Endpoints.Count(e => e.IsCampusNic)} 个");
Console.WriteLine();

var totals = new Dictionary<LinkCategory, long>();
var perProcess = new Dictionary<string, long>();
var connections = 0;
var unclassified = 0;

await using var capture = new CaptureService();
capture.ConnectionChanged += (_, _) => Interlocked.Increment(ref connections);
capture.ErrorOccurred += (_, message) => Console.WriteLine($"[采集错误] {message}");

try
{
    await capture.StartAsync();
}
catch (Exception ex)
{
    Console.WriteLine($"[启动失败] {ex.Message}");
    return 2;
}

using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)))
{
    try
    {
        await foreach (var entry in capture.Logs.ReadAllAsync(cts.Token))
        {
            if (!classifier.TryClassify(entry, out var category))
            {
                unclassified++;
                continue;
            }

            totals[category] = totals.GetValueOrDefault(category) + entry.Bytes;

            var key = $"{entry.PName} ({entry.PID})";
            perProcess[key] = perProcess.GetValueOrDefault(key) + entry.Bytes;
        }
    }
    catch (OperationCanceledException)
    {
        // 时间到，正常结束
    }
    finally
    {
        await capture.StopAsync();
    }
}

var stats = capture.Stats;

Console.WriteLine();
Console.WriteLine("=== 四类链路 ===");
foreach (var category in Enum.GetValues<LinkCategory>())
{
    var bytes = totals.GetValueOrDefault(category);
    Console.WriteLine($"  {category.DisplayName(),-22} {FormatBytes(bytes),12}  {(category.IsBillable() ? "计费" : "不计费")}");
}

Console.WriteLine();
Console.WriteLine($"=== 进程 Top 10（共 {perProcess.Count} 个） ===");
foreach (var (name, bytes) in perProcess.OrderByDescending(pair => pair.Value).Take(10))
{
    Console.WriteLine($"  {name,-40} {FormatBytes(bytes),12}");
}

Console.WriteLine();
Console.WriteLine("=== 采集统计 ===");
Console.WriteLine($"  写入 {stats.Written} 条，丢弃 {stats.Dropped} 条，解析失败 {stats.ParseErrors} 条，分类失败 {unclassified} 条");
Console.WriteLine($"  连接事件 {connections} 个（TCP 建立/断开）");
Console.WriteLine($"  最近错误: {stats.LastError ?? "无"}");

if (campusCidr.Count == 0 || campusIsExample || internalIsExample)
{
    Console.WriteLine();
    Console.WriteLine("⚠ 当前用的是示例表/空表，分类结果不具备计费意义。");
    Console.WriteLine("  把 config/campus.example.txt 复制成 config/campus.txt，填入本校网段（campus.txt 不进 git）。");
}

return 0;

// ================= 配置文件查找 =================

// 依次往上找：config/<真文件名>，找不到再回落到 config/<示例文件名>
static (string? Path, bool IsExample) ResolveConfigFile(string realName, string exampleName)
{
    foreach (var root in SearchRoots())
    {
        var real = Path.Combine(root, "config", realName);
        if (File.Exists(real)) return (real, false);
    }

    foreach (var root in SearchRoots())
    {
        var example = Path.Combine(root, "config", exampleName);
        if (File.Exists(example)) return (example, true);
    }

    return (null, false);
}

// 从当前目录和程序目录分别往上找 6 层：dotnet run 的 cwd 和工作目录不一定一样
static IEnumerable<string> SearchRoots()
{
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
    {
        var directory = new DirectoryInfo(start);

        for (var depth = 0; depth < 6 && directory is not null; depth++)
        {
            if (seen.Add(directory.FullName)) yield return directory.FullName;
            directory = directory.Parent;
        }
    }
}

static string Describe(string? file, bool isExample, string fallback)
{
    if (file is null) return fallback;

    var relative = Path.GetRelativePath(Environment.CurrentDirectory, file);
    var display = relative.StartsWith("..", StringComparison.Ordinal) ? file : relative;
    return isExample ? $"{display}（示例模板，请替换）" : display;
}

static string FormatBytes(long bytes) => bytes switch
{
    < 1024 => $"{bytes} B",
    < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
    < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
    _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
};
