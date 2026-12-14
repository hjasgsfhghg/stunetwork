using System.Windows;
using StuNetwork.APP.ViewModels;

namespace StuNetwork.APP;

public partial class SettingsWindow : Window
{
    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        DataContext = settings;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
