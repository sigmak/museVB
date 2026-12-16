using System.Text.Json;
using MuseVB.Designer;

namespace MuseVB.Ide;

// ---------------------------------------------------------------------
// IDE main-window placement + layout memory (proactive audit,
// 2026-12-14; layout extended 2026-12-15): the IDE always opened
// at a fixed 1440x900 windowed size, so a user who maximizes it
// (the normal way to run an IDE) had to redo that on every start.
// First run opens maximized; after that the last placement
// (bounds + maximized) is restored. Panel widths, the
// Toolbox/inspector split, the output panel height, Toolbox
// visibility and collapsed toolbox groups ride along in the same
// file, so the IDE reopens the way it was left. A missing/corrupt
// file simply means "first run" — placement memory must never
// block opening. Files written before the layout fields existed
// load with the layout defaults.
// ---------------------------------------------------------------------

/// <summary>Saved main-window placement + panel layout. Bounds
/// are the normal (non-maximized) window bounds, so
/// un-maximizing returns to a sensible rectangle.</summary>
public sealed record IdeWindowState(
    int X, int Y, int Width, int Height, bool Maximized,
    int LeftPanelWidth = IdeWindowState.DefaultLeftPanelWidth,
    int RightPanelWidth = IdeWindowState.DefaultRightPanelWidth,
    int ToolboxHeight = IdeWindowState.DefaultToolboxHeight,
    int OutputPanelHeight = IdeWindowState.DefaultOutputPanelHeight,
    bool ToolboxVisible = true,
    IReadOnlyList<string>? CollapsedToolboxGroups = null)
{
    public const int DefaultLeftPanelWidth = 260;
    public const int DefaultRightPanelWidth = 300;
    public const int DefaultToolboxHeight = 404;
    public const int DefaultOutputPanelHeight = 190;

    // Panel size limits: wide enough to be useful, narrow enough
    // that a corrupt save cannot squeeze the document area away.
    public const int MinLeftPanelWidth = 160;
    public const int MaxLeftPanelWidth = 600;
    public const int MinRightPanelWidth = 220;
    public const int MaxRightPanelWidth = 700;
    public const int MinToolboxHeight = 160;
    public const int MaxToolboxHeight = 1200;
    public const int MinOutputPanelHeight = 80;
    public const int MaxOutputPanelHeight = 800;

    /// <summary>First run: maximized, with the historical
    /// 1440x900 as the restore bounds and default panels.</summary>
    public static IdeWindowState Default =>
        new(80, 60, 1440, 900, Maximized: true);

    /// <summary>Usable bounds + layout: at least the IDE minimum
    /// window size and panel sizes inside their limits, so a
    /// corrupt/degenerate save cannot open an unusable window.
    /// Non-positive panel sizes mean "not saved yet" (a
    /// pre-layout window.json) and take the defaults. Collapsed
    /// groups keep only known toolbox groups, deduped. The shell
    /// additionally clamps into the visible screen and the
    /// actual client area (ClampLayoutToWindow).</summary>
    public IdeWindowState Sanitized() => this with
    {
        Width = Math.Max(Width, 1024),
        Height = Math.Max(Height, 640),
        LeftPanelWidth = ClampPanel(LeftPanelWidth,
            DefaultLeftPanelWidth,
            MinLeftPanelWidth, MaxLeftPanelWidth),
        RightPanelWidth = ClampPanel(RightPanelWidth,
            DefaultRightPanelWidth,
            MinRightPanelWidth, MaxRightPanelWidth),
        ToolboxHeight = ClampPanel(ToolboxHeight,
            DefaultToolboxHeight,
            MinToolboxHeight, MaxToolboxHeight),
        OutputPanelHeight = ClampPanel(OutputPanelHeight,
            DefaultOutputPanelHeight,
            MinOutputPanelHeight, MaxOutputPanelHeight),
        CollapsedToolboxGroups = SanitizeGroups(
            CollapsedToolboxGroups),
    };

    private static int ClampPanel(int value, int fallback,
        int min, int max) =>
        Math.Clamp(value <= 0 ? fallback : value, min, max);

    private static IReadOnlyList<string> SanitizeGroups(
        IReadOnlyList<string>? groups)
    {
        if (groups is null || groups.Count == 0)
            return Array.Empty<string>();
        var known = ControlCatalog.PaletteGroupOrder;
        return groups
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Select(g => g.Trim())
            .Where(g => known.Any(k => k.Equals(g,
                StringComparison.OrdinalIgnoreCase)))
            .Select(g => known.First(k => k.Equals(g,
                StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => known
                .Select((k, i) => (k, i))
                .First(x => x.k.Equals(g,
                    StringComparison.OrdinalIgnoreCase)).i)
            .ToList();
    }

    /// <summary>Layout fitted to an actual window client size:
    /// the document area keeps at least 360px of width and the
    /// inspector at least 180px of height, shrinking the right
    /// panel first, then the left. Pure; the shell calls it once
    /// the window is shown (maximized size known).</summary>
    public IdeWindowState ClampLayoutToWindow(
        int clientWidth, int clientHeight)
    {
        var state = Sanitized();
        var left = state.LeftPanelWidth;
        var right = state.ToolboxVisible
            ? state.RightPanelWidth : 0;
        var overflow = left + right + 360 - clientWidth;
        if (overflow > 0 && right > 0)
        {
            var shrink = Math.Min(overflow,
                right - MinRightPanelWidth);
            if (shrink > 0)
            {
                right -= shrink;
                overflow -= shrink;
            }
        }
        if (overflow > 0)
            left = Math.Max(MinLeftPanelWidth, left - overflow);
        var toolbox = Math.Min(state.ToolboxHeight,
            Math.Max(MinToolboxHeight, clientHeight - 260));
        var output = Math.Min(state.OutputPanelHeight,
            Math.Max(MinOutputPanelHeight, clientHeight - 320));
        return state with
        {
            LeftPanelWidth = left,
            RightPanelWidth = state.ToolboxVisible
                ? right : state.RightPanelWidth,
            ToolboxHeight = toolbox,
            OutputPanelHeight = output,
        };
    }

    // Record equality with a list member compares the list by
    // reference; compare collapsed groups by sequence instead
    // (null = none), so a save/load round-trip stays equal.
    public bool Equals(IdeWindowState? other) =>
        other is not null &&
        X == other.X && Y == other.Y &&
        Width == other.Width && Height == other.Height &&
        Maximized == other.Maximized &&
        LeftPanelWidth == other.LeftPanelWidth &&
        RightPanelWidth == other.RightPanelWidth &&
        ToolboxHeight == other.ToolboxHeight &&
        OutputPanelHeight == other.OutputPanelHeight &&
        ToolboxVisible == other.ToolboxVisible &&
        (CollapsedToolboxGroups ?? Array.Empty<string>())
            .SequenceEqual(
                other.CollapsedToolboxGroups ??
                Array.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(X);
        hash.Add(Y);
        hash.Add(Width);
        hash.Add(Height);
        hash.Add(Maximized);
        hash.Add(LeftPanelWidth);
        hash.Add(RightPanelWidth);
        hash.Add(ToolboxHeight);
        hash.Add(OutputPanelHeight);
        hash.Add(ToolboxVisible);
        foreach (var group in CollapsedToolboxGroups ??
                     Array.Empty<string>())
            hash.Add(group, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }
}

public static class IdeWindowStateStore
{
    /// <summary>%APPDATA%/MuseVB/window.json, beside recent.json.</summary>
    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData),
        "MuseVB", "window.json");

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
