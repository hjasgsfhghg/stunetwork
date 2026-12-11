using System.Threading.Channels;

namespace StuNetwork.Core.Capture;

/// <summary>
/// ETW 网络采集服务：Start/Stop 控制生命周期，Logs 是给上层（③⑤）的异步出口。
/// 详细契约与坑位说明见 _docx/接口/Capture.md，改接口必须同步改文档。
/// </summary>
public interface ICaptureService : IAsyncDisposable
{
    /// <summary>采集线程是否还活着。Stop 之后、线程退出之前也为 false。</summary>
    bool IsRunning { get; }

    /// <summary>流量记录出口。约定单消费者（SingleReader），必须持续读，否则队列满会丢最旧数据。</summary>
    ChannelReader<LogEntry> Logs { get; }

    /// <summary>运行计数快照（写入了多少、丢了多少、解析失败多少）。</summary>
    CaptureStats Stats { get; }

    /// <summary>最近一次采集线程/会话级错误；无错误为 null。</summary>
    string? LastError { get; }

    /// <summary>采集线程或 ETW 会话级别的错误。必须订阅，否则采集挂了没人知道。</summary>
    event EventHandler<string>? ErrorOccurred;

    /// <summary>TCP 连接建立/断开（为任务③预留，不订阅也不影响采集）。</summary>
    event EventHandler<ConnectionEvent>? ConnectionChanged;

    /// <summary>启动采集。需要管理员权限，权限不足会抛 InvalidOperationException。</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>停止采集并释放 ETW 会话。可重复调用。</summary>
    Task StopAsync();
}
