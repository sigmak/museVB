using System.Text.Json;

namespace MuseVB.Ide;

// ---------------------------------------------------------------------
// Installed COM/OCX list cache (2026-12-14 user requirement: the
// References dialog list must appear immediately, already-used
// items pre-checked, no registry-scan wait on every open).
//
// Three layers, fastest first:
//   1. process memory — reopening the dialog in one IDE session
//      renders instantly, zero I/O;
//   2. disk cache (%LOCALAPPDATA%\MuseVB\registered-com.json) — the
//      first dialog after IDE start renders from the last scan;
//   3. background registry refresh — started at IDE startup
//      (WarmUp) and whenever the cache is stale; when it finishes
//      with different rows, an open dialog re-renders in place
//      (checks preserved via ReferenceDialogState identity).
// The dialog only ever waits on a scan when there is no cache at
// all (very first run on the PC).
// ---------------------------------------------------------------------

public sealed class RegisteredComCache
{
    private const int FormatVersion = 1;
    private static readonly TimeSpan StaleAfter =
        TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private readonly string? _diskPath;
    private readonly Func<DateTimeOffset> _clock;
    private RegisteredComCatalog? _catalog;
    private DateTimeOffset _refreshedUtc = DateTimeOffset.MinValue;
    private bool _diskLoaded;
    private Task<RegisteredComCatalog?>? _refreshing;

    public RegisteredComCache(
        string? diskPath = null,
        Func<DateTimeOffset>? clock = null)
    {
        _diskPath = diskPath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The IDE-wide cache (disk under LocalApplicationData).</summary>
    public static RegisteredComCache Shared { get; } = new(
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "MuseVB", "registered-com.json"));

    /// <summary>Cached catalog, loading the disk cache on first
    /// access. Null only when nothing was ever scanned.</summary>
    public RegisteredComCatalog? Catalog
    {
        get
        {
            lock (_gate)
            {
                if (_catalog is null && !_diskLoaded)
                {
                    _diskLoaded = true;
                    _catalog = LoadDisk();
                }
                return _catalog;
            }
        }
    }

    public bool IsStale
    {
        get
        {
            lock (_gate)
                return _clock() - _refreshedUtc > StaleAfter;
        }
    }

    /// <summary>Background refresh when stale (or never refreshed
    /// this process). Concurrent callers share one scan. Returns
    /// the fresh catalog, or the cached one when the scan fails /
    /// the source is unavailable — a refresh failure never empties
    /// a list the user is looking at. Never throws.</summary>
    public Task<RegisteredComCatalog?> RefreshAsync(
        IRegisteredComSource source, bool force = false)
    {
        lock (_gate)
        {
            if (_refreshing is { IsCompleted: false } running)
                return running;
            if (!force && Catalog is not null && !IsStale)
                return Task.FromResult(_catalog);
            _refreshing = RefreshCoreAsync(source);
            return _refreshing;
        }
    }

    private async Task<RegisteredComCatalog?> RefreshCoreAsync(
        IRegisteredComSource source)
    {
        if (!source.IsAvailable) return Catalog;
        RegisteredComCatalog fresh;
        try
        {
            fresh = await Task.Run(() =>
                RegisteredComCatalogBuilder.Build(source.Read()))
                .ConfigureAwait(false);
        }
        catch
        {
            return Catalog; // keep showing the cached list
        }
        lock (_gate)
        {
            _catalog = fresh;
            _diskLoaded = true;
            _refreshedUtc = _clock();
        }
        SaveDisk(fresh);
        return fresh;
    }

    /// <summary>Fire-and-forget startup warm-up: disk cache into
    /// memory + background registry refresh, so the first
    /// References dialog is already instant.</summary>
    public void WarmUp(IRegisteredComSource source)
    {
        _ = Catalog;
        _ = RefreshAsync(source);
    }

    // ---- disk ---------------------------------------------------

    private sealed record DiskEntry(
        int Version,
        IReadOnlyList<RegisteredComComponent> Components,
        int SkippedCount);

    private RegisteredComCatalog? LoadDisk()
    {
        if (_diskPath is null) return null;
        try
        {
            if (!File.Exists(_diskPath)) return null;
            var entry = JsonSerializer.Deserialize<DiskEntry>(
                File.ReadAllText(_diskPath));
            if (entry is null || entry.Version != FormatVersion ||
                entry.Components is null)
                return null;
            return new RegisteredComCatalog(
                entry.Components, entry.SkippedCount);
        }
        catch
        {
            return null; // corrupt cache = no cache, scan instead
        }
    }

    private void SaveDisk(RegisteredComCatalog catalog)
    {
        if (_diskPath is null) return;
        try
        {
            Directory.CreateDirectory(
                Path.GetDirectoryName(_diskPath)!);
            var temp = _diskPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(
                new DiskEntry(FormatVersion, catalog.Components,
                    catalog.SkippedCount)));
            File.Move(temp, _diskPath, overwrite: true);
        }
        catch
        {
            // Cache persistence is best-effort; the in-memory
            // catalog already serves this session.
        }
    }
}
