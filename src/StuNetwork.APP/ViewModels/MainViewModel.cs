using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StuNetwork.Core.Capture;
using StuNetwork.Core.Classification;
using StuNetwork.Core.Flows;
using StuNetwork.Core.Persistence;

namespace StuNetwork.APP.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private const string DateFormat = "yyyy-MM-dd";

    private readonly CaptureService _capture = new(capacity: 20_000, bufferSizeMB: 16);
    private LinkClassifier _classifier;
    private readonly FlowAggregator _flows;
    private readonly SqliteFlowStore _store;
    private readonly DispatcherTimer _timer;
    private readonly List<FlowSnapshot> _pendingSave = [];
    private readonly long[] _archivedTotals = new long[4];
    private readonly HashSet<string> _expandedLive = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedHistory = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _settingsPath;

    // ========== 【流量告警模块 - 适配AppSettings版本，不再单独读写alert_config.json】 ==========
    private long _campusOutTotalBytes;
    private bool _alertTriggered;
    public Action<string, string>? OnShowTrayNotify;
    // ========================================================================================

    private CancellationTokenSource? _loopCts;
    private CancellationTokenSource? _historyCts;
    private Task? _consumerTask;
    private Task? _persistTask;
    private volatile string? _captureError;
    private volatile string? _persistError;
    private bool _uiVisible = true;
    private bool _running;
    private bool _refreshing;
    private bool _disposed;

    public AppSettings Settings { get; }
    public ObservableCollection<ProcessGroupRow> LiveGroups { get; } = [];
    public ObservableCollection<ProcessGroupRow> HistoryGroups { get; } = [];
    public ObservableCollection<string> HistoryDates { get; } = [];

    [ObservableProperty]
    private string _actionText = "开始采集";

    [ObservableProperty]
    private string _statusText = "已停止";

    [ObservableProperty]
    private string _footerText = string.Empty;

    [ObservableProperty]
    private string _writtenText = "0";

    [ObservableProperty]
    private string _droppedText = "0";

    [ObservableProperty]
    private string _parseErrorsText = "0";

    [ObservableProperty]
    private string _activeFlowsText = "0";

    [ObservableProperty]
    private string _noiseText = "0 B";

    [ObservableProperty]
    private string _campusInternalText = "0 B";

    [ObservableProperty]
    private string _campusExternalText = "0 B";

    [ObservableProperty]
    private string _nonCampusExternalText = "0 B";

    [ObservableProperty]
    private string? _selectedHistoryDate;

    [ObservableProperty]
    private string _historySummary = string.Empty;

    public MainViewModel()
    {
        // 加载网段配置，初始化全局单例
        var configSummary = LoadClassifierAndInitInstance();
        _classifier = LinkClassifier.Instance!;

        _flows = new FlowAggregator(_classifier, new FlowTableOptions
        {
            MaxFlows = 5_000,
            MaxCompleted = 2_000,
            EvictBatch = 256
        });

        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "StuNetwork");
        var dataDirectory = Path.Combine(appData, "data");
        _store = new SqliteFlowStore(dataDirectory);
        _settingsPath = Path.Combine(appData, "settings.json");
        Settings = AppSettings.Load(_settingsPath);

        _capture.ErrorOccurred += (_, message) => _captureError = message;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            try { Refresh(); }
            catch { /* 界面刷新失败不影响采集 */ }
        };

        FooterText = configSummary + "  ·  " + dataDirectory;
    }

    #region 【告警模块新增方法，读取Settings里面的阈值】
    private void CheckAlert(long addBytes)
    {
        if (!Settings.EnableDailyAlert || _alertTriggered) return;

        _campusOutTotalBytes += addBytes;
        long thresholdBytes = (long)(Settings.DailyAlertGB * 1024 * 1024 * 1024);

        if (_campusOutTotalBytes >= thresholdBytes)
        {
            _alertTriggered = true;
            double usedGB = Math.Round(_campusOutTotalBytes / (1024.0 * 1024 * 1024), 2);
            OnShowTrayNotify?.Invoke($"校园外网流量告警", $"累计已使用 {usedGB} GB，达到你设置的 {Settings.DailyAlertGB} GB 阈值！");
        }
    }

    public void ResetCampusOutAlert()
    {
        _campusOutTotalBytes = 0;
        _alertTriggered = false;
    }
    #endregion

    /// <summary>
    /// 【拓展加分功能】重新加载网段配置、刷新全局单例，配置窗口保存后调用这个
    /// </summary>
    public void ReloadClassifier()
    {
        var configSummary = LoadClassifierAndInitInstance();
        _classifier = LinkClassifier.Instance!;
        _flows.ReplaceClassifier(_classifier);
        FooterText = configSummary + "  ·  " + Path.GetDirectoryName(_settingsPath);
    }

    // 新增：按钮绑定的RelayCommand
    [RelayCommand]
    private void ReloadCampusRule()
    {
        try
        {
            ReloadClassifier();
            StatusText = "网段规则重载成功";
        }
        catch (Exception ex)
        {
            StatusText = "网段规则重载失败：" + ex.Message;
        }
    }

    public async Task InitializeAsync()
    {
        try
        {
            await _store.InitializeAsync();

            var totals = await _store.GetTotalCategoryTotalsAsync();
            foreach (var pair in totals) _archivedTotals[(int)pair.Key] = pair.Value;
        }
        catch (Exception ex)
        {
            _persistError = ex.Message;
        }

        try { Refresh(); }
        catch { }

        await RefreshHistoryDatesAsync();
    }

    public void SaveSettings() => Settings.Save(_settingsPath);

    public Task RefreshHistoryDatesAsync()
    {
        var previous = SelectedHistoryDate;
        var dates = _store.GetAvailableDates()
            .Select(date => date.ToString(DateFormat, CultureInfo.InvariantCulture))
            .ToList();

        HistoryDates.Clear();
        foreach (var date in dates) HistoryDates.Add(date);

        string? target = null;
        if (previous is not null && dates.Contains(previous)) target = previous;
        else if (dates.Count > 0) target = dates[0];

        SelectedHistoryDate = target;

        if (target is null)
        {
            HistoryGroups.Clear();
            HistorySummary = "暂无历史记录";
        }
        else if (SelectedHistoryDate == target && previous == target)
        {
            LoadHistoryForSelection(target);
        }

        return Task.CompletedTask;
    }

    [RelayCommand]
    private Task RefreshHistoryAsync() => RefreshHistoryDatesAsync();

    public void SetUiVisible(bool visible)
    {
        _uiVisible = visible;

        if (!visible)
        {
            _timer.Stop();
            _historyCts?.Cancel();
            LiveGroups.Clear();
            HistoryGroups.Clear();
            HistorySummary = string.Empty;

            _ = Task.Run(() =>
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            });
            return;
        }

        try { Refresh(); }
        catch { }

        if (_running) _timer.Start();
    }

    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (_running) await StopCaptureAsync();
        else await StartCaptureAsync();
    }

    private async Task StartCaptureAsync()
    {
        if (_running) return;

        try
        {
            await _store.InitializeAsync();
            await _capture.StartAsync();

            _captureError = null;
            _persistError = null;

            var cts = new CancellationTokenSource();
            _loopCts = cts;
            _consumerTask = Task.Run(() => ConsumeAsync(cts.Token));
            _persistTask = Task.Run(() => PersistAsync(cts.Token));

            _running = true;
            ActionText = "停止采集";
            StatusText = "采集中";
            if (_uiVisible) _timer.Start();
        }
        catch (Exception ex)
        {
            _running = false;
            ActionText = "开始采集";
            StatusText = "启动失败: " + ex.Message;
            return;
        }

        try { Refresh(); }
        catch { }
    }

    private async Task StopCaptureAsync()
    {
        if (!_running) return;

        _running = false;
        _timer.Stop();

        var cts = _loopCts;
        _loopCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }

        await _capture.StopAsync();

        try { if (_consumerTask is not null) await _consumerTask; } catch { }
        try { if (_persistTask is not null) await _persistTask; } catch { }

        _consumerTask = null;
        _persistTask = null;

        await FlushPendingAsync();
        cts?.Dispose();

        ActionText = "开始采集";
        StatusText = BuildStatusText();

        ResetCampusOutAlert(); // 停止采集，重置告警累计
        try { Refresh(); }
        catch { }
    }

    private async Task ConsumeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var entry in _capture.Logs.ReadAllAsync(cancellationToken))
            {
                _flows.Accept(entry);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _captureError = ex.Message;
        }
    }

    private async Task PersistAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
                await FlushPendingAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task FlushPendingAsync()
    {
        _flows.Sweep(DateTimeOffset.UtcNow);

        var completed = _flows.DrainCompleted();
        if (completed.Count > 0)
        {
            foreach (var flow in completed)
            {
                Interlocked.Add(ref _archivedTotals[(int)flow.Category], flow.PayloadBytes);

                // ========= 重点：只有校园外网，才送入告警统计 =========
                if (flow.Category == LinkCategory.CampusExternal)
                {
                    CheckAlert(flow.PayloadBytes);
                }
            }

            _pendingSave.AddRange(completed);
        }

        if (_pendingSave.Count == 0) return;

        try
        {
            await _store.SaveAsync(_pendingSave).ConfigureAwait(false);
            // ✅仅写入成功才清空队列；失败保留，等待下一个2s周期重试
            _pendingSave.Clear();
            _persistError = null;
        }
        catch (Exception ex)
        {
            _persistError = ex.Message;

            // 保护：数据库持续失败时，限制队列最大长度，防止内存无限上涨
            if (_pendingSave.Count > 5000)
            {
                int dropAmount = _pendingSave.Count - 2000;
                for (int i = 0; i < dropAmount; i++)
                {
                    _pendingSave.RemoveAt(0);
                }
            }
        }
    }

    private void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;

        try
        {
            var snapshot = _flows.Snapshot(DateTimeOffset.UtcNow, sweepExpired: false);
            var captureStats = _capture.Stats;
            var flowStats = _flows.Stats;

            WrittenText = captureStats.Written.ToString("N0");
            DroppedText = captureStats.Dropped.ToString("N0");
            ParseErrorsText = captureStats.ParseErrors.ToString("N0");
            ActiveFlowsText = flowStats.Active.ToString("N0");

            long totalActive = 0;
            foreach (var flow in snapshot) totalActive += flow.PayloadBytes;

            LiveGroups.Clear();
            foreach (var group in snapshot
                .GroupBy(GetProcessKey, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Sum(f => f.PayloadBytes)))
            {
                var flows = group.ToList();
                var row = new ProcessGroupRow(group.Key, flows, totalActive, _expandedLive.Contains(group.Key));
                row.ExpandedChanged += OnLiveGroupExpandedChanged;
                LiveGroups.Add(row);
            }

            var totals = new long[4];
            for (var i = 0; i < totals.Length; i++) totals[i] = Interlocked.Read(ref _archivedTotals[i]);
            foreach (var flow in snapshot) totals[(int)flow.Category] += flow.PayloadBytes;

            NoiseText = ByteFormat.Format(totals[(int)LinkCategory.Noise]);
            CampusInternalText = ByteFormat.Format(totals[(int)LinkCategory.CampusInternal]);
            CampusExternalText = ByteFormat.Format(totals[(int)LinkCategory.CampusExternal]);
            NonCampusExternalText = ByteFormat.Format(totals[(int)LinkCategory.NonCampusExternal]);

            StatusText = BuildStatusText();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void OnLiveGroupExpandedChanged(object? sender, bool expanded)
    {
        if (sender is not ProcessGroupRow row) return;
        if (expanded) _expandedLive.Add(row.ProcessName);
        else _expandedLive.Remove(row.ProcessName);
    }

    private void OnHistoryGroupExpandedChanged(object? sender, bool expanded)
    {
        if (sender is not ProcessGroupRow row) return;
        if (expanded) _expandedHistory.Add(row.ProcessName);
        else _expandedHistory.Remove(row.ProcessName);
    }

    partial void OnSelectedHistoryDateChanged(string? value)
        => LoadHistoryForSelection(value);

    private void LoadHistoryForSelection(string? value)
    {
        _historyCts?.Cancel();
        _historyCts?.Dispose();
        _historyCts = null;

        if (string.IsNullOrWhiteSpace(value) ||
            !DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            HistoryGroups.Clear();
            if (value is null) HistorySummary = string.Empty;
            return;
        }

        _expandedHistory.Clear();
        HistoryGroups.Clear();
        HistorySummary = "加载中...";

        var cts = new CancellationTokenSource();
        _historyCts = cts;
        _ = LoadHistoryAsync(date, cts.Token);
    }

    private async Task LoadHistoryAsync(DateOnly date, CancellationToken cancellationToken)
    {
        try
        {
            var flows = await _store.QueryFlowsAsync(date);
            if (cancellationToken.IsCancellationRequested) return;

            long total = 0;
            foreach (var flow in flows) total += flow.PayloadBytes;

            HistoryGroups.Clear();
            foreach (var group in flows
                .GroupBy(GetProcessKey, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Sum(f => f.PayloadBytes)))
            {
                var list = group.ToList();
                var row = new ProcessGroupRow(group.Key, list, total, _expandedHistory.Contains(group.Key));
                row.ExpandedChanged += OnHistoryGroupExpandedChanged;
                HistoryGroups.Add(row);
            }

            HistorySummary = $"{date.ToString(DateFormat, CultureInfo.InvariantCulture)}：共 {flows.Count} 条流，总流量 {ByteFormat.Format(total)}";
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested) HistorySummary = "加载失败: " + ex.Message;
        }
    }

    private string BuildStatusText()
    {
        var error = _captureError ?? _persistError;
        if (error is not null) return "错误: " + error;
        if (_capture.IsRunning) return "采集中";
        return _running ? "正在停止..." : "已停止";
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _timer.Stop();
        _historyCts?.Cancel();
        _historyCts?.Dispose();
        _historyCts = null;

        await StopCaptureAsync();
        await FlushPendingAsync();
        await _store.DisposeAsync();
    }

    private static string GetProcessKey(FlowSnapshot flow)
        => string.IsNullOrWhiteSpace(flow.ProcessName) ? $"PID {flow.Key.Pid}" : flow.ProcessName;

    /// <summary>
    /// 加载网段、调用Core里的ReloadCidrFiles初始化单例，返回底部状态栏摘要文字
    /// </summary>
    private static string LoadClassifierAndInitInstance()
    {
        try
        {
            var campusPath = FindConfig("campus.txt");
            var campusInternalPath = FindConfig("campus-internal.txt");
            LinkClassifier.ReloadCidrFiles(campusPath, campusInternalPath);

            string noteCampus = campusPath ?? "使用示例网段";
            string noteInternal = campusInternalPath ?? "使用示例网段";
            string summary = $"公网段 {noteCampus}  · 内网段 {noteInternal}";

            bool usingExample = campusPath is null || campusInternalPath is null;
            if (usingExample)
            {
                summary += " ⚠️ 正在使用示例网段，流量分类判定不准，请复制example文件并修改为本校真实网段";
            }
            return summary;
        }
        catch (Exception ex)
        {
            LinkClassifier.ReloadCidrFiles(null, null);
            return "配置加载失败: " + ex.Message;
        }
    }

    private static string? FindConfig(string fileName)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            for (var depth = 0; depth < 8 && directory is not null; depth++)
            {
                var candidate = Path.Combine(directory.FullName, "config", fileName);
                if (File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
        }

        return null;
    }
}
