using System.Threading.Channels;
namespace StuNetwork.Core.Capture;

/// <summary>
/// ETW 网络采集服务：Start/Stop 控制生命周期，Logs 是给 UI 的异步出口。
/// </summary>
public interface ICaptureService : IAsyncDisposable
{
    bool IsRunning { get; }
    ChannelReader<LogEntry> Logs { get; }
    /// <summary>采集线程或 ETW 会话级别的错误</summary>
    event EventHandler<string>? ErrorOccurred;
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync();
}