using CommunityToolkit.Mvvm.ComponentModel;

namespace StuNetwork.APP.ViewModels;

/// <summary>
/// 主窗口 ViewModel。任务⑤的入口就在这里：把 ICaptureService / LinkClassifier / IFlowStore
/// 接进来，再把数据喂给 ObservableCollection（写法见 _docx/接口/README.md）。
/// 目前只留一个状态字段，先保证工程能编译，不挡别人的活。
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    private string _status = "就绪（采集模块见 StuNetwork.Core.Capture）";
}
