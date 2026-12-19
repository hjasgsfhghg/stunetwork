using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using StuNetwork.APP.ViewModels;
using System.Linq;
using System.Drawing;

namespace StuNetwork.APP;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly System.Windows.Forms.NotifyIcon _trayIcon;
    private readonly System.Windows.Forms.ContextMenuStrip _trayMenu;
    private bool _shutdownRequested;
    private bool _shutdownCompleted;

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel();
        // 绑定告警托盘通知委托
        _viewModel.OnShowTrayNotify = SendTrayAlertNotification;
        DataContext = _viewModel;

        _trayMenu = new System.Windows.Forms.ContextMenuStrip();
        _trayMenu.Items.Add("显示主界面", null, (_, _) => ShowFromTray());
        _trayMenu.Items.Add("退出", null, (_, _) => CloseFromTray());

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "StuNetwork 流量监控",
            ContextMenuStrip = _trayMenu,
            Visible = false
        };
        _trayIcon.DoubleClick += (_, _) => ShowFromTray();
    }

    // 新增：流量告警气泡通知方法
    public void SendTrayAlertNotification(string title, string msg)
    {
        _trayIcon.ShowBalloonTip(3000, title, msg, System.Windows.Forms.ToolTipIcon.Info);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.InitializeAsync(); }
        catch { }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized) HideToTray();
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.TabControl { SelectedIndex: 1 } && DataContext is MainViewModel vm)
        {
            _ = vm.RefreshHistoryDatesAsync();
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_viewModel.Settings) { Owner = this };
        window.ShowDialog();
        _viewModel.SaveSettings();
    }

    private void OpenCidrConfig_Click(object sender, RoutedEventArgs e)
    {
        var cfgVm = new CidrConfigViewModel();
        cfgVm.AfterSaveReloadRule = () =>
        {
            _viewModel.ReloadClassifier();
        };
        cfgVm.CloseAction = () =>
        {
            this.Dispatcher.Invoke(() =>
            {
                var win = this.OwnedWindows.OfType<CidrConfigWindow>().FirstOrDefault();
                win?.Close();
            });
        };
        var win = new CidrConfigWindow(cfgVm);
        win.Owner = this;
        win.ShowDialog();
    }

    private void HideToTray_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void HideToTray()
    {
        _viewModel.SetUiVisible(false);
        Hide();
        _trayIcon.Visible = true;
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        _trayIcon.Visible = false;
        _viewModel.SetUiVisible(true);
        if (MainTabs.SelectedIndex == 1) _ = _viewModel.RefreshHistoryDatesAsync();
    }

    private void CloseFromTray()
    {
        _shutdownRequested = true;
        _ = ShutdownAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);

        if (_shutdownCompleted) return;

        e.Cancel = true;
        if (_shutdownRequested) return;

        _shutdownRequested = true;
        _ = ShutdownAsync();
    }

    private async Task ShutdownAsync()
    {
        _trayIcon.Visible = false;

        try { await _viewModel.DisposeAsync(); }
        catch { }

        _trayIcon.Dispose();
        _trayMenu.Dispose();

        _shutdownCompleted = true;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }
}
