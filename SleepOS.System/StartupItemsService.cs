using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;
using SleepOS.Core;

namespace SleepOS.WindowsSystem;

public static class StartupApprovalHelper
{
    public static bool IsEnabled(byte[]? approvalData)
    {
        if (approvalData is null || approvalData.Length == 0)
        {
            return true;
        }

        // Windows Task Manager / Explorer StartupApproved format:
        // Byte 0: 0x02 or 0x06 => Enabled; odd values (0x01, 0x03, 0x07) => Disabled.
        return (approvalData[0] & 0x01) == 0;
    }

    public static byte[] BuildApprovedValue(bool enabled, DateTimeOffset utcNow)
    {
        var bytes = new byte[12];
        bytes[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
        {
            var fileTime = BitConverter.GetBytes(utcNow.ToFileTime());
            Array.Copy(fileTime, 0, bytes, 4, 8);
        }

        return bytes;
    }
}

public interface IStartupItemsService
{
    IReadOnlyList<StartupItemInfo> GetStartupItems();
    (bool Success, string Message) SetItemEnabled(StartupItemInfo item, bool enabled);
}

[SupportedOSPlatform("windows")]
public sealed class StartupItemsService : IStartupItemsService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedFolderPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public IReadOnlyList<StartupItemInfo> GetStartupItems()
    {
        var items = new List<StartupItemInfo>();
        ReadRegistryRunKey(Registry.CurrentUser, StartupItemScope.CurrentUserRegistry, "Current User (Registry)", canModify: true, items);
        ReadRegistryRunKey(Registry.LocalMachine, StartupItemScope.LocalMachineRegistry, "All Users (Registry)", canModify: false, items);
        ReadStartupFolder(Environment.SpecialFolder.Startup, StartupItemScope.CurrentUserFolder, "Current User (Startup Folder)", canModify: true, items);
        ReadStartupFolder(Environment.SpecialFolder.CommonStartup, StartupItemScope.CommonFolder, "All Users (Startup Folder)", canModify: false, items);

        return items
            .OrderByDescending(i => i.CanModify)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public (bool Success, string Message) SetItemEnabled(StartupItemInfo item, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.CanModify)
        {
            return (false, string.IsNullOrWhiteSpace(item.ReadOnlyReason)
                ? "This machine-wide startup entry requires administrator elevation in Windows Task Manager."
                : item.ReadOnlyReason);
        }

        var approvedSubKey = item.Scope == StartupItemScope.CurrentUserRegistry
            ? ApprovedRunPath
            : ApprovedFolderPath;

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(approvedSubKey, writable: true);
            if (key is null)
            {
                return (false, "Windows could not open the StartupApproved registry key.");
            }

            var value = StartupApprovalHelper.BuildApprovedValue(enabled, DateTimeOffset.UtcNow);
            key.SetValue(item.Id, value, RegistryValueKind.Binary);
            item.IsEnabled = enabled;
            return (true, $"{item.Name} {(enabled ? "enabled" : "disabled")} for Windows sign-in (reversible).");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return (false, $"Could not update startup state for {item.Name}: {ex.Message}");
        }
    }

    private static void ReadRegistryRunKey(
        RegistryKey hive,
        StartupItemScope scope,
        string scopeLabel,
        bool canModify,
        ICollection<StartupItemInfo> items)
    {
        try
        {
            using var runKey = hive.OpenSubKey(RunKeyPath, writable: false);
            if (runKey is null) return;

            using var approvedKey = hive.OpenSubKey(ApprovedRunPath, writable: false);
            foreach (var name in runKey.GetValueNames())
            {
                if (runKey.GetValue(name) is not string command || string.IsNullOrWhiteSpace(command))
                {
                    continue;
                }

                var exePath = ExtractExecutablePath(command);
                var approvedBytes = approvedKey?.GetValue(name) as byte[];
                var isEnabled = StartupApprovalHelper.IsEnabled(approvedBytes);

                items.Add(new StartupItemInfo
                {
                    Id = name,
                    Name = name,
                    Command = command,
                    ExecutablePath = exePath,
                    Publisher = ReadPublisher(exePath),
                    Scope = scope,
                    ScopeLabel = scopeLabel,
                    ImpactEstimate = EstimateImpact(exePath),
                    IsEnabled = isEnabled,
                    CanModify = canModify,
                    ReadOnlyReason = canModify ? string.Empty : "Machine-wide HKLM entry (manage via Windows Task Manager)."
                });
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            // Skip inaccessible registry key.
        }
    }

    private static void ReadStartupFolder(
        Environment.SpecialFolder folder,
        StartupItemScope scope,
        string scopeLabel,
        bool canModify,
        ICollection<StartupItemInfo> items)
    {
        var path = Environment.GetFolderPath(folder);
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;

        try
        {
            var hive = scope == StartupItemScope.CurrentUserFolder ? Registry.CurrentUser : Registry.LocalMachine;
            using var approvedKey = hive.OpenSubKey(ApprovedFolderPath, writable: false);

            foreach (var file in Directory.EnumerateFiles(path))
            {
                var fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                var approvedBytes = approvedKey?.GetValue(fileName) as byte[];
                items.Add(new StartupItemInfo
                {
                    Id = fileName,
                    Name = Path.GetFileNameWithoutExtension(fileName),
                    Command = file,
                    ExecutablePath = file,
                    Publisher = "Startup Folder Item",
                    Scope = scope,
                    ScopeLabel = scopeLabel,
                    ImpactEstimate = "Medium",
                    IsEnabled = StartupApprovalHelper.IsEnabled(approvedBytes),
                    CanModify = canModify,
                    ReadOnlyReason = canModify ? string.Empty : "All-users Startup folder item."
                });
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            // Skip inaccessible folder.
        }
    }

    private static string ExtractExecutablePath(string command)
    {
        var trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            var end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed[1..end] : trimmed.Trim('"');
        }

        var exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeIdx >= 0 ? trimmed[..(exeIdx + 4)] : trimmed.Split(' ')[0];
    }

    private static string ReadPublisher(string exePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.CompanyName))
                {
                    return info.CompanyName;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore metadata read errors.
        }

        return "Not listed";
    }

    private static string EstimateImpact(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return "Unknown";
        var lower = exePath.ToLowerInvariant();
        if (lower.Contains("steam") || lower.Contains("discord") || lower.Contains("epic") || lower.Contains("teams"))
        {
            return "High";
        }

        return "Low / Medium";
    }
}
