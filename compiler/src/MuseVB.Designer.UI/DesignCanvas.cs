using MuseVB.Compiler;
using MuseVB.Compiler.ActiveX;
using MuseVB.WinForms;

namespace MuseVB.Designer;

// ---------------------------------------------------------------------
// Design surface (phase 3B; extracted to MuseVB.Designer.UI in phase 4
// so the standalone designer and the integrated IDE share it). Renders the form and its controls
// as REAL MuseVB.WinForms wrapper controls, so the design surface looks
// like the compiled program. All edits go through DesignerSession in
// twips; this class only converts twips<->pixels (15 twips/px at
// 96 DPI, times zoom) and translates mouse gestures into session
// calls (select / drag-move / handle-resize / rubber-band / drop /
// VB6 toolbox placement: tool click arms, click/drag on the form
// places the drawn rectangle, Esc/right-click back to Pointer).
//
// Menus and timers have no runtime visual: menus render as a menu bar
// strip under the form title bar, timers as a labeled placeholder.
// OCX controls render as the REAL ActiveX control (VbAxHost) when
// the type-library model is known, the OCX is registered, and its
// bitness matches this process; otherwise a labeled placeholder
// with the reason plus a guidance banner (never a crash).
//
// Mouse + cursor ownership: a real OCX (and any designed visual
// with inner windows) receives mouse messages on its own child
// window, never on the wrapper the canvas wired handlers to —
// fpSpread displayed and resized but could not be drag-moved
// (2026-12-14). Like the VS/Delphi designers, the canvas owns
// the mouse AND the cursor at design time over the whole
// designed-control area (geometric hit test, not HWND ancestry:
// an OCX window parented to the site, a windowless OCX, or one
// answering WM_SETCURSOR with its own cursor must not change
// the move affordance — 2026-12-14 retest, some OCXs showed the
// move cross and dragged, others did neither). An Application
// message filter routes those messages to the gesture handlers
// and swallows the originals, so the control stays inert:
// design-time click/drag selects/moves, handles resize,
// double-click opens the default handler, right-click shows
// the designer menu (OCX verbs/property pages are the only
// entry into the control's internal designer). Internal OCX
// interaction happens only at run time (F5 / made exe).
// Policy: CanvasMouseRouting (Designer.Core).
// ---------------------------------------------------------------------

public sealed class DesignCanvas : Panel, IMessageFilter
{
    private DesignerSession _session;
    private double _zoom = 1.0;
    private Panel _surface = new();
    private Panel _header = new();
    private Panel _menuBar = new();
    private Panel _client = new();
    private Panel _tray = new();
    private readonly Dictionary<FrmControl, Control> _visuals = new();
    private readonly List<Control> _adornments = new();
    // Selection frame = four edge panels in the overlay layer
    // (CanvasOverlay: never parented into a designed control —
    // TabControl throws ArgumentException on a child Panel).
    private readonly Dictionary<FrmControl, List<Panel>> _frames = new();
    private readonly List<(FrmControl Control, string Handle, Panel Grip)>
        _grips = new();
    private readonly List<Panel> _guides = new();

    // Drag state: one gesture at a time (move / resize /
    // rubber-band), start point+bounds captured at Begin.
    // State machine + mouse routing policy: CanvasMouseRouting
    // (Designer.Core, headless-tested).
    private readonly CanvasGestureMachine _gesture = new();
    private Panel? _rubberPanel;
    // Bounds of every selected control at gesture start, so Esc
    // can restore the exact pre-gesture layout (move or resize).
    private readonly Dictionary<FrmControl, TwipRect>
        _gestureStartBounds = new();
    private Control? _gestureSender;     // captured mouse sender
    private string? _hoverHandle;        // resize handle under mouse
    private Label? _sizeIndicator;       // live W×H chip while resizing
    private bool _restoringGesture;      // Esc-restore in progress
    private bool _handlingChange;        // OnSessionChanged guard
    private bool _changePending;         // queued re-raise
    private ContextMenuStrip? _contextMenu; // shown popup (see
    // DesignerContextMenuLifetime: disposed only on the deferred
    // tick after Closed, never inside Closed itself)
    // Deferred OCX property-change notifications (dispid per
    // control), coalesced onto one BeginInvoke round.
    private readonly HashSet<(FrmControl Control, int DispId)>
        _pendingOcxNotify = new();
    private bool _ocxNotifyScheduled;
    // OLE palette drag in progress: mouse messages belong to
    // the drag-drop machinery, not the gesture filter.
    private bool _paletteDragActive;
    // VB6 toolbox placement (2026-12-15): a toolbox click arms
    // a tool here; the next click/drag on the form places it
    // (drawn rectangle, or default size on a plain click), then
    // the tool returns to the Pointer. Esc/right-click cancels.
    // State + rectangle math: ToolboxPlacement (Designer.Core).
    private readonly ToolboxToolState _toolboxTool = new();
    private Panel? _placementPanel;
    private Point _placementStartPx;   // form-client pixels
    private FrmControl? _placementParent;
    private Point _placementOriginPx;  // parent top-left, client px
    private FrmControl? _placementClicked;
    private bool _placementDragging;
    private DateTime _lastPlacementAt = DateTime.MinValue;
    // OCX internal-edit mode (VB6-like): state machine in
    // Designer.Core; snapshot taken on entry, synced on exit.
    private readonly OcxInternalEditMachine _internalEdit = new();
    // Live OCX hosts preserved across Rebuild, keyed by the
    // model control. Rebuild used to destroy and recreate every
    // OCX from the stored .frx blob on ANY document change —
    // including the change raised by the internal-edit exit
    // sync itself — so when blob capture/load was lossy
    // (fpSpread stream Save E_FAIL) the just-typed sheet state
    // vanished on exit even though the live control held it.
    // The live host is now authoritative in-session; persisted
    // state is re-applied only when the stored blob actually
    // changed under it (undo / reopen), tracked by fingerprint.
    private readonly Dictionary<FrmControl, VbAxHost>
        _preservedOcxHosts = new();
    private readonly HashSet<VbAxHost> _reusedOcxHosts = new();
    private readonly Dictionary<VbAxHost, string>
        _ocxHostBlobFingerprint = new();
    // Fingerprint of the blob most recently captured FROM
    // this live host (internal-edit exit / save capture),
    // not yet consumed by a rebuild. The exit sync writes
    // that blob to the model and raises Changed BEFORE the
    // sync caller can record the new fingerprint, so the
    // rebuild saw "stored changed under it" and reloaded
    // the just-captured blob into the live host — Read
    // clobbered the workbook (sheet2's input landed in
    // sheet1, 2026-12-16). A stored blob matching the
    // captured fingerprint is the live host's own state:
    // never reload it. Consumed on first rebuild so a
    // later undo/redo to the same bytes still reloads.
    private readonly Dictionary<VbAxHost, string>
        _ocxCapturedBlobFingerprint = new();
    // Last scalar/Font values applied to each live host
    // (name -> signature). On a preserved-host rebuild
    // where the blob is NOT reloaded, only scalars whose
    // model value changed since last apply are re-set
    // (2026-12-16 audit): re-applying every .frm scalar
    // unconditionally let a stale context value clobber
    // live state the exit sync had not updated in the
    // model — e.g. Sheet=1 in the .frm flipping the user
    // back from sheet2 right after internal-edit exit,
    // with the next save capture then persisting the
    // clobbered workbook. Inspector edits still reach the
    // host: they change the model value, hence signature.
    private readonly Dictionary<VbAxHost,
        Dictionary<string, string>> _ocxAppliedScalars = new();
    private readonly Dictionary<FrmControl, bool>
        _ocxReloadPersisted = new();
    private OcxPropertySnapshot? _internalEditSnapshot;
    private bool _rebuildDeferredWhileEditing;
    // OCX controls whose live state was edited (internal edit
    // / property page) but whose exit capture did not prove a
    // stored blob change. Save All re-captures these (and any
    // live-dirty control) before writing files, so persistence
    // does not depend on the Esc-exit capture alone
    // (2026-12-15: edit -> Save All -> close -> reopen lost
    // the edit; capture only ran on exit, and a bag-only or
    // failed exit capture was never retried).
    private readonly HashSet<FrmControl> _ocxCapturePending =
        new();

    /// <summary>Display DPI scale (1.0 = 96 DPI). Handle/band sizes
    /// are constant physical size: they scale with DPI, not zoom.</summary>
    private double DpiScale => Math.Max(0.5, DeviceDpi / 96.0);

    /// <summary>Double-click on a control: create/open its default
    /// event handler (MainForm shows the code).</summary>
    public event Action<FrmControl, string>? HandlerRequested;

    /// <summary>Context-menu "Properties": the shell focuses the
    /// Object Inspector for this control.</summary>
    public event Action<FrmControl>? PropertiesRequested;

    /// <summary>The armed toolbox tool changed (null = Pointer):
    /// placement completed/cancelled, or a tool was armed. The
    /// shell syncs the palette highlight and status text.</summary>
    public event Action<PaletteItem?>? ToolboxToolChanged;

    /// <summary>OCX hosting attempt results (hosted real control /
    /// placeholder + specific reason / activation failure). The IDE
    /// shell routes this to the Output log; deduped per control so
    /// canvas rebuilds don't spam it. Subscribing replays the
    /// current entries (the first Rebuild runs in the constructor,
    /// before the shell can subscribe).</summary>
    public event Action<string>? DiagnosticLog
    {
        add
        {
            _diagnosticLog += value;
            if (value is not null)
            {
                foreach (var line in _ocxLogged.Values)
                    value(line);
                // Non-deduped lines from the constructor
                // Rebuild (restore/persist evidence on
                // reopen) used to vanish before the shell
                // subscribed — reopen showed no restore
                // line at all (2026-12-16). Replay once,
                // then clear: a second subscriber must not
                // re-emit the constructor lines.
                foreach (var line in _ocxLogReplay)
                    value(line);
                _ocxLogReplay.Clear();
            }
        }
        remove => _diagnosticLog -= value;
    }

    private Action<string>? _diagnosticLog;

    private readonly Dictionary<string, string> _ocxLogged = new();
    private readonly Dictionary<FrmControl, string> _ocxReasons =
        new();

    private void LogOcxOnce(string controlName, string line)
    {
        if (_ocxLogged.TryGetValue(controlName, out var previous) &&
            previous == line)
            return;
        _ocxLogged[controlName] = line;
        _diagnosticLog?.Invoke(line);
    }

    // Bounded replay buffer for LogOcx lines emitted before
    // the shell subscribes (constructor Rebuild on reopen).
    private readonly List<string> _ocxLogReplay = new();

    /// <summary>Non-deduped diagnostic (property-page sync
    /// results: every edit session reports its own outcome).</summary>
    private void LogOcx(string line)
    {
        if (_diagnosticLog is null)
        {
            _ocxLogReplay.Add(line);
            if (_ocxLogReplay.Count > 200)
                _ocxLogReplay.RemoveAt(0);
        }
        _diagnosticLog?.Invoke(line);
    }

    /// <summary>Live-value getter for snapshot/sync: Font as
    /// StdFont values, Picture as image bytes, everything else
    /// via IDispatch get.</summary>
    private static object? ReadLiveOcxValue(VbAxHost host,
        AxProperty property)
    {
        // Snapshot/sync reads every eligible property through
        // IDispatch: breadcrumb each one so a native crash in a
        // getter names the exact property.
        OcxBreadcrumb.Mark(
            $"snapshot read {host.Name}.{property.Name} " +
            $"(dispid={property.DispId})");
        if (property.Type.IsFont)
            return host.GetOcxFont(property.Name,
                    property.DispId) is { } font
                ? new AxFontValue(font.Name, font.Size,
                    font.Bold, font.Italic,
                    font.Underline, font.Strikethrough,
                    font.Weight, font.Charset)
                : null;
        if (property.Type.IsPicture)
            return host.GetOcxPictureBytes(
                property.Name, property.DispId);
        return host.GetOcxProperty(property.Name,
            property.DispId);
    }

    /// <summary>Persisted-state capture for exit/close sync.
    /// The designer exit path never calls an in-process
    /// IPersistStream/IPersistStorage/IPersistFile Save
    /// (host.SaveOcxBlob): F1Book's stream Save faults with
    /// ExecutionEngineException — an uncatchable native
    /// fault, not an HRESULT — on Esc exit even after
    /// UIDeactivate, via the raw OleSaveToStream path, when
    /// its property bag was incomplete and capture fell
    /// back to the stream chain (2026-12-15, cell edit
    /// working, Esc exit killed the IDE).
    ///
    /// Capture order (2026-12-16 isolated Save):
    ///   1. vendor save-to-file from the live control
    ///      (document state: cells/sheets),
    ///   2. property bag from the live control,
    ///   3. MuseVB.OcxSaveHelper: a separate process at the
    ///      OCX's bitness hosts a fresh instance, applies
    ///      stored blob + vendor blob + bag + .frm scalars,
    ///      and calls the control's Save THERE. Success
    ///      stores the canonical stream blob VB6 would have
    ///      written; a fault kills only the helper (CLSID
    ///      blocklisted, IDE keeps the vendor/bag capture).
    /// The helper blob is adopted only when its input was
    /// complete (vendor blob captured, or a complete bag):
    /// reconstruction from incomplete input could replace
    /// stored state with less than the live host holds.
    /// Policy (OcxPropertySync.DecideExitCapture) still
    /// governs the bag fallback when no helper blob lands.</summary>
    private byte[]? CaptureLiveOcxBlob(FrmControl control,
        VbAxHost host, string phase)
    {
        // Only the LATEST capture may claim "captured from
        // this live host" at the next rebuild: a fingerprint
        // left over from an earlier capture (identical-to-
        // stored, failed, or never consumed because no
        // rebuild followed) would wrongly skip a later
        // undo/redo reload landing on those bytes, while
        // the live host holds different state (2026-12-16
        // audit). Clear first; success paths re-record.
        _ocxCapturedBlobFingerprint.Remove(host);
        LogOcx(
            $"ActiveX: {control.Name} persist capture " +
            $"({phase}) starting (vendor save-to-file, then " +
            "property bag, then isolated Save helper; no " +
            "in-process Save/OcxState getter)");
        // Vendor save-to-file first (2026-12-15): the
        // property bag does not carry F1Book cell data, so
        // internal-edit changes were lost on Save All ->
        // close -> reopen even though exit no longer
        // faulted. Sheet controls persist their document
        // through ordinary dispatch methods (F1Book
        // Write/Read, fpSpread SaveToFile/LoadFromFile);
        // discovery is generic over the type library and
        // every attempt is logged by the host. Scalar sync
        // still runs beside this, so .frm properties the
        // vendor file does not carry are not lost.
        byte[]? vendorBlob = null;
        if (_session.ActiveXInfoFor(control) is { } model)
        {
            var candidates = VendorStateDiscovery.Discover(
                model.Library, model.CoClass,
                out var discoveryNotes);
            foreach (var note in discoveryNotes)
                LogOcx(
                    $"ActiveX: {control.Name} persist " +
                    $"capture ({phase}): vendor discovery: " +
                    note);
            if (candidates.Count > 0)
            {
                LogOcx(
                    $"ActiveX: {control.Name} persist " +
                    $"capture ({phase}): vendor candidate(s) " +
                    string.Join(", ", candidates.Select(c =>
                        c.SaveMethod + "/" + c.LoadMethod)));
                vendorBlob = host.TryCaptureVendorState(candidates);
                LogOcx(
                    $"ActiveX: {control.Name} persist " +
                    $"capture ({phase}): vendor " +
                    (vendorBlob is not null
                        ? "state " +
                          OleObjectBlob.Fingerprint(vendorBlob)
                        : "capture produced nothing"));
            }
            else
                LogOcx(
                    $"ActiveX: {control.Name} persist " +
                    $"capture ({phase}): no vendor " +
                    "save/load method pair in type library " +
                    "(see vendor discovery lines above)");
        }
        // Property bag from the live control (object values
        // converted recursively by TrySaveOcxPropertyBag:
        // pictures to bytes, nested IPersistPropertyBag
        // objects to nested bags). AxHost.OcxState capture
        // was tried 2026-12-15 and F1Book still faulted
        // inside `state = OcxState;` — every in-process
        // form of Save faults, hence the helper below.
        var bagEntries = host.TrySaveOcxPropertyBag();
        byte[]? bag = null;
        IReadOnlyList<string> droppedNames =
            Array.Empty<string>();
        var bagComplete = false;
        if (bagEntries is { Count: > 0 })
        {
            bag = BagBytesLogged(control, bagEntries, phase,
                out droppedNames);
            bagComplete = droppedNames.Count == 0;
        }

        // Isolated Save: only with complete input (vendor
        // document state, or a complete bag). The helper
        // reconstructs a fresh instance from stored blob +
        // vendor blob + bag + scalars and Saves there.
        if ((vendorBlob is not null || bagComplete) &&
            TryCaptureViaSaveHelper(control, host, phase,
                vendorBlob, bag) is { } helperBlob)
        {
            _ocxCapturedBlobFingerprint[host] =
                OleObjectBlob.Fingerprint(helperBlob);
            return helperBlob;
        }
        if (vendorBlob is not null)
        {
            _ocxCapturedBlobFingerprint[host] =
                OleObjectBlob.Fingerprint(vendorBlob);
            return vendorBlob;
        }
        // Sheet-cell dispatch capture (2026-12-16): vendor
        // rejected + no property bag (F1Book) left NOTHING
        // capturing the cells — the helper above is gated on
        // complete input, which this control can never
        // supply — and internal-edit changes reset on
        // save/close/reopen again. Cells are dispatch state;
        // capture them directly. An empty capture only
        // replaces a stored cell blob (user cleared the
        // sheet): replacing unknown stored state with empty
        // cells, or dirtying a no-op exit with an empty
        // blob, would both be regressions.
        if (host.TryCaptureSheetCells() is { } cellState)
        {
            var storedProperty =
                control.GetProperty("OleObjectBlob");
            var storedBlob = storedProperty is null
                ? null
                : _session.ReadFrxBlob(storedProperty);
            var storedCells = storedBlob is null
                ? null
                : OleObjectBlob.UnwrapSheetCells(storedBlob);
            if (cellState.Entries.Count > 0 ||
                storedCells is { Entries.Count: > 0 })
            {
                var cellBlob =
                    OleObjectBlob.WrapSheetCells(cellState);
                LogOcx(
                    $"ActiveX: {control.Name} persist " +
                    $"capture ({phase}): sheet-cell state " +
                    $"{cellState.Entries.Count} cell(s), " +
                    OleObjectBlob.Fingerprint(cellBlob));
                _ocxCapturedBlobFingerprint[host] =
                    OleObjectBlob.Fingerprint(cellBlob);
                return cellBlob;
            }
            LogOcx(
                $"ActiveX: {control.Name} persist capture " +
                $"({phase}): sheet-cell capture empty and " +
                "no stored cell state; not stored");
        }
        if (bag is null || bagEntries is null)
        {
            LogOcx(
                $"ActiveX: {control.Name} persist capture " +
                $"({phase}): no property bag state; blob " +
                "capture skipped, stored blob untouched, " +
                "scalar sync + live host carry the edit");
            return null;
        }
        switch (OcxPropertySync.DecideExitCapture(
                    hasBag: true, bagEntries.Count,
                    droppedNames.Count))
        {
            case OcxExitCapture.SkipAllDropped:
                LogOcx(
                    $"ActiveX: {control.Name} persist " +
                    $"capture ({phase}): property bag " +
                    $"dropped all {droppedNames.Count} " +
                    "object value(s) (" +
                    string.Join(", ", droppedNames) +
                    "); blob capture skipped, stored blob " +
                    "untouched, scalar sync + live host " +
                    "carry the edit");
                return null;
            case OcxExitCapture.UsePropertyBag
                when droppedNames.Count > 0:
                LogOcx(
                    $"ActiveX: {control.Name} persist " +
                    $"capture ({phase}): incomplete " +
                    "property bag accepted; dropped " +
                    $"{droppedNames.Count} object value(s) " +
                    "(" + string.Join(", ", droppedNames) +
                    ") — that state survives in-session " +
                    "in the live host but may not survive " +
                    "save/reopen; in-process stream Save " +
                    "not called");
                // Record the captured fingerprint like the
                // vendor/complete-bag paths (2026-12-16
                // audit): without it the sync's rebuild saw
                // "stored changed under it" and re-applied
                // this incomplete bag over the live host,
                // clobbering exactly the dropped-object
                // state the log says survives in-session.
                _ocxCapturedBlobFingerprint[host] =
                    OleObjectBlob.Fingerprint(bag);
                return bag;
            default:
                LogOcx(
                    $"ActiveX: {control.Name} persist " +
                    $"capture ({phase}): complete property " +
                    "bag; in-process stream Save not called");
                _ocxCapturedBlobFingerprint[host] =
                    OleObjectBlob.Fingerprint(bag);
                return bag;
        }
    }

    /// <summary>Run the isolated Save helper for one control
    /// and return its stream blob, or null with the reason
    /// logged (helper missing/crashed/timed out/refused —
    /// the caller falls back to the vendor/bag capture, the
    /// IDE never dies with the helper).</summary>
    private byte[]? TryCaptureViaSaveHelper(FrmControl control,
        VbAxHost host, string phase, byte[]? vendorBlob,
        byte[]? bag)
    {
        if (_session.ActiveXInfoFor(control) is not { } model)
            return null;
        var storedProperty = control.GetProperty("OleObjectBlob");
        var storedBlob = storedProperty is null
            ? null
            : _session.ReadFrxBlob(storedProperty);
        // A stored vendor blob is superseded by the fresh
        // vendor capture; sending both would let the stale
        // document state depersist first for nothing.
        if (vendorBlob is not null && storedBlob is not null &&
            OleObjectBlob.UnwrapVendorState(storedBlob)
                is not null)
            storedBlob = null;
        var scalars = new List<OcxSaveScalar>();
        foreach (var property in control.Properties)
        {
            if (property.IsBlock ||
                property.Value is null or
                    FrmValue.FrxReference ||
                OcxPropertySync.IsVolatile(property.Name))
                continue;
            var descriptor = model.CoClass
                .FindProperty(property.Name);
            if (descriptor is not { IsIndexed: false } ||
                !(descriptor.CanPut || descriptor.CanPutRef))
                continue;
            switch (property.Value)
            {
                case FrmValue.String text:
                    scalars.Add(new OcxSaveScalar(property.Name,
                        descriptor.DispId, "string",
                        Text: text.Value));
                    break;
                case FrmValue.Number number:
                    scalars.Add(new OcxSaveScalar(property.Name,
                        descriptor.DispId, "number",
                        Number: number.Value));
                    break;
            }
        }
        var request = new OcxSaveRequest(
            model.CoClass.Clsid.ToString("B"),
            model.Library.Name + "." + model.CoClass.Name,
            control.Name,
            model.Library.Path ?? host.OcxFilePath,
            model.Library.Bitness switch
            {
                AxBitness.X64 or AxBitness.Arm64 => 64,
                _ => 32,
            },
            storedBlob, vendorBlob, bag, scalars);
        LogOcx(
            $"ActiveX: {control.Name} persist capture " +
            $"({phase}): isolated Save helper starting " +
            $"(stored {OleObjectBlob.Fingerprint(storedBlob)}, " +
            $"vendor {OleObjectBlob.Fingerprint(vendorBlob)}, " +
            $"bag {OleObjectBlob.Fingerprint(bag)}, " +
            $"{scalars.Count} scalar(s))");
        if (OcxSaveHelperClient.TrySave(request,
                out var blob, out var error) && blob is not null)
        {
            LogOcx(
                $"ActiveX: {control.Name} persist capture " +
                $"({phase}): isolated Save helper produced " +
                $"stream blob {OleObjectBlob.Fingerprint(blob)}");
            return blob;
        }
        LogOcx(
            $"ActiveX: {control.Name} persist capture " +
            $"({phase}): isolated Save helper produced " +
            $"nothing ({error}); falling back to " +
            "vendor/property-bag capture");
        return null;
    }

    private byte[] BagBytesLogged(FrmControl control,
        IReadOnlyList<(string Name, object? Value)> entries,
        string phase, out IReadOnlyList<string> droppedNames)
    {
        var bag = BagBytes(control, entries, out droppedNames);
        LogOcx(
            $"ActiveX: {control.Name} persist capture " +
            $"({phase}) -> property bag, {entries.Count} " +
            "entries (" +
            string.Join(", ", entries.Take(12).Select(e => e.Name)) +
            (entries.Count > 12
                ? $", +{entries.Count - 12} more" : "") +
            "), " + OleObjectBlob.Fingerprint(bag));
        return bag;
    }

    private byte[] BagBytes(FrmControl control,
        IReadOnlyList<(string Name, object? Value)> entries,
        out IReadOnlyList<string> droppedNames)
    {
        var diagnostics = new List<string>();
        var bag = OcxPropertySync
            .BagBytesFromEntries(entries, diagnostics);
        // Diagnostics are "<Name>: object value (<type>) ..."
        // (BagBytesFromEntries); surface the names so the
        // exit log says exactly what state was dropped.
        droppedNames = diagnostics
            .Select(line => line.Split(':')[0])
            .ToList();
        foreach (var line in diagnostics)
            LogOcxOnce(control.Name + "\nbag" + line,
                $"ActiveX: {control.Name}." + line);
        return bag;
    }

    /// <summary>Snapshot the live OCX BEFORE its property pages /
    /// a verb opens (or before internal-edit UI activation), so
    /// the post-dialog/exit sync persists only what actually
    /// changed. SCALAR-ONLY: no persisted-state blob capture
    /// here — F1Book's IPersistStream Save faults with
    /// ExecutionEngineException while UI-activated
    /// (OleSaveToStream on internal-edit entry, 2026-12-15),
    /// so no Save call runs at entry/pre-dialog at all. The
    /// blob is captured once at exit/close, after
    /// UIDeactivate (SyncOcxFromLive), diffing against the
    /// stored .frx blob. Isolated: a snapshot failure logs
    /// and returns null (sync then falls back to model
    /// comparison) — it never blocks the dialog/entry.</summary>
    private OcxPropertySnapshot? CaptureOcxSnapshot(
        FrmControl control, VbAxHost host)
    {
        try
        {
            var snapshot = _session.CaptureOcxSnapshot(control,
                property => ReadLiveOcxValue(host, property),
                blobGetter: null, captureBlob: false);
            if (snapshot is not null)
                LogOcx(
                    $"ActiveX: {control.Name} scalar-only " +
                    "snapshot taken (blob capture deferred " +
                    "to exit/close after UIDeactivate)");
            return snapshot;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            LogOcx(
                $"ActiveX: {control.Name} pre-dialog snapshot " +
                $"failed: {ex.Message.Split('\n')[0]}");
            return null;
        }
    }

    /// <summary>Read the live OCX back into the designer model
    /// after its property pages / a verb closed (or internal
    /// edit exited). Callers UIDeactivate FIRST
    /// (host.DeactivateOcxUi): the blob capture inside must
    /// run deactivated — Save faults while UI-activated
    /// (F1Book 2026-12-15). Sync-eligible
    /// type-library properties via IDispatch plus the persisted
    /// state, diffed against the pre-dialog
    /// <paramref name="snapshot"/> so only dialog edits reach
    /// .frm/.frx (one undo step, document dirty; the Changed
    /// notification rebuilds canvas + inspector). ANY sync
    /// failure is isolated here: the control stays hosted, the
    /// designer continues, the error goes to Output only —
    /// never a placeholder swap (fpSpread font-dialog
    /// regression, 2026-12-14).</summary>
    private void SyncOcxFromLive(FrmControl control, VbAxHost host,
        OcxPropertySnapshot? snapshot, string phase = "exit")
    {
        try
        {
            var result = _session.SyncOcxProperties(control,
                property => ReadLiveOcxValue(host, property),
                () => CaptureLiveOcxBlob(control, host, phase),
                snapshot);
            // Pending only when persistence is unproven:
            // a changed blob was written, an identical
            // capture (BlobInSync) proves the stored blob
            // already equals live state. Treating identical
            // as unproven kept the control pending forever,
            // so every Save All re-ran the full scored
            // vendor capture (2026-12-16 audit).
            if (result.BlobChanged || result.BlobInSync)
                _ocxCapturePending.Remove(control);
            else
                _ocxCapturePending.Add(control);
            // The model blob now matches the live host (or the
            // capture failed and the live host is the only copy):
            // record its fingerprint so the rebuild this sync
            // triggers preserves the host instead of reloading
            // stale persisted state over the user's input.
            _ocxHostBlobFingerprint[host] =
                StoredBlobFingerprint(control);
            LogOcx(
                $"ActiveX: {control.Name} sync done: changed=[" +
                string.Join(", ", result.Changed) +
                $"], blobChanged={result.BlobChanged}, " +
                $"stored blob {StoredBlobFingerprintShort(control)}, " +
                $"document dirty={_session.IsDirty}");
            foreach (var line in result.Diagnostics)
                if (line.Contains("OleObjectBlob"))
                    // Every edit session reports its own blob
                    // outcome; deduping hid repeat failures.
                    LogOcx("ActiveX: " + line);
                else if (line.Contains("write-only at design time"))
                    LogOcxOnce(control.Name + "\nwriteonly",
                        "ActiveX: " + line);
                else
                    LogOcx("ActiveX: " + line);
            if (result.AnyChange)
                LogOcx(
                    $"ActiveX: {control.Name} property-page " +
                    $"edits synced to .frm/.frx: " +
                    string.Join(", ", result.Changed) +
                    " (document dirty; undo available)");
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Live state is uncaptured: Save All must retry.
            _ocxCapturePending.Add(control);
            LogOcx(
                $"ActiveX: {control.Name} read-back sync " +
                $"failed: {ex.Message.Split('\n')[0]}");
        }
    }

    /// <summary>Capture live OCX state before Save All /
    /// build / close writes files. If internal edit is still
    /// active, exit it first (its exit sync captures); then
    /// blob-only re-capture every control whose exit capture
    /// did not prove a stored change or that reported live
    /// changes. Every step logs to Output so a lost edit can
    /// be traced: discovery verdict, capture attempts, stored
    /// fingerprint, document dirty.</summary>
    public void CaptureLiveOcxStateForSave()
    {
        if (_internalEdit.IsEditing)
        {
            LogOcx("ActiveX: save requested during internal " +
                "edit; exiting internal edit to capture state");
            ExitOcxInternalEdit(OcxInternalEditExit.SaveRequested);
        }
        var targets = _visuals
            .Where(kv => kv.Value is VbAxHost &&
                (_ocxCapturePending.Contains(kv.Key) ||
                 _session.IsOcxLiveDirty(kv.Key)))
            .Select(kv => (Control: kv.Key,
                           Host: (VbAxHost)kv.Value))
            .ToList();
        if (targets.Count == 0)
        {
            LogOcx("ActiveX: save capture: no OCX control " +
                "with uncaptured live state");
            return;
        }
        foreach (var (control, host) in targets)
        {
            try
            {
                LogOcx(
                    $"ActiveX: {control.Name} save capture " +
                    $"starting (stored blob " +
                    $"{StoredBlobFingerprintShort(control)}, " +
                    $"liveDirty=" +
                    $"{_session.IsOcxLiveDirty(control)})");
                var result = _session.CaptureOcxBlobOnly(
                    control,
                    () => CaptureLiveOcxBlob(control, host,
                        "save"));
                if (result.BlobChanged || result.BlobInSync)
                    _ocxCapturePending.Remove(control);
                else
                    // Failed/no-state capture of a liveDirty-
                    // only control: stay pending so the next
                    // Save All retries (session Save clears
                    // liveDirty unconditionally; without
                    // pending the edit was never recaptured
                    // and was lost on close/reopen).
                    _ocxCapturePending.Add(control);
                _ocxHostBlobFingerprint[host] =
                    StoredBlobFingerprint(control);
                LogOcx(
                    $"ActiveX: {control.Name} save capture " +
                    $"done: blobChanged={result.BlobChanged}, " +
                    $"stored blob " +
                    $"{StoredBlobFingerprintShort(control)}, " +
                    $"document dirty={_session.IsDirty}");
                foreach (var line in result.Diagnostics)
                    LogOcx("ActiveX: " + line);
            }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                _ocxCapturePending.Add(control);
                LogOcx(
                    $"ActiveX: {control.Name} save capture " +
                    $"failed: {ex.GetType().Name}: " +
                    ex.Message.Split('\n')[0] +
                    " (save continues; live host preserved)");
            }
        }
    }

    /// <summary>Enter design-time internal edit for a hosted
    /// OCX: snapshot first (exit sync diffs against it), select
    /// it, adornment switches to the edit border + hint, focus
    /// goes to the OCX. Mouse/keyboard then pass through.</summary>
    private bool EnterOcxInternalEdit(FrmControl control,
        VbAxHost? host)
    {
        if (host is null || _gesture.IsActive ||
            _toolboxTool.IsArmed)
            return false;
        if (!_internalEdit.TryEnter(control, hostedOcx: true))
            return false;
        OcxBreadcrumb.Mark(
            $"EnterOcxInternalEdit({control.Name}) begin; " +
            $"breadcrumb log: {OcxBreadcrumb.FilePath}");
        try
        {
            if (!_session.IsSelected(control) ||
                _session.Selection.Count != 1)
                _session.Select(control);
            DrawAdornments();
            // Scalar-only snapshot BEFORE UI activation, and
            // no blob capture at entry at all: F1Book's
            // IPersistStream Save faults with
            // ExecutionEngineException while UI-activated
            // (OleSaveToStream, 2026-12-15) — the entry
            // snapshot used to run after activation and
            // capture the blob, which is exactly where it
            // died. Exit captures the blob after
            // UIDeactivate and diffs against the stored .frx
            // blob, so persistence needs no entry blob.
            OcxBreadcrumb.Mark(
                $"EnterOcxInternalEdit({control.Name}) -> " +
                "CaptureOcxSnapshot (scalar-only)");
            _internalEditSnapshot =
                CaptureOcxSnapshot(control, host);
            // Full OLE UI activation + focus on the OCX window:
            // mouse pass-through alone leaves sheet cells dead
            // (F1Book 2026-12-14, scrollbar only), and so does
            // ambient UserMode=False (2026-12-15: entered, but
            // only scrollbars moved) — SetOcxInternalEditActive
            // flips UserMode=True before activation and exit
            // restores False after the capture.
            OcxBreadcrumb.Mark(
                $"EnterOcxInternalEdit({control.Name}) -> " +
                "SetOcxInternalEditActive(true)");
            host.SetOcxInternalEditActive(true);
            LogOcx($"ActiveX: {control.Name} internal edit " +
                "mode (Esc or click outside to exit and sync)");
            OcxBreadcrumb.Mark(
                $"EnterOcxInternalEdit({control.Name}) done");
            return true;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Entry must never take the IDE down (2026-12-14:
            // clicking internal edit terminated the program).
            // Roll the mode back, best-effort deactivate, log.
            _internalEdit.Exit(OcxInternalEditExit.Disposed);
            _internalEditSnapshot = null;
            try { host.SetOcxInternalEditActive(false); }
            catch (Exception) { /* best-effort rollback */ }
            LogOcx(
                $"ActiveX: {control.Name} internal edit entry " +
                $"failed: {ex.GetType().Name}: " +
                ex.Message.Split('\n')[0] +
                " (designer continues)");
            try { DrawAdornments(); }
            catch (Exception) { /* best-effort rollback */ }
            return false;
        }
    }

    /// <summary>Exit internal edit: sync live state back like
    /// property-page close (snapshot diff, one undo), process
    /// notifications deferred during editing, rebuild.</summary>
    private void ExitOcxInternalEdit(OcxInternalEditExit reason)
    {
        var control = _internalEdit.Exit(reason);
        if (control is null) return;
        OcxBreadcrumb.Mark(
            $"ExitOcxInternalEdit({control.Name}, {reason}) begin");
        var snapshot = _internalEditSnapshot;
        _internalEditSnapshot = null;
        var deferred = _rebuildDeferredWhileEditing;
        _rebuildDeferredWhileEditing = false;
        try
        {
            if (deferred)
                LogOcx($"ActiveX: {control.Name} internal " +
                    "edit exited; deferred designer changes " +
                    "applied");
            if (_visuals.TryGetValue(control, out var visual) &&
                visual is VbAxHost host)
            {
                // UIDeactivate FIRST, then sync/capture, then
                // restore UserMode=False. F1Book's
                // IPersistStream Save faults with
                // ExecutionEngineException while UI-activated
                // (OleSaveToStream, 2026-12-15) and still
                // faulted on Esc exit after UIDeactivate when
                // the edit had run in design mode, and again
                // on Esc exit (2026-12-15, cell edit working)
                // when an incomplete property bag fell back
                // to the stream chain — capture now runs
                // deactivated, in the user mode the edit ran
                // in, property-bag ONLY (no in-process
                // stream/storage/file Save on this path).
                // UIDeactivate also commits any in-progress
                // cell edit in a well-behaved sheet control
                // before its state is read back. Persistence
                // does not depend on the capture alone: the
                // live host is preserved across the rebuild
                // below (fingerprint check in
                // SyncOcxFromLive / host preservation), so
                // even a failed capture keeps the typed state
                // in-session instead of reloading the old
                // .frx blob over it. Each step isolated: a
                // deactivate/sync failure logs and the exit
                // still completes.
                try
                {
                    OcxBreadcrumb.Mark(
                        $"ExitOcxInternalEdit({control.Name})" +
                        " -> DeactivateOcxUi");
                    if (!host.IsDisposed)
                        host.DeactivateOcxUi();
                }
                catch (Exception ex)
                    when (ex is not OutOfMemoryException)
                {
                    LogOcx(
                        $"ActiveX: {control.Name} internal " +
                        $"edit deactivate failed: " +
                        ex.Message.Split('\n')[0]);
                }
                try
                {
                    OcxBreadcrumb.Mark(
                        $"ExitOcxInternalEdit({control.Name})" +
                        " -> SyncOcxFromLive (deactivated, " +
                        "UserMode still True for capture)");
                    using (host.FreezeOcxEventScope())
                        SyncOcxFromLive(control, host, snapshot);
                }
                catch (Exception ex)
                    when (ex is not OutOfMemoryException)
                {
                    LogOcx(
                        $"ActiveX: {control.Name} internal " +
                        $"edit exit sync failed: " +
                        ex.Message.Split('\n')[0]);
                }
                finally
                {
                    // Back to plain design state only after
                    // the capture: internal edit ran with
                    // ambient UserMode=True (cells accept
                    // input only then, F1Book 2026-12-15).
                    try
                    {
                        if (!host.IsDisposed)
                            host.RestoreDesignAmbientUserMode();
                    }
                    catch (Exception ex)
                        when (ex is not OutOfMemoryException)
                    {
                        LogOcx(
                            $"ActiveX: {control.Name} " +
                            "UserMode restore failed: " +
                            ex.Message.Split('\n')[0]);
                    }
                }
            }
            if (_pendingOcxNotify.Count > 0 &&
                IsHandleCreated && !_ocxNotifyScheduled)
            {
                _ocxNotifyScheduled = true;
                BeginInvoke(ProcessOcxNotify);
            }
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            LogOcx(
                $"ActiveX: {control.Name} internal edit exit " +
                $"failed: {ex.GetType().Name}: " +
                ex.Message.Split('\n')[0] +
                " (designer continues)");
        }
        try { Focus(); }
        catch (Exception ex)
            when (ex is not OutOfMemoryException) { }
        try { Rebuild(); }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            LogOcx(
                $"ActiveX: {control.Name} rebuild after " +
                $"internal edit failed: " +
                ex.Message.Split('\n')[0]);
        }
    }

    private bool IsOverInternalEditControl(Point screenPoint)
    {
        if (_internalEdit.Control is not { } control ||
            !_visuals.TryGetValue(control, out var visual) ||
            !visual.IsHandleCreated)
            return false;
        var rect = new Rectangle(
            visual.PointToScreen(Point.Empty), visual.Size);
        return rect.Contains(screenPoint);
    }

    public DesignCanvas(DesignerSession session)
    {
        _session = session;
        AutoScroll = true;
        BackColor = Theme.Background;
        AllowDrop = true;
        TabStop = true; // keyboard focus for Esc-cancel during drags
        MouseDown += OnCanvasMouseDown;
        MouseMove += OnMouseMove;
        MouseUp += OnMouseUp;
        _session.Changed += OnSessionChanged;
        DragEnter += (_, e) =>
        {
            _paletteDragActive =
                e.Data?.GetDataPresent(typeof(PaletteItem)) == true;
            e.Effect = _paletteDragActive
                ? DragDropEffects.Copy : DragDropEffects.None;
        };
        DragOver += (_, e) =>
        {
            _paletteDragActive =
                e.Data?.GetDataPresent(typeof(PaletteItem)) == true;
            e.Effect = _paletteDragActive
                ? DragDropEffects.Copy : DragDropEffects.None;
        };
        DragLeave += (_, _) => _paletteDragActive = false;
        DragDrop += (_, e) =>
        {
            _paletteDragActive = false;
            OnPaletteDrop(null, e);
        };
        // Intercept mouse messages aimed at foreign child windows
        // of designed visuals (the real OCX window inside
        // VbAxHost, inner parts of custom/.NET controls): they
        // never reach the visual's MouseDown/Move/Up handlers, so
        // without this the control eats select/drag/double-click.
        Application.AddMessageFilter(this);
        Rebuild();
    }

    /// <summary>OCX hosts detached instead of disposed when
    /// a canvas/project closes. AxHost.Dispose drives OLE
    /// teardown (IOleObject.Close/SetClientSite) into the
    /// control, and F1Book faults uncatchably in its Save —
    /// Close Project terminated the whole IDE
    /// (2026-12-15). Detaching and keeping the host alive
    /// (hidden, unparented) leaks one host per closed
    /// project view but the IDE stays up; the process exit
    /// reclaims it. Breadcrumb names each orphan.</summary>
    private static readonly List<VbAxHost> OrphanedOcxHosts =
        new();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _internalEdit.Exit(OcxInternalEditExit.Disposed);
            var hosts = _preservedOcxHosts.Values
                .Concat(_visuals.Values.OfType<VbAxHost>())
                .Distinct().ToList();
            foreach (var host in hosts)
            {
                try
                {
                    OcxBreadcrumb.Mark(
                        $"DesignCanvas.Dispose: orphan OCX " +
                        $"host {host.Name} (no Dispose)");
                    host.Parent?.Controls.Remove(host);
                    host.Visible = false;
                    lock (OrphanedOcxHosts)
                        OrphanedOcxHosts.Add(host);
                }
                catch (Exception ex)
                    when (ex is not OutOfMemoryException)
                {
                    LogOcx(
                        $"ActiveX: {host.Name} detach on " +
                        $"close failed: " +
                        ex.Message.Split('\n')[0]);
                }
            }
            _preservedOcxHosts.Clear();
            _visuals.Clear();
            Application.RemoveMessageFilter(this);
            _contextMenu?.Dispose();
            _contextMenu = null;
        }
        base.Dispose(disposing);
    }

    // ---- designer mouse + cursor ownership ---------------------------
    //
    // Routing policy (which messages, swallow or pass, which
    // cursor) is CanvasMouseRouting in Designer.Core; this is
    // only the Win32 translation. The owner of a mouse point is
    // decided GEOMETRICALLY (innermost/front-most shown visual
    // containing the point), not by HWND ancestry: an OCX whose
    // in-place window is parented to the site/client instead of
    // the AxHost wrapper, a windowless OCX, or one covering only
    // part of its host bounds routes exactly like a standard
    // control. Ancestry is only a fallback for child windows
    // extending outside the visual's bounds. WM_SETCURSOR is
    // intercepted too — answering it is cursor ownership;
    // setting Cursor.Current on mouse-move alone lets the OCX
    // restore its own cursor right after (the per-OCX move-cross
    // difference, 2026-12-14). Adornments (grips/frame) and
    // designer surfaces outside any designed control keep their
    // existing handler path; popups/dialogs (different root
    // window, or a WinForms control outside this canvas) are
    // never stolen.

    private const int WmSetCursor = 0x0020;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmMouseWheel = 0x020A;
    private const int WmContextMenu = 0x007B;
    private const int MkLButton = 0x0001;
    private const int GaRoot = 2;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr child);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, int flags);

    bool IMessageFilter.PreFilterMessage(ref Message m)
    {
        // Internal edit: Esc exits (keyboard otherwise belongs
        // to the OCX); mouse over the edit control passes
        // through untouched; a button-down outside exits+syncs
        // and is consumed.
        if (_internalEdit.IsEditing)
        {
            if ((m.Msg == 0x0100 || m.Msg == 0x0104) &&
                m.WParam.ToInt64() == 0x1B) // WM_KEYDOWN Esc
            {
                ExitOcxInternalEdit(OcxInternalEditExit.Escape);
                return true;
            }
            var editKind = m.Msg switch
            {
                WmLButtonDown => DesignerMouseMessage.LeftDown,
                WmRButtonDown => DesignerMouseMessage.RightDown,
                _ => DesignerMouseMessage.Other,
            };
            if (editKind != DesignerMouseMessage.Other &&
                !IsOverInternalEditControl(MousePosition))
            {
                var consume = _internalEdit.DecideWhileEditing(
                    editKind, overEditControl: false) ==
                    DesignerMouseAction.Swallow;
                ExitOcxInternalEdit(
                    OcxInternalEditExit.ClickOutside);
                return consume;
            }
            return false; // OCX owns mouse/keyboard/cursor
        }
        // Toolbox placement: Esc returns to the Pointer tool
        // wherever focus sits in this window (palette button,
        // canvas, inspector) — VB6. A modal dialog keeps its Esc.
        if (_toolboxTool.IsArmed &&
            (m.Msg == 0x0100 || m.Msg == 0x0104) &&
            m.WParam.ToInt64() == 0x1B &&
            FindForm() is { } ownerForm &&
            Form.ActiveForm == ownerForm)
        {
            CancelToolboxTool();
            return true;
        }
        var kind = m.Msg switch
        {
            WmSetCursor => DesignerMouseMessage.SetCursor,
            WmMouseMove => DesignerMouseMessage.Move,
            WmLButtonDown => DesignerMouseMessage.LeftDown,
            WmLButtonUp => DesignerMouseMessage.LeftUp,
            WmLButtonDblClk => DesignerMouseMessage.LeftDoubleClick,
            WmRButtonDown => DesignerMouseMessage.RightDown,
            WmRButtonUp => DesignerMouseMessage.RightUp,
            WmMouseWheel => DesignerMouseMessage.Wheel,
            WmContextMenu => DesignerMouseMessage.ContextMenu,
            _ => DesignerMouseMessage.Other,
        };
        if (kind == DesignerMouseMessage.Other) return false;
        // Palette drag-drop owns the mouse until the drop.
        if (_paletteDragActive && !_gesture.IsActive)
            return false;
        // Placement drag running: same mouse ownership as a
        // move/resize gesture — tracked by screen position over
        // any window (a real OCX under the rectangle must not
        // eat the move/up), crosshair locked, other buttons
        // swallowed.
        if (_placementDragging)
        {
            switch (kind)
            {
                case DesignerMouseMessage.Move:
                    UpdatePlacement(
                        _client.PointToClient(MousePosition),
                        (m.WParam.ToInt64() & MkLButton) != 0
                            ? MouseButtons.Left
                            : MouseButtons.None);
                    return true;
                case DesignerMouseMessage.LeftUp:
                    FinishPlacement(
                        _client.PointToClient(MousePosition));
                    return true;
                case DesignerMouseMessage.SetCursor:
                    Cursor.Current = Cursors.Cross;
                    return true;
                default:
                    return true;
            }
        }
        if (_gesture.IsActive)
        {
            // Gesture running: the designer owns the mouse for
            // every control kind (CanvasMouseRouting). Move/up
            // are fed to the gesture by SCREEN position whatever
            // window they were aimed at — designed visual, foreign
            // OCX child, adornment/guide panel, surface, outside
            // the canvas — so OCX drag tracking is identical to a
            // standard control's and never depends on capture
            // sticking to the AxHost wrapper. The cursor stays
            // locked to the gesture. Other buttons are swallowed:
            // nothing else starts mid-gesture.
            var gestureAction = CanvasMouseRouting.Decide(kind,
                DesignerMouseTarget.OutsideCanvas,
                gestureActive: true);
            if (gestureAction == DesignerMouseAction.PassThrough)
                return false;
            if (gestureAction == DesignerMouseAction.DesignerCursor)
                Cursor.Current = MapCursor(
                    CanvasMouseRouting.GestureCursor(
                        _gesture.Kind, _gesture.ResizeHandle));
            else if (gestureAction ==
                     DesignerMouseAction.DesignerGesture)
            {
                if (kind == DesignerMouseMessage.Move)
                {
                    var buttons =
                        (m.WParam.ToInt64() & MkLButton) != 0
                            ? MouseButtons.Left
                            : MouseButtons.None;
                    HandleGestureMove(
                        _client.PointToClient(MousePosition),
                        buttons);
                }
                else // LeftUp
                    FinishGesture();
            }
            return true; // swallowed either way
        }
        // Non-client cursor queries (scrollbars, borders) are
        // not the designer's, even where a scrolled visual's
        // rect extends underneath them.
        if (kind == DesignerMouseMessage.SetCursor &&
            (m.LParam.ToInt64() & 0xFFFF) != 1) // HTCLIENT
            return false;
        // Adornment windows (grips/frame edges) are front-most
        // designer UI: their own handlers run, but the cursor
        // over them is still designer-decided (resize shape).
        if (FindAdornment(m.HWnd) is { } adornment)
        {
            if (kind == DesignerMouseMessage.SetCursor)
            {
                if (_toolboxTool.IsArmed)
                {
                    Cursor.Current = Cursors.Cross;
                    return true;
                }
                var adornPoint =
                    adornment.PointToClient(MousePosition);
                UpdateHover(adornment, new MouseEventArgs(
                    MouseButtons.None, 0,
                    adornPoint.X, adornPoint.Y, 0));
                Cursor.Current = adornment.Cursor;
                return true;
            }
            return false;
        }
        if (FindMouseOwner(m.HWnd, MousePosition) is not { } owner)
            return false; // not ours: normal delivery
        var (control, visual, target) = owner;
        // Armed toolbox tool over a designed control (incl. a
        // real OCX's foreign window): the click draws/places the
        // new control instead of selecting/moving this one, the
        // cursor is the placement crosshair, right-click cancels
        // back to the Pointer (VB6).
        if (_toolboxTool.IsArmed)
        {
            switch (kind)
            {
                case DesignerMouseMessage.LeftDown:
                    TryBeginPlacement(MousePosition, control);
                    return true;
                case DesignerMouseMessage.RightDown:
                    CancelToolboxTool();
                    return true;
                case DesignerMouseMessage.Move:
                case DesignerMouseMessage.SetCursor:
                    Cursor.Current = Cursors.Cross;
                    return true;
                case DesignerMouseMessage.LeftDoubleClick:
                case DesignerMouseMessage.LeftUp:
                case DesignerMouseMessage.RightUp:
                case DesignerMouseMessage.ContextMenu:
                case DesignerMouseMessage.Wheel:
                    return true;
                default:
                    return false;
            }
        }
        var action = CanvasMouseRouting.Decide(kind, target,
            gestureActive: false);
        switch (action)
        {
            case DesignerMouseAction.PassThrough:
                return false;
            case DesignerMouseAction.Swallow:
                return true;
            case DesignerMouseAction.DesignerCursor:
                ApplyDesignerCursor(control, visual, MousePosition);
                return true;
            case DesignerMouseAction.DesignerDoubleClick:
                if (OcxInternalEditMachine
                        .DoubleClickEntersInternalEdit(
                            KindOf(control),
                            visual is VbAxHost))
                    EnterOcxInternalEdit(control,
                        visual as VbAxHost);
                else
                    RequestDefaultHandler(control);
                return true;
            case DesignerMouseAction.DesignerContextMenu:
                // Right-down selects + shows the menu; the paired
                // WM_CONTEXTMENU is swallowed (already shown).
                if (kind == DesignerMouseMessage.RightDown)
                    ShowDesignerContextMenu(control, visual);
                return true;
            default: // DesignerGesture
                var point = visual.PointToClient(MousePosition);
                switch (kind)
                {
                    case DesignerMouseMessage.LeftDown:
                        // Unselected or selected, one gesture:
                        // OnControlMouseDown begins the move
                        // before selecting, so click-select and
                        // drag-move are the same motion (VS).
                        OnControlMouseDown(control,
                            new MouseEventArgs(MouseButtons.Left, 1,
                                point.X, point.Y, 0), visual);
                        break;
                    case DesignerMouseMessage.Move:
                        var buttons =
                            (m.WParam.ToInt64() & MkLButton) != 0
                                ? MouseButtons.Left
                                : MouseButtons.None;
                        OnMouseMove(visual,
                            new MouseEventArgs(buttons, 0,
                                point.X, point.Y, 0));
                        ApplyDesignerCursor(control, visual,
                            MousePosition);
                        break;
                    case DesignerMouseMessage.LeftUp:
                        OnMouseUp(visual,
                            new MouseEventArgs(MouseButtons.Left, 1,
                                point.X, point.Y, 0));
                        break;
                }
                return true;
        }
    }

    /// <summary>Cursor classification of a designed control.</summary>
    private DesignerControlKind KindOf(FrmControl control) =>
        control.IsForm ? DesignerControlKind.Form
        : control.IsMenu ? DesignerControlKind.Menu
        : CanvasOverlay.IsLayoutOwned(control.ShortType)
            ? DesignerControlKind.LayoutOwned
        : IsTray(control) ? DesignerControlKind.NonVisual
        : CustomControlType.IsExternalOcxType(control.TypeName)
            ? DesignerControlKind.Ocx
        : CustomControlType.IsCustom(control.TypeName)
            ? DesignerControlKind.Custom
            : DesignerControlKind.Standard;

    private static Cursor MapCursor(DesignerCursorKind kind) =>
        kind switch
        {
            DesignerCursorKind.Move => Cursors.SizeAll,
            DesignerCursorKind.ResizeNWSE => Cursors.SizeNWSE,
            DesignerCursorKind.ResizeNESW => Cursors.SizeNESW,
            DesignerCursorKind.ResizeWE => Cursors.SizeWE,
            DesignerCursorKind.ResizeNS => Cursors.SizeNS,
            _ => Cursors.Default,
        };

    /// <summary>Apply the designer cursor for a mouse point over
    /// a designed control: resize shape on the primary
    /// selection's handle band, move cross over every movable
    /// interior (selected or not, every kind/window shape),
    /// default over locked/docked/layout-owned/menu/form.
    /// Sets both the current cursor and the visual's, so no
    /// later WM_SETCURSOR answer from the control can undo it
    /// (those are intercepted and re-decided here anyway).</summary>
    private void ApplyDesignerCursor(FrmControl control,
        Control visual, Point screenPoint)
    {
        if (_toolboxTool.IsArmed)
        {
            visual.Cursor = Cursors.Cross;
            Cursor.Current = Cursors.Cross;
            return;
        }
        var point = visual.PointToClient(screenPoint);
        var handle = ResizeHitAt(visual, new MouseEventArgs(
            MouseButtons.None, 0, point.X, point.Y, 0), out _);
        if (handle != _hoverHandle)
        {
            _hoverHandle = handle;
            InvalidateGrips();
        }
        var movable = !_session.IsLocked(control) &&
            DockLayout.CanDragMove(DesignerSession.DockOf(control));
        var cursor = MapCursor(CanvasMouseRouting.HoverCursor(
            KindOf(control),
            visual is VbAxHost
                ? DesignerWindowShape.ForeignChild
                : DesignerWindowShape.OwnWindow,
            _session.IsSelected(control), movable, handle));
        visual.Cursor = cursor;
        Cursor.Current = cursor;
    }

    /// <summary>The adornment control owning this window
    /// (grip/frame edge/guide/size chip), or null.</summary>
    private Control? FindAdornment(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        foreach (var adornment in _adornments)
            if (adornment.IsHandleCreated &&
                (adornment.Handle == hwnd ||
                 IsChild(adornment.Handle, hwnd)))
                return adornment;
        if (_sizeIndicator is { IsHandleCreated: true } chip &&
            chip.Handle == hwnd)
            return chip;
        return null;
    }

    /// <summary>Owner of a mouse message: the designed control
    /// whose AREA contains the point (geometric, innermost /
    /// front-most), falling back to HWND ancestry for foreign
    /// child windows extending outside the visual's bounds.
    /// Null when the message is not the designer's: outside
    /// every designed control, aimed at a popup/dialog (other
    /// root window), or at WinForms UI outside this canvas
    /// (inspector/toolbox/menu strip) that happens to overlap
    /// the point. A native window (no WinForms control) in the
    /// same root over a designed control IS the designer's —
    /// that is exactly the OCX window parented to the site
    /// instead of the host wrapper.</summary>
    private (FrmControl Control, Control Visual,
        DesignerMouseTarget Target)? FindMouseOwner(
        IntPtr hwnd, Point screenPoint)
    {
        if (hwnd == IntPtr.Zero || !IsHandleCreated) return null;
        var geometric = FindGeometricOwner(screenPoint);
        var ancestry = FindForeignChildOwner(hwnd);
        if (geometric is { } hit)
        {
            // Only the visible client area is designer-owned:
            // a scrolled visual extending under the canvas
            // scrollbars must not steal their mouse/wheel.
            var clientScreen = new Rectangle(
                PointToScreen(Point.Empty), ClientSize);
            if (!clientScreen.Contains(screenPoint) &&
                ancestry is null)
                return null;
            var ours = hwnd == Handle || IsChild(Handle, hwnd) ||
                ancestry is not null ||
                (GetAncestor(hwnd, GaRoot) ==
                     GetAncestor(Handle, GaRoot) &&
                 Control.FromHandle(hwnd) is null);
            if (!ours) return null;
            return (hit.Control, hit.Visual,
                ancestry is not null &&
                ReferenceEquals(ancestry.Value.Control, hit.Control)
                    ? DesignerMouseTarget.ForeignChildWindow
                    : DesignerMouseTarget.DesignedControlArea);
        }
        return ancestry is { } foreign
            ? (foreign.Control, foreign.Visual,
               DesignerMouseTarget.ForeignChildWindow)
            : null;
    }

    /// <summary>Innermost/front-most shown visual whose screen
    /// rect contains the point (CanvasMouseRouting.
    /// ChooseHitCandidate), or null.</summary>
    private (FrmControl Control, Control Visual)?
        FindGeometricOwner(Point screenPoint)
    {
        var hits = new List<(FrmControl, Control)>();
        var candidates = new List<DesignerHitCandidate>();
        foreach (var (control, visual) in _visuals)
        {
            if (!visual.IsHandleCreated || !IsShown(visual))
                continue;
            var rect = new Rectangle(
                visual.PointToScreen(Point.Empty), visual.Size);
            if (rect.Width <= 0 || rect.Height <= 0 ||
                !rect.Contains(screenPoint))
                continue;
            var depth = 0;
            for (var parent = control.Parent;
                 parent is not null; parent = parent.Parent)
                depth++;
            var zOrder = visual.Parent?.Controls
                .GetChildIndex(visual) ?? 0;
            hits.Add((control, visual));
            candidates.Add(new DesignerHitCandidate(depth,
                (long)rect.Width * rect.Height, zOrder));
        }
        var winner = CanvasMouseRouting.ChooseHitCandidate(
            candidates);
        return winner >= 0 ? hits[winner] : null;
    }

    /// <summary>The designed control owning the foreign child
    /// window <paramref name="hwnd"/> (innermost visual
    /// containing it), or null. A message aimed at a designed
    /// visual itself is not foreign — geometric ownership
    /// decides that case, so an ancestor visual under a nested
    /// OCX point does not steal it.</summary>
    private (FrmControl Control, Control Visual)?
        FindForeignChildOwner(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        (FrmControl, Control)? best = null;
        var bestArea = long.MaxValue;
        foreach (var (control, visual) in _visuals)
        {
            if (!visual.IsHandleCreated) continue;
            if (visual.Handle == hwnd) continue;
            if (!IsChild(visual.Handle, hwnd)) continue;
            // Innermost owner wins (OCX inside a Frame: the OCX,
            // not the frame). Area is a reliable depth proxy here:
            // a nested visual is smaller than its container.
            var area = (long)visual.Width * visual.Height;
            if (area < bestArea)
            {
                bestArea = area;
                best = (control, visual);
            }
        }
        return best;
    }

    /// <summary>Right-click on a designed control (possibly via
    /// its foreign child window — the message filter routes it
    /// here, so it works over a real AxHost): select it (keeping
    /// an existing multi-selection it belongs to) and show the
    /// designer popup menu. Menu shape per control kind is
    /// DesignerContextMenu.Build (Designer.Core, tested); OCX
    /// entries open the control's property pages / execute its
    /// verbs. The control's own menu never shows at design
    /// time.</summary>
    private void ShowDesignerContextMenu(FrmControl control,
        Control? visual)
    {
        // Right-click with a tool armed cancels the tool (VB6);
        // it never opens the designer menu mid-placement.
        if (_toolboxTool.IsArmed)
        {
            CancelToolboxTool();
            return;
        }
        if (!_session.IsSelected(control))
            _session.Select(control);
        Focus();
        var kind = control.IsForm
            ? DesignerMenuTargetKind.Form
            : control.IsMenu
                ? DesignerMenuTargetKind.Menu
                : CustomControlType.IsCustom(control.TypeName)
                    ? DesignerMenuTargetKind.Custom
                    : CustomControlType.IsExternalOcxType(
                          control.TypeName)
                        ? DesignerMenuTargetKind.Ocx
                        : DesignerMenuTargetKind.Standard;
        var host = visual as VbAxHost;
        var hasPages = false;
        IReadOnlyList<OcxVerbInfo> verbs = Array.Empty<OcxVerbInfo>();
        if (host is not null && _session.Selection.Count <= 1)
        {
            try
            {
                hasPages = host.HasOcxPropertyPages;
                verbs = host.GetOcxVerbs()
                    .Select(v => new OcxVerbInfo(v.VerbId, v.Name,
                        v.Enabled, v.Checked)).ToList();
            }
            catch (Exception ex) when (
                ex is InvalidOperationException or
                System.Runtime.InteropServices.COMException)
            {
                // Broken OCX: menu without its entries, designer up.
                LogOcxOnce(control.Name + "\nverbs",
                    $"ActiveX: {control.Name} verb enumeration " +
                    $"failed: {ex.Message}");
            }
        }
        var canPaste = false;
        try
        {
            canPaste = Clipboard.ContainsText() &&
                DesignerSession.IsClipboardText(Clipboard.GetText());
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Clipboard busy: Paste just stays disabled.
        }
        var model = DesignerContextMenu.Build(kind,
            _session.Selection.Count, canPaste,
            locked: _session.Selection.Any(c => _session.IsLocked(c)),
            hasPages, verbs,
            canInternalEdit: host is not null);
        // Lifetime: WinForms raises Closed BEFORE dispatching the
        // clicked item's Click, so disposing the strip in Closed
        // (the old code) made every pick throw
        // ObjectDisposedException on the fpSpread popup
        // (2026-12-14). DesignerContextMenuLifetime defers
        // disposal to a posted tick that runs after the click.
        _contextMenu?.Close();
        _contextMenu?.Dispose();
        var menu = new ContextMenuStrip { Font = Theme.Ui };
        _contextMenu = menu;
        var lifetime = new DesignerContextMenuLifetime();
        foreach (var entry in model)
        {
            if (entry.Command == DesignerMenuCommand.Separator)
            {
                menu.Items.Add(new ToolStripSeparator());
                continue;
            }
            var item = new ToolStripMenuItem(entry.Text)
            {
                Enabled = entry.Enabled,
                Checked = entry.Checked,
                ShortcutKeyDisplayString = entry.Command switch
                {
                    DesignerMenuCommand.Cut => "Ctrl+X",
                    DesignerMenuCommand.Copy => "Ctrl+C",
                    DesignerMenuCommand.Paste => "Ctrl+V",
                    DesignerMenuCommand.Delete => "Del",
                    _ => "",
                },
            };
            var captured = entry;
            item.Click += (_, _) =>
            {
                if (lifetime.ItemClicked())
                    ExecuteMenuCommand(captured, control, host);
            };
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) =>
        {
            if (!lifetime.Closed()) return;
            void DisposeDeferred()
            {
                if (!lifetime.DeferredDispose()) return;
                if (_contextMenu == menu) _contextMenu = null;
                menu.Dispose();
            }
            // Posted, not synchronous: runs after the item Click
            // dispatch that follows Closed. If the canvas is
            // already gone there is no click left to protect.
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(DisposeDeferred);
            else
                DisposeDeferred();
        };
        menu.Show(MousePosition);
    }

    private void ExecuteMenuCommand(DesignerMenuItem entry,
        FrmControl control, VbAxHost? host)
    {
        // Single routing table (Designer.Core, headless-tested):
        // every enabled item executes exactly its own action;
        // OCX verbs carry their verb id to DoVerb. Isolated: a
        // menu action failure logs, never terminates the IDE.
        try
        {
        DesignerMenuDispatch.Dispatch(entry,
            new DesignerMenuActions(
                Cut: () =>
                {
                    if (_session.CutSelectionToText() is { } cut)
                        Clipboard.SetText(cut);
                },
                Copy: () =>
                {
                    if (_session.CopySelectionToText() is { } copy)
                        Clipboard.SetText(copy);
                },
                Paste: () =>
                {
                    try
                    {
                        _session.PasteFromText(
                            Clipboard.GetText());
                    }
                    catch (System.Runtime.InteropServices
                               .ExternalException)
                    {
                        // Clipboard busy: nothing pasted.
                    }
                },
                Delete: () => _session.DeleteSelection(),
                BringToFront: () =>
                {
                    if (_session.PrimarySelection is { } front)
                        _session.BringToFront(front);
                },
                SendToBack: () =>
                {
                    if (_session.PrimarySelection is { } back)
                        _session.SendToBack(back);
                },
                Lock: () => _session.ToggleLockSelection(),
                Properties: () =>
                    PropertiesRequested?.Invoke(control),
                OcxPropertyPages: () =>
                    RunOcxDialog(control, host, () =>
                        host!.ShowPropertyPages(this,
                            control.Name + " Properties")),
                OcxVerb: verbId =>
                    RunOcxDialog(control, host, () =>
                    {
                        host!.ExecuteOcxVerb(verbId, this);
                        return true;
                    }, verbId),
                OcxInternalEdit: () =>
                    EnterOcxInternalEdit(control, host),
                DefaultEventHandler: () =>
                    RequestDefaultHandler(control)));
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            LogOcx(
                $"Designer menu {entry.Command} on " +
                $"{control.Name} failed: " +
                $"{ex.GetType().Name}: " +
                ex.Message.Split('\n')[0] +
                " (designer continues)");
        }
    }

    /// <summary>Run an OCX property-pages/verb dialog with the
    /// pre-dialog snapshot + post-dialog read-back sync. The
    /// snapshot is taken only when a dialog will actually run,
    /// sync runs only when it did, and any failure is isolated
    /// to the Output log (control stays hosted).</summary>
    private void RunOcxDialog(FrmControl control,
        VbAxHost? host, Func<bool> show, int? verbId = null)
    {
        if (host is null) return;
        try
        {
            // Freeze events for snapshot + dialog + sync: edits
            // inside the dialog are persisted by the snapshot
            // sync, and notify dispatch must not rebuild the
            // canvas under the modal dialog. The host also
            // freezes inside ShowPropertyPages/ExecuteOcxVerb;
            // the freeze is ref-counted, so nesting pairs.
            using var frozen = host.FreezeOcxEventScope();
            // Scalar-only snapshot (no Save at entry — see
            // CaptureOcxSnapshot).
            var snapshot = CaptureOcxSnapshot(control, host);
            if (show())
            {
                // A verb/designer window may have UI-activated
                // the control itself; UIDeactivate before the
                // close capture, exactly like internal-edit
                // exit (Save faults while UI-activated,
                // F1Book 2026-12-15). Harmless when the
                // control was never activated (property
                // pages). A verb that flipped UserMode (none
                // do today) is restored after the sync.
                OcxBreadcrumb.Mark(
                    $"RunOcxDialog({control.Name}) close -> " +
                    "DeactivateOcxUi");
                if (!host.IsDisposed)
                    host.DeactivateOcxUi();
                try
                {
                    SyncOcxFromLive(control, host, snapshot);
                }
                finally
                {
                    if (!host.IsDisposed)
                        host.RestoreDesignAmbientUserMode();
                }
            }
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            LogOcxOnce(
                control.Name + "\n" +
                (verbId is { } id ? "verb" + id : "pages"),
                $"ActiveX: {control.Name} " +
                (verbId is { } v
                    ? $"verb {v} failed: "
                    : "property pages failed: ") +
                ex.Message.Split('\n')[0]);
        }
    }

    /// <summary>Live OCX property-change notification
    /// (IPropertyNotifySink.OnChanged / IAdviseSink data
    /// change). Queued and coalesced: the callback can arrive
    /// from inside a property get or activation, where reading
    /// back or rebuilding would recurse/destroy the host.
    /// Isolated: a notification failure logs, never crashes
    /// the designer or unwinds into the OCX.</summary>
    private void OnOcxPropertyChanged(FrmControl control,
        VbAxHost host, int dispid)
    {
        try
        {
            // Only the current visual for this control counts:
            // a host replaced by a rebuild/placeholder must not
            // dirty the document from beyond the grave.
            if (!_visuals.TryGetValue(control, out var visual) ||
                !ReferenceEquals(visual, host))
                return;
            _pendingOcxNotify.Add((control, dispid));
            // Deferred during internal edit: read-back/rebuild
            // would destroy the host mid-edit; exit syncs all.
            if (_internalEdit.IsEditingControl(control)) return;
            if (_ocxNotifyScheduled || !IsHandleCreated) return;
            _ocxNotifyScheduled = true;
            BeginInvoke(ProcessOcxNotify);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            LogOcx(
                $"ActiveX: {control.Name} property-change " +
                $"notification failed: {ex.Message.Split('\n')[0]}");
        }
    }

    private void ProcessOcxNotify()
    {
        _ocxNotifyScheduled = false;
        var pending = _pendingOcxNotify.ToList();
        _pendingOcxNotify.Clear();
        foreach (var (control, dispid) in pending)
        {
            try
            {
                if (!_visuals.TryGetValue(control, out var visual) ||
                    visual is not VbAxHost host)
                    continue;
                switch (_session.ClassifyOcxNotify(control, dispid))
                {
                    case DesignerSession.OcxNotifyDisposition
                        .SyncProperty:
                    {
                        // Read back just this property into the
                        // model: dirty via serialization, Changed
                        // refreshes canvas + inspector. Frozen so
                        // the read-back get cannot re-notify.
                        using var frozen =
                            host.FreezeOcxEventScope();
                        var result = _session
                            .SyncOcxPropertyByDispId(control, dispid,
                                property => ReadLiveOcxValue(
                                    host, property));
                        foreach (var line in result.Diagnostics)
                            LogOcx("ActiveX: " + line);
                        if (result.AnyChange)
                            LogOcx(
                                $"ActiveX: {control.Name}." +
                                string.Join(", ", result.Changed) +
                                " changed on the live control; " +
                                "synced to .frm (document dirty)");
                        break;
                    }
                    case DesignerSession.OcxNotifyDisposition
                        .MarkLiveDirty:
                        if (_session.NoteOcxLiveChange(
                                control, dispid))
                            LogOcx(
                                $"ActiveX: {control.Name} live " +
                                $"state changed (dispid {dispid}); " +
                                "document dirty");
                        break;
                    case DesignerSession.OcxNotifyDisposition
                        .Ignore:
                        break; // volatile/runtime state
                }
            }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                LogOcx(
                    $"ActiveX: {control.Name} property-change " +
                    $"sync failed: {ex.Message.Split('\n')[0]}");
            }
        }
    }

    // ---- VB6 toolbox placement -------------------------------------
    //
    // Toolbox click arms a tool; click/drag on the form places
    // it; placement returns to the Pointer. Toolbox double-click
    // adds centered. Drag-drop from the palette is unchanged
    // (drop at cursor, default size) and also returns to the
    // Pointer. Tray/menu/child items place by click on the
    // form/tray/parent instead of a drawn rectangle, so OCX,
    // custom and tray entries all keep working.

    /// <summary>The armed toolbox tool, or null (Pointer).</summary>
    public PaletteItem? ArmedToolboxTool => _toolboxTool.Selected;

    /// <summary>Arm a toolbox tool (palette click), or disarm
    /// with null (Pointer row). Any running gesture/placement
    /// drag is abandoned first.</summary>
    public void ArmToolboxTool(PaletteItem? item)
    {
        if (_internalEdit.IsEditing)
            ExitOcxInternalEdit(
                OcxInternalEditExit.SessionChanged);
        if (_gesture.IsActive) CancelGesture();
        AbandonPlacementDrag();
        if (item is null)
        {
            if (_toolboxTool.Cancel() is not null)
                ToolboxToolChanged?.Invoke(null);
        }
        else if (_toolboxTool.Select(item))
        {
            ToolboxToolChanged?.Invoke(item);
        }
        if (item is null) ResetPlacementCursors();
        else
        {
            Cursor = Cursors.Cross;
            Focus();
        }
    }

    /// <summary>Esc/right-click: back to the Pointer tool,
    /// abandoning any placement drag in progress.</summary>
    public void CancelToolboxTool()
    {
        AbandonPlacementDrag();
        if (_toolboxTool.Cancel() is not null)
            ToolboxToolChanged?.Invoke(null);
        ResetPlacementCursors();
    }

    /// <summary>Toolbox double-click: add centered at the
    /// default size and return to the Pointer.</summary>
    public void PlaceToolboxToolCentered(PaletteItem item)
    {
        AbandonPlacementDrag();
        _toolboxTool.CompletePlacement();
        _session.AddControlCentered(item);
        _lastPlacementAt = DateTime.UtcNow;
        ResetPlacementCursors();
        ToolboxToolChanged?.Invoke(null);
        Focus();
    }

    private void AbandonPlacementDrag()
    {
        _placementDragging = false;
        _placementParent = null;
        _placementClicked = null;
        if (_placementPanel is not null)
        {
            _placementPanel.Parent?.Controls.Remove(
                _placementPanel);
            _placementPanel.Dispose();
            _placementPanel = null;
        }
        Capture = false;
    }

    /// <summary>Clear placement crosshairs left on visuals by
    /// hover routing; the next hover re-decides each cursor.</summary>
    private void ResetPlacementCursors()
    {
        Cursor = Cursors.Default;
        Cursor.Current = Cursors.Default;
        foreach (var visual in _visuals.Values)
            if (visual.Cursor == Cursors.Cross)
                visual.Cursor = Cursors.Default;
        foreach (var surface in new Control[]
                 { _surface, _header, _menuBar, _client, _tray })
            if (surface.Cursor == Cursors.Cross)
                surface.Cursor = Cursors.Default;
    }

    /// <summary>Known placement containers: the form, Frame,
    /// PictureBox, TabPage, SplitterPanel, and custom controls
    /// whose base type is a container. An existing OCX/custom
    /// control under the point is NOT a parent — drawing over
    /// fpSpread places the new control on the form in front of
    /// it, never nested inside the OCX.</summary>
    private bool IsPlacementContainer(FrmControl control)
    {
        if (control.IsForm ||
            control.ShortType is "Frame" or "PictureBox" or
                "TabPage" or "SplitterPanel")
            return true;
        if (!CustomControlType.IsCustom(control.TypeName) ||
            _session.IsCustomNonVisual(control))
            return false;
        var baseType = _session.CustomInfoFor(control)
            ?.BaseTypeName ?? "";
        return baseType.Contains("Panel") ||
               baseType.Contains("UserControl") ||
               baseType.Contains("ContainerControl") ||
               baseType.Contains("GroupBox") ||
               baseType.Contains("TabPage") ||
               baseType.Contains("SplitContainer");
    }

    /// <summary>Innermost placement container under a
    /// form-client point, with its origin in client pixels.
    /// A point on a TabControl header strip resolves to its
    /// selected page, as palette drop always did.</summary>
    private (FrmControl Parent, Point OriginPx)
        FindPlacementParent(Point clientPoint)
    {
        var parent = _session.Document.Root;
        var origin = Point.Empty;
        var bestArea = long.MaxValue;
        foreach (var candidate in _session.Document.AllControls()
                     .Where(IsPlacementContainer))
        {
            if (candidate.IsForm) continue;
            if (!_visuals.TryGetValue(candidate, out var visual) ||
                !IsShown(visual))
                continue;
            var candidateOrigin = _client.PointToClient(
                visual.PointToScreen(Point.Empty));
            var rect = new Rectangle(candidateOrigin, visual.Size);
            var area = (long)rect.Width * rect.Height;
            if (rect.Contains(clientPoint) && area < bestArea)
            {
                bestArea = area;
                parent = candidate;
                origin = candidateOrigin;
            }
        }
        if (parent.IsForm)
        {
            foreach (var tabs in _session.Document.AllControls()
                         .Where(c => c.ShortType == "TabControl"))
            {
                if (!_visuals.TryGetValue(tabs, out var tabsVisual) ||
                    tabsVisual is not TabControl tabControl)
                    continue;
                var tabsOrigin = _client.PointToClient(
                    tabsVisual.PointToScreen(Point.Empty));
                if (!new Rectangle(tabsOrigin, tabsVisual.Size)
                        .Contains(clientPoint))
                    continue;
                if (tabControl.SelectedTab?.Tag is FrmControl page &&
                    _visuals.TryGetValue(page, out var pageVisual))
                {
                    parent = page;
                    origin = _client.PointToClient(
                        pageVisual.PointToScreen(Point.Empty));
                }
                break;
            }
        }
        return (parent, origin);
    }

    /// <summary>Mouse-down with a tool armed: start the
    /// placement drag (preview rectangle) when the point is a
    /// legal placement spot for this kind. Returns false when
    /// the spot does not apply (header, tray for a visual tool,
    /// ...) — the tool stays armed and the click does nothing
    /// else. The parent is decided at the start point, VB6-style:
    /// drawing from inside a Frame parents into the Frame even
    /// if the rectangle extends past it.</summary>
    private bool TryBeginPlacement(Point screenPoint,
        FrmControl? clicked)
    {
        if (_toolboxTool.Selected is not { } item ||
            _placementDragging || _gesture.IsActive)
            return false;
        var kind = _session.PlacementKindFor(item);
        var clientPoint = _client.PointToClient(screenPoint);
        var inClient = new Rectangle(Point.Empty, _client.Size)
            .Contains(clientPoint);
        var inTray = _tray.Visible && _tray.IsHandleCreated &&
            new Rectangle(_tray.PointToScreen(Point.Empty),
                _tray.Size).Contains(screenPoint);
        switch (kind)
        {
            case ToolboxPlacementKind.Draw:
            case ToolboxPlacementKind.FixedSize:
                if (!inClient) return false;
                break;
            case ToolboxPlacementKind.Tray:
                if (!inClient && !inTray) return false;
                break;
            case ToolboxPlacementKind.ChildItem:
            case ToolboxPlacementKind.Menu:
                if (!inClient && clicked is null) return false;
                break;
        }
        _placementStartPx = clientPoint;
        _placementClicked = clicked;
        (_placementParent, _placementOriginPx) =
            FindPlacementParent(clientPoint);
        _placementDragging = true;
        _placementPanel = new Panel
        {
            BackColor = Theme.AccentSoft,
            BorderStyle = BorderStyle.FixedSingle,
            // Never eats mouse: tracking arrives through the
            // message filter by screen position anyway.
            Enabled = false,
            Bounds = PlacementPreviewBounds(clientPoint),
        };
        _client.Controls.Add(_placementPanel);
        _placementPanel.BringToFront();
        Cursor.Current = Cursors.Cross;
        Focus();
        return true;
    }

    private Rectangle PlacementPreviewBounds(Point clientPoint)
    {
        var item = _toolboxTool.Selected;
        if (item is not null &&
            _session.PlacementKindFor(item) ==
                ToolboxPlacementKind.FixedSize)
            return new Rectangle(_placementStartPx,
                new Size(Math.Max(8, TwipsToPx(item.DefaultWidth)),
                    Math.Max(8, TwipsToPx(item.DefaultHeight))));
        return Rectangle.FromLTRB(
            Math.Min(_placementStartPx.X, clientPoint.X),
            Math.Min(_placementStartPx.Y, clientPoint.Y),
            Math.Max(_placementStartPx.X, clientPoint.X),
            Math.Max(_placementStartPx.Y, clientPoint.Y));
    }

    private void UpdatePlacement(Point clientPoint,
        MouseButtons buttons)
    {
        if (!_placementDragging) return;
        if (buttons != MouseButtons.Left)
        {
            // Lost mouse-up: abandon the drag, keep the tool.
            AbandonPlacementDrag();
            return;
        }
        Cursor.Current = Cursors.Cross;
        if (_placementPanel is not null)
            _placementPanel.Bounds =
                PlacementPreviewBounds(clientPoint);
    }

    /// <summary>Mouse-up ending a placement drag: place the
    /// control and return to the Pointer. Releasing outside the
    /// form client area (draw/fixed/tray) cancels just this
    /// drag — the tool stays armed for another try.</summary>
    private void FinishPlacement(Point clientPoint)
    {
        if (!_placementDragging ||
            _toolboxTool.Selected is not { } item)
        {
            AbandonPlacementDrag();
            return;
        }
        var kind = _session.PlacementKindFor(item);
        var startPx = _placementStartPx;
        var parent = _placementParent ?? _session.Document.Root;
        var originPx = _placementOriginPx;
        var clicked = _placementClicked;
        var inClient = new Rectangle(Point.Empty, _client.Size)
            .Contains(clientPoint);
        AbandonPlacementDrag();
        if (!inClient &&
            kind is ToolboxPlacementKind.Draw or
                ToolboxPlacementKind.FixedSize)
            return; // released outside: tool stays armed
        _toolboxTool.CompletePlacement();
        switch (kind)
        {
            case ToolboxPlacementKind.Draw:
            {
                var rect = ToolboxPlacement.DrawnRectTwips(
                    startPx.X, startPx.Y,
                    clientPoint.X, clientPoint.Y,
                    originPx.X, originPx.Y,
                    item.DefaultWidth, item.DefaultHeight,
                    _zoom, _session.GridTwips,
                    _session.SnapEnabled,
                    allowFlat: item.ShortType == "Line");
                _session.AddControl(item, parent,
                    rect.Left, rect.Top, rect.Width, rect.Height);
                break;
            }
            case ToolboxPlacementKind.FixedSize:
            {
                var rect = ToolboxPlacement.DrawnRectTwips(
                    startPx.X, startPx.Y, startPx.X, startPx.Y,
                    originPx.X, originPx.Y,
                    item.DefaultWidth, item.DefaultHeight,
                    _zoom, _session.GridTwips,
                    _session.SnapEnabled);
                _session.AddControl(item, parent,
                    rect.Left, rect.Top);
                break;
            }
            case ToolboxPlacementKind.Tray:
                // Next tray slot, wherever on the form/tray the
                // click landed.
                _session.AddControl(item);
                break;
            case ToolboxPlacementKind.Menu:
                _session.AddControl(item,
                    clicked is { IsMenu: true }
                        ? clicked
                        : _session.Document.Root);
                break;
            case ToolboxPlacementKind.ChildItem:
            {
                var wanted = ToolboxPlacement.WantedParentType(item);
                FrmControl? host = null;
                for (var c = clicked; c is not null; c = c.Parent)
                    if (c.ShortType == wanted)
                    {
                        host = c;
                        break;
                    }
                if (host is not null)
                    _session.AddControl(item, host);
                else
                    // Clicked elsewhere on the form: the first
                    // such parent, as the old click-add did.
                    _session.AddControl(item);
                break;
            }
        }
        _lastPlacementAt = DateTime.UtcNow;
        ResetPlacementCursors();
        ToolboxToolChanged?.Invoke(null);
        Focus();
    }

    /// <summary>Gray canvas area around the form: right-click
    /// cancels an armed tool; left-click does nothing (the tool
    /// stays armed until it is placed, Esc, or Pointer).</summary>
    private void OnCanvasMouseDown(object? sender,
        MouseEventArgs e)
    {
        if (_toolboxTool.IsArmed &&
            e.Button == MouseButtons.Right)
            CancelToolboxTool();
    }

    public void SetSession(DesignerSession session)
    {
        CancelToolboxTool();
        ExitOcxInternalEdit(OcxInternalEditExit.SessionChanged);
        _session.Changed -= OnSessionChanged;
        _session = session;
        _session.Changed += OnSessionChanged;
        Rebuild();
    }

    public double Zoom
    {
        get => _zoom;
        set { _zoom = Math.Clamp(value, 0.25, 3.0); Rebuild(); }
    }

    private int TwipsToPx(int twips) =>
        CanvasGeometry.TwipsToPx(twips, _zoom);

    private void OnSessionChanged()
    {
        // Reentrancy guard: Rebuild creates real controls (incl.
        // AxHost OCXs); anything raised back into the session
        // while handling a change queues one more round instead
        // of recursing until StackOverflow (2026-12-13).
        if (_handlingChange)
        {
            _changePending = true;
            return;
        }
        _handlingChange = true;
        try
        {
            for (var round = 0; round < 16; round++)
            {
                _changePending = false;
                OnSessionChangedCore();
                if (!_changePending) break;
            }
        }
        finally
        {
            _handlingChange = false;
            _changePending = false;
        }
    }

    private void OnSessionChangedCore()
    {
        if (_internalEdit.IsEditing)
        {
            // Never rebuild under the editing OCX; exit syncs
            // and rebuilds once.
            _rebuildDeferredWhileEditing = true;
            return;
        }
        if (_restoringGesture) return; // Esc-restore: one Rebuild after
        if (_gesture.IsActive)
        {
            // Mid-gesture: don't destroy the control under the mouse
            // (Rebuild would drop mouse capture and the MouseUp,
            // leaving the drag stuck on so the control then follows
            // the mouse to a strange place — the 2026-12-13 Windows
            // test bug). Just follow the model and redraw
            // adornments/guides. Selection adornments are recreated
            // only when the selection itself changed (select-then-
            // drag), never on every move (grip capture).
            SyncVisualPositions();
            if (AdornmentsStale()) DrawAdornments();
            else RepositionAdornments();
            DrawGuides();
        }
        else
        {
            Rebuild();
        }
    }

    // ---- rendering ------------------------------------------------------

    public void Rebuild()
    {
        HideSizeIndicator();
        _hoverHandle = null;
        // The placement preview lives in the old client panel;
        // the armed tool itself survives a rebuild.
        _placementPanel = null;
        _placementDragging = false;
        SuspendLayout();
        // Detach live OCX hosts before clearing: they survive
        // the rebuild (see _preservedOcxHosts) instead of being
        // recreated from the stored blob.
        foreach (var (control, visual) in _visuals)
            if (visual is VbAxHost host && !host.IsDisposed)
            {
                _preservedOcxHosts[control] = host;
                host.Parent?.Controls.Remove(host);
            }
        _reusedOcxHosts.Clear();
        _ocxReloadPersisted.Clear();
        Controls.Clear();
        _visuals.Clear();
        _adornments.Clear();
        _frames.Clear();
        _grips.Clear();
        _guides.Clear();

        var root = _session.Document.Root;
        var formBounds = _session.GetBounds(root);
        var clientW = Math.Max(80, TwipsToPx(formBounds.Width));
        var clientH = Math.Max(60, TwipsToPx(formBounds.Height));
        var topMenus = root.Children.Where(c => c.IsMenu).ToList();
        var menuH = topMenus.Count > 0 ? 24 : 0;
        var trayControls = _session.Document.AllControls()
            .Where(IsTray).ToList();
        var trayH = trayControls.Count > 0 ? 84 : 0;

        // OCX guidance banner: shown when any OCX control cannot be
        // hosted for real here (missing model/registration or
        // bitness mismatch), with the fix — not a silent placeholder.
        var ocxBanner = OcxBannerText(root);
        var bannerH = ocxBanner is null ? 0 : 30;
        _surface = new Panel
        {
            Location = new Point(28, 28 + bannerH),
            Size = new Size(clientW + 2, 30 + menuH + clientH + trayH + 1),
            BackColor = Theme.Surface,
            BorderStyle = BorderStyle.FixedSingle,
        };
        _header = new Panel
        {
            Location = new Point(0, 0),
            Size = new Size(clientW + 2, 30),
            BackColor = Theme.Accent,
        };
        // Form icon in the title bar, as at runtime: the form's
        // MuseVBIcon when set and loadable, the MuseVB default when
        // unset, and a "?" placeholder when the file is
        // missing/invalid (never a crash, never silent).
        var iconBox = new PictureBox
        {
            Location = new Point(7, 7),
            Size = new Size(16, 16),
            SizeMode = PictureBoxSizeMode.StretchImage,
            BackColor = Color.Transparent,
        };
        var iconState = _session.IconState(root);
        try
        {
            var iconBytes = iconState == DesignerSession.FormIconState.Ok
                ? File.ReadAllBytes(_session.FormIconPath(root)!)
                : iconState == DesignerSession.FormIconState.Unset
                    ? DefaultIcon.Bytes
                    : null;
            if (iconBytes is not null)
            {
                using var iconStream = new MemoryStream(iconBytes);
                using var icon = new Icon(iconStream, 16, 16);
                iconBox.Image = icon.ToBitmap();
            }
        }
        catch
        {
            iconState = DesignerSession.FormIconState.Invalid;
        }
        if (iconBox.Image is null)
        {
            iconBox.BackColor = Color.FromArgb(120, 255, 255, 255);
            var placeholder = new Label
            {
                Text = "?",
                ForeColor = Color.White,
                Font = Theme.UiBold,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill,
            };
            iconBox.Controls.Add(placeholder);
            iconBox.Tag = iconState; // Missing/Invalid placeholder
        }
        var title = new Label
        {
            Text = root.GetString("Caption") ?? root.Name,
            ForeColor = Color.White,
            Font = Theme.UiBold,
            AutoSize = false,
            Location = new Point(29, 6),
            Size = new Size(Math.Max(40, clientW - 109), 18),
        };
        var windowButtons = new Label
        {
            Text = "—   □   ✕",
            ForeColor = Color.White,
            Font = Theme.Ui,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleRight,
            Location = new Point(clientW - 78, 6),
            Size = new Size(72, 18),
        };
        _header.Controls.Add(iconBox);
        _header.Controls.Add(title);
        _header.Controls.Add(windowButtons);
        _header.MouseDown += (s, e) =>
            OnSurfaceMouseDown((Control)s!, e, root, rubberBand: false);
        title.MouseDown += (s, e) =>
            OnSurfaceMouseDown((Control)s!, e, root, rubberBand: false);
        iconBox.MouseDown += (s, e) =>
            OnSurfaceMouseDown((Control)s!, e, root, rubberBand: false);
        foreach (var part in new Control[]
                 { _header, title, windowButtons, iconBox })
        {
            part.MouseMove += OnMouseMove;
            part.MouseUp += OnMouseUp;
        }
        _surface.MouseMove += OnMouseMove;
        _surface.MouseUp += OnMouseUp;
        _header.DoubleClick += (_, _) => RequestDefaultHandler(root);
        _surface.Controls.Add(_header);

        if (menuH > 0)
        {
            _menuBar = new Panel
            {
                Location = new Point(1, 30),
                Size = new Size(clientW, menuH),
                BackColor = Theme.Surface,
            };
            var x = 6;
            foreach (var menu in topMenus)
            {
                var caption = (menu.GetString("Caption") ?? menu.Name)
                    .Replace("&", "");
                var item = new Label
                {
                    Text = caption,
                    Font = Theme.Ui,
                    ForeColor = Theme.Text,
                    AutoSize = true,
                    Location = new Point(x, 4),
                    Cursor = Cursors.Hand,
                    Tag = menu,
                };
                item.MouseDown += (_, e) => OnControlMouseDown(menu, e, item);
                item.MouseMove += OnMouseMove;
                item.MouseUp += OnMouseUp;
                item.DoubleClick += (_, _) => RequestDefaultHandler(menu);
                _menuBar.Controls.Add(item);
                x += item.PreferredWidth + 14;
            }
            _surface.Controls.Add(_menuBar);
        }

        _client = new Panel
        {
            Location = new Point(1, 30 + menuH),
            Size = new Size(clientW, clientH),
            BackColor = root.GetInt("BackColor") is { } back
                ? VbConvert.FromOle(back) : Theme.Surface,
            // Ambient contract: AxHost's site answers ambient
            // Back/ForeColor/Font from the immediate parent, so
            // the form client area must carry the FORM's values,
            // not the canvas theme (2026-12-14 site audit).
            ForeColor = root.GetInt("ForeColor") is { } fore
                ? VbConvert.FromOle(fore) : Theme.Text,
            Font = FontFrom(root) ?? Theme.Ui,
        };
        _client.Paint += PaintDotGrid;
        _client.MouseDown += (s, e) =>
            OnSurfaceMouseDown((Control)s!, e, root, rubberBand: true);
        _client.MouseMove += OnMouseMove;
        _client.MouseUp += OnMouseUp;
        _client.DoubleClick += (_, _) =>
        {
            if (_session.PrimarySelection == root)
                RequestDefaultHandler(root);
        };
        _surface.Controls.Add(_client);

        // Component tray: non-visual components (NotifyIcon,
        // dialogs) live here, VS-style, below the form surface.
        _tray = new Panel
        {
            Location = new Point(1, 30 + menuH + clientH),
            Size = new Size(clientW, trayH),
            BackColor = Theme.Background,
            Visible = trayH > 0,
        };
        if (trayH > 0)
        {
            _tray.Controls.Add(new Label
            {
                Text = "COMPONENT TRAY",
                Font = new Font("Segoe UI", 7.5f, FontStyle.Bold),
                ForeColor = Theme.Muted,
                Location = new Point(8, 4),
                AutoSize = true,
            });
            _tray.MouseDown += OnTrayMouseDown;
            _tray.MouseMove += OnMouseMove;
            _tray.MouseUp += OnMouseUp;
            _surface.Controls.Add(_tray);
        }

        AddVisuals(root, _client);
        // Activation failures are only known after AddVisuals tried
        // to host the real controls; pick the banner up then too.
        if (ocxBanner is null && OcxBannerText(root) is { } late)
        {
            ocxBanner = late;
            _surface.Location = new Point(_surface.Location.X,
                _surface.Location.Y + 30);
        }
        if (ocxBanner is not null)
        {
            var banner = new Label
            {
                Text = ocxBanner,
                Font = Theme.UiSmall,
                ForeColor = Theme.Accent,
                BackColor = Theme.AccentSoft,
                Location = new Point(28, 4),
                Size = new Size(Math.Max(200, clientW + 2), 26),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 8, 0),
            };
            Controls.Add(banner);
        }
        Controls.Add(_surface);
        // Preserved hosts no control claimed (deleted control,
        // session/document switch) are disposed now.
        foreach (var (control, host) in
                 _preservedOcxHosts.ToList())
            if (!_reusedOcxHosts.Contains(host))
            {
                _preservedOcxHosts.Remove(control);
                _ocxHostBlobFingerprint.Remove(host);
                _ocxCapturedBlobFingerprint.Remove(host);
                _ocxAppliedScalars.Remove(host);
                host.Dispose();
            }
        DrawAdornments();
        ResumeLayout();
    }

    private string StoredBlobFingerprint(FrmControl control)
    {
        // ALL stored .frx state, not only OleObjectBlob: a VB6
        // F1Book carries its workbook in _0.._35 $ string chunks
        // (+ _count/_ver) and fpSpread in binary SpreadDesigner,
        // with no OleObjectBlob at all (2026-12-17 calendar
        // project). Fingerprinting only OleObjectBlob reported
        // "stored blob none" for those controls, so the
        // preserved-host reload decision could never see their
        // stored state change (undo/reopen) and never reload it.
        var parts = new List<string>();
        foreach (var property in control.Properties)
        {
            if (property.Value is FrmValue.FrxReference)
                parts.Add(property.Name + "=" +
                    OleObjectBlob.Fingerprint(
                        _session.ReadFrxBlob(property)));
            else if (property.Name is "_count" or "_ver" &&
                     property.Value is FrmValue.Number number)
                parts.Add(property.Name + "=" +
                    ((int)number.Value).ToString(
                        System.Globalization.CultureInfo
                            .InvariantCulture));
        }
        return parts.Count == 0
            ? OleObjectBlob.Fingerprint(null)
            : string.Join(";", parts);
    }

    /// <summary>Log-display form of StoredBlobFingerprint.
    /// The full composite (36 chunk parts) flooded Output
    /// on every rebuild (2026-12-17 calendar log); the
    /// comparison value stays exact, the log shows part
    /// count, total bytes and one hash of the composite.</summary>
    private string StoredBlobFingerprintShort(FrmControl control)
    {
        var full = StoredBlobFingerprint(control);
        if (full == "none" || !full.Contains(';'))
            return full;
        var parts = full.Split(';');
        long totalBytes = 0;
        foreach (var part in parts)
        {
            var eq = part.IndexOf('=');
            if (eq < 0) continue;
            var rest = part[(eq + 1)..];
            var space = rest.IndexOf(' ');
            if (space > 0 && long.TryParse(rest[..space],
                    out var bytes))
                totalBytes += bytes;
        }
        var hash = OleObjectBlob.Fingerprint(
            System.Text.Encoding.UTF8.GetBytes(full));
        var hashOnly = hash[(hash.IndexOf('#') + 1)..];
        return $"{parts.Length} part(s), {totalBytes} bytes " +
               $"#{hashOnly[..8]}";
    }

    private void PaintDotGrid(object? sender, PaintEventArgs e)
    {
        if (!_session.SnapEnabled) return;
        var step = Math.Max(4, TwipsToPx(_session.GridTwips));
        using var brush = new SolidBrush(Theme.CanvasDots);
        for (var x = step; x < _client.Width; x += step)
            for (var y = step; y < _client.Height; y += step)
                e.Graphics.FillRectangle(brush, x, y, 1, 1);
    }

    /// <summary>Add child visuals. .frm order is back-to-front and
    /// WinForms puts first-added front-most, so add in reverse —
    /// same as the codegen, keeping design surface == runtime.</summary>
    private void AddVisuals(FrmControl parent, Control parentVisual)
    {
        foreach (var child in parent.Children.AsEnumerable().Reverse())
        {
            if (child.IsMenu) continue;
            if (IsTray(child))
            {
                var trayVisual = CreateVisual(child);
                _visuals[child] = trayVisual;
                _tray.Controls.Add(trayVisual);
                EndInitOcx(child, trayVisual);
                continue;
            }
            if (ControlCatalog.IsStripItem(child))
            {
                // Real item inside the strip; no separate canvas
                // visual (select it via the inspector selector).
                if (parentVisual is ToolStrip strip)
                {
                    ToolStripItem item = child.ShortType == "ToolStripButton"
                        ? new VbToolStripButton()
                        : new VbToolStripStatusLabel();
                    item.Text = (child.GetString("Caption") ?? child.Name)
                        .Replace("&", "");
                    item.Tag = child;
                    strip.Items.Insert(0, item);
                }
                continue;
            }
            if (child.ShortType == "SplitterPanel" &&
                parentVisual is SplitContainer split)
            {
                var panels = parent.Children
                    .Where(c => c.ShortType == "SplitterPanel").ToList();
                var panel = panels.IndexOf(child) == 1 ||
                            child.Name.EndsWith("Panel2",
                                StringComparison.OrdinalIgnoreCase)
                    ? split.Panel2 : split.Panel1;
                panel.Tag = child;
                _visuals[child] = panel;
                panel.MouseDown += (_, e) =>
                    OnControlMouseDown(child, e, panel);
                panel.DoubleClick += (_, _) => RequestDefaultHandler(child);
                if (child.GetInt("BackColor") is { } panelBack)
                    panel.BackColor = VbConvert.FromOle(panelBack);
                AddVisuals(child, panel);
                continue;
            }
            var visual = CreateVisual(child);
            _visuals[child] = visual;
            if (parentVisual is TabControl tabs && visual is TabPage page)
                tabs.TabPages.Add(page);
            else if (CanvasOverlay.CanParentVisual(
                         parent.ShortType, child.ShortType))
                parentVisual.Controls.Add(visual);
            else
                // Child-restricting parent with a foreign child in
                // the model (e.g. a non-TabPage nested in a
                // TabControl block): WinForms would throw
                // ArgumentException here. Route the visual to a
                // legal host instead — the model is untouched, the
                // control stays visible/selectable, and saving
                // round-trips the file as-is.
                RouteForeignChild(parent, parentVisual, visual)
                    .Controls.Add(visual);
            EndInitOcx(child, visual);
            if (ControlCatalog.IsContainer(child) ||
                child.ShortType is "TabControl" or "SplitContainer" or
                    "ToolStrip" or "StatusStrip")
                AddVisuals(child, visual);
        }
        // TabPages were added back-to-front above; restore file order.
        if (parentVisual is TabControl tabControl)
        {
            var pages = parent.Children
                .Where(c => c.ShortType == "TabPage")
                .Select(c => _visuals.TryGetValue(c, out var v)
                    ? v as TabPage : null)
                .Where(p => p is not null).Cast<TabPage>().ToList();
            tabControl.TabPages.Clear();
            tabControl.TabPages.AddRange(pages.ToArray());
            if (parent.GetInt("SelectedIndex") is { } selected &&
                selected >= 0 && selected < pages.Count)
                tabControl.SelectedIndex = selected;
        }
    }

    /// <summary>Legal visual host for a model child its parent
    /// control rejects (CanvasOverlay.CanParentVisual == false):
    /// TabControl strays render inside the selected/first TabPage,
    /// SplitContainer strays in Panel1, strip strays next to the
    /// strip. Falls back to the form client area.</summary>
    private Control RouteForeignChild(FrmControl parent,
        Control parentVisual, Control visual)
    {
        switch (parentVisual)
        {
            case TabControl tabs:
                return (Control?)tabs.SelectedTab ??
                       tabs.TabPages.Cast<TabPage>().FirstOrDefault() ??
                       _client;
            case SplitContainer split:
                return split.Panel1;
            case ToolStrip:
                return parentVisual.Parent ?? _client;
            default:
                return _client;
        }
    }

    private bool IsTray(FrmControl control) =>
        ControlCatalog.IsNonVisual(control) ||
        _session.IsCustomNonVisual(control);

    private string PlaceholderText(FrmControl control)
    {
        if (CustomControlType.IsCustom(control.TypeName))
        {
            var info = _session.CustomInfoFor(control);
            return control.Name + "\n" + control.ShortType +
                   (info is null
                       ? "\n(assembly missing)"
                       : "\n(" + info.AssemblyName + ")");
        }
        if (CustomControlType.IsExternalOcxType(control.TypeName))
            return control.Name + "\n" + control.TypeName +
                   "\n(OCX placeholder)" +
                   (OcxPlaceholderReason(control) is { } reason
                       ? "\n" + reason : "");
        return IsTray(control)
            ? control.Name + "\n" + control.ShortType
            : control.Name;
    }

    // Custom-control assemblies loaded for design-time rendering,
    // one collectible context per assembly path. Cataloging and
    // codegen never load them (metadata only); only placing/
    // rendering a control on the canvas does, isolated so a broken
    // dll yields a placeholder, not a crashed IDE.
    private static readonly Dictionary<string,
        System.Runtime.Loader.AssemblyLoadContext> CustomContexts =
        new(StringComparer.OrdinalIgnoreCase);

    private Control? TryCreateCustomVisual(FrmControl control)
    {
        var info = _session.CustomInfoFor(control);
        if (info?.AssemblyPath is not { } path || !File.Exists(path))
            return null;
        try
        {
            if (!CustomContexts.TryGetValue(path, out var context))
            {
                context = new CustomLoadContext(
                    Path.GetDirectoryName(Path.GetFullPath(path))!);
                CustomContexts[path] = context;
            }
            System.Reflection.Assembly assembly;
            using (var stream = File.OpenRead(path))
                assembly = context.LoadFromStream(stream);
            var type = assembly.GetType(info.FullTypeName);
            if (type is null ||
                Activator.CreateInstance(type) is not Control visual)
                return null;
            return visual;
        }
        catch
        {
            return null; // placeholder + message, never a crash
        }
    }

    private sealed class CustomLoadContext
        : System.Runtime.Loader.AssemblyLoadContext
    {
        private readonly string _directory;
        public CustomLoadContext(string directory)
            : base("MuseVBCustom:" + directory, isCollectible: true) =>
            _directory = directory;

        protected override System.Reflection.Assembly? Load(
            System.Reflection.AssemblyName name)
        {
            var candidate = Path.Combine(_directory, name.Name + ".dll");
            if (!File.Exists(candidate)) return null; // framework fallback
            using var stream = File.OpenRead(candidate);
            return LoadFromStream(stream);
        }
    }

    // ---- OCX real hosting ----------------------------------------------

    /// <summary>Hosting decision for this OCX control from the
    /// facts available here: model, effective bitness (model, else
    /// PE header of the registered server), registration. Pure
    /// decision logic lives in AxHosting (headless-tested).</summary>
    private AxHostingDecision OcxDecision(FrmControl control)
    {
        var model = _session.ActiveXInfoFor(control);
        string? clsid = null;
        string? serverPath = null;
        var bitness = AxBitness.Unknown;
        if (model is { } known)
        {
            clsid = known.CoClass.Clsid.ToString("B");
            serverPath = VbAxHost.RegisteredServerPath(clsid);
            bitness = known.Library.Bitness;
            if (bitness == AxBitness.Unknown &&
                serverPath is not null)
                bitness = PeBitness.ReadFile(serverPath);
        }
        return AxHosting.Decide(new AxHostingFacts(
            control.Name, control.TypeName,
            ModelPresent: model is not null,
            ModelDiagnostic: model is null
                ? _session.ActiveXDiagnostics.Count > 0
                    ? string.Join("; ", _session.ActiveXDiagnostics)
                    : _session.ActiveXTypeLibraries.Count > 0
                        // Models loaded but none provides this type:
                        // name them, so the placeholder says what is
                        // actually referenced instead of a generic
                        // "add the OCX and reopen".
                        ? $"no referenced type library provides " +
                          $"'{control.TypeName}' (loaded: " +
                          string.Join(", ", _session
                              .ActiveXTypeLibraries
                              .Select(l => l.Name)) + ")"
                        : null
                : null,
            OcxBitness: bitness,
            ProcessBitness: PeBitness.CurrentProcess,
            Registered: serverPath is not null,
            Clsid: clsid,
            RegisteredServerPath: serverPath));
    }

    /// <summary>Why this OCX control is a placeholder, or null when
    /// it hosts for real. Activation failures from the last attempt
    /// win over the pre-check decision.</summary>
    private string? OcxPlaceholderReason(FrmControl control) =>
        _ocxReasons.TryGetValue(control, out var stored)
            ? stored
            : OcxDecision(control).Reason;

    private string? OcxBannerText(FrmControl root)
    {
        foreach (var control in root.Descendants())
        {
            if (!CustomControlType.IsExternalOcxType(control.TypeName) ||
                CustomControlType.IsCustom(control.TypeName))
                continue;
            if (OcxPlaceholderReason(control) is { } reason)
                return "ActiveX: " + control.Name + " (" +
                       control.TypeName + ") is a placeholder — " +
                       reason;
        }
        return null;
    }

    /// <summary>Host the real OCX control on the design surface.
    /// Any failure (unregistered, bitness, control error) returns
    /// null and the caller shows the placeholder with the reason:
    /// the designer never crashes on a broken OCX.</summary>
    private Control? TryCreateOcxVisual(FrmControl control)
    {
        var decision = OcxDecision(control);
        if (!decision.CanHost)
        {
            _ocxReasons[control] = decision.Reason!;
            LogOcxOnce(control.Name, decision.LogLine);
            return null;
        }
        var model = _session.ActiveXInfoFor(control)!.Value;
        if (_preservedOcxHosts.TryGetValue(control,
                out var preserved) && !preserved.IsDisposed)
        {
            _reusedOcxHosts.Add(preserved);
            var stored = StoredBlobFingerprint(control);
            // Capture records the OleObjectBlob fingerprint
            // alone; the stored fingerprint is composite (all
            // .frx state), so compare against its OleObjectBlob
            // part — otherwise every capture rebuild would
            // "reload" stored fragments over the live edit.
            var storedOle = OleObjectBlob.Fingerprint(
                control.GetProperty("OleObjectBlob") is { } oleProp
                    ? _session.ReadFrxBlob(oleProp)
                    : null);
            var capturedFromLive =
                _ocxCapturedBlobFingerprint.TryGetValue(
                    preserved, out var captured) &&
                (captured == stored || captured == storedOle);
            // Consume unconditionally: the fingerprint is
            // only valid for the first rebuild after its
            // capture. Keeping a non-matching entry let a
            // later undo/redo landing on those exact bytes
            // skip its reload while the live host held the
            // pre-undo state (2026-12-16 audit) — e.g. an
            // identical save capture (no rebuild followed),
            // then undo, then redo.
            _ocxCapturedBlobFingerprint.Remove(preserved);
            var reload = !capturedFromLive &&
                         (!_ocxHostBlobFingerprint.TryGetValue(
                              preserved, out var known) ||
                          known != stored);
            _ocxReloadPersisted[control] = reload;
            if (reload || capturedFromLive)
                _ocxHostBlobFingerprint[preserved] = stored;
            LogOcx(
                $"ActiveX: {control.Name} live host preserved " +
                $"across rebuild (stored blob " +
                $"{StoredBlobFingerprintShort(control)}; " +
                (reload
                    ? "stored state changed under it, reloading"
                    : capturedFromLive
                        ? "stored blob was captured from this " +
                          "live host, no blob reload"
                        : "live state kept, no blob reload") +
                ")");
            _ocxReasons.Remove(control);
            return preserved;
        }
        try
        {
            var host = new VbAxHost(
                model.CoClass.Clsid.ToString("B"),
                model.Library.Name + "." + model.CoClass.Name,
                model.CoClass.EventInterfaceId == Guid.Empty
                    ? null
                    : model.CoClass.EventInterfaceId.ToString("B"));
            // AxHost initialization protocol (what the WinForms
            // designer generates): BeginInit before siting,
            // EndInit after the host is parented (AddVisuals).
            ((System.ComponentModel.ISupportInitialize)host)
                .BeginInit();
            // Design mode ambient: the OCX must know it is being
            // designed (UserMode = False), like VB6.
            // Unknown/extender design-time properties are logged
            // and skipped by the host, never activation failures.
            host.OcxDiagnostic += line =>
            {
                // Persistence attempt lines are per-session
                // evidence (interface/HRESULT/bytes), never
                // deduped away.
                if (line.Contains(" persist:"))
                    LogOcx(line);
                else
                    LogOcxOnce(control.Name + "\n" + line, line);
            };
            host.OcxApplyFailed += (name, _) =>
                _session.NoteOcxApplyFailure(control, name);
            // Ambient DisplayName is answered from the container
            // name / Site.Name / host Name: give the host the
            // control's name (it was never set, so the answer
            // was ""), then design-mode ambient. AmbientLocaleId
            // defaults to the current culture in the host;
            // Back/ForeColor/Font sync from the parent form
            // client area / container on siting (VbAxHost).
            host.Name = control.Name;
            host.OcxFilePath = model.Library.Path ?? "";
            host.OcxExpectedBitnessBits =
                model.Library.Bitness switch
                {
                    MuseVB.Compiler.ActiveX.AxBitness.X86 => 32,
                    MuseVB.Compiler.ActiveX.AxBitness.X64 or
                    MuseVB.Compiler.ActiveX.AxBitness.Arm64 => 64,
                    _ => 0,
                };
            host.AmbientDisplayName = control.Name;
            host.AmbientUserMode = false;
            // Bindable-property / data-change notifications from
            // the live control: deferred + coalesced, then
            // synced into the model or marked dirty (never
            // synchronous — OnChanged can fire from a property
            // get, and rebuilding mid-call would destroy the
            // host under the control).
            host.OcxPropertyChanged += dispid =>
                OnOcxPropertyChanged(control, host, dispid);
            // Do NOT force creation here: the host is not sited yet
            // (no parent, no IOleClientSite), and controls like
            // Farpoint Spread refuse or misbehave when created
            // unsited. Creation is forced in EndInitOcx, after
            // AddVisuals parents the host — the WinForms designer
            // order (BeginInit -> site -> EndInit).
            _ocxReasons.Remove(control);
            _ocxReloadPersisted[control] = true;
            _ocxHostBlobFingerprint[host] =
                StoredBlobFingerprint(control);
            LogOcxOnce(control.Name, decision.LogLine);
            return host;
        }
        catch (Exception ex) when (ex is InvalidOperationException or
                                       System.Runtime.InteropServices
                                           .COMException)
        {
            // Specific reason on the placeholder + Output log —
            // never a generic rectangle (2026-12-13).
            var (reason, log) = AxHosting.ActivationFailure(
                control.Name, control.TypeName,
                model.CoClass.Clsid.ToString("B"), ex);
            _ocxReasons[control] = reason;
            LogOcxOnce(control.Name, log);
            return null;
        }
    }

    /// <summary>Complete the AxHost BeginInit/EndInit protocol
    /// after the host is sited in its parent, then force creation
    /// so a broken OCX is swapped for the labeled placeholder
    /// (specific reason + Output log) instead of a dead rectangle.
    /// The canvas stays up either way.</summary>
    private void EndInitOcx(FrmControl control, Control visual)
    {
        if (visual is not VbAxHost host) return;
        try
        {
            // Activation + queued design-time state application
            // is not a user edit: suppress notify dispatch (the
            // host also suppresses inside its queue flush).
            using var suppressed = host.SuppressOcxPropertyNotify();
            // A preserved host already completed BeginInit/
            // EndInit in its first rebuild; repeating EndInit
            // is not part of the AxHost protocol.
            if (!_reusedOcxHosts.Contains(host))
                ((System.ComponentModel.ISupportInitialize)host)
                    .EndInit();
            host.EnsureOcx();
            // Right-click menu (incl. the OCX's property pages and
            // verbs) is built dynamically in
            // ShowDesignerContextMenu — probed there, after sited
            // creation, never assigned as a static ContextMenuStrip
            // (the foreign OCX window would eat the right-click).
        }
        catch (Exception ex) when (ex is InvalidOperationException or
                                       System.Runtime.InteropServices
                                           .COMException)
        {
            var (reason, log) = AxHosting.ActivationFailure(
                control.Name, control.TypeName, host.Clsid, ex);
            _ocxReasons[control] = reason;
            LogOcxOnce(control.Name, log);
            ReplaceWithOcxPlaceholder(control, host, reason);
        }
    }

    /// <summary>Swap a failed OCX host for the labeled placeholder
    /// in place (same parent, index, bounds and gestures), so the
    /// reason is visible on the canvas, not just in the log.</summary>
    private void ReplaceWithOcxPlaceholder(FrmControl control,
        VbAxHost host, string reason)
    {
        if (host.Parent is not { } parent) return;
        var placeholder = new VbOcxPlaceholder
        {
            OcxTypeName = control.TypeName,
            Caption = control.GetString("Caption") ?? control.Name,
            Reason = reason,
            Tag = control,
            Bounds = host.Bounds,
            Font = FontFrom(control) ?? Theme.Ui,
        };
        placeholder.MouseDown += (_, e) =>
            OnControlMouseDown(control, e, placeholder);
        placeholder.MouseMove += OnMouseMove;
        placeholder.MouseUp += OnMouseUp;
        placeholder.DoubleClick += (_, _) =>
            RequestDefaultHandler(control);
        var index = parent.Controls.GetChildIndex(host);
        parent.Controls.Remove(host);
        parent.Controls.Add(placeholder);
        parent.Controls.SetChildIndex(placeholder, index);
        _visuals[control] = placeholder;
        _preservedOcxHosts.Remove(control);
        _reusedOcxHosts.Remove(host);
        _ocxHostBlobFingerprint.Remove(host);
        _ocxCapturedBlobFingerprint.Remove(host);
        _ocxAppliedScalars.Remove(host);
        host.Dispose();
    }

    /// <summary>Apply stored .frm properties to the hosted OCX
    /// (design-time only; the model stays the source of truth).
    /// Failures are ignored per property — a misbehaving setter
    /// must not break the designer.</summary>
    private void ApplyOcxDesignProperties(FrmControl control,
        VbAxHost host, bool includePersistedState = true)
    {
        // Design-time state application is not a user edit:
        // OnChanged fired by these sets must not dirty the
        // document (queued sets are also suppressed in the
        // host's queue flush).
        using var suppressed = host.SuppressOcxPropertyNotify();
        if (_session.ActiveXInfoFor(control) is not { } model) return;
        // Preserved host, blob not reloaded: the live state
        // is authoritative, so re-set only scalars whose
        // model value changed since last apply (inspector
        // edit, sync write-back, undo). Re-applying every
        // .frm scalar let stale context values (Sheet=1)
        // clobber internal-edit state the sync had not
        // written back to the model (2026-12-16 audit).
        // New host / blob reload (includePersistedState)
        // applies everything, VB6 order.
        if (!_ocxAppliedScalars.TryGetValue(host,
                out var appliedScalars))
            _ocxAppliedScalars[host] =
                appliedScalars = new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);
        bool ShouldApplyScalar(string name, string signature)
        {
            if (!includePersistedState &&
                appliedScalars.TryGetValue(name,
                    out var previous) &&
                previous == signature)
                return false;
            appliedScalars[name] = signature;
            return true;
        }
        // A stored OleObjectBlob — sheet-cell state, vendor
        // state, or a genuine VB6 .frx blob — carries the
        // workbook content; FileName/NumSheets scalars
        // applied after it can re-initialize the workbook
        // and wipe it (sheet-cell case 2026-12-16; VB6
        // original project opening reset, same day: the
        // .frm text properties queue behind the blob and
        // flush after depersist). The blob already holds
        // both values, so skip the scalars whenever a
        // blob is being applied, not only for cell state.
        var sheetCellBlob = includePersistedState &&
            control.GetProperty("OleObjectBlob") is { } blobProp &&
            _session.ReadFrxBlob(blobProp) is { Length: > 0 };
        // Persisted state first (VB6 order): OleObjectBlob /
        // property-bag blob, Font blocks, Picture .frx data —
        // the values property-page sync wrote. Text properties
        // below then override, as in VB6 and in codegen. All of
        // these queue on the host until siting/EndInit.
        //
        // Chunked $ string state (_0.._N + _count/_ver) and
        // binary .frx properties (SpreadDesigner) are NOT
        // IDispatch members: dispatch puts answered "has no
        // member '_0'" / DISP_E_TYPEMISMATCH and the control
        // stayed initialized (2026-12-17 calendar log). VB6
        // loads them through IPersistPropertyBag::Load with
        // the whole .frm property set as the bag, so collect
        // that set and hand it to the host as one load; the
        // frx loop below then skips chunk/binary entries and
        // the scalar loop skips _count/_ver (both in the bag).
        var bagEntries = includePersistedState
            ? CollectPersistedBagEntries(control, model)
            : null;
        if (bagEntries is not null)
        {
            host.LoadPersistedPropertyBag(
                bagEntries.Select(e => e.Name).ToArray(),
                bagEntries.Select(e => e.Value).ToArray());
            LogOcx(
                $"ActiveX: {control.Name} persisted " +
                $"property-bag state queued for " +
                $"IPersistPropertyBag.Load " +
                $"({bagEntries.Count} entries; result in " +
                "persist: lines)");
        }
        foreach (var property in control.Properties)
        {
            try
            {
                if (property.IsBlock)
                {
                    var descriptor = model.CoClass
                        .FindProperty(property.Name);
                    if ((descriptor?.Type.IsFont == true ||
                         property.Name.Equals("Font",
                             StringComparison.OrdinalIgnoreCase)) &&
                        ShouldApplyScalar(
                            "FontBlock:" + property.Name,
                            string.Join("|",
                                property.GetSubString("Name"),
                                property.GetSubNumber("Size"),
                                property.GetSubNumber("Bold"),
                                property.GetSubNumber("Weight"),
                                property.GetSubNumber("Italic"),
                                property.GetSubNumber("Underline"),
                                property.GetSubNumber(
                                    "Strikethrough"))))
                        host.SetOcxFontProperty(property.Name,
                            property.GetSubString("Name") ??
                                "MS Sans Serif",
                            property.GetSubNumber("Size") ?? 8.25,
                            (property.GetSubNumber("Bold") ??
                             ((property.GetSubNumber("Weight") ??
                               400) >= 700 ? -1 : 0)) != 0,
                            (property.GetSubNumber("Italic") ??
                             0) != 0,
                            (property.GetSubNumber("Underline") ??
                             0) != 0,
                            (property.GetSubNumber("Strikethrough")
                             ?? 0) != 0);
                    continue;
                }
                if (property.Value is not FrmValue.FrxReference)
                    continue;
                // Preserved live host: its in-session state is
                // authoritative; reloading the stored blob/bag
                // here is what erased internal-edit input when
                // capture was lossy. Only a stored-blob change
                // (undo/reopen) reloads, decided in
                // TryCreateOcxVisual.
                if (!includePersistedState) continue;
                if (_session.ReadFrxBlob(property) is not
                    { Length: > 0 } blob)
                    continue;
                if (property.Value is FrmValue.FrxReference
                        { IsString: true })
                {
                    // VB6 string property stored in .frx
                    // ($"Form1.frx":0000): F1Book persists its
                    // workbook as _0.._35 string chunks. They
                    // are property-bag entries, not dispatch
                    // members — already collected into the
                    // IPersistPropertyBag.Load above.
                    continue;
                }
                else if (FrxPropertyBag.TryParse(blob) is { } bag)
                {
                    // MuseVB bag (array property / property-bag
                    // persistence): apply entries late-bound.
                    // Volatile runtime entries (a .frm polluted
                    // by the pre-snapshot sync) are never
                    // re-applied.
                    foreach (var (entryName, entryValue) in
                             bag.Entries)
                    {
                        if (OcxPropertySync.IsVolatile(entryName))
                            continue;
                        if (entryValue.Value is string or bool
                            or IConvertible)
                            host.TrySetMember(entryName,
                                entryValue.Value);
                        else if (entryValue.Value is byte[]
                                     image &&
                                 model.CoClass
                                     .FindProperty(entryName)
                                     ?.Type.IsPicture == true)
                            // Picture object converted to
                            // bytes at bag capture.
                            host.SetOcxPicture(entryName, image);
                        else if (entryValue.Kind ==
                                     AxVarType.Dispatch &&
                                 entryValue.Value is byte[]
                                     blockBytes &&
                                 FrxPropertyBag.TryParse(
                                     blockBytes) is { } nested)
                            // Nested property-bag object.
                            foreach (var (nestedName,
                                         nestedValue) in
                                     nested.Entries)
                                if (nestedValue.Value is
                                    string or bool or
                                    IConvertible)
                                    host.ApplyOcxNestedBagValue(
                                        entryName, nestedName,
                                        nestedValue.Value);
                    }
                }
                else if (property.Name.Equals("OleObjectBlob",
                             StringComparison.OrdinalIgnoreCase))
                {
                    var vendor =
                        OleObjectBlob.UnwrapVendorState(blob);
                    LogOcx(
                        $"ActiveX: {control.Name} restore " +
                        $"stored OleObjectBlob " +
                        OleObjectBlob.Fingerprint(blob) +
                        (vendor is not null
                            ? $"; vendor state via " +
                              $"{vendor.SaveMethod}/" +
                              $"{vendor.LoadMethod} " +
                              $"({vendor.FileName}, " +
                              $"{vendor.Payload.Length} bytes)"
                            : "; not vendor-tagged state"));
                    host.LoadOcxBlob(blob);
                    LogOcx(
                        $"ActiveX: {control.Name} restore " +
                        "queued/applied (see persist: lines " +
                        "for the load attempts)");
                }
                else if (model.CoClass.FindProperty(property.Name)
                             ?.Type.IsPicture != true &&
                         property.Name is not ("Picture" or "Icon"
                             or "MouseIcon" or "DragIcon"))
                {
                    // Binary .frx property (fpSpread
                    // SpreadDesigner): a property-bag entry,
                    // not a dispatch put (byte[] put answered
                    // DISP_E_TYPEMISMATCH, 2026-12-17) —
                    // already collected into the
                    // IPersistPropertyBag.Load above.
                    continue;
                }
                else
                {
                    // Picture/Icon .frx data. VB6 wraps image
                    // bytes in a 12-byte header (total-4, 'lt',
                    // data size); MuseVB sync stores raw image
                    // bytes. Strip the header when present.
                    var image = blob.Length > 12 &&
                                blob[4] == (byte)'l' &&
                                blob[5] == (byte)'t'
                        ? blob[12..]
                        : blob;
                    host.SetOcxPicture(property.Name, image);
                }
            }
            catch (Exception ex) when (
                ex is InvalidOperationException or
                System.Runtime.InteropServices.COMException)
            {
                LogOcxOnce(control.Name + "\nfrx" + property.Name,
                    $"ActiveX: {control.Name}.{property.Name} " +
                    $"stored state not applied: {ex.Message}");
            }
        }
        foreach (var property in control.Properties)
        {
            if (property.IsBlock ||
                property.Value is FrmValue.FrxReference)
                continue;
            // Volatile runtime state stored in the .frm (the
            // pre-snapshot sync wrote fpSpread's ActiveCol/hWnd/
            // Action/...): never re-apply at design time —
            // setting ActiveCol failed activation with
            // 0x8000FFFF and dropped the control to a
            // placeholder. Skipping keeps an already-polluted
            // .frm opening hosted.
            if (sheetCellBlob &&
                (property.Name.Equals("FileName",
                     StringComparison.OrdinalIgnoreCase) ||
                 property.Name.Equals("NumSheets",
                     StringComparison.OrdinalIgnoreCase)))
                continue;
            if (property.Name is "_count" or "_ver" &&
                control.Properties.Any(q =>
                    q.Value is FrmValue.FrxReference
                        { IsString: true }))
            {
                // Chunked string persistence terminator: a
                // property-bag entry served with the chunks
                // in the IPersistPropertyBag.Load above, and
                // never re-put alone on a preserved host
                // (that reassembled the workbook from a
                // consumed buffer and reset it, 2026-12-17).
                continue;
            }
            if (OcxPropertySync.IsVolatile(property.Name))
            {
                LogOcxOnce(
                    control.Name + "\nvolatile" + property.Name,
                    $"ActiveX: {control.Name}.{property.Name} " +
                    "is volatile runtime state; stored value " +
                    "not applied (not an activation failure).");
                continue;
            }
            var descriptor = model.CoClass.FindProperty(property.Name);
            var writable = descriptor is { IsIndexed: false } &&
                (descriptor.CanPut || descriptor.CanPutRef);
            // Extender properties (Height/Width/Left/Top/Visible/
            // TabIndex/Tag/Name/Container/...) belong to the
            // container, not the OCX: bounds come from the model
            // (GetBounds), the rest is inspector/model state.
            // Forwarding them via IDispatch made fpSpread fail
            // activation with DISP_E_UNKNOWNNAME (2026-12-14) —
            // VB6/VS never send them to the control.
            switch (AxExtender.Route(property.Name, writable))
            {
                case AxPropertyRoute.Host:
                case AxPropertyRoute.Skip:
                    continue;
                case AxPropertyRoute.HostAndOcxTry:
                    // BackColor/ForeColor applied after the loop
                    // through the host (which forwards if present);
                    // Caption/MousePointer try-forward here.
                    if (property.Name.Equals("Caption",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        var caption =
                            control.GetString("Caption") ?? "";
                        if (ShouldApplyScalar("Caption", caption))
                            host.Caption = caption;
                    }
                    else if (property.Name.Equals("MousePointer",
                                 StringComparison.OrdinalIgnoreCase) &&
                             control.GetInt("MousePointer") is { } mp &&
                             ShouldApplyScalar("MousePointer",
                                 mp.ToString(
                                     System.Globalization
                                         .CultureInfo
                                         .InvariantCulture)))
                        host.MousePointer = mp;
                    continue;
            }
            object? value = property.Value switch
            {
                FrmValue.String text => text.Value,
                FrmValue.Number number => descriptor is not null &&
                    descriptor.Type.Kind == AxVarType.Boolean
                    ? number.Value != 0
                    : number.Value,
                _ => null,
            };
            if (value is null) continue;
            if (!ShouldApplyScalar(property.Name,
                    value.GetType().Name + ":" +
                    Convert.ToString(value,
                        System.Globalization.CultureInfo
                            .InvariantCulture)))
                continue;
            try
            {
                if (writable)
                    host.SetOcxProperty(descriptor!.Name,
                        descriptor.DispId, value,
                        (int)descriptor.Type.Kind);
                else
                    // Unknown to the type library: late-bound try;
                    // a missing member is logged + skipped by the
                    // host, never an activation failure.
                    host.TrySetMember(property.Name, value);
            }
            catch (Exception ex) when (ex is InvalidOperationException
                                           or System.Runtime
                                               .InteropServices
                                               .COMException)
            {
                // Design-time only; queued sets are guarded in
                // VbAxHost.FlushQueue the same way. Remember
                // the failure so sync stops re-persisting it.
                _session.NoteOcxApplyFailure(control,
                    property.Name);
            }
        }
        if (control.GetInt("BackColor") is { } back &&
            ShouldApplyScalar("BackColor",
                back.ToString(System.Globalization
                    .CultureInfo.InvariantCulture)))
            host.BackColor = back;
        if (control.GetInt("ForeColor") is { } fore &&
            ShouldApplyScalar("ForeColor",
                fore.ToString(System.Globalization
                    .CultureInfo.InvariantCulture)))
            host.ForeColor = fore;
    }

    /// <summary>The .frm property set as VB6 property-bag
    /// entries, when the control carries chunked $ string
    /// state or a binary .frx property — the two shapes
    /// only IPersistPropertyBag::Load can consume. Null
    /// otherwise (plain scalars keep the dispatch path).
    /// Entries: chunks as strings (VT_BSTR), binary payload
    /// as byte[] (host reconstructs the VB6 object form or
    /// serves VT_ARRAY|VT_UI1), Font block as VbAxFontInfo
    /// (StdFont), scalars typed (bool/int/double/string),
    /// underscore persistence (_ExtentX/_Version/_StockProps/
    /// _count/_ver) included, host extender geometry
    /// excluded. Codegen parity: WinFormsCodeGen.
    /// EmitPersistedPropertyBag.</summary>
    private List<(string Name, object? Value)>?
        CollectPersistedBagEntries(FrmControl control,
            (AxTypeLibrary Library, AxCoClass CoClass) model)
    {
        var entries = new List<(string, object?)>();
        var hasBagState = false;
        foreach (var property in control.Properties)
        {
            if (property.IsBlock)
            {
                var descriptor = model.CoClass
                    .FindProperty(property.Name);
                if (descriptor?.Type.IsFont == true ||
                    property.Name.Equals("Font",
                        StringComparison.OrdinalIgnoreCase))
                    entries.Add((property.Name,
                        new VbAxFontInfo(
                            property.GetSubString("Name") ??
                                "MS Sans Serif",
                            property.GetSubNumber("Size") ?? 8.25,
                            (property.GetSubNumber("Bold") ??
                             ((property.GetSubNumber("Weight") ??
                               400) >= 700 ? -1 : 0)) != 0,
                            (property.GetSubNumber("Italic") ??
                             0) != 0,
                            (property.GetSubNumber("Underline") ??
                             0) != 0,
                            (property.GetSubNumber(
                                "Strikethrough") ?? 0) != 0,
                            (int)(property.GetSubNumber("Weight") ??
                                  400),
                            (int)(property.GetSubNumber("Charset") ??
                                  0))));
                continue;
            }
            if (property.Value is FrmValue.FrxReference reference)
            {
                if (_session.ReadFrxBlob(property) is not
                        { Length: > 0 } blob)
                    continue;
                if (reference.IsString)
                {
                    entries.Add((property.Name,
                        SourceText.DecodeAnsiString(
                            FrxFile.Payload(blob))));
                    hasBagState = true;
                }
                else if (!property.Name.Equals("OleObjectBlob",
                             StringComparison
                                 .OrdinalIgnoreCase) &&
                         FrxPropertyBag.TryParse(blob) is null &&
                         model.CoClass.FindProperty(property.Name)
                             ?.Type.IsPicture != true &&
                         property.Name is not ("Picture" or "Icon"
                             or "MouseIcon" or "DragIcon"))
                {
                    entries.Add((property.Name,
                        FrxFile.Payload(blob)));
                    hasBagState = true;
                }
                continue;
            }
            if (property.Name is "Left" or "Top" or "Width" or
                "Height" or "Name" or "Index" or "TabIndex" or
                "TabStop" or "Enabled" or "Visible" or "Tag" or
                "Container" or "Parent" or "ToolTipText" or
                "HelpContextID" or "WhatsThisHelpID" or
                "DragMode" or "DragIcon" or "MuseVBDock" or
                "MuseVBAnchors")
                continue;
            object? value = property.Value switch
            {
                FrmValue.String text => text.Value,
                FrmValue.Number number =>
                    model.CoClass.FindProperty(property.Name)
                        ?.Type.Kind == AxVarType.Boolean
                        ? number.Value != 0
                        : number.Value == Math.Truncate(
                              number.Value) &&
                          Math.Abs(number.Value) <= int.MaxValue
                            ? (int)number.Value
                            : number.Value,
                _ => null,
            };
            if (value is not null)
                entries.Add((property.Name, value));
        }
        return hasBagState ? entries : null;
    }

    private Control CreateVisual(FrmControl control)
    {
        Control visual;
        if (CustomControlType.IsCustom(control.TypeName))
        {
            visual = TryCreateCustomVisual(control) ?? new Panel();
        }
        else if (CustomControlType.IsExternalOcxType(control.TypeName))
        {
            visual = TryCreateOcxVisual(control) ??
                new VbOcxPlaceholder
                {
                    OcxTypeName = control.TypeName,
                    Caption = control.GetString("Caption") ??
                              control.Name,
                    Reason = OcxPlaceholderReason(control) ??
                             "real control could not be created " +
                             "(see Output log)",
                };
        }
        else
        {
            visual = control.ShortType switch
            {
            "Label" => new VbLabel(),
            "TextBox" => new VbTextBox(),
            "CommandButton" => new VbButton(),
            "CheckBox" => new VbCheckBox(),
            "OptionButton" => new VbOptionButton(),
            "ComboBox" => new VbComboBox(),
            "ListBox" => new VbListBox(),
            "Frame" => new VbFrame(),
            "PictureBox" => new VbPictureBox(),
            "Image" => new VbImage(),
            "HScrollBar" => new VbHScrollBar(),
            "VScrollBar" => new VbVScrollBar(),
            "Shape" => new VbShape(),
            "Line" => new VbLine(),
            "DataGrid" or "DataGridView" => new VbDataGrid(),
            "TreeView" => new VbTreeView(),
            "ListView" => new VbListView(),
            "TabControl" => new VbTabControl(),
            "TabPage" => new VbTabPage(),
            "DateTimePicker" => new VbDateTimePicker(),
            "NumericUpDown" => new VbNumericUpDown(),
            "RichTextBox" => new VbRichTextBox(),
            "ProgressBar" => new VbProgressBar(),
            "TrackBar" => new VbTrackBar(),
            "MonthCalendar" => new VbMonthCalendar(),
            "SplitContainer" => new VbSplitContainer(),
            "ToolStrip" => new VbToolStrip(),
            "StatusStrip" => new VbStatusStrip(),
                _ => new Panel(), // Timer / tray placeholder + unknown
            };
        }
        visual.Tag = control;
        if (visual is not VbAxHost)
            // Container visuals carry the ambient font for any
            // OCX nested inside: the control's own Font block,
            // else the form's, else theme (site audit).
            visual.Font = FontFrom(control) ??
                          FontFrom(_session.Document.Root) ??
                          Theme.Ui;
        ApplyDesignProperties(control, visual);
        var bounds = _session.GetBounds(control);
        visual.Bounds = IsTray(control)
            ? new Rectangle(TwipsToPx(bounds.Left),
                18 + TwipsToPx(bounds.Top), 92, 52)
            : new Rectangle(
                TwipsToPx(bounds.Left), TwipsToPx(bounds.Top),
                Math.Max(6, TwipsToPx(bounds.Width)),
                Math.Max(6, TwipsToPx(bounds.Height)));
        // Design-time: controls must not act (a Button must not click,
        // a TextBox must not take typing). Mouse gestures are ours.
        // A preserved OCX host already carries these handlers
        // from its first rebuild; wiring again would double
        // every gesture.
        if (visual is not VbAxHost reusedHost ||
            !_reusedOcxHosts.Contains(reusedHost))
        {
            visual.MouseDown +=
                (_, e) => OnControlMouseDown(control, e, visual);
            visual.MouseMove += OnMouseMove;
            visual.MouseUp += OnMouseUp;
            visual.DoubleClick += (_, _) =>
            {
                if (OcxInternalEditMachine
                        .DoubleClickEntersInternalEdit(
                            KindOf(control), visual is VbAxHost))
                    EnterOcxInternalEdit(control,
                        visual as VbAxHost);
                else
                    RequestDefaultHandler(control);
            };
        }
        // Disabled controls receive no mouse events in WinForms, so
        // keep everything enabled and neutralize editing instead.
        switch (visual)
        {
            case VbTextBox textBox: textBox.ReadOnly = true; break;
            case VbComboBox comboBox:
                comboBox.DropDownStyle = ComboBoxStyle.Simple; break;
            case VbCheckBox checkBox: checkBox.AutoCheck = false; break;
            case VbOptionButton optionButton:
                optionButton.AutoCheck = false; break;
            case VbDataGrid dataGrid: dataGrid.ReadOnly = true; break;
            case VbRichTextBox richText: richText.ReadOnly = true; break;
            case VbTreeView tree: tree.LabelEdit = false; break;
            case VbListView list: list.LabelEdit = false; break;
        }
        return visual;
    }

    private void ApplyDesignProperties(FrmControl control, Control visual)
    {
        var caption = control.GetString("Caption");
        switch (visual)
        {
            case VbLabel label:
                label.Caption = caption ?? control.Name;
                label.AutoSize = false;
                if (control.GetInt("Alignment") is { } alignment)
                    label.TextAlign = alignment switch
                    {
                        1 => ContentAlignment.TopRight,
                        2 => ContentAlignment.TopCenter,
                        _ => ContentAlignment.TopLeft,
                    };
                break;
            case VbButton button:
                button.Caption = (caption ?? control.Name).Replace("&", "");
                break;
            case VbCheckBox check:
                check.Caption = (caption ?? control.Name).Replace("&", "");
                check.Value = control.GetInt("Value") ?? 0;
                break;
            case VbOptionButton option:
                option.Caption = (caption ?? control.Name).Replace("&", "");
                option.Value = control.GetBool("Value") ?? false;
                break;
            case VbFrame frame:
                frame.Caption = (caption ?? control.Name).Replace("&", "");
                break;
            case VbTextBox text:
                text.Text = control.GetString("Text") ?? "";
                text.MultiLine = control.GetBool("MultiLine") ?? false;
                if (control.GetString("PasswordChar") is { Length: > 0 } pw)
                    text.PasswordChar = pw[0];
                break;
            case VbComboBox combo:
                combo.Text = control.GetString("Text") ?? "";
                break;
            case VbPictureBox picture:
                picture.BorderStyle = BorderStyle.FixedSingle;
                break;
            case VbImage image:
                image.BorderStyle = BorderStyle.FixedSingle;
                break;
            case VbShape shape:
                shape.Shape = control.GetInt("Shape") ?? 0;
                shape.FillColor = control.GetInt("FillColor") ?? 0;
                shape.FillStyle = control.GetInt("FillStyle") ?? 1;
                shape.BorderColor = control.GetInt("BorderColor") ?? 0;
                break;
            case VbLine line:
                line.BorderColor = control.GetInt("BorderColor") ?? 0;
                line.X1 = control.GetInt("X1") ?? 0;
                line.Y1 = control.GetInt("Y1") ?? 0;
                line.X2 = control.GetInt("X2") ?? 0;
                line.Y2 = control.GetInt("Y2") ?? 0;
                break;
            case VbDataGrid grid:
                grid.Caption = caption ?? "";
                break;
            case VbTabPage page:
                page.Caption = (caption ?? control.Name).Replace("&", "");
                break;
            case VbRichTextBox rich:
                rich.Text = control.GetString("Text") ?? "";
                break;
            case VbProgressBar progress:
                progress.Minimum = control.GetInt("Min") ?? 0;
                progress.Maximum = Math.Max(progress.Minimum,
                    control.GetInt("Max") ?? 100);
                progress.Value = Math.Clamp(
                    control.GetInt("Value") ?? 0,
                    progress.Minimum, progress.Maximum);
                break;
            case VbTrackBar track:
                track.Minimum = control.GetInt("Min") ?? 0;
                track.Maximum = Math.Max(track.Minimum,
                    control.GetInt("Max") ?? 10);
                track.Value = Math.Clamp(control.GetInt("Value") ?? 0,
                    track.Minimum, track.Maximum);
                break;
            case VbNumericUpDown numeric:
                numeric.Minimum = control.GetNumber("Minimum") ?? 0;
                numeric.Maximum = Math.Max(numeric.Minimum,
                    control.GetNumber("Maximum") ?? 100);
                numeric.Value = Math.Clamp(
                    control.GetNumber("Value") ?? 0,
                    numeric.Minimum, numeric.Maximum);
                numeric.DecimalPlaces =
                    control.GetInt("DecimalPlaces") ?? 0;
                break;
            case VbDateTimePicker picker:
                picker.Format = (DateTimePickerFormat)Math.Clamp(
                    control.GetInt("Format") ?? 0, 0, 3);
                picker.ShowCheckBox =
                    control.GetBool("ShowCheckBox") ?? false;
                picker.ShowUpDown = control.GetBool("ShowUpDown") ?? false;
                break;
            case VbListView listView:
                listView.View = (View)Math.Clamp(
                    control.GetInt("View") ?? 0, 0, 4);
                listView.GridLines = control.GetBool("GridLines") ?? false;
                listView.CheckBoxes =
                    control.GetBool("CheckBoxes") ?? false;
                listView.FullRowSelect =
                    control.GetBool("FullRowSelect") ?? false;
                break;
            case VbTreeView treeView:
                treeView.CheckBoxes =
                    control.GetBool("CheckBoxes") ?? false;
                treeView.ShowLines = control.GetBool("ShowLines") ?? true;
                treeView.ShowPlusMinus =
                    control.GetBool("ShowPlusMinus") ?? true;
                treeView.ShowRootLines =
                    control.GetBool("ShowRootLines") ?? true;
                break;
            case VbTabControl tabControl:
                tabControl.Alignment = (TabAlignment)Math.Clamp(
                    control.GetInt("Alignment") ?? 0, 0, 3);
                tabControl.Appearance = (TabAppearance)Math.Clamp(
                    control.GetInt("Appearance") ?? 0, 0, 2);
                break;
            case VbSplitContainer splitContainer:
                splitContainer.Orientation =
                    (control.GetInt("Orientation") ?? 0) == 1
                        ? Orientation.Horizontal
                        : Orientation.Vertical;
                if (control.GetInt("SplitterDistance") is { } distance)
                    splitContainer.SplitterDistance = distance;
                break;
            case VbToolStrip toolStrip:
                toolStrip.Dock = (DockStyle)Math.Clamp(
                    control.GetInt("Dock") ?? 0, 0, 5);
                break;
            case VbStatusStrip statusStrip:
                statusStrip.Dock = (DockStyle)Math.Clamp(
                    control.GetInt("Dock") ?? 0, 0, 5);
                break;
            case VbMonthCalendar calendar:
                calendar.ShowToday = control.GetBool("ShowToday") ?? true;
                calendar.ShowWeekNumbers =
                    control.GetBool("ShowWeekNumbers") ?? false;
                break;
            case VbOcxPlaceholder ocx:
                ocx.Caption = caption ?? control.Name;
                break;
            case VbAxHost axHost:
                ApplyOcxDesignProperties(control, axHost,
                    includePersistedState:
                        !_ocxReloadPersisted.TryGetValue(control,
                            out var reload) || reload);
                break;
            case Panel placeholder: // Timer / tray / missing custom
                placeholder.BorderStyle = BorderStyle.FixedSingle;
                placeholder.BackColor = Theme.AccentSoft;
                var placeholderLabel = new Label
                {
                    Text = PlaceholderText(control),
                    Font = Theme.UiSmall,
                    ForeColor = Theme.Accent,
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleCenter,
                };
                placeholderLabel.MouseDown += (_, e) =>
                    OnControlMouseDown(control, e, placeholder);
                placeholderLabel.MouseMove += OnMouseMove;
                placeholderLabel.MouseUp += OnMouseUp;
                placeholderLabel.DoubleClick += (_, _) => RequestDefaultHandler(control);
                placeholder.Controls.Add(placeholderLabel);
                break;
        }
        if (visual.GetType() != typeof(Panel) ||
            !CustomControlType.IsCustom(control.TypeName))
        {
            if (control.GetInt("BackColor") is { } back)
                visual.BackColor = VbConvert.FromOle(back);
            if (control.GetInt("ForeColor") is { } fore)
                visual.ForeColor = VbConvert.FromOle(fore);
        }
        // Custom .NET control rendered for real: apply every
        // stored property by reflection (design-time only; the
        // model stays the source of truth). Failures are ignored
        // per property — a misbehaving setter must not break the
        // designer. A real Panel-derived custom control is not the
        // placeholder (exact Panel type), so it still applies.
        if (CustomControlType.IsCustom(control.TypeName) &&
            visual.GetType() != typeof(Panel) &&
            _session.CustomInfoFor(control) is { } info)
            ApplyCustomDesignProperties(control, visual, info);
    }

    /// <summary>Apply stored .frm properties to the real custom
    /// control instance: scalars, enums (actual values), OLE /
    /// alpha / named colors, fonts (any property name), DateTime /
    /// Point / Guid / … and complex types through their
    /// TypeConverter, collections (assign, or Clear+Add for
    /// read-only Content collections like Items), Nothing.</summary>
    private void ApplyCustomDesignProperties(FrmControl control,
        Control visual, CustomControlInfo info)
    {
        foreach (var property in control.Properties)
        {
            try
            {
                var name = property.Name;
                // Geometry is twips in the file, pixels on canvas:
                // bounds are applied by the caller. Dock/Anchors
                // come from the session rows below.
                if (name is "Left" or "Top" or "Width" or "Height" or
                    "MuseVBDock" or "MuseVBAnchors" or "Dock" or "Anchor" or
                    "Index" or "ToolTipText")
                    continue;
                var storageName = name.Equals("MuseVBIndex",
                    StringComparison.OrdinalIgnoreCase)
                    ? "Index" : name;
                var descriptor = info.FindProperty(storageName)
                    ?? (storageName.Equals("Caption",
                            StringComparison.OrdinalIgnoreCase)
                        ? info.FindProperty("Text") : null);
                var memberName = descriptor?.Name ?? storageName;
                var member = visual.GetType().GetProperties()
                    .FirstOrDefault(m => m.Name.Equals(memberName,
                        StringComparison.OrdinalIgnoreCase) &&
                        m.GetIndexParameters().Length == 0);
                if (member is null) continue;

                if (property.IsBlock)
                {
                    // Font block under any property name.
                    if (member.CanWrite &&
                        typeof(Font).IsAssignableFrom(member.PropertyType) &&
                        FontFromBlock(property) is { } font)
                        member.SetValue(visual, font);
                    continue;
                }

                if (descriptor is not null &&
                    CustomValueCodec.IsCollectionProperty(descriptor,
                        out var elementType) &&
                    CustomValueCodec.DecodeCollectionItems(
                        property.Value) is { } items)
                {
                    ApplyCollection(visual, member, descriptor,
                        elementType, items);
                    continue;
                }

                if (!member.CanWrite) continue;
                var value = ConvertStoredValue(descriptor, property,
                    member.PropertyType);
                if (value is not null ||
                    CustomValueCodec.IsNothing(property.Value))
                    member.SetValue(visual, value);
            }
            catch { /* design-time only, per property */ }
        }
        // Dock/Anchors rows are the same properties the real
        // control exposes; apply the session's effective values.
        try
        {
            visual.Dock = DesignerSession.DockOf(control) switch
            {
                VbDock.Top => DockStyle.Top,
                VbDock.Bottom => DockStyle.Bottom,
                VbDock.Left => DockStyle.Left,
                VbDock.Right => DockStyle.Right,
                VbDock.Fill => DockStyle.Fill,
                _ => DockStyle.None,
            };
            var anchors = DesignerSession.AnchorsOf(control);
            visual.Anchor =
                (anchors.HasFlag(VbAnchors.Top)
                    ? AnchorStyles.Top : AnchorStyles.None) |
                (anchors.HasFlag(VbAnchors.Bottom)
                    ? AnchorStyles.Bottom : AnchorStyles.None) |
                (anchors.HasFlag(VbAnchors.Left)
                    ? AnchorStyles.Left : AnchorStyles.None) |
                (anchors.HasFlag(VbAnchors.Right)
                    ? AnchorStyles.Right : AnchorStyles.None);
        }
        catch { /* design-time only */ }
    }

    private static Font? FontFromBlock(FrmProperty block)
    {
        if (!block.IsBlock) return null;
        var name = block.GetSubString("Name") ?? "Segoe UI";
        var size = (float)(block.GetSubNumber("Size") ?? 9);
        var style = FontStyle.Regular;
        if ((block.GetSubNumber("Weight") ?? 400) >= 700 ||
            (block.GetSubNumber("Bold") ?? 0) != 0)
            style |= FontStyle.Bold;
        if ((block.GetSubNumber("Italic") ?? 0) != 0)
            style |= FontStyle.Italic;
        if ((block.GetSubNumber("Underline") ?? 0) != 0)
            style |= FontStyle.Underline;
        if ((block.GetSubNumber("Strikethrough") ?? 0) != 0)
            style |= FontStyle.Strikeout;
        try { return new Font(name, size, style); }
        catch { return null; }
    }

    private static void ApplyCollection(Control visual,
        System.Reflection.PropertyInfo member,
        CustomPropertyInfo descriptor, string elementType,
        IReadOnlyList<string> items)
    {
        var targetType = member.PropertyType;
        object? ConvertItem(string item)
        {
            var element = Nullable.GetUnderlyingType(
                ResolveRuntimeType(elementType) ?? typeof(object))
                ?? ResolveRuntimeType(elementType) ?? typeof(string);
            if (element == typeof(string) ||
                element == typeof(object))
                return item;
            var converter = System.ComponentModel.TypeDescriptor
                .GetConverter(element);
            return converter.CanConvertFrom(typeof(string))
                ? converter.ConvertFromInvariantString(item)
                : Convert.ChangeType(item, element,
                    System.Globalization.CultureInfo.InvariantCulture);
        }

        if (member.CanWrite &&
            descriptor.SerializationVisibility != "Content")
        {
            // Assign a fresh array/list of the property's type.
            var element = targetType.IsArray
                ? targetType.GetElementType()!
                : ResolveRuntimeType(elementType) ?? typeof(string);
            var array = Array.CreateInstance(element, items.Count);
            for (var i = 0; i < items.Count; i++)
                array.SetValue(ConvertItem(items[i]), i);
            if (targetType.IsArray ||
                targetType.IsAssignableFrom(array.GetType()))
            {
                member.SetValue(visual, array);
                return;
            }
            var listType = targetType.IsInterface ||
                           targetType.IsAbstract
                ? typeof(List<>).MakeGenericType(element)
                : targetType;
            var list = Activator.CreateInstance(listType);
            var add = listType.GetMethod("Add");
            if (list is null || add is null) return;
            foreach (var item in items)
                add.Invoke(list, new[] { ConvertItem(item) });
            member.SetValue(visual, list);
            return;
        }

        // Read-only / Content collection (Items, Nodes, …):
        // Clear + Add on the live collection, like VS.
        var collection = member.GetValue(visual);
        if (collection is null) return;
        var collectionType = collection.GetType();
        collectionType.GetMethod("Clear", Type.EmptyTypes)
            ?.Invoke(collection, null);
        var addMethod = collectionType.GetMethods()
            .FirstOrDefault(m => m.Name == "Add" &&
                                 m.GetParameters().Length == 1);
        if (addMethod is null) return;
        foreach (var item in items)
        {
            var parameterType = addMethod.GetParameters()[0]
                .ParameterType;
            object? converted = parameterType == typeof(string) ||
                                parameterType == typeof(object)
                ? item
                : ConvertItem(item);
            addMethod.Invoke(collection, new[] { converted });
        }
    }

    private static Type? ResolveRuntimeType(string catalogTypeName)
    {
        var name = CustomValueCodec.UnwrapNullable(catalogTypeName)
            .Replace('+', '.');
        if (name.EndsWith("[]", StringComparison.Ordinal))
            return ResolveRuntimeType(name[..^2])?.MakeArrayType();
        var bracket = name.IndexOf('[');
        if (bracket > 0 && name.EndsWith(']'))
        {
            var head = name[..bracket];
            var args = name[(bracket + 1)..^1].Split(',')
                .Select(a => ResolveRuntimeType(a.Trim()))
                .ToArray();
            if (args.Any(a => a is null)) return null;
            var definition = Type.GetType(
                head + "`" + args.Length) ??
                AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType(head + "`" + args.Length))
                    .FirstOrDefault(t => t is not null);
            return definition?.MakeGenericType(
                args.Cast<Type>().ToArray());
        }
        return Type.GetType(name) ??
               AppDomain.CurrentDomain.GetAssemblies()
                   .Select(a => a.GetType(name))
                   .FirstOrDefault(t => t is not null);
    }

    private static object? ConvertStoredValue(
        CustomPropertyInfo? descriptor, FrmProperty property,
        Type targetType)
    {
        if (CustomValueCodec.IsNothing(property.Value)) return null;
        var underlying = Nullable.GetUnderlyingType(targetType) ??
                         targetType;
        switch (property.Value)
        {
            case FrmValue.Number number:
                if (underlying.IsEnum)
                    return Enum.ToObject(underlying,
                        Convert.ChangeType(number.SourceText,
                            Enum.GetUnderlyingType(underlying),
                            System.Globalization.CultureInfo
                                .InvariantCulture));
                if (underlying == typeof(bool))
                    return number.Value != 0;
                if (underlying == typeof(Color))
                    return VbConvert.FromOle((int)number.Value);
                if (underlying == typeof(string))
                    return number.SourceText;
                return Convert.ChangeType(number.SourceText, underlying,
                    System.Globalization.CultureInfo.InvariantCulture);
            case FrmValue.String text:
            {
                if (underlying == typeof(string) ||
                    underlying == typeof(object))
                    return text.Value;
                if (underlying == typeof(Color))
                {
                    if (text.Value.StartsWith('#') &&
                        text.Value.Length == 9 &&
                        uint.TryParse(text.Value[1..],
                            System.Globalization.NumberStyles.HexNumber,
                            null, out var argb))
                        return Color.FromArgb(unchecked((int)argb));
                    return Color.FromName(text.Value);
                }
                if (underlying.IsEnum)
                    return Enum.Parse(underlying, text.Value,
                        ignoreCase: true);
                if (typeof(Image).IsAssignableFrom(underlying))
                    return Image.FromFile(text.Value);
                if (underlying == typeof(Icon))
                    return new Icon(text.Value);
                if (underlying == typeof(Cursor))
                    return new Cursor(text.Value);
                // Universal path: the property's own TypeConverter
                // (custom converter attribute honored through
                // TypeDescriptor), else the type's converter.
                var converter = System.ComponentModel.TypeDescriptor
                    .GetConverter(underlying);
                if (converter.CanConvertFrom(typeof(string)))
                    return converter.ConvertFromInvariantString(
                        text.Value);
                return Convert.ChangeType(text.Value, underlying,
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            case FrmValue.Raw raw:
                return underlying.IsEnum
                    ? Enum.Parse(underlying, raw.Text, ignoreCase: true)
                    : Convert.ChangeType(raw.Text, underlying,
                        System.Globalization.CultureInfo
                            .InvariantCulture);
            default:
                return null;
        }
    }

    private static Font? FontFrom(FrmControl control)
    {
        var font = control.GetProperty("Font");
        if (font is not { IsBlock: true }) return null;
        var name = font.GetSubString("Name") ?? "Segoe UI";
        var size = (float)(font.GetSubNumber("Size") ?? 9);
        var style = FontStyle.Regular;
        if ((font.GetSubNumber("Weight") ?? 400) >= 700) style |= FontStyle.Bold;
        if ((font.GetSubNumber("Italic") ?? 0) != 0) style |= FontStyle.Italic;
        try { return new Font(name, size, style); }
        catch { return null; }
    }

    private void SyncVisualPositions()
    {
        foreach (var (control, visual) in _visuals)
        {
            if (control.ShortType is "TabPage" or "SplitterPanel")
                continue; // parent layout owns these bounds
            if (visual is ToolStrip or StatusStrip &&
                visual.Dock != DockStyle.None)
                continue;
            var bounds = _session.GetBounds(control);
            visual.Bounds = IsTray(control)
                ? new Rectangle(TwipsToPx(bounds.Left),
                    18 + TwipsToPx(bounds.Top), 92, 52)
                : new Rectangle(
                    TwipsToPx(bounds.Left), TwipsToPx(bounds.Top),
                    Math.Max(6, TwipsToPx(bounds.Width)),
                    Math.Max(6, TwipsToPx(bounds.Height)));
        }
        var root = _session.Document.Root;
        var formBounds = _session.GetBounds(root);
        var menuH = root.Children.Any(c => c.IsMenu) ? 24 : 0;
        _client.Size = new Size(
            Math.Max(80, TwipsToPx(formBounds.Width)),
            Math.Max(60, TwipsToPx(formBounds.Height)));
        _surface.Size = new Size(_client.Width + 2,
            30 + menuH + _client.Height +
            (_tray.Visible ? _tray.Height : 0) + 1);
        _header.Width = _client.Width + 2;
    }

    // ---- selection adornments (overlay layer) ---------------------------
    //
    // Frames/grips/guides are designer Panels parented ONLY to the
    // overlay layer (the form surface, or the canvas itself for the
    // form's own frame) — never into a designed control or its
    // parent container. TabControl/SplitContainer/strips throw
    // ArgumentException on a foreign child Panel (2026-12-13
    // Windows test: clicking a placed TabControl stopped the IDE).
    // Policy + geometry: CanvasOverlay (Designer.Core, tested).

    /// <summary>Visual bounds in surface pixel coordinates (the
    /// overlay layer's space), wherever the visual is nested —
    /// form client, Frame, TabPage, splitter panel, tray.</summary>
    private PxRect SurfaceRect(Control visual)
    {
        var origin = _surface.PointToClient(
            visual.PointToScreen(Point.Empty));
        return new PxRect(origin.X, origin.Y,
            visual.Width, visual.Height);
    }

    /// <summary>True when the visual is actually shown (a control
    /// on a non-selected TabPage is not; it gets no frame).</summary>
    private static bool IsShown(Control visual)
    {
        for (Control? c = visual; c is not null; c = c.Parent)
            if (!c.Visible) return false;
        return true;
    }

    /// <summary>Controls that should currently have a frame.</summary>
    private HashSet<FrmControl> ExpectedAdornmentControls() =>
        _session.Selection
            .Where(c => !c.IsMenu &&
                        !CanvasOverlay.IsLayoutOwned(c.ShortType) &&
                        (c.IsForm ||
                         (_visuals.TryGetValue(c, out var v) &&
                          IsShown(v))))
            .ToHashSet();

    /// <summary>Overlay host + rect for a control's frame/grips.
    /// Non-form: the surface. Form: the canvas, ringing the
    /// surface (the frame would clip inside the surface).</summary>
    private (Control Host, PxRect Rect) AdornmentPlacement(
        FrmControl control) =>
        control.IsForm
            ? (this, new PxRect(_surface.Left, _surface.Top,
                _surface.Width, _surface.Height))
            : (_surface, SurfaceRect(_visuals[control]));

    private void DrawAdornments()
    {
        foreach (var adornment in _adornments)
        {
            adornment.Parent?.Controls.Remove(adornment);
            adornment.Dispose();
        }
        _adornments.Clear();
        _frames.Clear();
        _grips.Clear();

        foreach (var control in ExpectedAdornmentControls())
        {
            var (host, rect) = AdornmentPlacement(control);
            // Accent frame: four thin edge panels, front-most in
            // the overlay, so they never cover the control.
            var edges = new List<Panel>();
            foreach (var edge in CanvasOverlay.FrameEdges(rect))
            {
                var panel = new Panel
                {
                    Bounds = new Rectangle(edge.Left, edge.Top,
                        edge.Width, edge.Height),
                    BackColor = _internalEdit
                            .IsEditingControl(control)
                        ? Color.FromArgb(0xEA, 0x58, 0x0C)
                        : Theme.Accent,
                    Tag = "adornment",
                    // While editing, the frame must not eat any
                    // click (edges sit over the OCX scrollbar /
                    // sheet tabs): disabled panels are
                    // mouse-transparent, clicks fall to the OCX.
                    Enabled = !_internalEdit
                        .IsEditingControl(control),
                };
                panel.MouseDown += (s, e) =>
                    OnAdornmentMouseDown((Control)s!, e);
                panel.MouseMove += OnMouseMove;
                panel.MouseUp += OnMouseUp;
                host.Controls.Add(panel);
                panel.BringToFront();
                edges.Add(panel);
                _adornments.Add(panel);
            }
            _frames[control] = edges;
            if (_internalEdit.IsEditingControl(control))
            {
                var hint = new Label
                {
                    Text = "내부 편집 중 — Esc 또는 바깥 클릭으로 종료",
                    Font = Theme.UiSmall,
                    ForeColor = Color.White,
                    BackColor = Color.FromArgb(0xEA, 0x58, 0x0C),
                    AutoSize = true,
                    Padding = new Padding(6, 2, 6, 2),
                    Location = new Point(rect.Left,
                        Math.Max(0, rect.Top - 22)),
                    Tag = "adornment",
                    Enabled = false, // mouse-transparent hint
                };
                host.Controls.Add(hint);
                hint.BringToFront();
                _adornments.Add(hint);
                continue; // no resize grips while editing
            }

            // Resize handles on the primary selection only.
            // Visible square is 9px at 100% DPI (CanvasOverlay);
            // the grabbable zone is much larger — an 18px square
            // around each handle plus an 8px band along every
            // edge — hit-tested in ResizeHitAt, so the resize
            // cursor does not exist only on a fleeting 8px island
            // (2026-12-13 Windows test).
            if (control != _session.PrimarySelection) continue;
            // Docked controls resize by their free edge only
            // (Fill: no handles at all) — DockLayout rules.
            var allowedHandles = control.IsForm
                ? null
                : DockLayout.AllowedResizeHandles(
                    DesignerSession.DockOf(control));
            foreach (var (handle, gripRect) in
                     CanvasOverlay.GripRects(rect, DpiScale)
                         .Where(g => allowedHandles is null ||
                                     allowedHandles.Contains(g.Handle)))
            {
                var grip = new Panel
                {
                    Bounds = new Rectangle(gripRect.Left, gripRect.Top,
                        gripRect.Width, gripRect.Height),
                    BackColor = Theme.Surface,
                    Cursor = HandleCursor(handle),
                    Tag = handle,
                };
                var captured = handle;
                grip.Paint += (_, e) =>
                {
                    var active = captured == _hoverHandle ||
                        (_gesture.IsResizing && captured == _gesture.ResizeHandle);
                    using var fill = new SolidBrush(
                        active ? Theme.Accent : Theme.Surface);
                    e.Graphics.FillRectangle(fill,
                        0, 0, grip.Width, grip.Height);
                    using var pen = new Pen(Theme.Accent);
                    e.Graphics.DrawRectangle(pen, 0, 0,
                        grip.Width - 1, grip.Height - 1);
                };
                grip.MouseDown += (s, e) =>
                    OnHandleMouseDown(control, captured, (Control)s!, e);
                grip.MouseMove += OnMouseMove;
                grip.MouseUp += OnMouseUp;
                host.Controls.Add(grip);
                grip.BringToFront();
                _adornments.Add(grip);
                _grips.Add((control, handle, grip));
            }
        }
    }

    /// <summary>True when the drawn selection frames no longer
    /// match the session selection (e.g. the mouse-down that
    /// started this drag also changed the selection).</summary>
    private bool AdornmentsStale() =>
        !ExpectedAdornmentControls().SetEquals(_frames.Keys);

    /// <summary>Follow the model during a drag without recreating
    /// the adornments (recreating would drop mouse capture).</summary>
    private void RepositionAdornments()
    {
        foreach (var (control, edges) in _frames)
        {
            var (_, rect) = AdornmentPlacement(control);
            var placed = CanvasOverlay.FrameEdges(rect);
            for (var i = 0; i < edges.Count && i < placed.Count; i++)
                edges[i].Bounds = new Rectangle(placed[i].Left,
                    placed[i].Top, placed[i].Width, placed[i].Height);
        }
        foreach (var (control, handle, grip) in _grips)
        {
            var (_, rect) = AdornmentPlacement(control);
            var placed = CanvasOverlay.GripRects(rect, DpiScale)
                .First(g => g.Handle == handle).Rect;
            grip.Bounds = new Rectangle(placed.Left, placed.Top,
                placed.Width, placed.Height);
        }
    }

    private static Cursor HandleCursor(string? handle) =>
        CanvasOverlay.CursorForHandle(handle) switch
        {
            ResizeCursorKind.SizeNWSE => Cursors.SizeNWSE,
            ResizeCursorKind.SizeNESW => Cursors.SizeNESW,
            ResizeCursorKind.SizeNS => Cursors.SizeNS,
            ResizeCursorKind.SizeWE => Cursors.SizeWE,
            _ => Cursors.Default,
        };

    private static bool IsResizeCursor(Cursor? cursor) =>
        cursor is not null &&
        (cursor.Handle == Cursors.SizeNWSE.Handle ||
         cursor.Handle == Cursors.SizeNESW.Handle ||
         cursor.Handle == Cursors.SizeNS.Handle ||
         cursor.Handle == Cursors.SizeWE.Handle);

    // ---- snap guides -------------------------------------------------------

    /// <summary>Show alignment guides when the moving selection's
    /// edges/centers line up with a sibling's (modern designer cue;
    /// grid snap itself is in the session). Guides live in the
    /// overlay layer (the surface), like frames/grips — never
    /// parented into the designed container.</summary>
    private void DrawGuides()
    {
        foreach (var guide in _guides)
        {
            guide.Parent?.Controls.Remove(guide);
            guide.Dispose();
        }
        _guides.Clear();
        var primary = _session.PrimarySelection;
        if ((!_gesture.IsMoving && !_gesture.IsResizing) || primary is null ||
            primary.IsForm ||
            primary.Parent is null ||
            !_visuals.TryGetValue(primary, out var primaryVisual))
            return;
        var moving = SurfaceRect(primaryVisual);
        foreach (var sibling in primary.Parent.Children)
        {
            if (sibling == primary || sibling.IsMenu ||
                _session.IsSelected(sibling) ||
                !_visuals.TryGetValue(sibling, out var siblingVisual) ||
                !IsShown(siblingVisual))
                continue;
            var (xs, ys) = CanvasOverlay.GuidePositions(
                moving, SurfaceRect(siblingVisual));
            foreach (var x in xs) AddGuide(vertical: true, x);
            foreach (var y in ys) AddGuide(vertical: false, y);
        }
    }

    private void AddGuide(bool vertical, int positionPx)
    {
        var guide = new Panel
        {
            BackColor = Theme.Accent,
            // Never eats mouse: guides are recreated on every drag
            // move, and a guide panel under the cursor must not
            // steal hover/tracking from the gesture.
            Enabled = false,
            Bounds = vertical
                ? new Rectangle(positionPx, 0, 1, _surface.Height)
                : new Rectangle(0, positionPx, _surface.Width, 1),
        };
        _surface.Controls.Add(guide);
        guide.BringToFront();
        _guides.Add(guide);
    }

    // ---- mouse gestures ------------------------------------------------------
    //
    // Resize grabbing (2026-12-13 Windows test: "the resize-cursor
    // point passes too fleetingly"): the primary selection can be
    // grabbed by an 18px zone around each handle or an 8px band
    // along any edge (CanvasOverlay.HitTestResize, DPI-scaled,
    // zoom-independent), with the resize cursor shown over that
    // whole area and locked for the drag. Esc cancels a drag or
    // resize and restores the exact start bounds; a live size chip
    // shows W×H while resizing. The form resizes the same way by
    // its surface border.

    private Point ToClientPoint(Control sender, MouseEventArgs e) =>
        _client.PointToClient(sender.PointToScreen(e.Location));

    /// <summary>Resize handle grabbed at this mouse position, or
    /// null. Only the primary selection resizes. Sender rules keep
    /// ordinary clicks intact: a click deep inside another control
    /// (or a child nested in the primary) selects/moves as before;
    /// the band outside the primary's rect acts like the handles
    /// themselves — topmost — even over a sibling.</summary>
    private string? ResizeHitAt(Control sender, MouseEventArgs e,
        out FrmControl? primary)
    {
        primary = _session.PrimarySelection;
        if (primary is null || primary.IsMenu ||
            _session.IsLocked(primary) ||
            CanvasOverlay.IsLayoutOwned(primary.ShortType) ||
            IsTray(primary))
            return null;
        if (!primary.IsForm &&
            (!_visuals.TryGetValue(primary, out var visual) ||
             !IsShown(visual)))
            return null;
        var (host, rect) = AdornmentPlacement(primary);
        var point = host.PointToClient(
            sender.PointToScreen(e.Location));
        var handle = CanvasOverlay.HitTestResize(
            rect, point.X, point.Y, DpiScale);
        if (handle is null) return null;
        // Docked: only the free edge grabs (Fill grabs nothing),
        // so the resize cursor never promises a locked edge.
        if (!primary.IsForm &&
            !DockLayout.AllowedResizeHandles(
                DesignerSession.DockOf(primary)).Contains(handle))
            return null;
        var senderIsAdornment = sender.Tag is string;
        var senderIsPrimary = ReferenceEquals(sender.Tag, primary);
        var outsideRect = point.X < rect.Left || point.X > rect.Right ||
                          point.Y < rect.Top || point.Y > rect.Bottom;
        if (primary.IsForm)
            // Form border only from designer surfaces (header,
            // client, tray, adornments) — a control sitting at the
            // form's edge still gets its own click.
            return sender.Tag is null || senderIsAdornment
                ? handle : null;
        return senderIsAdornment || senderIsPrimary ||
               sender.Tag is null || outsideRect
            ? handle : null;
    }

    private void SnapshotGestureBounds()
    {
        _gestureStartBounds.Clear();
        foreach (var control in _session.Selection)
            if (!control.IsMenu)
                _gestureStartBounds[control] =
                    _session.GetBounds(control);
    }

    private void StartResize(FrmControl control, string handle,
        Control sender, MouseEventArgs e)
    {
        var startPx = ToClientPoint(sender, e);
        if (!_gesture.BeginResize(handle, startPx.X, startPx.Y,
                _session.GetBounds(control)))
            return; // a gesture is already running
        _hoverHandle = handle;
        _gestureSender = sender;
        SnapshotGestureBounds();
        _session.BeginTransaction();
        sender.Capture = true;
        sender.Cursor = HandleCursor(handle); // locked for the drag
        Focus();
        UpdateSizeIndicator();
        InvalidateGrips();
    }

    private void InvalidateGrips()
    {
        foreach (var (_, _, grip) in _grips) grip.Invalidate();
    }

    /// <summary>Live W×H chip near the selection's SE corner while
    /// resizing (overlay layer, like the frames/grips).</summary>
    private void UpdateSizeIndicator()
    {
        var primary = _session.PrimarySelection;
        if (!_gesture.IsResizing || primary is null)
        {
            HideSizeIndicator();
            return;
        }
        var (host, rect) = AdornmentPlacement(primary);
        _sizeIndicator ??= new Label
        {
            AutoSize = true,
            BackColor = Theme.Text,
            ForeColor = Color.White,
            Font = Theme.UiSmall,
            Padding = new Padding(6, 3, 6, 3),
            Enabled = false, // never eats mouse during the drag
        };
        if (_sizeIndicator.Parent != host)
        {
            _sizeIndicator.Parent?.Controls.Remove(_sizeIndicator);
            host.Controls.Add(_sizeIndicator);
        }
        var bounds = _session.GetBounds(primary);
        _sizeIndicator.Text = CanvasGeometry.SizeIndicatorText(
            bounds.Width, bounds.Height);
        var x = Math.Clamp(rect.Right + 10, 0,
            Math.Max(0, host.ClientSize.Width - _sizeIndicator.Width));
        var y = Math.Clamp(rect.Bottom + 10, 0,
            Math.Max(0, host.ClientSize.Height - _sizeIndicator.Height));
        _sizeIndicator.Location = new Point(x, y);
        _sizeIndicator.BringToFront();
        _sizeIndicator.Visible = true;
    }

    private void HideSizeIndicator()
    {
        if (_sizeIndicator is null) return;
        _sizeIndicator.Parent?.Controls.Remove(_sizeIndicator);
        _sizeIndicator.Dispose();
        _sizeIndicator = null;
    }

    /// <summary>Mouse-down while a toolbox tool is armed: left
    /// starts placement, right cancels to the Pointer. Returns
    /// true when the click was consumed by placement (including
    /// an illegal spot — the tool stays armed, nothing else
    /// happens), false when no tool is armed.</summary>
    private bool HandleArmedMouseDown(Control sender,
        MouseEventArgs e, FrmControl? clicked)
    {
        if (!_toolboxTool.IsArmed) return false;
        if (e.Button == MouseButtons.Right)
            CancelToolboxTool();
        else if (e.Button == MouseButtons.Left)
            TryBeginPlacement(
                sender.PointToScreen(e.Location), clicked);
        return true;
    }

    private void OnTrayMouseDown(object? sender, MouseEventArgs e)
    {
        if (sender is Control control)
            HandleArmedMouseDown(control, e, clicked: null);
    }

    private void OnAdornmentMouseDown(Control sender, MouseEventArgs e)
    {
        if (HandleArmedMouseDown(sender, e,
                _session.PrimarySelection))
            return;
        if (e.Button == MouseButtons.Right)
        {
            if (_session.PrimarySelection is { } selected)
                ShowDesignerContextMenu(selected,
                    _visuals.GetValueOrDefault(selected));
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (ResizeHitAt(sender, e, out var primary) is { } handle &&
            primary is not null)
            StartResize(primary, handle, sender, e);
    }

    private void OnControlMouseDown(FrmControl control, MouseEventArgs e,
        Control sender)
    {
        if (HandleArmedMouseDown(sender, e, control)) return;
        if (e.Button == MouseButtons.Right)
        {
            // Right-click: designer popup menu (selection inside).
            // Foreign child windows reach the same menu through
            // the message filter.
            ShowDesignerContextMenu(control, sender);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        var additive = (ModifierKeys & Keys.Control) != 0;
        if (additive)
        {
            _session.ToggleSelect(control);
            return;
        }
        // Grabbing the primary selection's edge/handle band resizes
        // it, even when the band overlaps this (sibling) control.
        if (ResizeHitAt(sender, e, out var primary) is { } handle &&
            primary is not null)
        {
            StartResize(primary, handle, sender, e);
            return;
        }
        // Gesture state FIRST, selection second. Selecting raises
        // Changed; with the move gesture already begun,
        // OnSessionChanged
        // takes the mid-gesture path instead of Rebuild()-ing the
        // canvas and destroying the visual under the mouse (which
        // also orphaned sender.Capture, lost the MouseUp, and left
        // the control following the mouse afterwards).
        if (control.IsMenu)
        {
            // Menus have no position to drag; selecting is enough
            // (and must not drag the rest of the selection).
            _session.Select(control);
            return;
        }
        if (_session.IsLocked(control) ||
            !DockLayout.CanDragMove(DesignerSession.DockOf(control)))
        {
            // Locked/docked controls are not drag-moved: clicking
            // selects only (unlock / re-dock via menu/inspector).
            // The free-edge resize band was handled above.
            _session.Select(control);
            Focus();
            return;
        }
        var startPx = ToClientPoint(sender, e);
        if (!_gesture.BeginMove(startPx.X, startPx.Y,
                _session.GetBounds(control)))
            return; // a gesture is already running
        _gestureSender = sender;
        _session.BeginTransaction();
        sender.Capture = true;
        Focus();
        if (!_session.IsSelected(control))
            _session.Select(control);
        // Drag math is relative to the PRIMARY selection (the one
        // MoveSelection snaps), which is not necessarily the
        // clicked control in a multi-selection.
        _gesture.AnchorStartBounds(_session.GetBounds(
            _session.PrimarySelection ?? control));
        SnapshotGestureBounds();
    }

    private void OnSurfaceMouseDown(Control sender, MouseEventArgs e,
        FrmControl root, bool rubberBand)
    {
        if (HandleArmedMouseDown(sender, e, root)) return;
        if (e.Button == MouseButtons.Right)
        {
            ShowDesignerContextMenu(root, null);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        // The selection's edge band (form border included) resizes
        // from the header/client/tray too, not just from handles.
        if (ResizeHitAt(sender, e, out var primary) is { } handle &&
            primary is not null)
        {
            StartResize(primary, handle, sender, e);
            return;
        }
        if (!rubberBand)
        {
            _session.Select(root);
            Focus();
            return;
        }
        // Rubber-band multi-select starts on the client area.
        // Same ordering rule as control drag: gesture flag before
        // Select, so the canvas is not rebuilt under the mouse.
        if (!_gesture.BeginRubberBand(e.Location.X, e.Location.Y))
            return; // a gesture is already running
        _gestureSender = sender;
        _session.Select(root);
        _rubberPanel = new Panel
        {
            BackColor = Theme.AccentSoft,
            BorderStyle = BorderStyle.FixedSingle,
            Bounds = new Rectangle(e.Location, Size.Empty),
        };
        _client.Controls.Add(_rubberPanel);
        _rubberPanel.BringToFront();
        _client.Capture = true;
        Focus();
    }

    private void OnHandleMouseDown(FrmControl control, string handle,
        Control sender, MouseEventArgs e)
    {
        if (HandleArmedMouseDown(sender, e, control)) return;
        if (e.Button == MouseButtons.Right)
        {
            ShowDesignerContextMenu(control,
                _visuals.GetValueOrDefault(control));
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        StartResize(control, handle, sender, e);
    }

    /// <summary>Hover feedback: resize cursor over the whole
    /// handle zone / edge band, grip highlight, and clearing the
    /// resize cursor when leaving the band (without clobbering
    /// cursors other controls set deliberately, e.g. menu Hand).</summary>
    private void UpdateHover(Control sender, MouseEventArgs e)
    {
        if (_toolboxTool.IsArmed)
        {
            sender.Cursor = Cursors.Cross;
            Cursor.Current = Cursors.Cross;
            return;
        }
        var handle = ResizeHitAt(sender, e, out _);
        if (handle != _hoverHandle)
        {
            _hoverHandle = handle;
            InvalidateGrips();
        }
        if (handle is not null)
            sender.Cursor = HandleCursor(handle);
        else if (sender.Tag is FrmControl control &&
                 !control.IsForm && !control.IsMenu &&
                 !CanvasOverlay.IsLayoutOwned(control.ShortType) &&
                 !_session.IsLocked(control) &&
                 DockLayout.CanDragMove(
                     DesignerSession.DockOf(control)))
            // Movable control interior, selected or not: drag
            // anywhere inside to move it (unselected: the same
            // gesture selects first) — same affordance and move
            // cross for standard, custom, and OCX controls,
            // whatever their window shape. The message filter
            // owns WM_SETCURSOR over the control area, so an
            // OCX cannot replace this with its own cursor.
            sender.Cursor = Cursors.SizeAll;
        else if (IsResizeCursor(sender.Cursor) ||
                 sender.Cursor.Handle == Cursors.SizeAll.Handle)
            sender.Cursor = Cursors.Default;
    }

    private void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (sender is not Control control) return;
        if (_placementDragging)
        {
            UpdatePlacement(ToClientPoint(control, e), e.Button);
            return;
        }
        if (!_gesture.IsActive)
        {
            UpdateHover(control, e);
            return;
        }
        // Gesture tracking normally arrives through the message
        // filter (screen position, any target window); a move
        // delivered to a handler anyway takes the same path.
        HandleGestureMove(ToClientPoint(control, e), e.Button);
    }

    /// <summary>One gesture move, in form-client pixels — the
    /// single tracking path for standard, custom, and OCX-hosted
    /// controls. The message filter feeds it from the screen
    /// mouse position while a gesture runs, so tracking does not
    /// depend on which window (visual, foreign OCX child,
    /// adornment) the move was aimed at or on mouse capture.</summary>
    private void HandleGestureMove(Point clientPoint,
        MouseButtons buttons)
    {
        if (!_gesture.IsActive) return;
        // A move with no button pressed means the MouseUp was lost
        // (capture dropped): end the gesture instead of letting
        // the control follow the mouse around the form.
        if (buttons != MouseButtons.Left)
        {
            FinishGesture();
            return;
        }
        if (_gesture.IsRubberBand && _rubberPanel is not null)
        {
            _rubberPanel.Bounds = Rectangle.FromLTRB(
                Math.Min(_gesture.StartPx.X, clientPoint.X),
                Math.Min(_gesture.StartPx.Y, clientPoint.Y),
                Math.Max(_gesture.StartPx.X, clientPoint.X),
                Math.Max(_gesture.StartPx.Y, clientPoint.Y));
            return;
        }
        if (!_gesture.IsMoving && !_gesture.IsResizing) return;
        var (deltaLeft, deltaTop) = CanvasGeometry.DragDeltaTwips(
            _gesture.StartPx.X, _gesture.StartPx.Y,
            clientPoint.X, clientPoint.Y, _zoom);
        var primary = _session.PrimarySelection;
        if (primary is null) return;

        if (_gesture.IsMoving)
        {
            Cursor.Current = Cursors.SizeAll;
            // Move relative to the drag start (not incrementally), so
            // grid snap does not accumulate rounding drift. Zero
            // mouse movement is a zero delta: a plain click to
            // select never moves the control.
            if (deltaLeft == 0 && deltaTop == 0) return;
            var target = CanvasGeometry.MovedBounds(
                _gesture.StartBounds, deltaLeft, deltaTop);
            var current = _session.GetBounds(primary);
            _session.MoveSelection(
                target.Left - current.Left,
                target.Top - current.Top);
        }
        else if (_gesture.IsResizing)
        {
            // Cursor stays locked to the handle for the whole drag,
            // wherever the mouse wanders.
            Cursor.Current = HandleCursor(_gesture.ResizeHandle);
            var min = Math.Max(1, _session.GridTwips);
            var b = CanvasGeometry.ResizedBoundsClamped(
                _gesture.StartBounds, _gesture.ResizeHandle, deltaLeft, deltaTop,
                min, min);
            if (primary.IsForm)
                _session.SetBounds(primary, 0, 0, b.Width, b.Height);
            else
                _session.SetBounds(primary, b.Left, b.Top,
                    b.Width, b.Height);
            UpdateSizeIndicator();
        }
    }

    private void OnMouseUp(object? sender, MouseEventArgs e)
    {
        if (_placementDragging && sender is Control control)
        {
            FinishPlacement(ToClientPoint(control, e));
            return;
        }
        FinishGesture();
    }

    /// <summary>Esc during a drag/resize/rubber-band cancels it:
    /// original bounds restored exactly, no undo step left. Esc
    /// with a toolbox tool armed returns to the Pointer.</summary>
    protected override bool ProcessCmdKey(ref Message msg,
        Keys keyData)
    {
        if (keyData == Keys.Escape && _toolboxTool.IsArmed)
        {
            CancelToolboxTool();
            return true;
        }
        if (keyData == Keys.Escape &&
            _gesture.IsActive)
        {
            CancelGesture();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void CancelGesture()
    {
        if (_gesture.IsRubberBand)
        {
            _gesture.Cancel();
            if (_rubberPanel is not null)
            {
                _client.Controls.Remove(_rubberPanel);
                _rubberPanel.Dispose();
                _rubberPanel = null;
            }
            if (_gestureSender is { } rubberSender)
                rubberSender.Capture = false;
            _gestureSender = null;
            return;
        }
        if (!_gesture.IsMoving && !_gesture.IsResizing) return;
        _gesture.Cancel();
        // Restore inside the transaction (no extra undo entries),
        // then drop the transaction's snapshot.
        _restoringGesture = true;
        try
        {
            foreach (var (control, bounds) in _gestureStartBounds)
                _session.SetBounds(control,
                    control.IsForm ? 0 : bounds.Left,
                    control.IsForm ? 0 : bounds.Top,
                    bounds.Width, bounds.Height, snap: false);
            _session.CancelTransaction();
        }
        finally { _restoringGesture = false; }
        _gestureStartBounds.Clear();
        HideSizeIndicator();
        ResetGestureCursor();
        Rebuild();
    }

    private void ResetGestureCursor()
    {
        if (_gestureSender is { } sender)
        {
            // Explicit release: an intercepted mouse-up is
            // swallowed, so don't rely on the system dropping
            // capture for us.
            sender.Capture = false;
            if (IsResizeCursor(sender.Cursor) ||
                sender.Cursor.Handle == Cursors.SizeAll.Handle)
                sender.Cursor = Cursors.Default;
        }
        _gestureSender = null;
        _hoverHandle = null;
    }

    /// <summary>End any in-progress gesture (MouseUp, or a
    /// button-less MouseMove after a lost MouseUp). Always clears
    /// the gesture flags so no drag can get stuck on.</summary>
    private void FinishGesture()
    {
        if (_gesture.IsRubberBand)
        {
            _gesture.Finish();
            if (_rubberPanel is not null)
            {
                var band = _rubberPanel.Bounds;
                _client.Controls.Remove(_rubberPanel);
                _rubberPanel.Dispose();
                _rubberPanel = null;
                if (band.Width > 4 && band.Height > 4)
                {
                    var hits = _session.Document.Root.Children
                        .Where(c => !c.IsMenu &&
                            _visuals.TryGetValue(c, out var v) &&
                            band.IntersectsWith(v.Bounds))
                        .ToList();
                    if (hits.Count > 0)
                    {
                        _session.Select(hits[0]);
                        foreach (var hit in hits.Skip(1))
                            _session.Select(hit, additive: true);
                    }
                }
            }
            if (_gestureSender is { } rubberSender)
                rubberSender.Capture = false;
            _gestureSender = null;
            return;
        }
        if (_gesture.IsMoving || _gesture.IsResizing)
        {
            _gesture.Finish();
            _gestureStartBounds.Clear();
            HideSizeIndicator();
            ResetGestureCursor();
            _session.EndTransaction();
            Rebuild();
        }
    }

    private void RequestDefaultHandler(FrmControl control)
    {
        // No handler jump while a tool is armed, nor from the
        // second click of a double-click whose first click just
        // placed a control.
        if (_toolboxTool.IsArmed ||
            DateTime.UtcNow - _lastPlacementAt <
                TimeSpan.FromMilliseconds(600))
            return;
        var defaultEvent = _session.EventDescriptorsFor(control)
            .FirstOrDefault(e => e.IsDefault)
            ?? _session.EventDescriptorsFor(control).FirstOrDefault();
        if (defaultEvent is not null)
            HandlerRequested?.Invoke(control, defaultEvent.Name);
    }

    // ---- palette drop ---------------------------------------------------------

    private void OnPaletteDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(typeof(PaletteItem)) is not PaletteItem item)
            return;
        var clientPoint = _client.PointToClient(new Point(e.X, e.Y));
        // Drop into the innermost placement container under the
        // cursor, else the form (never inside an existing OCX).
        // Position is centered on the cursor in the parent's
        // twip coordinates (CanvasGeometry, tested). Tray/menu/
        // child items take their default placement, custom
        // non-visual included.
        var (parent, origin) = FindPlacementParent(clientPoint);
        AbandonPlacementDrag();
        _toolboxTool.CompletePlacement();
        if (_session.PlacementKindFor(item) is
            ToolboxPlacementKind.Tray or
            ToolboxPlacementKind.Menu or
            ToolboxPlacementKind.ChildItem)
            _session.AddControl(item);
        else
        {
            var (left, top) = CanvasGeometry.DropPositionTwips(
                clientPoint.X, clientPoint.Y, origin.X, origin.Y,
                item.DefaultWidth, item.DefaultHeight, _zoom);
            _session.AddControl(item, parent, left, top);
        }
        _lastPlacementAt = DateTime.UtcNow;
        ResetPlacementCursors();
        ToolboxToolChanged?.Invoke(null);
    }
}
