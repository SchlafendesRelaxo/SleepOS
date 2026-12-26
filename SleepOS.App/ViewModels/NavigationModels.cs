namespace SleepOS.App.ViewModels;

public enum NavPageId
{
    Dashboard,
    GamingOptimizer,
    SystemOptimizer,
    ProcessManager,
    MemorySaver,
    SystemCleaner,
    StartupManager,
    Hardware,
    Network,
    Maintenance,
    HistoryRollback,
    Settings
}

public sealed record NavItemDescriptor(
    NavPageId Id,
    string Group,
    string Title,
    string IconGlyph,
    string Description,
    string ShortcutHint = "");

public sealed record CommandPaletteItem(
    string Title,
    string Description,
    string Category,
    string IconGlyph,
    Func<Task> ExecuteAsync)
{
    public string SearchText => $"{Category} {Title} {Description}";
}
