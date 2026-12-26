using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using SleepOS.Core;

namespace SleepOS.WindowsSystem;

public interface IWindowsSystemService
{
    string GetActivePowerProfile();
    Guid? GetActivePowerSchemeGuid();
    IReadOnlyList<PowerSchemeInfo> GetPowerSchemes();
    bool SetPowerProfile(string profileName);
    bool SetPowerSchemeByGuid(Guid schemeGuid);
    IReadOnlyList<string> GetNetworkAdapters();
    void ClearDnsCache();
    void RestartExplorer();
    void OpenWindowsUpdateSettings();
    void OpenWindowsStorageSettings();
    void OpenWindowsPowerSettings();
    void OpenWindowsTaskManager();
    void OpenWindowsStartupSettings();
    void OpenWindowsDeviceManager();
    void OpenWindowsDiskCleanup();
    void OpenWindowsNetworkSettings();
    void OpenWindowsSystemInfo();
    void OpenWindowsDefenderSettings();
    void OpenWindowsDisplaySettings();
}

public static class PowerProfileFormatter
{
    public static readonly Guid BalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid PowerSaverGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid UltimatePerformanceGuid = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    public static string FormatActiveProfile(string output)
    {
        var match = Regex.Match(
            output,
            @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        if (!Guid.TryParse(match.Value, out var schemeId))
        {
            return "Unavailable";
        }

        return FormatSchemeGuid(schemeId);
    }

    public static string FormatSchemeGuid(Guid schemeId, string? friendlyName = null)
    {
        return schemeId.ToString("D").ToLowerInvariant() switch
        {
            "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "High performance",
            "381b4222-f694-41f0-9685-ff5bb260df2e" => "Balanced",
            "a1841308-3541-4fab-bc81-f71556f20b4a" => "Power saver",
            "e9a42b02-d5df-448d-aa00-03f14749eb61" => "Ultimate Performance",
            _ => string.IsNullOrWhiteSpace(friendlyName) ? "Other Windows plan" : friendlyName.Trim()
        };
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsSystemService : IWindowsSystemService
{
    private const uint AccessScheme = 16;
    private const uint ErrorMoreData = 234;
    private const uint ErrorNoMoreItems = 259;

    public string GetActivePowerProfile()
    {
        var activeGuid = GetActivePowerSchemeGuid();
        if (activeGuid is not { } guid)
        {
            return "Unavailable";
        }

        var friendly = ReadPowerSchemeString(guid, isDescription: false);
        return PowerProfileFormatter.FormatSchemeGuid(guid, friendly);
    }

    public Guid? GetActivePowerSchemeGuid()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var activeGuidPtr) == 0 && activeGuidPtr != IntPtr.Zero)
            {
                try
                {
                    return Marshal.PtrToStructure<Guid>(activeGuidPtr);
                }
                finally
                {
                    LocalFree(activeGuidPtr);
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Fall through to powercfg.exe fallback.
        }

        try
        {
            var result = RunSystemCommand("powercfg.exe", "/getactivescheme");
            var match = Regex.Match(result.Output, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
            return Guid.TryParse(match.Value, out var parsed) ? parsed : null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    public IReadOnlyList<PowerSchemeInfo> GetPowerSchemes()
    {
        var schemes = new List<PowerSchemeInfo>();
        var activeGuid = GetActivePowerSchemeGuid();

        try
        {
            uint index = 0;
            uint bufferSize = (uint)Marshal.SizeOf<Guid>();
            var buffer = Marshal.AllocHGlobal((int)bufferSize);
            try
            {
                while (true)
                {
                    var size = bufferSize;
                    var status = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buffer, ref size);
                    if (status == ErrorNoMoreItems)
                    {
                        break;
                    }

                    if (status != 0)
                    {
                        break;
                    }

                    var guid = Marshal.PtrToStructure<Guid>(buffer);
                    var friendly = ReadPowerSchemeString(guid, isDescription: false);
                    var description = ReadPowerSchemeString(guid, isDescription: true);
                    var displayName = PowerProfileFormatter.FormatSchemeGuid(guid, friendly);

                    schemes.Add(new PowerSchemeInfo(
                        guid,
                        displayName,
                        description ?? string.Empty,
                        activeGuid == guid));
                    index++;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Ignored; empty list triggers fallback below.
        }

        return schemes;
    }

    public bool SetPowerProfile(string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName))
        {
            return false;
        }

        var normalized = profileName.Trim();
        Guid? targetGuid = normalized switch
        {
            "Balanced" or "Custom" => PowerProfileFormatter.BalancedGuid,
            "High performance" or "Gaming" or "Performance" or "Extreme Gaming" => PowerProfileFormatter.HighPerformanceGuid,
            "Power saver" or "Battery Saver" => PowerProfileFormatter.PowerSaverGuid,
            "Ultimate Performance" => PowerProfileFormatter.UltimatePerformanceGuid,
            _ => null
        };

        if (targetGuid is null)
        {
            var matching = GetPowerSchemes().FirstOrDefault(s =>
                string.Equals(s.Name, normalized, StringComparison.OrdinalIgnoreCase));
            targetGuid = matching?.SchemeGuid;
        }

        return targetGuid is { } guid && SetPowerSchemeByGuid(guid);
    }

    public bool SetPowerSchemeByGuid(Guid schemeGuid)
    {
        try
        {
            if (PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid) == 0)
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Fallback to powercfg.exe below.
        }

        try
        {
            return RunSystemCommand("powercfg.exe", $"/setactive {schemeGuid:D}").ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    public IReadOnlyList<string> GetNetworkAdapters()
    {
        var adapters = new List<string>();
        using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_NetworkAdapter WHERE NetEnabled = TRUE");
        using var results = searcher.Get();
        foreach (ManagementObject item in results)
        {
            using (item)
            {
                if (item["Name"] is string adapter)
                {
                    adapters.Add(adapter);
                }
            }
        }

        return adapters;
    }

    public void ClearDnsCache()
    {
        var result = RunSystemCommand("ipconfig.exe", "/flushdns");
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Output)
                ? "Windows could not clear the DNS cache."
                : result.Output.Trim());
        }
    }

    public void RestartExplorer()
    {
        var currentSessionId = Process.GetCurrentProcess().SessionId;
        foreach (var proc in Process.GetProcessesByName("explorer"))
        {
            using (proc)
            {
                try
                {
                    if (proc.SessionId == currentSessionId)
                    {
                        proc.Kill();
                        proc.WaitForExit(3000);
                    }
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
                {
                    // Continue attempting relaunch if Explorer already exited.
                }
            }
        }

        var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var explorer = Process.Start(new ProcessStartInfo
        {
            FileName = File.Exists(explorerPath) ? explorerPath : "explorer.exe",
            UseShellExecute = true
        });
        if (explorer is null)
        {
            throw new InvalidOperationException("Windows could not restart File Explorer.");
        }
    }

    public void OpenWindowsUpdateSettings() => OpenShellTarget("ms-settings:windowsupdate");
    public void OpenWindowsStorageSettings() => OpenShellTarget("ms-settings:storagesense");
    public void OpenWindowsPowerSettings() => OpenShellTarget("ms-settings:powersleep");
    public void OpenWindowsStartupSettings() => OpenShellTarget("ms-settings:startupapps");
    public void OpenWindowsNetworkSettings() => OpenShellTarget("ms-settings:network");
    public void OpenWindowsDefenderSettings() => OpenShellTarget("windowsdefender:");
    public void OpenWindowsDisplaySettings() => OpenShellTarget("ms-settings:display");
    public void OpenWindowsTaskManager() => OpenSystemTool("taskmgr.exe");
    public void OpenWindowsDeviceManager() => OpenSystemTool("devmgmt.msc", useShellExecute: true);
    public void OpenWindowsDiskCleanup() => OpenSystemTool("cleanmgr.exe");
    public void OpenWindowsSystemInfo() => OpenSystemTool("msinfo32.exe");

    private static void OpenShellTarget(string uri)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = uri,
            UseShellExecute = true
        });
        if (process is null)
        {
            throw new InvalidOperationException($"Windows could not open {uri}.");
        }
    }

    private static void OpenSystemTool(string executableName, bool useShellExecute = false)
    {
        var fullPath = Path.Combine(Environment.SystemDirectory, executableName);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Windows tool '{executableName}' was not found.", fullPath);
        }

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = fullPath,
            UseShellExecute = useShellExecute || executableName.EndsWith(".msc", StringComparison.OrdinalIgnoreCase)
        });
        if (process is null)
        {
            throw new InvalidOperationException($"Windows could not launch {executableName}.");
        }
    }

    private static (int ExitCode, string Output) RunSystemCommand(string systemExecutable, string arguments)
    {
        var fullPath = Path.Combine(Environment.SystemDirectory, systemExecutable);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = File.Exists(fullPath) ? fullPath : systemExecutable,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(15_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new TimeoutException($"{systemExecutable} timed out after 15 seconds.");
        }

        Task.WaitAll([stdoutTask, stderrTask], TimeSpan.FromSeconds(2));
        var output = string.Concat(stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty,
                                   stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty);
        return (process.ExitCode, output);
    }

    private static string? ReadPowerSchemeString(Guid schemeGuid, bool isDescription)
    {
        try
        {
            uint bufferSize = 0;
            var firstStatus = isDescription
                ? PowerReadDescription(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref bufferSize)
                : PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref bufferSize);

            if (bufferSize == 0 || (firstStatus != 0 && firstStatus != ErrorMoreData))
            {
                return null;
            }

            var buffer = Marshal.AllocHGlobal((int)bufferSize);
            try
            {
                var status = isDescription
                    ? PowerReadDescription(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buffer, ref bufferSize)
                    : PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buffer, ref bufferSize);

                if (status != 0)
                {
                    return null;
                }

                return Marshal.PtrToStringUni(buffer)?.TrimEnd('\0').Trim();
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(
        IntPtr rootPowerKey,
        IntPtr schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        uint accessFlags,
        uint index,
        IntPtr buffer,
        ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        IntPtr buffer,
        ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDescription(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        IntPtr buffer,
        ref uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
