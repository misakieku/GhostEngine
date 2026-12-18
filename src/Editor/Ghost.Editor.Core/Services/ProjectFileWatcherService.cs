using Ghost.Core;
using System.Collections.Concurrent;

namespace Ghost.Editor.Core.Services;

public enum WatchedChangeKind : byte
{
    Created = 0,
    Modified = 1,
    Deleted = 2,
    Renamed = 3,
}

public readonly record struct WatchedAssetChange(WatchedChangeKind Kind, string FullPath, string? OldFullPath, bool IsDirectory, bool IsMetaFile);

/// <summary>
/// Watches project asset directories with event coalescing, debouncing, temp-file filtering,
/// and internal self-write suppression to avoid redundant reimports.
/// </summary>
public sealed class ProjectFileWatcherService : IDisposable
{
    private static readonly string[] s_ignoredDirectorySegments = ["obj", "bin", ".git", ".vs", ".ghoststudio"];

    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<string, long> _suppressedUntilUtcTicks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WatchedAssetChange> _pendingChanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _pendingLock = new();
    private readonly Timer _debounceTimer;
    private readonly int _debounceMs;

    private bool _disposed;

    public event Action<IReadOnlyList<WatchedAssetChange>>? BatchReady;
    public event Action? OverflowOccurred;

    public ProjectFileWatcherService(IEnumerable<string> directoriesToWatch, int debounceMs = 250)
    {
        _debounceMs = Math.Max(50, debounceMs);
        _debounceTimer = new Timer(OnDebounceTimerElapsed, null, Timeout.Infinite, Timeout.Infinite);
        UpdateWatchedDirectories(directoriesToWatch);
    }

    public void UpdateWatchedDirectories(IEnumerable<string> directoriesToWatch)
    {
        if (_disposed)
        {
            return;
        }

        ClearWatchers();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawDir in directoriesToWatch)
        {
            if (string.IsNullOrWhiteSpace(rawDir) || !Directory.Exists(rawDir))
            {
                continue;
            }

            var canonical = Path.GetFullPath(rawDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!seen.Add(canonical))
            {
                continue;
            }

            try
            {
                var watcher = new FileSystemWatcher(canonical)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 65536,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };

                watcher.Created += OnWatcherCreated;
                watcher.Changed += OnWatcherChanged;
                watcher.Deleted += OnWatcherDeleted;
                watcher.Renamed += OnWatcherRenamed;
                watcher.Error += OnWatcherError;
                watcher.EnableRaisingEvents = true;

                _watchers.Add(watcher);
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to start FileSystemWatcher on '{canonical}': {ex.Message}");
            }
        }
    }

    public void SuppressPath(string fullPath, int durationMs = 1500)
    {
        if (_disposed || string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        var canonical = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var expiry = DateTime.UtcNow.Ticks + TimeSpan.FromMilliseconds(Math.Max(100, durationMs)).Ticks;
        _suppressedUntilUtcTicks[canonical] = expiry;
        _suppressedUntilUtcTicks[canonical + ".meta"] = expiry;
    }

    public void SuppressPaths(IEnumerable<string> fullPaths, int durationMs = 1500)
    {
        foreach (var p in fullPaths)
        {
            SuppressPath(p, durationMs);
        }
    }

    /// <summary>
    /// Forces any queued events to flush immediately (useful in deterministic tests).
    /// </summary>
    public void FlushNow()
    {
        if (_disposed)
        {
            return;
        }

        FlushPendingBatch();
    }

    private void OnWatcherCreated(object sender, FileSystemEventArgs e)
    {
        EnqueuePathEvent(WatchedChangeKind.Created, e.FullPath, null);
    }

    private void OnWatcherChanged(object sender, FileSystemEventArgs e)
    {
        EnqueuePathEvent(WatchedChangeKind.Modified, e.FullPath, null);
    }

    private void OnWatcherDeleted(object sender, FileSystemEventArgs e)
    {
        EnqueuePathEvent(WatchedChangeKind.Deleted, e.FullPath, null);
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        EnqueuePathEvent(WatchedChangeKind.Renamed, e.FullPath, e.OldFullPath);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        Logger.Warning($"FileSystemWatcher buffer/monitor error: {e.GetException()?.Message}");
        OverflowOccurred?.Invoke();
    }

    private void EnqueuePathEvent(WatchedChangeKind kind, string rawPath, string? oldRawPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(rawPath))
        {
            return;
        }

        var fullPath = Path.GetFullPath(rawPath);
        if (ShouldIgnorePath(fullPath) || IsSuppressed(fullPath))
        {
            return;
        }

        var oldFullPath = string.IsNullOrWhiteSpace(oldRawPath) ? null : Path.GetFullPath(oldRawPath);
        var isMeta = fullPath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
        var isDir = kind != WatchedChangeKind.Deleted && Directory.Exists(fullPath);

        // Directory LastWrite notifications fire whenever child files are edited; ignore directory Modified noise.
        if (isDir && kind == WatchedChangeKind.Modified)
        {
            return;
        }

        lock (_pendingLock)
        {
            if (_pendingChanges.TryGetValue(fullPath, out var existing))
            {
                if (existing.Kind == WatchedChangeKind.Created && kind == WatchedChangeKind.Modified)
                {
                    // Preserve Created so brand-new external files still open staging.
                    kind = WatchedChangeKind.Created;
                }
                else if (existing.Kind == WatchedChangeKind.Created && kind == WatchedChangeKind.Deleted)
                {
                    _pendingChanges.Remove(fullPath);
                    RescheduleTimerLocked();
                    return;
                }
                else if (existing.Kind == WatchedChangeKind.Deleted && kind == WatchedChangeKind.Created)
                {
                    kind = WatchedChangeKind.Modified;
                }
                else if (existing.Kind == WatchedChangeKind.Renamed && kind == WatchedChangeKind.Modified)
                {
                    kind = WatchedChangeKind.Renamed;
                    oldFullPath = existing.OldFullPath;
                }
            }

            _pendingChanges[fullPath] = new WatchedAssetChange(kind, fullPath, oldFullPath, isDir, isMeta);
            RescheduleTimerLocked();
        }
    }

    private void RescheduleTimerLocked()
    {
        if (!_disposed)
        {
            _debounceTimer.Change(_debounceMs, Timeout.Infinite);
        }
    }

    private void OnDebounceTimerElapsed(object? state)
    {
        FlushPendingBatch();
    }

    private void FlushPendingBatch()
    {
        WatchedAssetChange[] batch;
        lock (_pendingLock)
        {
            if (_pendingChanges.Count == 0)
            {
                return;
            }

            batch = new WatchedAssetChange[_pendingChanges.Count];
            var idx = 0;
            foreach (var change in _pendingChanges.Values)
            {
                batch[idx++] = change;
            }

            _pendingChanges.Clear();
        }

        PruneExpiredSuppressions();
        BatchReady?.Invoke(batch);
    }

    private bool IsSuppressed(string fullPath)
    {
        var nowTicks = DateTime.UtcNow.Ticks;
        var normalized = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (_suppressedUntilUtcTicks.TryGetValue(normalized, out var expiry) && nowTicks <= expiry)
        {
            return true;
        }

        foreach (var (suppressedPath, exp) in _suppressedUntilUtcTicks)
        {
            if (nowTicks > exp)
            {
                continue;
            }

            if (normalized.StartsWith(suppressedPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void PruneExpiredSuppressions()
    {
        var nowTicks = DateTime.UtcNow.Ticks;
        foreach (var (key, expiry) in _suppressedUntilUtcTicks)
        {
            if (nowTicks > expiry)
            {
                _suppressedUntilUtcTicks.TryRemove(key, out _);
            }
        }
    }

    private static bool ShouldIgnorePath(string fullPath)
    {
        var name = Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(name))
        {
            return true;
        }

        if (name.StartsWith("~$", StringComparison.Ordinal)
            || name.StartsWith(".", StringComparison.Ordinal)
            || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "Thumbs.db", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var segments = fullPath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var i = 0; i < segments.Length; i++)
        {
            for (var j = 0; j < s_ignoredDirectorySegments.Length; j++)
            {
                if (string.Equals(segments[i], s_ignoredDirectorySegments[j], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void ClearWatchers()
    {
        for (var i = 0; i < _watchers.Count; i++)
        {
            var w = _watchers[i];
            w.EnableRaisingEvents = false;
            w.Created -= OnWatcherCreated;
            w.Changed -= OnWatcherChanged;
            w.Deleted -= OnWatcherDeleted;
            w.Renamed -= OnWatcherRenamed;
            w.Error -= OnWatcherError;
            w.Dispose();
        }

        _watchers.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceTimer.Dispose();
        ClearWatchers();
        lock (_pendingLock)
        {
            _pendingChanges.Clear();
        }
    }
}
