namespace MuseVB.Designer;

// ---------------------------------------------------------------------
// Delphi-style grouped component palette (phase 3B; extracted from
// MuseVB.Designer MainForm.BuildPalette in phase 4 so the standalone
// designer and the integrated IDE share it).
//
// Every row shows the control's own icon before its text, like
// VB/Delphi/C# form designers (2026-12-13): built-in vector glyphs,
// the original ToolboxBitmap/OCX icon for reference-loaded
// controls, or a generated initials tile — never text-only, never
// blank (ToolboxIcons / ToolboxIconRenderer). Icons render at the
// exact DPI pixel size and re-render on DPI change.
//
// A search box filters rows by name/type/group (icons kept);
// group headers stay, empty groups hide while filtering. Group
// headers collapse/expand their group (state: ToolboxGroupState;
// the IDE persists it with the window layout). While filtering,
// groups with matches show expanded so search results are never
// hidden inside a collapsed group.
//
// VB6 placement (2026-12-15): clicking a row SELECTS the tool
// (ToolSelected; the Pointer row at the top is the selection
// tool) and the user draws the control on the form — a click
// there places the default size, a drag the drawn rectangle.
// Double-clicking a row adds it centered at the default size
// (ToolDoubleClicked). Esc returns to the Pointer. Dragging a
// row onto the form still drops it at the cursor
// (DoDragDrop(PaletteItem), DesignCanvas accepts).
// ---------------------------------------------------------------------

public sealed class ComponentPalette : Panel
{
    /// <summary>The selected tool changed: a palette item (host
    /// arms it on the active canvas), or null for the Pointer
    /// tool (host disarms).</summary>
    public event Action<PaletteItem?>? ToolSelected;

    /// <summary>A row was double-clicked: add this control
    /// centered at its default size (VB6).</summary>
    public event Action<PaletteItem>? ToolDoubleClicked;

    /// <summary>Collapsed toolbox groups changed (host persists
    /// them with the IDE layout).</summary>
    public event Action<IReadOnlyList<string>>?
        CollapsedGroupsChanged;

    private static readonly Color SelectedBack =
        Color.FromArgb(0xBF, 0xDB, 0xFE);

    private readonly TextBox _search = new()
    {
        PlaceholderText = "Search toolbox…",
        Font = Theme.Ui,
        Dock = DockStyle.Top,
        BorderStyle = BorderStyle.FixedSingle,
    };

    private readonly ItemsPanel _items = new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        BackColor = Theme.Surface,
    };

    private IReadOnlyList<PaletteItem> _customItems =
        Array.Empty<PaletteItem>();
    private readonly ToolTip _toolTip = new();
    private readonly List<Button> _buttons = new();
    private readonly List<Button> _headers = new();
    private readonly ToolboxGroupState _groups = new();
    private Button? _pointerButton;
    private PaletteItem? _selectedTool;
    private int _customHeaderY;
    private int _builtForDpi;

    // Double-buffered scroll surface: with many custom items the
    // rows repaint without flicker (icons are cached bitmaps).
    private sealed class ItemsPanel : Panel
    {
        public ItemsPanel() => DoubleBuffered = true;
    }

    public ComponentPalette()
    {
        Width = 214;
        BackColor = Theme.Surface;
        Font = Theme.Ui;
        Padding = new Padding(0, 0, 0, 0);
        _search.TextChanged += (_, _) => Build();
        _items.Resize += (_, _) => FitButtonWidths();
        Controls.Add(_items);
        Controls.Add(_search);
        Build();
    }

    /// <summary>The armed tool, or null for the Pointer.</summary>
    public PaletteItem? SelectedTool => _selectedTool;

    /// <summary>Collapsed group names (persisted form).</summary>
    public IReadOnlyList<string> CollapsedGroups =>
        _groups.CollapsedGroups;

    /// <summary>Restore collapsed groups (IDE layout). Does not
    /// raise CollapsedGroupsChanged — restoring is not a user
    /// edit.</summary>
    public void SetCollapsedGroups(
        IEnumerable<string>? collapsed)
    {
        if (_groups.SetCollapsed(collapsed)) Build();
    }

    /// <summary>Reflect a tool selection made elsewhere (the
    /// canvas completed/cancelled a placement and returned to
    /// the Pointer) without raising ToolSelected again.</summary>
    public void SyncToolSelection(PaletteItem? item)
    {
        _selectedTool = item;
        RefreshSelection();
    }

    /// <summary>Replace the Custom group contents (chosen .NET
    /// controls + OCX entries from the project's references).
    /// An armed custom tool that no longer exists is cancelled
    /// back to the Pointer.</summary>
    public void SetCustomItems(IReadOnlyList<PaletteItem> items)
    {
        _customItems = items;
        if (_selectedTool is { } selected &&
            (selected.IsCustom || selected.IsOcx) &&
            !items.Any(item => SameItem(item, selected)))
        {
            _selectedTool = null;
            Build();
            ToolSelected?.Invoke(null);
            return;
        }
        Build();
    }

    /// <summary>Scroll so the Custom group header is at the top
    /// (called after Add Reference applies, so newly added
    /// controls are visibly there — expanding the group first
    /// when it was collapsed).</summary>
    public void ScrollToCustomGroup()
    {
        if (_groups.IsCollapsed(ControlCatalog.CustomGroup))
        {
            _groups.Toggle(ControlCatalog.CustomGroup);
            Build();
            CollapsedGroupsChanged?.Invoke(
                _groups.CollapsedGroups);
        }
        _items.AutoScrollPosition =
            new Point(0, Math.Max(0, _customHeaderY - 4));
    }

    /// <summary>Esc: back to the Pointer tool; with no tool
    /// armed, clear the search instead.</summary>
    protected override bool ProcessCmdKey(ref Message msg,
        Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            if (_selectedTool is not null)
            {
                SelectTool(null);
                return true;
            }
            if (_search.Text.Length > 0)
            {
                _search.Clear();
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void SelectTool(PaletteItem? item)
    {
        _selectedTool = item;
        RefreshSelection();
        ToolSelected?.Invoke(item);
    }

    private static bool SameItem(PaletteItem a, PaletteItem b) =>
        a.TypeName.Equals(b.TypeName,
            StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.AssemblyPath, b.AssemblyPath,
            StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.FullTypeName, b.FullTypeName,
            StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.OcxPath, b.OcxPath,
            StringComparison.OrdinalIgnoreCase);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_builtForDpi != DeviceDpi) Build();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Build();
    }

    private int IconPixelSize =>
        ToolboxIcons.PixelSize(DeviceDpi / 96.0);

    private void FitButtonWidths()
    {
        var width = Math.Max(120, _items.ClientSize.Width - 16);
        foreach (var button in _buttons) button.Width = width;
        foreach (var header in _headers) header.Width = width;
    }

    private Button MakeRowButton(string text, int y)
    {
        var button = new Button
        {
            Text = text,
            TextAlign = ContentAlignment.MiddleLeft,
            FlatStyle = FlatStyle.Flat,
            Font = Theme.Ui,
            ForeColor = Theme.Text,
            BackColor = Theme.Surface,
            Location = new Point(8, y),
            Size = new Size(190, 28),
            Cursor = Cursors.Hand,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor =
            Theme.AccentSoft;
        button.FlatAppearance.MouseDownBackColor = SelectedBack;
        return button;
    }

    private void Build()
    {
        _builtForDpi = DeviceDpi;
        // Dispose the rebuilt buttons instead of leaking a set on
        // every RefreshAll. Button images are shared cache bitmaps
        // (ToolboxIconRenderer) and are not disposed with buttons.
        foreach (var control in _items.Controls.Cast<Control>()
                     .ToList())
            control.Dispose();
        _items.Controls.Clear();
        _buttons.Clear();
        _headers.Clear();
        _pointerButton = null;

        var query = _search.Text;
        var filtering = !string.IsNullOrWhiteSpace(query);
        var ordered = ControlCatalog.FilterPaletteItems(
            ControlCatalog.OrderedPaletteItems(_customItems), query);
        var groups = ordered
            .GroupBy(p => p.Group)
            .Select(g => (Key: g.Key, Items: g.ToList()))
            .ToList();
        // Custom group right after Standard (see
        // ControlCatalog.PaletteGroupOrder); its header shows even
        // while empty, with a hint, so where referenced controls
        // land is discoverable. While filtering, empty groups hide.
        if (!filtering && _customItems.Count == 0)
            groups.Insert(Math.Min(1, groups.Count),
                (ControlCatalog.CustomGroup, new List<PaletteItem>()));

        var y = 8;
        // The Pointer (selection) tool, VB6's first toolbox row:
        // highlighted whenever no control tool is armed, which is
        // also where a completed placement returns.
        if (!filtering ||
            "pointer".Contains(query.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            _pointerButton = MakeRowButton("↖  Pointer", y);
            _pointerButton.Padding = new Padding(6, 0, 0, 0);
            _pointerButton.BackColor = _selectedTool is null
                ? SelectedBack
                : Theme.Surface;
            _toolTip.SetToolTip(_pointerButton,
                "Selection tool (Esc). Click a control tool, " +
                "then draw it on the form.");
            _pointerButton.Click += (_, _) => SelectTool(null);
            _items.Controls.Add(_pointerButton);
            _buttons.Add(_pointerButton);
            y += 34;
        }
        foreach (var group in groups)
        {
            if (group.Key == ControlCatalog.CustomGroup)
                _customHeaderY = y;
            var expanded = _groups.IsExpanded(
                group.Key, filtering);
            var header = new Button
            {
                Text = (expanded ? "▾ " : "▸ ") +
                       group.Key.ToUpperInvariant(),
                TextAlign = ContentAlignment.MiddleLeft,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                ForeColor = Theme.Muted,
                BackColor = Theme.Surface,
                Location = new Point(4, y),
                Size = new Size(190, 22),
                Cursor = Cursors.Hand,
                Tag = group.Key,
            };
            header.FlatAppearance.BorderSize = 0;
            header.FlatAppearance.MouseOverBackColor =
                Theme.AccentSoft;
            header.FlatAppearance.MouseDownBackColor =
                Theme.AccentSoft;
            _toolTip.SetToolTip(header, filtering
                ? "Search results always show expanded."
                : expanded
                    ? "Click to collapse this group."
                    : "Click to expand this group.");
            var groupKey = group.Key;
            header.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(_search.Text))
                    return; // filtering forces expanded display
                _groups.Toggle(groupKey);
                Build();
                CollapsedGroupsChanged?.Invoke(
                    _groups.CollapsedGroups);
            };
            _items.Controls.Add(header);
            _headers.Add(header);
            y += 24;
            if (!expanded)
            {
                y += 4;
                continue;
            }
            if (group.Key == ControlCatalog.CustomGroup &&
                _customItems.Count == 0 && !filtering)
            {
                var empty = new Label
                {
                    Text = "  (Project ▸ Add Reference…)",
                    Font = Theme.UiSmall,
                    ForeColor = Theme.Muted,
                    Location = new Point(10, y),
                    AutoSize = true,
                };
                _items.Controls.Add(empty);
                y += 24;
            }
            foreach (var item in group.Items)
            {
                var button = MakeRowButton(item.DisplayName, y);
                button.Image = ToolboxIconRenderer.Render(item,
                    IconPixelSize);
                button.ImageAlign = ContentAlignment.MiddleLeft;
                button.TextImageRelation =
                    TextImageRelation.ImageBeforeText;
                button.Padding = new Padding(6, 0, 0, 0);
                button.BackColor =
                    _selectedTool is { } selected &&
                    SameItem(item, selected)
                        ? SelectedBack
                        : Theme.Surface;
                button.Tag = item;
                _toolTip.SetToolTip(button,
                    (item.Description is { Length: > 0 } description
                        ? description + "\n"
                        : "") +
                    "Click: select tool, then draw on the form.\n" +
                    "Double-click: add centered, default size.");
                var dragStart = Point.Empty;
                var dragged = false;
                button.MouseDown += (_, e) =>
                {
                    dragStart = e.Location;
                    dragged = false;
                };
                button.MouseMove += (_, e) =>
                {
                    if (e.Button != MouseButtons.Left || dragged)
                        return;
                    if (Math.Abs(e.X - dragStart.X) +
                        Math.Abs(e.Y - dragStart.Y) < 6) return;
                    dragged = true;
                    button.DoDragDrop(item, DragDropEffects.Copy);
                };
                button.Click += (_, _) =>
                {
                    if (dragged) { dragged = false; return; }
                    SelectTool(item);
                };
                button.DoubleClick += (_, _) =>
                {
                    if (dragged) return;
                    ToolDoubleClicked?.Invoke(item);
                };
                _items.Controls.Add(button);
                _buttons.Add(button);
                y += 30;
            }
            y += 10;
        }
        if (filtering && ordered.Count == 0)
        {
            var none = new Label
            {
                Text = "No controls match the search.",
                Font = Theme.UiSmall,
                ForeColor = Theme.Muted,
                Location = new Point(10, y),
                AutoSize = true,
            };
            _items.Controls.Add(none);
            y += 24;
        }
        var hint = new Label
        {
            Text = "Click a tool, then draw on\n" +
                   "the form. Double-click adds\n" +
                   "centered. Esc = Pointer.",
            Font = Theme.UiSmall,
            ForeColor = Theme.Muted,
            Location = new Point(10, y),
            AutoSize = true,
        };
        _items.Controls.Add(hint);
        FitButtonWidths();
    }

    private void RefreshSelection()
    {
        foreach (var button in _buttons)
            button.BackColor =
                button == _pointerButton
                    ? _selectedTool is null
                        ? SelectedBack
                        : Theme.Surface
                    : button.Tag is PaletteItem item &&
                      _selectedTool is { } selected &&
                      SameItem(item, selected)
                        ? SelectedBack
                        : Theme.Surface;
    }
}
