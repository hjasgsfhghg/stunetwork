using System.IO;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StuNetwork.Core.Classification;
using System.Collections.ObjectModel;

namespace StuNetwork.APP;

public partial class CidrConfigWindow : Window
{
    public CidrConfigWindow(CidrConfigViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}

public partial class CidrConfigViewModel : ObservableObject
{
    public Action? CloseAction;
    // 【新增】回调：保存完成后，通知主ViewModel执行重载网段
    public Action? AfterSaveReloadRule;

    [ObservableProperty]
    private string _errorMsg = "";

    [ObservableProperty]
    private CidrEntry? _selectedItem;

    public ObservableCollection<CidrEntry> CidrList { get; set; } = new();

    private readonly List<string> StuInner = new List<string> { "172.29.0.0/16", "2001:250:3003:aa29::/64" };
    private readonly List<string> StuOuter = new List<string> { "202.192.144.0/20", "2001:250:3003::/48" };

    private string InternalFilePath => Path.Combine(AppContext.BaseDirectory, "campus-internal.txt");
    private string OuterFilePath => Path.Combine(AppContext.BaseDirectory, "campus.txt");

    [RelayCommand]
    void AddItem()
    {
        CidrList.Add(new CidrEntry { Kind = "校园内网", CidrText = "" });
    }

    [RelayCommand]
    void RemoveSelected()
    {
        if (SelectedItem != null)
            CidrList.Remove(SelectedItem);
    }

    [RelayCommand]
    void LoadStuDefault()
    {
        CidrList.Clear();
        foreach (var s in StuInner)
            CidrList.Add(new CidrEntry { Kind = "校园内网", CidrText = s });
        foreach (var s in StuOuter)
            CidrList.Add(new CidrEntry { Kind = "校园外网", CidrText = s });
        ErrorMsg = "";
    }

    [RelayCommand]
    void Cancel()
    {
        CloseAction?.Invoke();
    }

    [RelayCommand]
    async Task Save()
    {
        ErrorMsg = "";
        foreach (var item in CidrList)
        {
            if (!LinkClassifier.TryParseCidr(item.CidrText, out _))
            {
                ErrorMsg = $"网段格式错误：{item.CidrText}";
                return;
            }
        }

        try
        {
            var innerLines = CidrList.Where(x => x.Kind == "校园内网").Select(x => x.CidrText).ToList();
            var outerLines = CidrList.Where(x => x.Kind == "校园外网").Select(x => x.CidrText).ToList();

            await File.WriteAllLinesAsync(InternalFilePath, innerLines);
            await File.WriteAllLinesAsync(OuterFilePath, outerLines);

            // ✅不再直接调用LinkClassifier.ReloadCidrFiles！交给MainViewModel
            AfterSaveReloadRule?.Invoke();

            System.Windows.MessageBox.Show("保存成功，网段已生效！");
            CloseAction?.Invoke();
        }
        catch (IOException ex)
        {
            ErrorMsg = $"文件读写失败：{ex.Message}";
        }
        catch (UnauthorizedAccessException)
        {
            ErrorMsg = "权限不足，无法写入配置文件，请使用管理员运行程序！";
        }
        catch (Exception ex)
        {
            ErrorMsg = $"保存异常：{ex.Message}";
        }
    }
}

public partial class CidrEntry : ObservableObject
{
    [ObservableProperty]
    private string _kind = "校园内网";

    [ObservableProperty]
    private string _cidrText = "";
}
