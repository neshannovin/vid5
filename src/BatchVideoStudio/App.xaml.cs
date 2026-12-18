using System.Windows;
using System.Windows.Threading;
using BatchVideoStudio.Services;

namespace BatchVideoStudio;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await SelfTest.RunAsync(e.Args[1]);
            Shutdown(code);
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show("خطای پیش‌بینی‌نشده:\n" + e.Exception.Message, "Batch Video Studio",
            MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK,
            MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        e.Handled = true;
    }
}
