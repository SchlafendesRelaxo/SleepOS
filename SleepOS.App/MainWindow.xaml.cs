using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SleepOS.App.Services;
using SleepOS.App.ViewModels;
using SleepOS.App.Views;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using UserControl = System.Windows.Controls.UserControl;

namespace SleepOS.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _metricsTimer;
    private readonly ObservableCollection<CommandPaletteItem> _visibleCommands = [];
    private readonly Dictionary<NavPageId, UserControl> _viewCache = [];
    private readonly Dictionary<NavPageId, RadioButton> _navButtons = [];
    private List<CommandPaletteItem> _commandActions = [];
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _trayIconHandle;
    private bool _sidebarCollapsed;
    private bool _isExiting;
    private IInputElement? _priorFocus;

    public MainWindow()
    {
        InitializeComponent();
        Icon = BrandIconFactory.CreateWindowIcon(64);
        CommandResultsList.ItemsSource = _visibleCommands;

        _metricsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _metricsTimer.Tick += MetricsTimer_Tick;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
        StateChanged += MainWindow_StateChanged;
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ClampWindowToWorkArea();
        BuildSidebarNav();
        BuildCommandActions();

        if (Vm is { } vm)
        {
            vm.PropertyChanged -= ViewModel_PropertyChanged;
            vm.PropertyChanged += ViewModel_PropertyChanged;
            ThemeManager.Apply(this, vm.ColorMode, vm.AccentTheme, vm.GlassBackdropEnabled);
            _metricsTimer.Interval = TimeSpan.FromSeconds(vm.MetricsRefreshSeconds);
            RenderActivePage(vm.CurrentPage, animate: false);
        }

        _metricsTimer.Start();
    }

    private void ClampWindowToWorkArea()
    {
        var work = SystemParameters.WorkArea;
        if (Width > work.Width) Width = Math.Max(MinWidth, work.Width - 24);
        if (Height > work.Height) Height = Math.Max(MinHeight, work.Height - 24);
    }

    private void BuildSidebarNav()
    {
        NavButtonsPanel.Children.Clear();
        _navButtons.Clear();
        if (Vm is null) return;

        string? lastGroup = null;
        foreach (var item in Vm.NavItems)
        {
            if (!string.Equals(lastGroup, item.Group, StringComparison.Ordinal))
            {
                lastGroup = item.Group;
                var heading = new TextBlock
                {
                    Text = item.Group,
                    Margin = new Thickness(10, 12, 0, 4),
                    Tag = "GroupHeading"
                };
                heading.SetResourceReference(StyleProperty, "KickerStyle");
                NavButtonsPanel.Children.Add(heading);
            }

            var contentPanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            var glyph = new TextBlock
            {
                Text = item.IconGlyph,
                Width = 22,
                Margin = new Thickness(0, 0, 10, 0)
            };
            glyph.SetResourceReference(StyleProperty, "IconGlyphStyle");

            var label = new TextBlock
            {
                Text = item.Title,
                VerticalAlignment = VerticalAlignment.Center
            };

            contentPanel.Children.Add(glyph);
            contentPanel.Children.Add(label);

            var navBtn = new RadioButton
            {
                GroupName = "SidebarNavGroup",
                Content = contentPanel,
                ToolTip = string.IsNullOrEmpty(item.ShortcutHint) ? item.Title : $"{item.Title} ({item.ShortcutHint})",
                IsChecked = Vm.CurrentPage == item.Id
            };
            navBtn.SetResourceReference(StyleProperty, "NavRadioButton");
            navBtn.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, item.Title);
            navBtn.Click += (_, _) =>
            {
                if (Vm is not null) Vm.CurrentPage = item.Id;
            };

            _navButtons[item.Id] = navBtn;
            NavButtonsPanel.Children.Add(navBtn);
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Vm is null) return;

        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.CurrentPage):
                RenderActivePage(Vm.CurrentPage, animate: Vm.PageAnimationsEnabled);
                if (_navButtons.TryGetValue(Vm.CurrentPage, out var btn))
                {
                    btn.IsChecked = true;
                }
                break;

            case nameof(MainWindowViewModel.ColorMode):
            case nameof(MainWindowViewModel.AccentTheme):
            case nameof(MainWindowViewModel.GlassBackdropEnabled):
                ThemeManager.Apply(this, Vm.ColorMode, Vm.AccentTheme, Vm.GlassBackdropEnabled);
                break;

            case nameof(MainWindowViewModel.MetricsRefreshSeconds):
                _metricsTimer.Interval = TimeSpan.FromSeconds(Vm.MetricsRefreshSeconds);
                break;
        }
    }

    private void RenderActivePage(NavPageId pageId, bool animate)
    {
        if (!_viewCache.TryGetValue(pageId, out var view))
        {
            view = pageId switch
            {
                NavPageId.Dashboard => new DashboardView(),
                NavPageId.Hardware => new HardwareView(),
                NavPageId.Network => new NetworkView(),
                NavPageId.GamingOptimizer => new GamingOptimizerView(),
                NavPageId.SystemOptimizer => new OptimizerView(),
                NavPageId.MemorySaver => new MemorySaverView(),
                NavPageId.ProcessManager => new ProcessManagerView(),
                NavPageId.SystemCleaner => new SystemCleanerView(),
                NavPageId.StartupManager => new StartupManagerView(),
                NavPageId.Maintenance => new MaintenanceCenterView(),
                NavPageId.HistoryRollback => new HistoryRollbackView(),
                NavPageId.Settings => new SettingsView(),
                _ => new DashboardView()
            };
            _viewCache[pageId] = view;
        }

        PageHost.Content = view;
        if (!animate)
        {
            view.Opacity = 1;
            view.RenderTransform = Transform.Identity;
            return;
        }

        view.Opacity = 0;
        var offset = new TranslateTransform(0, 6);
        view.RenderTransform = offset;

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        view.BeginAnimation(OpacityProperty, fade);
        offset.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        SidebarColumn.Width = new GridLength(_sidebarCollapsed ? 66 : 232);
        SidebarHeaderLabel.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarToggleGlyph.Text = _sidebarCollapsed ? "\uE76C" : "\uE76B";
        SidebarFooterText.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;

        foreach (var child in NavButtonsPanel.Children)
        {
            if (child is TextBlock { Tag: "GroupHeading" } heading)
            {
                heading.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
            }
            else if (child is RadioButton btn && btn.Content is StackPanel sp && sp.Children.Count >= 2)
            {
                btn.HorizontalContentAlignment = _sidebarCollapsed
                    ? System.Windows.HorizontalAlignment.Center
                    : System.Windows.HorizontalAlignment.Left;
                btn.Padding = _sidebarCollapsed ? new Thickness(0) : new Thickness(10, 0, 10, 0);
                sp.Children[0].SetValue(MarginProperty, _sidebarCollapsed ? new Thickness(0) : new Thickness(0, 0, 10, 0));
                sp.Children[1].Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
            }
        }
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void ToggleWindowState(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow(object sender, RoutedEventArgs e)
    {
        _isExiting = true;
        Close();
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            RootFrame.BorderThickness = new Thickness(0);
            RootFrame.Margin = new Thickness(7);
            MaxRestoreIcon.Text = "\uE923";
        }
        else
        {
            RootFrame.BorderThickness = new Thickness(1);
            RootFrame.Margin = new Thickness(0);
            MaxRestoreIcon.Text = "\uE922";
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_isExiting && Vm is { MinimizeToTrayOnClose: true })
        {
            e.Cancel = true;
            ShowInTray();
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _metricsTimer.Stop();
        _trayIcon?.ContextMenuStrip?.Dispose();
        _trayIcon?.Dispose();
        _trayIcon = null;
        _trayIconHandle?.Dispose();
        _trayIconHandle = null;

        if (Vm is { } vm)
        {
            vm.PropertyChanged -= ViewModel_PropertyChanged;
            vm.RestorePerformancePolicies();
        }
    }

    internal void ShowInTray()
    {
        EnsureTrayIcon();
        Hide();
    }

    private void EnsureTrayIcon()
    {
        if (_trayIcon is not null) return;

        var menu = new System.Windows.Forms.ContextMenuStrip();
        var openItem = new System.Windows.Forms.ToolStripMenuItem("Open SleepOS");
        openItem.Click += (_, _) => RestoreFromTray();
        var exitItem = new System.Windows.Forms.ToolStripMenuItem("Exit SleepOS");
        exitItem.Click += (_, _) =>
        {
            _isExiting = true;
            Close();
        };
        menu.Items.Add(openItem);
        menu.Items.Add(exitItem);

        _trayIconHandle = BrandIconFactory.CreateTrayIcon(32);
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _trayIconHandle,
            Text = "SleepOS",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ToggleNotifications_Click(object sender, RoutedEventArgs e)
    {
        NotificationDrawer.Visibility = NotificationDrawer.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (NotificationDrawer.Visibility == Visibility.Visible)
        {
            Vm?.MarkNotificationsRead();
        }
    }

    private void CommandCenter_Click(object sender, RoutedEventArgs e) => OpenCommandPalette();

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;

        if (mods == ModifierKeys.Control && e.Key == Key.K)
        {
            e.Handled = true;
            if (CommandPaletteOverlay.Visibility == Visibility.Visible) CloseCommandPalette();
            else OpenCommandPalette();
            return;
        }

        if (CommandPaletteOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseCommandPalette();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = ExecuteSelectedCommandAsync();
            }
            else if (e.Key == Key.Down && _visibleCommands.Count > 0)
            {
                e.Handled = true;
                CommandResultsList.SelectedIndex = Math.Min(_visibleCommands.Count - 1, CommandResultsList.SelectedIndex + 1);
                CommandResultsList.ScrollIntoView(CommandResultsList.SelectedItem);
            }
            else if (e.Key == Key.Up && _visibleCommands.Count > 0)
            {
                e.Handled = true;
                CommandResultsList.SelectedIndex = Math.Max(0, CommandResultsList.SelectedIndex - 1);
                CommandResultsList.ScrollIntoView(CommandResultsList.SelectedItem);
            }

            return;
        }

        if (e.Key == Key.Escape && NotificationDrawer.Visibility == Visibility.Visible)
        {
            NotificationDrawer.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F5 && mods == ModifierKeys.None)
        {
            Vm?.RefreshMetrics();
            e.Handled = true;
            return;
        }

        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.G)
        {
            Vm?.ToggleGamingMode();
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && Vm is not null)
        {
            NavPageId? target = e.Key switch
            {
                Key.D1 => NavPageId.Dashboard,
                Key.D2 => NavPageId.Hardware,
                Key.D3 => NavPageId.Network,
                Key.D4 => NavPageId.GamingOptimizer,
                Key.D5 => NavPageId.SystemOptimizer,
                Key.D6 => NavPageId.MemorySaver,
                Key.D7 => NavPageId.ProcessManager,
                Key.D8 => NavPageId.SystemCleaner,
                Key.D9 => NavPageId.StartupManager,
                Key.OemComma => NavPageId.Settings,
                _ => null
            };
            if (target is { } page)
            {
                Vm.CurrentPage = page;
                e.Handled = true;
            }
        }
    }

    private void OpenCommandPalette()
    {
        _priorFocus = Keyboard.FocusedElement;
        CommandPaletteOverlay.Visibility = Visibility.Visible;
        CommandSearchBox.Clear();
        FilterCommandActions();
        CommandSearchBox.Focus();
        Keyboard.Focus(CommandSearchBox);
    }

    private void CloseCommandPalette()
    {
        CommandPaletteOverlay.Visibility = Visibility.Collapsed;
        if (_priorFocus is not null)
        {
            Keyboard.Focus(_priorFocus);
            _priorFocus = null;
        }
    }

    private void CommandPaletteOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, CommandPaletteOverlay))
        {
            CloseCommandPalette();
        }
    }

    private void CommandSearchBox_TextChanged(object sender, TextChangedEventArgs e) => FilterCommandActions();

    private void CommandResultsList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        _ = ExecuteSelectedCommandAsync();

    private void FilterCommandActions()
    {
        var terms = CommandSearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _visibleCommands.Clear();
        foreach (var cmd in _commandActions.Where(c => terms.All(t => c.SearchText.Contains(t, StringComparison.OrdinalIgnoreCase))))
        {
            _visibleCommands.Add(cmd);
        }

        CommandResultsList.SelectedIndex = _visibleCommands.Count > 0 ? 0 : -1;
        CommandNoResults.Visibility = _visibleCommands.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ExecuteSelectedCommandAsync()
    {
        if (CommandResultsList.SelectedItem is not CommandPaletteItem cmd) return;
        CloseCommandPalette();
        await cmd.ExecuteAsync();
    }

    private void BuildCommandActions()
    {
        if (Vm is null) return;
        _commandActions = [];

        foreach (var nav in Vm.NavItems)
        {
            var targetId = nav.Id;
            _commandActions.Add(new CommandPaletteItem(
                $"Go to {nav.Title}",
                nav.Description,
                nav.Group,
                nav.IconGlyph,
                () => { Vm.CurrentPage = targetId; return Task.CompletedTask; }));
        }

        _commandActions.Add(new CommandPaletteItem("Refresh Live Telemetry", "Capture fresh CPU, RAM, GPU, disk, and network readings.", "ACTION", "\uE72C", () => Vm.RefreshMetricsAsync()));
        _commandActions.Add(new CommandPaletteItem("Toggle Gaming Mode", "Switch between Gaming and Balanced modes.", "ACTION", "\uE7FC", () => { Vm.ToggleGamingMode(); return Task.CompletedTask; }));
        _commandActions.Add(new CommandPaletteItem("Capture Benchmark Snapshot", "Record current CPU, RAM, and background process counts.", "ACTION", "\uE9D2", () => Vm.CapturePerformanceBenchmarkAsync()));
        _commandActions.Add(new CommandPaletteItem("Scan System Cleaner", "Preview temp files, crash dumps, caches, and Recycle Bin.", "ACTION", "\uE74D", async () => { Vm.CurrentPage = NavPageId.SystemCleaner; await Vm.ScanCleanerAsync(); }));
        _commandActions.Add(new CommandPaletteItem("Scan Running Processes", "Inspect all running processes and protections.", "ACTION", "\uE9D2", async () => { Vm.CurrentPage = NavPageId.ProcessManager; await Vm.ScanAllProcessesAsync(); }));
        _commandActions.Add(new CommandPaletteItem("Restore All Active Overrides", "Revert all temporary EcoQoS, memory, and CPU priority changes.", "ROLLBACK", "\uE81C", () => { Vm.RestoreAllModifications(); return Task.CompletedTask; }));
    }

    private void MetricsTimer_Tick(object? sender, EventArgs e)
    {
        if (Vm is null) return;
        if (Vm.AutoRefreshEnabled)
        {
            _ = Vm.RefreshMetricsAsync();
        }
    }
}
