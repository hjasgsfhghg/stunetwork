using System.Windows;
using System.Security.Principal;

namespace StuNetwork.APP
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // Check if the application is running with administrative privileges
            if (!IsRunningAsAdministrator())
            {
                MessageBox.Show("需要管理权限", "StuNetwork", MessageBoxButton.OK, MessageBoxImage.Warning);
                Application.Current.Shutdown(1);
                return;
            }
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }


        private static bool IsRunningAsAdministrator()
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            WindowsPrincipal principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

    }
}
