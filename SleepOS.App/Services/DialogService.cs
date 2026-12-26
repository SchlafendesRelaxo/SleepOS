using System.Windows;
using Microsoft.Win32;
using SleepOS.App.Controls;
using SleepOS.Core;
using Application = System.Windows.Application;

namespace SleepOS.App.Services;

public interface IDialogService
{
    bool Confirm(
        string title,
        string message,
        string? details = null,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        OptimizationRiskLevel riskLevel = OptimizationRiskLevel.Medium,
        bool isDestructive = false);

    string? PickExecutableFile(string title = "Select executable");
    string? PickSaveReportPath(string defaultFileName, string filter);
}

public sealed class DialogService : IDialogService
{
    public bool Confirm(
        string title,
        string message,
        string? details = null,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        OptimizationRiskLevel riskLevel = OptimizationRiskLevel.Medium,
        bool isDestructive = false)
    {
        var owner = Application.Current?.MainWindow;
        var dialog = new ConfirmDialog(title, message, details, confirmLabel, cancelLabel, riskLevel, isDestructive)
        {
            Owner = owner is { IsLoaded: true, IsVisible: true } ? owner : null
        };
        return dialog.ShowDialog() == true;
    }

    public string? PickExecutableFile(string title = "Select executable")
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = title,
            Filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true,
            DereferenceLinks = true
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickSaveReportPath(string defaultFileName, string filter)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export SleepOS system report",
            FileName = defaultFileName,
            Filter = filter
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
