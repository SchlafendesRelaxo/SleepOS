using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using SleepOS.Core;
using Application = System.Windows.Application;

namespace SleepOS.App.Services;

public interface INotificationService
{
    ObservableCollection<AppNotification> Notifications { get; }
    AppNotification? ActiveToast { get; }
    int UnreadCount { get; }
    event EventHandler? StateChanged;
    void Push(string title, string message, NotificationSeverity severity = NotificationSeverity.Info, bool showToast = true);
    void MarkAllRead();
    void ClearAll();
    void DismissToast();
}

public sealed class NotificationService : INotificationService, IDisposable
{
    private const int MaxEntries = 100;
    private readonly DispatcherTimer? _toastTimer;
    private bool _disposed;

    public NotificationService()
    {
        if (Application.Current is not null)
        {
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
            _toastTimer.Tick += (_, _) => DismissToast();
        }
    }

    public ObservableCollection<AppNotification> Notifications { get; } = [];
    public AppNotification? ActiveToast { get; private set; }
    public int UnreadCount => Notifications.Count(n => !n.IsRead);
    public event EventHandler? StateChanged;

    public void Push(string title, string message, NotificationSeverity severity = NotificationSeverity.Info, bool showToast = true)
    {
        void Apply()
        {
            var entry = new AppNotification
            {
                Timestamp = DateTimeOffset.Now,
                Severity = severity,
                Title = title,
                Message = message,
                IsRead = false
            };

            Notifications.Insert(0, entry);
            while (Notifications.Count > MaxEntries)
            {
                Notifications.RemoveAt(Notifications.Count - 1);
            }

            if (showToast)
            {
                ActiveToast = entry;
                _toastTimer?.Stop();
                _toastTimer?.Start();
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(Apply);
        }
        else
        {
            Apply();
        }
    }

    public void MarkAllRead()
    {
        foreach (var item in Notifications)
        {
            item.IsRead = true;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearAll()
    {
        Notifications.Clear();
        DismissToast();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void DismissToast()
    {
        _toastTimer?.Stop();
        ActiveToast = null;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _toastTimer?.Stop();
    }
}
