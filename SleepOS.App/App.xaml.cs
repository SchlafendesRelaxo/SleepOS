using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SleepOS.App.Services;
using SleepOS.App.ViewModels;
using SleepOS.Games;
using SleepOS.Monitoring;
using SleepOS.Overlay;
using SleepOS.Settings;
using SleepOS.Updater;
using SleepOS.WindowsSystem;
using Application = System.Windows.Application;

namespace SleepOS.App;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;
    private FileLoggerProvider? _fileLoggerProvider;

    private async void OnStartup(object sender, StartupEventArgs e)
    {
        RegisterGlobalExceptionHandlers();

        try
        {
            var startupDelay = e.Args
                .Select(arg => arg.StartsWith("--startup-delay=", StringComparison.OrdinalIgnoreCase)
                    ? arg["--startup-delay=".Length..]
                    : string.Empty)
                .Select(val => int.TryParse(val, out var parsed) ? parsed : 0)
                .DefaultIfEmpty(0)
                .First();

            if (startupDelay > 0)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(startupDelay, 0, 300)));
            }

            _fileLoggerProvider = new FileLoggerProvider();

            var services = new ServiceCollection();
            services.AddLogging(builder =>
            {
                builder.SetMinimumLevel(LogLevel.Information);
                builder.AddProvider(_fileLoggerProvider);
            });

            services.AddSingleton(_fileLoggerProvider);
            services.AddSingleton<IAppSettingsStore, JsonAppSettingsStore>();
            services.AddSingleton<IOperationHistoryStore, JsonOperationHistoryStore>();
            services.AddSingleton<ISystemMonitorService, SystemMonitorService>();
            services.AddSingleton<IHardwareInventoryService, HardwareInventoryService>();
            services.AddSingleton<IDriverInventoryService, DriverInventoryService>();
            services.AddSingleton<INetworkDiagnosticsService, NetworkDiagnosticsService>();
            services.AddSingleton<IWindowsSystemService, WindowsSystemService>();
            services.AddSingleton<IDesktopShortcutService, DesktopShortcutService>();
            services.AddSingleton<ITemporaryFilesCleanupService, TemporaryFilesCleanupService>();
            services.AddSingleton<ISystemCleanerService, SystemCleanerService>();
            services.AddSingleton<IStartupItemsService, StartupItemsService>();
            services.AddSingleton<IProcessManagementService, ProcessManagementService>();
            services.AddSingleton<IWindowsStartupService, WindowsStartupService>();
            services.AddSingleton<IGameService, GameService>();
            services.AddSingleton<IOverlayService, OverlayService>();
            services.AddSingleton<InstalledVersionService>();
            services.AddSingleton<INotificationService, NotificationService>();
            services.AddSingleton<IDialogService, DialogService>();
            services.AddSingleton<MainWindowViewModel>();

            Services = services.BuildServiceProvider();

            var viewModel = Services.GetRequiredService<MainWindowViewModel>();
            ThemeManager.Apply(null, viewModel.ColorMode, viewModel.AccentTheme, viewModel.GlassBackdropEnabled);

            var mainWindow = new MainWindow
            {
                DataContext = viewModel
            };

            MainWindow = mainWindow;
            mainWindow.Show();
            ShutdownMode = ShutdownMode.OnMainWindowClose;

            if (e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
            {
                mainWindow.ShowInTray();
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError("SleepOS startup failed: {0}", ex);
            System.Windows.MessageBox.Show(
                $"SleepOS encountered a startup error:\n{ex.Message}",
                "SleepOS Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        TryRestorePoliciesSafe();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        TryRestorePoliciesSafe();
        (Services as IDisposable)?.Dispose();
        _fileLoggerProvider?.Dispose();
        base.OnExit(e);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Trace.TraceError("Unhandled UI exception: {0}", e.Exception);
        LogError("Unhandled UI exception", e.Exception);
        TryRestorePoliciesSafe();
        e.Handled = true;

        var notify = Services?.GetService<INotificationService>();
        notify?.Push("Unexpected error", e.Exception.Message, Core.NotificationSeverity.Error);
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            Trace.TraceError("Fatal domain exception: {0}", ex);
            LogError("Fatal domain exception", ex);
        }

        TryRestorePoliciesSafe();
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Trace.TraceError("Unobserved task exception: {0}", e.Exception);
        LogError("Unobserved task exception", e.Exception);
        e.SetObserved();
    }

    private static void LogError(string message, Exception ex)
    {
        try
        {
            Services?.GetService<ILogger<App>>()?.LogError(ex, "{Message}", message);
        }
        catch
        {
            // Logging must never throw during crash handling.
        }
    }

    private static void TryRestorePoliciesSafe()
    {
        try
        {
            Services?.GetService<MainWindowViewModel>()?.RestorePerformancePolicies();
        }
        catch
        {
            // Best-effort cleanup on shutdown.
        }
    }
}
