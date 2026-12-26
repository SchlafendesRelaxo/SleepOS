using System.Text.Json;
using SleepOS.Core;

namespace SleepOS.Settings;

public interface IAppSettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
    string? LastLoadWarning { get; }
}

public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly string _backupPath;
    private readonly object _ioLock = new();

    public JsonAppSettingsStore(string? filePath = null)
    {
        var rawPath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SleepOS",
            "settings.json");
        _filePath = Path.GetFullPath(rawPath);
        _backupPath = _filePath + ".bak";
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    public string? LastLoadWarning { get; private set; }

    public AppSettings Load()
    {
        lock (_ioLock)
        {
            LastLoadWarning = null;
            if (!File.Exists(_filePath))
            {
                return new AppSettings();
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new AppSettings();
                }

                var settings = JsonSerializer.Deserialize<AppSettings>(json, ReadOptions) ?? new AppSettings();
                NormalizeSettings(settings);
                return settings;
            }
            catch (JsonException ex)
            {
                BackupCorruptFile(_filePath);
                LastLoadWarning = $"Settings file was corrupted and backed up ({ex.Message}).";
                return TryLoadBackup() ?? new AppSettings();
            }
            catch (IOException ex)
            {
                LastLoadWarning = $"Could not read settings file: {ex.Message}";
                return TryLoadBackup() ?? new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        NormalizeSettings(settings);

        lock (_ioLock)
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(settings, WriteOptions);
            var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";

            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(_filePath))
                {
                    File.Replace(tempPath, _filePath, _backupPath, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, _filePath, overwrite: true);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
                }
            }
        }
    }

    private AppSettings? TryLoadBackup()
    {
        if (!File.Exists(_backupPath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(_backupPath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            var settings = JsonSerializer.Deserialize<AppSettings>(json, ReadOptions);
            if (settings is not null)
            {
                NormalizeSettings(settings);
            }

            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void BackupCorruptFile(string filePath)
    {
        try
        {
            var corruptPath = $"{filePath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}.bak";
            File.Copy(filePath, corruptPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort backup.
        }
    }

    private static void NormalizeSettings(AppSettings settings)
    {
        settings.SchemaVersion = Math.Max(2, settings.SchemaVersion);
        settings.CleanupTempMinAgeDays = Math.Clamp(settings.CleanupTempMinAgeDays, 1, 365);
        settings.StartupDelaySeconds = Math.Clamp(settings.StartupDelaySeconds, 0, 300);
        settings.ManagedApplications ??= [];
        settings.GameProfiles ??= [];
        settings.BenchmarkHistory ??= [];
        settings.GameSessionHistory ??= [];
    }
}

public interface IOperationHistoryStore
{
    IReadOnlyList<OperationHistoryEntry> LoadEntries();
    void Record(OperationHistoryEntry entry);
    void MarkRolledBack(string rollbackKey);
    void Clear();
}

public sealed class JsonOperationHistoryStore : IOperationHistoryStore
{
    private const int MaxEntries = 400;
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly object _ioLock = new();

    public JsonOperationHistoryStore(string? filePath = null)
    {
        var rawPath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SleepOS",
            "history.json");
        _filePath = Path.GetFullPath(rawPath);
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    public IReadOnlyList<OperationHistoryEntry> LoadEntries()
    {
        lock (_ioLock)
        {
            if (!File.Exists(_filePath))
            {
                return Array.Empty<OperationHistoryEntry>();
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return Array.Empty<OperationHistoryEntry>();
                }

                return JsonSerializer.Deserialize<List<OperationHistoryEntry>>(json) ?? [];
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                return Array.Empty<OperationHistoryEntry>();
            }
        }
    }

    public void Record(OperationHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_ioLock)
        {
            var list = LoadEntries().ToList();
            list.Insert(0, entry);
            if (list.Count > MaxEntries)
            {
                list = list.Take(MaxEntries).ToList();
            }

            SaveList(list);
        }
    }

    public void MarkRolledBack(string rollbackKey)
    {
        if (string.IsNullOrWhiteSpace(rollbackKey))
        {
            return;
        }

        lock (_ioLock)
        {
            var list = LoadEntries().ToList();
            var changed = false;
            foreach (var item in list.Where(e => string.Equals(e.RollbackKey, rollbackKey, StringComparison.OrdinalIgnoreCase) && !e.IsRolledBack))
            {
                item.IsRolledBack = true;
                changed = true;
            }

            if (changed)
            {
                SaveList(list);
            }
        }
    }

    public void Clear()
    {
        lock (_ioLock)
        {
            SaveList([]);
        }
    }

    private void SaveList(List<OperationHistoryEntry> entries)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(entries, WriteOptions));
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
        }
    }
}
