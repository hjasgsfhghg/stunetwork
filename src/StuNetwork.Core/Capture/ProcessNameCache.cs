using System.Collections.Concurrent;

namespace StuNetwork.Core.Capture;

/// <summary>
/// PID → 进程名 的缓存。
/// ETW 不保证每个事件都能解析出进程名：同一个进程的前几条事件可能拿不到名字，
/// 不缓存的话任务③会把一个进程拆成“Weixin”和“PID 31264”两条流，排行表直接花掉。
/// 线程安全：只在采集线程写，但读也允许并发，所以用 ConcurrentDictionary。
/// </summary>
public sealed class ProcessNameCache
{
    private readonly ConcurrentDictionary<int, string> _names = new();

    /// <summary>已缓存的进程数（PID 会复用，数量不严格等于“跑过多少个进程”）。</summary>
    public int Count => _names.Count;

    /// <summary>
    /// 用本次解析到的名字更新缓存并返回展示名。
    /// 解析不到名字时用缓存里的旧值，再不行才回落成 "PID 1234"。
    /// </summary>
    public string Resolve(int pid, string? resolvedName)
    {
        if (!string.IsNullOrWhiteSpace(resolvedName))
        {
            _names[pid] = resolvedName;
            return resolvedName;
        }

        return _names.TryGetValue(pid, out var cached) ? cached : $"PID {pid}";
    }

    /// <summary>PID 复用/进程退出后如果想清理，可调用这个。</summary>
    public void Clear() => _names.Clear();
}
