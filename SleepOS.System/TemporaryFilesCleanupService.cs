namespace SleepOS.WindowsSystem;

public sealed record CleanupSummary(long Bytes, int Files, int SkippedItems);

public interface ITemporaryFilesCleanupService
{
    CleanupSummary Scan();
    CleanupSummary Clean();
}

public static class CleanupPathSafety
{
    public static bool IsPathInsideAllowedRoot(string candidatePath, IEnumerable<string> allowedRoots)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        string fullCandidate;
        try
        {
            fullCandidate = Path.GetFullPath(candidatePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        foreach (var root in allowedRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            string fullRoot;
            try
            {
                fullRoot = Path.GetFullPath(root)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsProtectedSystemOrRootDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return true;
        }

        var full = Path.GetFullPath(directoryPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full)?
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var profileDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var docsDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return string.Equals(full, windowsDir, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(full, profileDir, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(full, docsDir, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class TemporaryFilesCleanupService : ITemporaryFilesCleanupService
{
    private readonly int _minimumAgeDays;
    private readonly string _temporaryDirectory;

    public TemporaryFilesCleanupService()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp"), 30)
    {
    }

    public TemporaryFilesCleanupService(string temporaryDirectory, int minimumAgeDays = 30)
    {
        var resolved = Path.GetFullPath(temporaryDirectory);
        if (CleanupPathSafety.IsProtectedSystemOrRootDirectory(resolved))
        {
            throw new ArgumentException("Temporary cleanup cannot target a drive root or user/system root directory.", nameof(temporaryDirectory));
        }

        _temporaryDirectory = resolved;
        _minimumAgeDays = Math.Clamp(minimumAgeDays, 1, 365);
    }

    public CleanupSummary Scan()
    {
        var (files, skippedItems) = FindCandidates();
        return new CleanupSummary(files.Sum(file => file.Bytes), files.Count, skippedItems);
    }

    public CleanupSummary Clean()
    {
        var (files, skippedItems) = FindCandidates();
        long deletedBytes = 0;
        var deletedFiles = 0;
        var cutoff = DateTime.UtcNow - TimeSpan.FromDays(_minimumAgeDays);

        foreach (var file in files)
        {
            try
            {
                if (!CleanupPathSafety.IsPathInsideAllowedRoot(file.Path, [_temporaryDirectory]) ||
                    !File.Exists(file.Path) ||
                    HasReparsePointInChain(file.Path, _temporaryDirectory))
                {
                    skippedItems++;
                    continue;
                }

                var info = new FileInfo(file.Path);
                if (info.LastWriteTimeUtc >= cutoff)
                {
                    skippedItems++;
                    continue;
                }

                File.Delete(file.Path);
                deletedBytes += file.Bytes;
                deletedFiles++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skippedItems++;
            }
        }

        return new CleanupSummary(deletedBytes, deletedFiles, skippedItems);
    }

    private (List<CandidateFile> Files, int SkippedItems) FindCandidates()
    {
        var files = new List<CandidateFile>();
        var skippedItems = 0;
        if (!Directory.Exists(_temporaryDirectory))
        {
            return (files, skippedItems);
        }

        try
        {
            if ((File.GetAttributes(_temporaryDirectory) & FileAttributes.ReparsePoint) != 0)
            {
                return (files, 1);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (files, 1);
        }

        var cutoff = DateTime.UtcNow - TimeSpan.FromDays(_minimumAgeDays);
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(_temporaryDirectory);

        while (pendingDirectories.Count > 0)
        {
            var currentDirectory = pendingDirectories.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(currentDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skippedItems++;
                continue;
            }

            foreach (var entry in entries)
            {
                try
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        skippedItems++;
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pendingDirectories.Push(entry);
                        continue;
                    }

                    var fileInfo = new FileInfo(entry);
                    if (fileInfo.LastWriteTimeUtc < cutoff)
                    {
                        files.Add(new CandidateFile(entry, fileInfo.Length));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skippedItems++;
                }
            }
        }

        return (files, skippedItems);
    }

    internal static bool HasReparsePointInChain(string filePath, string stopRoot)
    {
        var fullRoot = Path.GetFullPath(stopRoot).TrimEnd(Path.DirectorySeparatorChar);
        var current = Path.GetFullPath(filePath);
        while (!string.IsNullOrEmpty(current) && current.Length >= fullRoot.Length)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }

            if (string.Equals(current.TrimEnd(Path.DirectorySeparatorChar), fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }

        return false;
    }

    private sealed record CandidateFile(string Path, long Bytes);
}
