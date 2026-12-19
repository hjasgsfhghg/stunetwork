using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;

namespace StuNetwork.APP.ViewModels;

public sealed partial class AppSettings : ObservableObject
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [ObservableProperty]
    private bool _showPid = true;

    [ObservableProperty]
    private bool _showCategory = true;

    [ObservableProperty]
    private bool _showProtocol = true;

    [ObservableProperty]
    private bool _showLocalPort;

    [ObservableProperty]
    private bool _showRemote = true;

    [ObservableProperty]
    private bool _showDown = true;

    [ObservableProperty]
    private bool _showUp = true;

    [ObservableProperty]
    private bool _showTotal = true;

    // 新增流量告警配置
    [ObservableProperty]
    private bool _enableDailyAlert = false;

    [ObservableProperty]
    private double _dailyAlertGB = 8.0;

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
        }
        catch
        {
            // 损坏或被手工改错时回到默认设置
        }

        return new AppSettings();
    }

    public void Save(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
        }
    }
}
