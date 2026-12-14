using System.Text.Json;

namespace VB7.Ide;

// ---------------------------------------------------------------------
// IDE main-window placement memory (proactive audit, 2026-12-14):
// the IDE always opened at a fixed 1440x900 windowed size, so a
// user who maximizes it (the normal way to run an IDE) had to redo
// that on every start. First run opens maximized; after that the
// last placement (bounds + maximized) is restored. Panel widths
// are not persisted yet. A missing/corrupt file simply means
// "first run" — placement memory must never block opening.
// ---------------------------------------------------------------------

/// <summary>Saved main-window placement. Bounds are the normal
/// (non-maximized) window bounds, so un-maximizing returns to a
/// sensible rectangle.</summary>
public sealed record IdeWindowState(
    int X, int Y, int Width, int Height, bool Maximized)
{
    /// <summary>First run: maximized, with the historical
    /// 1440x900 as the restore bounds.</summary>
    public static IdeWindowState Default =>
        new(80, 60, 1440, 900, Maximized: true);

    /// <summary>Usable bounds: at least the IDE minimum size, so a
    /// corrupt/degenerate save cannot open an unusable window.
    /// The shell additionally clamps into the visible screen.</summary>
    public IdeWindowState Sanitized() => this with
    {
        Width = Math.Max(Width, 1024),
        Height = Math.Max(Height, 640),
    };
}

public static class IdeWindowStateStore
{
    /// <summary>%APPDATA%/VB7/window.json, beside recent.json.</summary>
    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData),
        "VB7", "window.json");

    public static IdeWindowState Load(string? path = null)
    {
        try
        {
            var file = path ?? DefaultPath();
            if (File.Exists(file) &&
                JsonSerializer.Deserialize<IdeWindowState>(
                    File.ReadAllText(file)) is { } state)
                return state.Sanitized();
        }
        catch (Exception ex) when (ex is IOException or
                                       JsonException or
                                       UnauthorizedAccessException)
        {
            // Fall through to the default placement.
        }
        return IdeWindowState.Default;
    }

    /// <summary>Best-effort save; failures are ignored (placement
    /// memory must never block closing the IDE).</summary>
    public static void Save(IdeWindowState state, string? path = null)
    {
        try
        {
            var file = path ?? DefaultPath();
            var directory = Path.GetDirectoryName(
                Path.GetFullPath(file));
            if (directory is not null)
                Directory.CreateDirectory(directory);
            File.WriteAllText(file,
                JsonSerializer.Serialize(state.Sanitized()));
        }
        catch (Exception ex) when (ex is IOException or
                                       UnauthorizedAccessException)
        {
        }
    }
}
