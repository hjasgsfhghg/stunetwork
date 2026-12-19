using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using OxyPlot.Legends;  // ✅【新增这一行】
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using StuNetwork.APP.ViewModels;

namespace StuNetwork.APP;

public partial class FlowChartWindow : Window, IDisposable
{
    public FlowChartViewModel ViewModel { get; }
    private bool _disposed;

    // 构造：接收MainViewModel实例，和你OpenChart命令匹配
    public FlowChartWindow(MainViewModel mainVm)
    {
        ViewModel = new FlowChartViewModel(mainVm);
        DataContext = ViewModel;
        InitializeComponent();
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel.StopViewTimer();
        base.OnClosed(e);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            ViewModel.StopViewTimer();
        }
        _disposed = true;
    }
}

public partial class FlowChartViewModel : ObservableObject
{
    private readonly MainViewModel _mainVm;
    // 这个Timer只做界面刷新，不采集任何数据！数据源来自mainVm已经采集好的队列
    private readonly DispatcherTimer _viewRefreshTimer;

    private readonly LineSeries _noiseSeries;
    private readonly LineSeries _campusInSeries;
    private readonly LineSeries _campusOutSeries;
    private readonly LineSeries _nonCampusOutSeries;

    public PlotModel PlotModel { get; }

    public FlowChartViewModel(MainViewModel mainVm)
    {
        _mainVm = mainVm;

        PlotModel = new PlotModel
        {
            Title = "四类网段实时流量",
            TitleFontSize = 14
        };

        // ✅【新增图例代码，就这一小段，放在这里】
        PlotModel.Legends.Add(new Legend
        {
            LegendPosition = LegendPosition.TopRight
        });

        // X轴：本地时间，和DateTime.Now对齐
        var timeAxis = new DateTimeAxis
        {
            Position = AxisPosition.Bottom,
            StringFormat = "HH:mm:ss",
            Title = "本地时间",
            TimeZone = TimeZoneInfo.Local,
            IsZoomEnabled = true,
            IsPanEnabled = true
        };
        // Y轴：速率 B/s
        var valueAxis = new LinearAxis
        {
            Position = AxisPosition.Left,
            Title = "流量 (B/s)",
            Minimum = 0,
            IsZoomEnabled = true,
            IsPanEnabled = true
        };

        // 4条折线，每个都写Title → OxyPlot自动生成图例，图例自带
        _noiseSeries = new LineSeries
        {
            Title = "本地回环/杂项",
            Color = OxyColors.Green,
            StrokeThickness = 2
        };
        _campusInSeries = new LineSeries
        {
            Title = "校园内网(不计费)",
            Color = OxyColors.LightSeaGreen,
            StrokeThickness = 2
        };
        _campusOutSeries = new LineSeries
        {
            Title = "校园外网(计费)",
            Color = OxyColors.CornflowerBlue,
            StrokeThickness = 2
        };
        _nonCampusOutSeries = new LineSeries
        {
            Title = "其他公网",
            Color = OxyColors.OrangeRed,
            StrokeThickness = 2
        };

        PlotModel.Axes.Add(timeAxis);
        PlotModel.Axes.Add(valueAxis);
        PlotModel.Series.Add(_noiseSeries);
        PlotModel.Series.Add(_campusInSeries);
        PlotModel.Series.Add(_campusOutSeries);
        PlotModel.Series.Add(_nonCampusOutSeries);

        // 界面每秒刷新一次，读取已经采集好的数据
        _viewRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _viewRefreshTimer.Tick += (_, _) => RefreshChartView();
        _viewRefreshTimer.Start();

        RefreshChartView();
    }

    private void RefreshChartView()
    {
        _noiseSeries.Points.Clear();
        _campusInSeries.Points.Clear();
        _campusOutSeries.Points.Clear();
        _nonCampusOutSeries.Points.Clear();

        // 直接读取MainViewModel里面已经采集好的采样队列
        foreach (var sample in _mainVm.ChartSamples)
        {
            // ========== 只修改了这一行，其余全部原样保留 ==========
            double x = DateTimeAxis.ToDouble(sample.LocalTime.ToUniversalTime());
            _noiseSeries.Points.Add(new DataPoint(x, sample.NoiseBps));
            _campusInSeries.Points.Add(new DataPoint(x, sample.CampusInBps));
            _campusOutSeries.Points.Add(new DataPoint(x, sample.CampusOutBps));
            _nonCampusOutSeries.Points.Add(new DataPoint(x, sample.NonCampusOutBps));
        }
        PlotModel.InvalidatePlot(true);
    }

    public void StopViewTimer()
    {
        if (_viewRefreshTimer != null && _viewRefreshTimer.IsEnabled)
        {
            _viewRefreshTimer.Stop();
        }
    }
}
