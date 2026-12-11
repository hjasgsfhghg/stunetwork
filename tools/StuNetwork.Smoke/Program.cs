// 任务①②的冒烟工具：采 N 秒真实流量，按四类链路和进程直接打出结果。
// 设计文档 11.15 要求的“Console 证明能抓到某程序的 IP 和流量”，就是它。
// 必须管理员运行（ETW 内核事件需要提权），否则会打印明确的错误并退出。
//
// 用法：
//   StuNetwork.Smoke.exe [--seconds 10] [--cidr campus.txt] [--internal-cidr campus-internal.txt]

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

var campusCidr = campusCidrPath is null ? new CidrTable() : CidrTable.Load(campusCidrPath);
var campusInternalCidr = campusInternalCidrPath is null ? null : CidrTable.Load(campusInternalCidrPath);

var endpoints = LocalNetworkProbe.Snapshot(campusCidr, campusInternalCidr);
var classifier = new LinkClassifier(campusCidr, campusInternalCidr, endpoints);

Console.WriteLine($"采集 {seconds} 秒……");
Console.WriteLine($"  校园网公网段: {campusCidr.Count} 条{(campusCidr.Count == 0 ? "（未提供 --cidr，全部按非校园网处理）" : "")}");
Console.WriteLine($"  校园网内网段: {(campusInternalCidr is null ? "未提供" : $"{campusInternalCidr.Count} 条")}");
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

return 0;

static string FormatBytes(long bytes) => bytes switch
{
    < 1024 => $"{bytes} B",
    < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
    < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
    _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
};
