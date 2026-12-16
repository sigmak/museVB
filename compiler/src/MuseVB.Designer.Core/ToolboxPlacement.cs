using MuseVB.Compiler;

namespace MuseVB.Designer;

// ---------------------------------------------------------------------
// VB6-style toolbox placement (2026-12-15): clicking a toolbox item
// SELECTS the tool, it does not add the control. The user then
// draws a rectangle on the form (position + size), or just clicks
// for the default size at that point, exactly like VB6. Double-
// clicking the toolbox item adds it centered at the default size.
// Esc (or the Pointer tool, or right-click) cancels back to the
// pointer; a completed placement also returns to the pointer.
//
// The state machine, the placement-kind classification and the
// drawn/centered rectangle math live here, headless, so they are
// unit-tested on Linux; ComponentPalette/DesignCanvas only
// translate WinForms mouse/keyboard events.
// ---------------------------------------------------------------------

/// <summary>How a palette item is placed on the form.</summary>
public enum ToolboxPlacementKind
{
    /// <summary>Visual control: drag a rectangle for position +
    /// size; a plain click places the default size.</summary>
    Draw,

    /// <summary>Fixed-size visual (Timer): click/drag chooses the
    /// position only, the size stays the default.</summary>
    FixedSize,

    /// <summary>Non-visual component (dialogs, ADO trio,
    /// NotifyIcon, CommonDialog, custom non-visual): a click on
    /// the form/tray adds it to the component tray.</summary>
    Tray,

    /// <summary>Child item with a specific parent (TabPage,
    /// ToolStripButton, StatusLabel): a click on that parent (or
    /// anywhere, falling back to the first such parent) adds it
    /// inside.</summary>
    ChildItem,

    /// <summary>Menu: a click on the form adds a top-level menu,
    /// a click on an existing menu nests under it.</summary>
    Menu,
}

public static class ToolboxPlacement
{
    /// <summary>Classify one palette item. Custom non-visual
    /// components are known only to the session (assembly
    /// metadata), so the caller passes that fact in.</summary>
    public static ToolboxPlacementKind Classify(
        PaletteItem item, bool isCustomNonVisual)
    {
        if (item.ShortType == "Menu")
            return ToolboxPlacementKind.Menu;
        if (item.ShortType is "TabPage" or "ToolStripButton" or
            "ToolStripStatusLabel")
            return ToolboxPlacementKind.ChildItem;
        var probe = new FrmControl(item.TypeName, item.NameBase);
        if (ControlCatalog.IsNonVisual(probe) || isCustomNonVisual)
            return ToolboxPlacementKind.Tray;
        if (item.ShortType == "Timer")
            return ToolboxPlacementKind.FixedSize;
        return ToolboxPlacementKind.Draw;
    }

    /// <summary>The parent type a ChildItem belongs in, or null
    /// for every other kind.</summary>
    public static string? WantedParentType(PaletteItem item) =>
        item.ShortType switch
        {
            "TabPage" => "TabControl",
            "ToolStripButton" => "ToolStrip",
            "ToolStripStatusLabel" => "StatusStrip",
            _ => null,
        };

    /// <summary>Snap one twip value to the grid when enabled
    /// (same rule as DesignerSession.Snap).</summary>
    public static int Snap(int twips, int gridTwips,
        bool snapEnabled) =>
        snapEnabled && gridTwips > 0
            ? (int)Math.Round(twips / (double)gridTwips) * gridTwips
            : twips;

    /// <summary>
    /// Rectangle drawn on the form, in the parent container's
    /// twip coordinates. Start/end/origin are form-client pixels
    /// (origin = the parent container's top-left in that space,
    /// 0,0 for the form itself). A drag smaller than the click
    /// threshold in BOTH dimensions is a plain click: the
    /// default size at the start point (VB6). A real drag uses
    /// the drawn size, normalized for any drag direction,
    /// snapped, with a one-grid-step minimum per dimension
    /// (except a Line, which may be flat).
    /// </summary>
    public static TwipRect DrawnRectTwips(
        int startPxX, int startPxY, int endPxX, int endPxY,
        int originPxX, int originPxY,
        int defaultWidthTwips, int defaultHeightTwips,
        double zoom, int gridTwips, bool snapEnabled,
        bool allowFlat = false)
    {
        var startLeft = CanvasGeometry.PxToTwips(
            startPxX - originPxX, zoom);
        var startTop = CanvasGeometry.PxToTwips(
            startPxY - originPxY, zoom);
        var endLeft = CanvasGeometry.PxToTwips(
            endPxX - originPxX, zoom);
        var endTop = CanvasGeometry.PxToTwips(
            endPxY - originPxY, zoom);
        var drawnWidth = Math.Abs(endLeft - startLeft);
        var drawnHeight = Math.Abs(endTop - startTop);
        var threshold = Math.Max(60, gridTwips / 2);
        if (drawnWidth < threshold && drawnHeight < threshold)
            return new TwipRect(
                Snap(startLeft, gridTwips, snapEnabled),
                Snap(startTop, gridTwips, snapEnabled),
                Math.Max(1, defaultWidthTwips),
                Math.Max(1, defaultHeightTwips));
        var left = Math.Min(startLeft, endLeft);
        var top = Math.Min(startTop, endTop);
        var width = Snap(drawnWidth, gridTwips, snapEnabled);
        var height = Snap(drawnHeight, gridTwips, snapEnabled);
        var min = allowFlat ? 0 : Math.Max(1, gridTwips);
        return new TwipRect(
            Snap(left, gridTwips, snapEnabled),
            Snap(top, gridTwips, snapEnabled),
            Math.Max(min, width),
            Math.Max(min, height));
    }

    /// <summary>Default-size rectangle centered in a parent of
    /// the given twip size (toolbox double-click), snapped and
    /// clamped inside the parent's top-left.</summary>
    public static TwipRect CenteredRectTwips(
        int parentWidthTwips, int parentHeightTwips,
        int defaultWidthTwips, int defaultHeightTwips,
        int gridTwips, bool snapEnabled)
    {
        var width = Math.Max(1, defaultWidthTwips);
        var height = Math.Max(1, defaultHeightTwips);
        var left = Math.Max(0, (parentWidthTwips - width) / 2);
        var top = Math.Max(0, (parentHeightTwips - height) / 2);
        return new TwipRect(
            Math.Max(0, Snap(left, gridTwips, snapEnabled)),
            Math.Max(0, Snap(top, gridTwips, snapEnabled)),
            width, height);
    }
}

/// <summary>
/// The selected toolbox tool: null = the Pointer (selection)
/// tool, the resting state. Selecting a tool arms it; completing
/// a placement or cancelling returns to the Pointer. Selecting
/// another tool replaces the armed one. Pure state; the palette
/// shows it, the canvas acts on it.
/// </summary>
public sealed class ToolboxToolState
{
    public PaletteItem? Selected { get; private set; }
    public bool IsArmed => Selected is not null;

    /// <summary>Arm a tool (toolbox click). Returns true when
    /// the selection changed.</summary>
    public bool Select(PaletteItem item)
    {
        if (ReferenceEquals(Selected, item)) return false;
        Selected = item;
        return true;
    }

    /// <summary>Back to the Pointer tool (Esc, Pointer click,
    /// right-click, document switch). Returns the tool that was
    /// armed, or null when already on the Pointer.</summary>
    public PaletteItem? Cancel()
    {
        var was = Selected;
        Selected = null;
        return was;
    }

    /// <summary>A placement finished: return to the Pointer and
    /// hand back the placed item (null when nothing was armed —
    /// a palette drag-drop, which never arms).</summary>
    public PaletteItem? CompletePlacement() => Cancel();
}

/// <summary>
/// Toolbox group expand/collapse state. Groups start expanded;
/// the collapsed set is what the IDE persists with the window
/// layout. While the toolbox search filters, every group with a
/// match shows expanded (a collapsed group must not hide search
/// results) without changing the stored state.
/// </summary>
public sealed class ToolboxGroupState
{
    private readonly HashSet<string> _collapsed =
        new(StringComparer.OrdinalIgnoreCase);

    public ToolboxGroupState(IEnumerable<string>? collapsed = null)
    {
        if (collapsed is not null)
            foreach (var group in collapsed)
                if (!string.IsNullOrWhiteSpace(group))
                    _collapsed.Add(Canonical(group));
    }

    /// <summary>Known groups keep their canonical casing in the
    /// persisted form, whatever case was saved.</summary>
    private static string Canonical(string group)
    {
        var trimmed = group.Trim();
        return ControlCatalog.PaletteGroupOrder.FirstOrDefault(
                   g => g.Equals(trimmed,
                       StringComparison.OrdinalIgnoreCase))
               ?? trimmed;
    }

    /// <summary>Collapsed group names, in palette group order
    /// (unknown groups last, alphabetical) — the persisted form.</summary>
    public IReadOnlyList<string> CollapsedGroups =>
        _collapsed
            .OrderBy(group =>
            {
                var index = ControlCatalog.PaletteGroupOrder
                    .Select((g, i) => (g, i))
                    .FirstOrDefault(x => x.g.Equals(group,
                        StringComparison.OrdinalIgnoreCase)).i;
                return ControlCatalog.PaletteGroupOrder.Any(g =>
                           g.Equals(group,
                               StringComparison.OrdinalIgnoreCase))
                    ? index
                    : ControlCatalog.PaletteGroupOrder.Count;
            })
            .ThenBy(group => group,
                StringComparer.OrdinalIgnoreCase)
            .ToList();

    public bool IsCollapsed(string group) =>
        _collapsed.Contains(group);

    /// <summary>Whether the group's items show: collapsed hides
    /// them, except while search-filtering.</summary>
    public bool IsExpanded(string group, bool filtering) =>
        filtering || !_collapsed.Contains(group);

    /// <summary>Toggle one group; returns its new collapsed
    /// state.</summary>
    public bool Toggle(string group)
    {
        group = Canonical(group);
        if (!_collapsed.Remove(group))
        {
            _collapsed.Add(group);
            return true;
        }
        return false;
    }

    /// <summary>Replace the whole set (layout restore). Returns
    /// true when it changed.</summary>
    public bool SetCollapsed(IEnumerable<string>? collapsed)
    {
        var next = new HashSet<string>(
            (collapsed ?? Array.Empty<string>())
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Select(Canonical),
            StringComparer.OrdinalIgnoreCase);
        if (next.SetEquals(_collapsed)) return false;
        _collapsed.Clear();
        _collapsed.UnionWith(next);
        return true;
    }
}
