using SleepOS.Core;

namespace SleepOS.Games;

public sealed record GameSessionUpdateResult(
    IReadOnlyList<GameSessionRecord> StartedSessions,
    IReadOnlyList<GameSessionRecord> EndedSessions,
    IReadOnlyList<GameSessionRecord> ActiveSessions);

public sealed class GameSessionTracker
{
    private readonly object _sync = new();
    private readonly Dictionary<string, GameSessionRecord> _active = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<GameSessionRecord> ActiveSessions
    {
        get
        {
            lock (_sync)
            {
                return _active.Values
                    .OrderBy(record => record.StartedAt)
                    .Select(CloneRecord)
                    .ToArray();
            }
        }
    }

    public GameSessionUpdateResult StartOrUpdateSessions(
        IReadOnlyList<GameSession> runningGames,
        DateTimeOffset? timestamp = null,
        PerformanceBenchmarkRecord? currentSnapshot = null,
        string? appliedActionsSummary = null)
    {
        ArgumentNullException.ThrowIfNull(runningGames);

        var now = timestamp ?? DateTimeOffset.Now;
        var started = new List<GameSessionRecord>();
        var ended = new List<GameSessionRecord>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        lock (_sync)
        {
            foreach (var game in runningGames)
            {
                if (!IsTrackableRunningGame(game))
                {
                    continue;
                }

                var key = BuildSessionKey(game);
                if (key.Length == 0 || !seenKeys.Add(key))
                {
                    continue;
                }

                var gameName = !string.IsNullOrWhiteSpace(game.DisplayName)
                    ? game.DisplayName.Trim()
                    : game.Name.Trim();
                var performanceMode = string.IsNullOrWhiteSpace(game.PerformanceMode)
                    ? "Gaming"
                    : game.PerformanceMode.Trim();

                if (_active.TryGetValue(key, out var existing))
                {
                    existing.DurationSeconds = Math.Max(0, (now - existing.StartedAt).TotalSeconds);
                    if (string.IsNullOrWhiteSpace(existing.ExecutablePath) && !string.IsNullOrWhiteSpace(game.Path))
                    {
                        existing.ExecutablePath = game.Path;
                    }

                    if (!string.IsNullOrWhiteSpace(appliedActionsSummary))
                    {
                        existing.AppliedActionsSummary = appliedActionsSummary.Trim();
                    }
                }
                else
                {
                    var record = new GameSessionRecord
                    {
                        GameName = gameName,
                        ExecutablePath = game.Path ?? string.Empty,
                        PerformanceMode = performanceMode,
                        StartedAt = now,
                        EndedAt = null,
                        DurationSeconds = 0,
                        BeforeSnapshot = currentSnapshot,
                        AfterSnapshot = null,
                        AppliedActionsSummary = appliedActionsSummary?.Trim() ?? string.Empty
                    };

                    _active[key] = record;
                    started.Add(CloneRecord(record));
                }
            }

            foreach (var (key, record) in _active.ToArray())
            {
                if (seenKeys.Contains(key))
                {
                    continue;
                }

                record.EndedAt = now;
                record.DurationSeconds = Math.Max(0, (now - record.StartedAt).TotalSeconds);
                record.AfterSnapshot = currentSnapshot;
                _active.Remove(key);
                ended.Add(CloneRecord(record));
            }

            var activeSnapshot = _active.Values
                .OrderBy(record => record.StartedAt)
                .Select(CloneRecord)
                .ToArray();

            return new GameSessionUpdateResult(started, ended, activeSnapshot);
        }
    }

    public IReadOnlyList<GameSessionRecord> EndAllSessions(
        DateTimeOffset? timestamp = null,
        PerformanceBenchmarkRecord? afterSnapshot = null)
    {
        var now = timestamp ?? DateTimeOffset.Now;
        lock (_sync)
        {
            var ended = new List<GameSessionRecord>(_active.Count);
            foreach (var record in _active.Values.OrderBy(entry => entry.StartedAt))
            {
                record.EndedAt = now;
                record.DurationSeconds = Math.Max(0, (now - record.StartedAt).TotalSeconds);
                record.AfterSnapshot = afterSnapshot;
                ended.Add(CloneRecord(record));
            }

            _active.Clear();
            return ended;
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _active.Clear();
        }
    }

    private static bool IsTrackableRunningGame(GameSession? game)
    {
        if (game is null)
        {
            return false;
        }

        if (!string.Equals(game.Status, "Running", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var name = !string.IsNullOrWhiteSpace(game.DisplayName) ? game.DisplayName : game.Name;
        return !string.IsNullOrWhiteSpace(name) &&
               !string.Equals(name.Trim(), "No active game detected", StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(name.Trim(), "No known game process detected", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildSessionKey(GameSession game)
    {
        var normalizedPath = GameService.NormalizePathForComparison(game.Path);
        if (normalizedPath.Length > 0)
        {
            return normalizedPath;
        }

        var name = !string.IsNullOrWhiteSpace(game.Name) ? game.Name : game.DisplayName;
        return GameService.NormalizeProcessName(name);
    }

    private static GameSessionRecord CloneRecord(GameSessionRecord source) => new()
    {
        GameName = source.GameName,
        ExecutablePath = source.ExecutablePath,
        PerformanceMode = source.PerformanceMode,
        StartedAt = source.StartedAt,
        EndedAt = source.EndedAt,
        DurationSeconds = source.DurationSeconds,
        BeforeSnapshot = source.BeforeSnapshot,
        AfterSnapshot = source.AfterSnapshot,
        AppliedActionsSummary = source.AppliedActionsSummary
    };
}
