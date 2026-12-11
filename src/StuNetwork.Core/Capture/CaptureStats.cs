namespace StuNetwork.Core.Capture;

/// <summary>
/// 采集运行的计数快照，随时可读，不影响采集。
/// 计费场景必须看清 Dropped：丢包=少算流量，UI 需要显式提示“数据不完整”。
/// </summary>
/// <param name="Running">采集线程是否还活着。</param>
/// <param name="Written">成功写进通道的事件数。</param>
/// <param name="Dropped">因通道满被丢弃的事件数（近似值，单写者下误差极小，见接口文档）。</param>
/// <param name="ParseErrors">地址/字段解析失败而被跳过的事件数。</param>
/// <param name="LastError">最近一次采集线程或会话级错误信息；无错误为 null。</param>
public readonly record struct CaptureStats(
    bool Running,
    long Written,
    long Dropped,
    long ParseErrors,
    string? LastError);
