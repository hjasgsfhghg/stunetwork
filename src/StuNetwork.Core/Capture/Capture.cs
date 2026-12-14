using System.Net;
using System.Threading.Channels;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Diagnostics.Tracing;

namespace StuNetwork.Core.Capture;

public sealed record LogEntry
(
    DateTimeOffset Timestamp,   // 事件时间（UTC）
    string EventName,           // TcpIp/Recv、UdpIp/Send ...
    int PID,                    // 进程 ID
    string PName,               // 进程名
    string Protocol,            // TCP / UDP
    string Direction,           // Send / Recv
    string SourceAddress,       // 源 IP
    int SourcePort,             // 源端口
    string DestinationAddress,  // 目标 IP
    int DestinationPort,        // 目标端口
    int Bytes,                  // 本次事件字节数
    ulong ConnId = 0            // 内核连接 ID（TCP 才有）
)
{
    public bool IsReceive => string.Equals(Direction, "Recv", StringComparison.OrdinalIgnoreCase);

    public string LocalAddress => SourceAddress;

    public string RemoteAddress => DestinationAddress;

    public int LocalPort => SourcePort;

    public int RemotePort => DestinationPort;
}

public readonly record struct CaptureStats(
    bool Running,
    long Written,
    long Dropped,
    long ParseErrors,
    string? LastError);

public interface ICaptureService : IAsyncDisposable
{
    bool IsRunning { get; }

    ChannelReader<LogEntry> Logs { get; }

    CaptureStats Stats { get; }

    string? LastError { get; }

    event EventHandler<string>? ErrorOccurred;

    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync();
}

public sealed class SessionClock
{
    private long _anchorUtcTicks;  // 0 = 还没锚定

    public void Anchor(DateTimeOffset sessionStartUtc)
        => Interlocked.Exchange(ref _anchorUtcTicks, sessionStartUtc.ToUniversalTime().UtcTicks);

    public DateTimeOffset ToTimestamp(double relativeMilliseconds)
    {
        var anchor = Interlocked.Read(ref _anchorUtcTicks);
        if (anchor == 0)
        {
            // 兜底：没锚定时按“现在”反推，保证第一条事件约等于当前时刻而不是 1970 年
            var guess = DateTimeOffset.UtcNow.AddMilliseconds(-relativeMilliseconds).UtcTicks;
            Interlocked.CompareExchange(ref _anchorUtcTicks, guess, 0);
            anchor = Interlocked.Read(ref _anchorUtcTicks);
        }

        return new DateTimeOffset(anchor, TimeSpan.Zero).AddMilliseconds(relativeMilliseconds);
    }
}

public sealed class CaptureService : ICaptureService
{
    private const string SessionName = "StuNetwork-KernelNetwork";

    private readonly Channel<LogEntry> _channel;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SessionClock _clock = new();
    private readonly int _capacity;
    private readonly int _bufferSizeMB;

    private TraceEventSession? _session;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _disposed;
    private volatile string? _lastError;

    private long _written;
    private long _dropped;
    private long _parseErrors;

    public event EventHandler<string>? ErrorOccurred;

    public CaptureService(int capacity = 100_000, int bufferSizeMB = 64)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSizeMB);

        _capacity = capacity;
        _bufferSizeMB = bufferSizeMB;

        // 有界队列 + 丢最旧：宁可少数据也不能卡住 ETW 线程（卡住=内核事件堆积）
        _channel = Channel.CreateBounded<LogEntry>(
            new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
    }

    public bool IsRunning => _running && _thread is { IsAlive: true };

    public ChannelReader<LogEntry> Logs => _channel.Reader;

    public string? LastError => _lastError;

    public CaptureStats Stats => new(
        IsRunning,
        Interlocked.Read(ref _written),
        Interlocked.Read(ref _dropped),
        Interlocked.Read(ref _parseErrors),
        _lastError);

    // ================= 生命周期 =================

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is not null) return;   // 已在运行或正在停止

            // 先判权限：不判的话 ETW 会抛一堆看不懂的 HRESULT
            if (TraceEventSession.IsElevated() != true)
            {
                throw new InvalidOperationException(
                    "ETW 内核网络事件采集需要管理员权限，请以管理员身份运行（或给 exe 打 requireAdministrator manifest）。");
            }

            // 上次崩溃可能留下同名会话，不清掉新建会失败
            StopOrphanSession();

            var session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true,
                BufferSizeMB = _bufferSizeMB
            };

            try
            {
                session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
                Subscribe(session.Source.Kernel);
            }
            catch
            {
                session.Dispose();
                throw;
            }

            _session = session;
            _clock.Anchor(DateTimeOffset.UtcNow);   // 必须在 Process() 之前锚定时间基准

            var thread = new Thread(() => ProcessLoop(session))
            {
                IsBackground = true,
                Name = "ETW-Network"
            };
            _thread = thread;
            thread.Start();
            _running = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        TraceEventSession? session;
        Thread? thread;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            session = _session;
            thread = _thread;
            _session = null;
            _thread = null;

            if (session is null)
            {
                _running = false;
                return;
            }

            try { session.Stop(); } catch { /* 已经停了 */ }
        }
        finally
        {
            _gate.Release();
        }

        // Join 放到线程池：StopAsync 常从 UI 线程调用，不能把界面卡 3 秒
        if (thread is not null && thread != Thread.CurrentThread)
        {
            await Task.Run(() => thread.Join(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        }

        try { session.Dispose(); } catch { /* 已经释放 */ }

        _running = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await StopAsync().ConfigureAwait(false);
        _disposed = true;
        _channel.Writer.TryComplete();   // 让消费者的 await foreach 能自然结束
    }

    // ================= ETW 事件订阅 =================

    private void Subscribe(KernelTraceEventParser kernel)
    {
        // IPv4 TCP —— 注意：TcpIpSend 的回调参数是 TcpIpSendTraceData，
        // 它和 TcpIpTraceData 是兄弟类型（都直接继承 TraceEvent），用 is TcpIpTraceData 会漏掉所有发送事件。
        kernel.TcpIpRecv += data => Publish(data, "TCP", "Recv", data.saddr, data.daddr, data.sport, data.dport, data.size, data.connid);
        kernel.TcpIpSend += data => Publish(data, "TCP", "Send", data.saddr, data.daddr, data.sport, data.dport, data.size, data.connid);

        // IPv6 TCP —— 独立的 4 组事件，不单独订阅就永远抓不到 ::1 和 IPv6 流量
        kernel.TcpIpRecvIPV6 += data => Publish(data, "TCP", "Recv", data.saddr, data.daddr, data.sport, data.dport, data.size, data.connid);
        kernel.TcpIpSendIPV6 += data => Publish(data, "TCP", "Send", data.saddr, data.daddr, data.sport, data.dport, data.size, data.connid);

        // 注意：这里刻意不订阅 TcpIp/Retransmit。
        // 实测该事件的 saddr 可能是对端（对端重传的入向报文也走这个事件），
        // 而事件本身不带方向，硬按 Send 处理会把对端重传记到本机账上、还会被判成“本地回环”。
        // 宁可少一个维度的数据，也不能污染计费。详见 _docx/接口/Capture.md 第 8 节。

        // UDP —— 注意：内核给 UDP 的是“报文方向”（saddr = 发送方），和 TCP 的“本机 socket 元组”相反。
        // 实测：UdpIp/Recv 的 saddr 是 DNS 服务器 10.129.17.10，daddr 才是本机。
        // 为了让对外契约统一成“saddr = 本机 / daddr = 对端”，收方向在这里就地翻转。
        kernel.UdpIpRecv += data => Publish(data, "UDP", "Recv", data.daddr, data.saddr, data.dport, data.sport, data.size);
        kernel.UdpIpSend += data => Publish(data, "UDP", "Send", data.saddr, data.daddr, data.sport, data.dport, data.size);
        kernel.UdpIpRecvIPV6 += data => Publish(data, "UDP", "Recv", data.daddr, data.saddr, data.dport, data.sport, data.size);
        kernel.UdpIpSendIPV6 += data => Publish(data, "UDP", "Send", data.saddr, data.daddr, data.sport, data.dport, data.size);
    }

    private void ProcessLoop(TraceEventSession session)
    {
        try
        {
            // 阻塞，直到 Stop()/Dispose()
            session.Source.Process();
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
        finally
        {
            _running = false;
        }
    }

    private void ReportError(Exception ex)
    {
        _lastError = ex.Message;
        var handler = ErrorOccurred;
        if (handler is null) return;
        // 订阅者抛异常不能反过来污染采集线程
        try { handler(this, ex.Message); } catch { /* 忽略订阅者的异常 */ }
    }

    // ================= 事件 → LogEntry =================

    private void Publish(
        TraceEvent data,
        string protocol,
        string direction,
        IPAddress? source,
        IPAddress? destination,
        int sourcePort,
        int destinationPort,
        int bytes,
        ulong connId = 0)
    {
        try
        {
            if (source is null || destination is null)
            {
                Interlocked.Increment(ref _parseErrors);
                return;
            }

            var entry = new LogEntry(
                _clock.ToTimestamp(data.TimeStampRelativeMSec),
                data.EventName,
                data.ProcessID,
                data.ProcessName ?? string.Empty,
                protocol,
                direction,
                source.ToString(),
                sourcePort,
                destination.ToString(),
                destinationPort,
                bytes,
                connId);

            Enqueue(entry);
        }
        catch
        {
            // 单条事件解析失败不能终止整个采集线程，但必须计数，否则“少算流量”无从追查
            Interlocked.Increment(ref _parseErrors);
        }
    }

    private void Enqueue(LogEntry entry)
    {
        if (!_channel.Writer.TryWrite(entry))
        {
            // 通道已 Complete（Dispose 后采集线程收尾），只能丢
            Interlocked.Increment(ref _dropped);
            return;
        }

        Interlocked.Increment(ref _written);

        // DropOldest 模式下 TryWrite 永远返回 true，只能靠“写后队列仍满”近似判断刚丢了最旧一条。
        // 单写者（ETW 线程）下误差极小，接口文档里已注明这是近似值。
        if (_channel.Reader.CanCount && _channel.Reader.Count >= _capacity)
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    // ================= 残留会话清理 =================

    private static void StopOrphanSession()
    {
        var names = TraceEventSession.GetActiveSessionNames();
        if (names is null || !names.Contains(SessionName, StringComparer.OrdinalIgnoreCase)) return;

        // 同名会话只可能是上次异常退出的残留（单实例场景），清掉再新建
        using var orphan = TraceEventSession.GetActiveSession(SessionName);
        orphan?.Stop();
    }
}
