using System.Threading.Channels;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;

namespace StuNetwork.Core.Capture;

public sealed class CaptureService : ICaptureService
{
    private const string SessionName = "StuNetwork-KernelNetwork";
    private readonly Channel<LogEntry> _channel;
    private TraceEventSession? _session;
    private Thread? _thread;
    public event EventHandler<string>? ErrorOccurred;


    public bool IsRunning => _thread is { IsAlive: true };
    public ChannelReader<LogEntry> Logs => _channel.Reader;

    //初始化隧道和定义传送带
    public CaptureService(int capacity = 100_000)
    {
        _channel = Channel.CreateBounded<LogEntry>(
            new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
    }
    //启动
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        //保护
        if (IsRunning)
            return Task.CompletedTask;

        var session = new TraceEventSession(SessionName) { StopOnDispose = true };
        try
        {
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);

            var kernel = session.Source.Kernel;
            kernel.TcpIpRecv += data => Emit(data, "TCP", "Recv");
            kernel.TcpIpSend += data => Emit(data, "TCP", "Send");
            kernel.UdpIpRecv += data => Emit(data, "UDP", "Recv");
            kernel.UdpIpSend += data => Emit(data, "UDP", "Send");

            //定义到全局
            _session = session;
            _thread = new Thread(() =>
            {
                try
                {
                    // 阻塞，直到 Stop()/Dispose()
                    session.Source.Process();
                }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(this, ex.Message);
                }
            })
            {
                IsBackground = true,
                Name = "ETW-Network"
            };
            _thread.Start();

            return Task.CompletedTask;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }


    private void Emit(TraceEvent data, string protocol, string direction)
    {
        try
        {
            string source, destination;
            int sourcePort, destinationPort, bytes;

            if (data is TcpIpTraceData tcp)
            {
                source = tcp.saddr?.ToString() ?? string.Empty;
                destination = tcp.daddr?.ToString() ?? string.Empty;
                sourcePort = tcp.sport;
                destinationPort = tcp.dport;
                bytes = tcp.size;
            }
            else if (data is UdpIpTraceData udp)
            {
                source = udp.saddr?.ToString() ?? string.Empty;
                destination = udp.daddr?.ToString() ?? string.Empty;
                sourcePort = udp.sport;
                destinationPort = udp.dport;
                bytes = udp.size;
            }
            else
            {
                return;
            }

            var entry = new LogEntry(
                new DateTimeOffset(data.TimeStamp),
                data.EventName,
                data.ProcessID,
                string.IsNullOrWhiteSpace(data.ProcessName)
                    ? $"PID {data.ProcessID}"
                    : data.ProcessName,
                protocol,
                direction,
                source,
                sourcePort,
                destination,
                destinationPort,
                bytes);

            // 有界队列，写不进去说明消费端跟不上，DropOldest 会丢最旧的
            _channel.Writer.TryWrite(entry);
        }
        catch
        {
            // 单条事件解析失败，不能终止整个采集线程
        }
    }

    public Task StopAsync()
    {
        var session = _session;
        var thread = _thread;
        _session = null;
        _thread = null;

        try { session?.Stop(); } catch { /* 已经停了 */ }
        thread?.Join(TimeSpan.FromSeconds(3));
        session?.Dispose();

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _channel.Writer.TryComplete();
    }
}