namespace StuNetwork.Core.Capture;

/// <summary>
/// ETW 时间换算器。
/// 坑：TraceEvent 的 TraceEvent.TimeStamp 是 DateTime，Kind 不受我们控制，
/// 直接 new DateTimeOffset(TimeStamp) 有整体偏移 8 小时的风险。
/// 所以这里只信“相对毫秒”，把它加到我们自己的 UTC 锚点上，结果一定是 UTC。
/// </summary>
public sealed class SessionClock
{
    private long _anchorUtcTicks;  // 0 = 还没锚定

    /// <summary>在开始收事件之前锚定会话起点（约定传 UTC 时间）。</summary>
    public void Anchor(DateTimeOffset sessionStartUtc)
        => Interlocked.Exchange(ref _anchorUtcTicks, sessionStartUtc.ToUniversalTime().UtcTicks);

    /// <summary>把 ETW 的“会话内相对毫秒”换算成 UTC 时间戳。</summary>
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
