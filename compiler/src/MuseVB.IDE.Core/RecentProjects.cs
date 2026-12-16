using System.Text.Json;

namespace MuseVB.Ide;

// ---------------------------------------------------------------------
// Most-recently-used project list for the IDE start page / File menu.
// Persisted as a JSON array of full paths; a missing or corrupt file
// simply starts empty (the MRU must never block opening the IDE).
// ---------------------------------------------------------------------

public sealed class RecentProjects
{
    private const int MaxItems = 10;
    private readonly string _filePath;
    private readonly List<string> _items = new();

    public RecentProjects(string filePath)
    {
        _filePath = filePath;
        try
        {
            if (File.Exists(filePath))
            {
                var loaded = JsonSerializer.Deserialize<List<string>>(
                    File.ReadAllText(filePath));
                if (loaded is not null)
                    _items.AddRange(loaded
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Take(MaxItems));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException
                                       or UnauthorizedAccessException)
        {
            _items.Clear();
        }
    }

    /// <summary>Most-recent-first snapshot.</summary>
    public IReadOnlyList<string> Items => _items.ToList();

    /// <summary>Record a project as most recent: deduped
    /// case-insensitively, capped at 10, persisted immediately.</summary>
    public void Add(string projectPath)
    {
        var fullPath = Path.GetFullPath(projectPath);
        _items.RemoveAll(p => p.Equals(fullPath,
            StringComparison.OrdinalIgnoreCase));
        _items.Insert(0, fullPath);
        if (_items.Count > MaxItems)
            _items.RemoveRange(MaxItems, _items.Count - MaxItems);
        Persist();
    }

    /// <summary>Drop one entry (a recent project whose file is
    /// gone): the menu must not keep offering a dead path that
    /// errors on every click. Returns true when an entry was
    /// removed. Persisted immediately, like Add.</summary>
    public bool Remove(string projectPath)
    {
        var removed = _items.RemoveAll(p => p.Equals(
            Path.GetFullPath(projectPath),
            StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Persist();
        return removed;
    }

    /// <summary>Drop every entry whose file no longer exists
    /// (the startup dialog calls this before showing the list,
    /// so a deleted/moved project never sits there erroring).
    /// Returns the removed paths, most-recent-first; persisted
    /// once when anything was removed.</summary>
    public IReadOnlyList<string> PruneMissing(
        Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        var removed = new List<string>();
        _items.RemoveAll(p =>
        {
            if (fileExists(p)) return false;
            removed.Add(p);
            return true;
        });
        if (removed.Count > 0) Persist();
        return removed;
    }

    /// <summary>Display split of one recent path for the startup
    /// dialog: project name (file name without .vbp) + its
    /// folder. String-based, accepting both separators, because
    /// recent paths are Windows paths even when this logic is
    /// headless-tested on Linux.</summary>
    public static (string Name, string Directory) Describe(
        string projectPath)
    {
        var trimmed = projectPath.TrimEnd('\\', '/');
        var cut = trimmed.LastIndexOfAny(new[] { '\\', '/' });
        var fileName = cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
        var directory = cut > 0 ? trimmed[..cut]
            : cut == 0 ? trimmed[..1]
            : "";
        if (directory.EndsWith(':'))
            directory += trimmed[cut];
        var name = fileName.EndsWith(".vbp",
                StringComparison.OrdinalIgnoreCase)
            ? fileName[..^4]
            : fileName;
        return (name.Length > 0 ? name : fileName, directory);
    }

    private void Persist()
    {
        // Best-effort: the MRU must never block opening or
        // closing the IDE (unwritable app-data folder, ...).
        try
        {
            var directory = Path.GetDirectoryName(
                Path.GetFullPath(_filePath));
            if (directory is not null)
                Directory.CreateDirectory(directory);
            File.WriteAllText(_filePath,
                JsonSerializer.Serialize(_items));
        }
        catch (Exception ex) when (ex is IOException or
                                       UnauthorizedAccessException)
        {
        }
    }

    /// <summary>%APPDATA%/MuseVB/recent.json (per-user app data on
    /// every OS via Environment.SpecialFolder.ApplicationData).</summary>
    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData),
        "MuseVB", "recent.json");
}
