using System.Threading;
using System.Windows;
using Velopack;
using MessageBox = System.Windows.MessageBox;

namespace SleepOS.App;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\SleepOS_SingleInstance_Mutex";

    [STAThread]
    private static void Main()
    {
        VelopackApp.Build().Run();

        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "SleepOS is already running. Check the system tray or taskbar.",
                "SleepOS",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var application = new App();
        application.InitializeComponent();
        application.Run();
    }
}
