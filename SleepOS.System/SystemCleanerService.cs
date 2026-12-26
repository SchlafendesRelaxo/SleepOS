using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SleepOS.Core;

namespace SleepOS.WindowsSystem;

public interface ISystemCleanerService
{
    Task<IReadOnlyList<CleanupCategoryPreview>> ScanCategoriesAsync(int tempMinAgeDays = 30, CancellationToken cancellationToken = default);
    Task<CleanupSummary> CleanSelectedFilesAsync(IEnumerable<CleanupFileEntry> files, CancellationToken cancellationToken = default);
    RecycleBinStatus QueryRecycleBin();
    bool EmptyRecycleBin();
    IReadOnlyList<DriveStatusInfo> GetDrives();
}

[SupportedOSPlatform("windows")]
public sealed class SystemCleanerService : ISystemCleanerService
{
    private const uint SherbNoConfirmation = 0x00000001;
    private const uint SherbNoProgressUi = 0x00000002;
    private const uint SherbNoSound = 0x00000004;

    public Task<IReadOnlyList<CleanupCategoryPreview>> ScanCategoriesAsync(int tempMinAgeDays = 30, CancellationToken cancellationToken = default)
    {
        var clampedAge = Math.Clamp(tempMinAgeDays, 1, 365);
        return Task.Run<IReadOnlyList<CleanupCategoryPreview>>(() =>
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var previews = new List<CleanupCategoryPreview>
            {
                ScanDirectoryCategory(
                    CleanupCategoryKind.UserTemp,
                    "Local Temporary Files",
                    $"Files in %LOCALAPPDATA%\\Temp untouched for at least {clampedAge} days.",
                    "Documents, Downloads, Desktop, and Windows system folders are never touched.",
                    [Path.Combine(localAppData, "Temp")],
                    TimeSpan.FromDays(clampedAge),
                    isDefaultSelected: true,
                    requiresConsent: false,
                    isAnalysisOnly: false,
                    fileFilter: null,
                    cancellationToken),

                ScanDirectoryCategory(
                    CleanupCategoryKind.WindowsErrorReports,
                    "Windows Crash & Error Reports",
                    "Archived WER crash reports and local CrashDumps.",
                    "Safe to delete unless you are actively debugging a recent application crash.",
                    [
                        Path.Combine(localAppData, "CrashDumps"),
                        Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportArchive"),
                        Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportQueue")
                    ],
                    TimeSpan.FromDays(7),
                    isDefaultSelected: true,
                    requiresConsent: false,
                    isAnalysisOnly: false,
                    fileFilter: null,
                    cancellationToken),

                ScanDirectoryCategory(
                    CleanupCategoryKind.ShaderCache,
                    "DirectX & GPU Shader Cache",
                    "Compiled D3D/NVIDIA/AMD shader caches.",
                    "Games may briefly re-compile shaders on next launch. Only select if troubleshooting or low on space.",
                    [
                        Path.Combine(localAppData, "D3DSCache"),
                        Path.Combine(localAppData, "NVIDIA", "DXCache"),
                        Path.Combine(localAppData, "AMD", "DxCache")
                    ],
                    TimeSpan.FromDays(14),
                    isDefaultSelected: false,
                    requiresConsent: true,
                    isAnalysisOnly: false,
                    fileFilter: null,
                    cancellationToken),

                ScanDirectoryCategory(
                    CleanupCategoryKind.ThumbnailCache,
                    "Windows Thumbnail Cache",
                    "Explorer thumbcache_*.db files.",
                    "Windows regenerates thumbnails automatically as folders are viewed.",
                    [Path.Combine(localAppData, "Microsoft", "Windows", "Explorer")],
                    TimeSpan.FromDays(14),
                    isDefaultSelected: false,
                    requiresConsent: true,
                    isAnalysisOnly: false,
                    fileFilter: name => name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) &&
                                        name.EndsWith(".db", StringComparison.OrdinalIgnoreCase),
                    cancellationToken),

                ScanBrowserCaches(localAppData, cancellationToken),
                BuildRecycleBinPreview()
            };

            return previews;
        }, cancellationToken);
    }

    public Task<CleanupSummary> CleanSelectedFilesAsync(IEnumerable<CleanupFileEntry> files, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var allowedRoots = GetAllowedCleanupRoots();
            long deletedBytes = 0;
            var deletedCount = 0;
            var skipped = 0;

            foreach (var entry in files.DistinctBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Category is CleanupCategoryKind.BrowserCacheAnalysis or CleanupCategoryKind.RecycleBin)
                {
                    skipped++;
                    continue;
                }

                try
                {
                    if (!CleanupPathSafety.IsPathInsideAllowedRoot(entry.FilePath, allowedRoots) ||
                        !File.Exists(entry.FilePath))
                    {
                        skipped++;
                        continue;
                    }

                    var matchedRoot = allowedRoots.First(r =>
                        CleanupPathSafety.IsPathInsideAllowedRoot(entry.FilePath, [r]));
                    if (TemporaryFilesCleanupService.HasReparsePointInChain(entry.FilePath, matchedRoot))
                    {
                        skipped++;
                        continue;
                    }

                    var info = new FileInfo(entry.FilePath);
                    var len = info.Length;
                    File.Delete(entry.FilePath);
                    deletedBytes += len;
                    deletedCount++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped++;
                }
            }

            return new CleanupSummary(deletedBytes, deletedCount, skipped);
        }, cancellationToken);
    }

    public RecycleBinStatus QueryRecycleBin()
    {
        try
        {
            var info = new ShQueryRbInfo { cbSize = (uint)Marshal.SizeOf<ShQueryRbInfo>() };
            var hr = SHQueryRecycleBinW(null, ref info);
            if (hr != 0)
            {
                return new RecycleBinStatus(0, 0, false, $"Windows returned HRESULT 0x{hr:X8}");
            }

            return new RecycleBinStatus(info.i64Size, info.i64NumItems, true);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return new RecycleBinStatus(0, 0, false, ex.Message);
        }
    }

    public bool EmptyRecycleBin()
    {
        try
        {
            var hr = SHEmptyRecycleBinW(IntPtr.Zero, null, SherbNoConfirmation | SherbNoProgressUi | SherbNoSound);
            // S_OK (0) or E_UNEXPECTED when already empty on some builds
            return hr == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    public IReadOnlyList<DriveStatusInfo> GetDrives()
    {
        var list = new List<DriveStatusInfo>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable) || d.TotalSize <= 0)
                    {
                        continue;
                    }

                    list.Add(new DriveStatusInfo(
                        d.Name,
                        string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel,
                        d.DriveFormat,
                        d.DriveType.ToString(),
                        d.TotalSize,
                        d.AvailableFreeSpace));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip inaccessible drive.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignored.
        }

        return list;
    }

    private CleanupCategoryPreview BuildRecycleBinPreview()
    {
        var status = QueryRecycleBin();
        return new CleanupCategoryPreview
        {
            Category = CleanupCategoryKind.RecycleBin,
            Title = "Windows Recycle Bin",
            Description = status.IsAvailable
                ? $"{status.ItemCount:N0} item(s) waiting in Recycle Bin."
                : "Recycle Bin status unavailable.",
            SafetyNote = "Emptying the Recycle Bin permanently removes deleted items and requires explicit confirmation.",
            IsSelected = false,
            RequiresExplicitConsent = true,
            IsAnalysisOnly = false,
            TotalBytes = status.SizeBytes,
            FileCount = (int)Math.Min(status.ItemCount, int.MaxValue),
            Warnings = status.Warning is null ? Array.Empty<string>() : [status.Warning]
        };
    }

    private static CleanupCategoryPreview ScanBrowserCaches(string localAppData, CancellationToken cancellationToken)
    {
        var cacheDirs = new[]
        {
            Path.Combine(localAppData, "Google", "Chrome", "User Data", "Default", "Cache"),
            Path.Combine(localAppData, "Microsoft", "Edge", "User Data", "Default", "Cache"),
            Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data", "Default", "Cache")
        };

        var result = ScanDirectoryCategory(
            CleanupCategoryKind.BrowserCacheAnalysis,
            "Browser Cache Analysis (Read-Only)",
            "Measures Chrome/Edge/Brave cache size without modifying profiles, cookies, or logins.",
            "Analysis only — SleepOS never deletes browser profiles, passwords, or session data.",
            cacheDirs,
            TimeSpan.Zero,
            isDefaultSelected: false,
            requiresConsent: true,
            isAnalysisOnly: true,
            fileFilter: null,
            cancellationToken);

        return result;
    }

    private static CleanupCategoryPreview ScanDirectoryCategory(
        CleanupCategoryKind kind,
        string title,
        string description,
        string safetyNote,
        IEnumerable<string> roots,
        TimeSpan minAge,
        bool isDefaultSelected,
        bool requiresConsent,
        bool isAnalysisOnly,
        Func<string, bool>? fileFilter,
        CancellationToken cancellationToken)
    {
        var entries = new List<CleanupFileEntry>();
        var warnings = new List<string>();
        var skipped = 0;
        long totalBytes = 0;
        var cutoff = minAge <= TimeSpan.Zero ? DateTime.MaxValue : DateTime.UtcNow - minAge;

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;

            try
            {
                if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                {
                    warnings.Add($"Skipped reparse point root: {root}");
                    skipped++;
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
                continue;
            }

            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                IEnumerable<string> items;
                try
                {
                    items = Directory.EnumerateFileSystemEntries(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped++;
                    continue;
                }

                foreach (var item in items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var attrs = File.GetAttributes(item);
                        if ((attrs & FileAttributes.ReparsePoint) != 0)
                        {
                            skipped++;
                            continue;
                        }

                        if ((attrs & FileAttributes.Directory) != 0)
                        {
                            stack.Push(item);
                            continue;
                        }

                        var name = Path.GetFileName(item);
                        if (fileFilter is not null && !fileFilter(name))
                        {
                            continue;
                        }

                        var info = new FileInfo(item);
                        if (minAge > TimeSpan.Zero && info.LastWriteTimeUtc >= cutoff)
                        {
                            continue;
                        }

                        totalBytes += info.Length;
                        entries.Add(new CleanupFileEntry(
                            item,
                            name,
                            info.Length,
                            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                            kind));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        skipped++;
                    }
                }
            }
        }

        return new CleanupCategoryPreview
        {
            Category = kind,
            Title = title,
            Description = description,
            SafetyNote = safetyNote,
            IsSelected = isDefaultSelected && entries.Count > 0,
            RequiresExplicitConsent = requiresConsent,
            IsAnalysisOnly = isAnalysisOnly,
            TotalBytes = totalBytes,
            FileCount = entries.Count,
            SkippedItems = skipped,
            SampleFiles = entries.OrderByDescending(e => e.SizeBytes).Take(150).ToArray(),
            Warnings = warnings
        };
    }

    private static string[] GetAllowedCleanupRoots()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return
        [
            Path.Combine(localAppData, "Temp"),
            Path.Combine(localAppData, "CrashDumps"),
            Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportArchive"),
            Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportQueue"),
            Path.Combine(localAppData, "D3DSCache"),
            Path.Combine(localAppData, "NVIDIA", "DXCache"),
            Path.Combine(localAppData, "AMD", "DxCache"),
            Path.Combine(localAppData, "Microsoft", "Windows", "Explorer")
        ];
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? pszRootPath, ref ShQueryRbInfo pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public uint cbSize;
        public long i64Size;
        public long i64NumItems;
    }
}
