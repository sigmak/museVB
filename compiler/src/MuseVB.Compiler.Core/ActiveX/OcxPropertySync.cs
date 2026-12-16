using System.Globalization;

namespace MuseVB.Compiler.ActiveX;

// ---------------------------------------------------------------------
// OCX property-page / verb read-back sync (2026-12-14 user feedback:
// property pages that change the live control but never reach the
// .frm/.frx are a half feature).
//
// After the control's own property pages (ISpecifyPropertyPages) or a
// verb (IOleObject::DoVerb — About, a custom designer) closes, the
// designer reads back the sync-eligible type-library properties
// through IDispatch and syncs ONLY the values that changed versus a
// snapshot taken BEFORE the dialog opened (2026-12-14 regression:
// comparing against the .frm model wrote ~300 fpSpread defaults and
// volatile runtime state — ActiveCol, hWnd, ... — into the .frm,
// and re-applying ActiveCol then failed activation, dropping the
// control to a placeholder). Simple values become .frm text lines,
// Font becomes a
// BeginProperty block, Picture/array/complex values and the
// OleObjectBlob (IPersistStream/IPersistPropertyBag state) become
// .frx blobs referenced from the .frm. The values then survive
// save/reopen and Make (WinFormsCodeGen applies .frm lines, the
// Font block, bag blobs and the OleObjectBlob at run time).
//
// This file is the pure planning half: given the model, a live-value
// getter and the existing .frx blob reader, it computes the exact
// model edits (changed only) with per-property isolation — one
// failing get is a diagnostic, never a lost sync. DesignerSession
// applies the plan as one undo step; DesignCanvas supplies the live
// getter from VbAxHost. Headless-tested with a fake property source.
// ---------------------------------------------------------------------

/// <summary>StdFont values read back from a live OCX Font property
/// (IFontDisp). The designer stores them as a BeginProperty block,
/// the VB6 .frm form.</summary>
public sealed record AxFontValue(
    string Name, double Size, bool Bold, bool Italic,
    bool Underline, bool Strikethrough, int Weight = 0,
    int Charset = 0);

/// <summary>What one planned model edit does.</summary>
public enum OcxSyncAction
{
    /// <summary>Set a scalar .frm line (Value + optional Comment).</summary>
    SetValue,
    /// <summary>Set a BeginProperty Font block (Font).</summary>
    SetFont,
    /// <summary>Store Blob in the .frx and reference it from the
    /// .frm line (Picture bytes, MuseVB property-bag bytes for arrays,
    /// the OleObjectBlob).</summary>
    SetBlob,
    /// <summary>Live value is Empty/Null: remove the stored line
    /// (back to the control default).</summary>
    Remove,
}

/// <summary>One planned edit to a FrmControl property.</summary>
public sealed record OcxSyncEdit(
    string Name, OcxSyncAction Action,
    FrmValue? Value = null, string? Comment = null,
    AxFontValue? Font = null, byte[]? Blob = null);

/// <summary>Outcome of one read-back sync: what changed, what was
/// already in sync, what was skipped (with the reason), and
/// per-property diagnostics. Nothing is silently dropped.</summary>
public sealed record OcxSyncResult(
    IReadOnlyList<string> Changed,
    int Unchanged,
    IReadOnlyList<(string Name, string Reason)> Skipped,
    IReadOnlyList<string> Diagnostics,
    bool BlobChanged,
    IReadOnlyList<string>? WriteOnlyObserved = null,
    // Capture produced state identical to the stored blob:
    // persistence is proven in sync even though nothing was
    // written. Without this distinction (2026-12-16 audit)
    // the designer treated every identical capture as
    // "not proven" and kept the control capture-pending
    // forever, so EVERY Save All re-ran the full vendor
    // capture (now up to ~17 scored Write attempts) for a
    // control that was already persisted.
    bool BlobInSync = false)
{
    public bool AnyChange => Changed.Count > 0;
}

/// <summary>Live values captured BEFORE a property page / verb
/// opens. The post-dialog sync persists only properties whose
/// value differs from this snapshot, so defaults and untouched
/// state never reach the .frm. A property whose pre-dialog read
/// failed is in <see cref="Failures"/> and is never persisted
/// (change cannot be proven — e.g. fpSpread's write-only
/// Action/InterfaceDesigner, whose getter throws 0x80020009).</summary>
public sealed record OcxPropertySnapshot(
    IReadOnlyDictionary<string, object?> Values,
    IReadOnlyDictionary<string, string> Failures,
    byte[]? Blob = null,
    string? BlobFailure = null,
    IReadOnlySet<string>? WriteOnly = null,
    // True when the snapshot deliberately did NOT capture the
    // persisted-state blob (scalar-only snapshot). Internal-edit
    // entry and property-page/verb snapshots are scalar-only:
    // F1Book's IPersistStream Save faults with
    // ExecutionEngineException while the control is
    // UI-activated (OleSaveToStream, 2026-12-15), so no Save
    // call may run at entry/pre-dialog at all. The exit/close
    // capture runs after UIDeactivate and diffs against the
    // stored .frx blob instead.
    bool BlobSkipped = false);

/// <summary>Designer exit/close persisted-state capture policy
/// (2026-12-15): the designer NEVER calls an in-process
/// IPersistStream/IPersistStorage/IPersistFile Save on the
/// exit path. F1Book's stream Save faults with
/// ExecutionEngineException (uncatchable native fault) even
/// after UIDeactivate, via the raw OleSaveToStream path, so
/// probing it kills the IDE. Exit capture is property-bag
/// only; scalar sync and live-host preservation carry the
/// rest. Tradeoff: state only a stream/storage/file blob
/// carries (sheet cell data a bag drops as object values)
/// is not persisted to .frx — it survives in-session in the
/// live host, and the dropped entry names are logged, but
/// save/reopen may lose it. That is accepted over an IDE
/// crash on every Esc exit.</summary>
public enum OcxExitCapture
{
    /// <summary>Bag has at least one representable entry:
    /// store it, even when some object values were dropped
    /// (incomplete bag beats no capture + crash).</summary>
    UsePropertyBag,
    /// <summary>No bag (unsupported, refused, or empty):
    /// skip blob capture, keep the stored blob untouched,
    /// rely on scalar sync + live host.</summary>
    SkipNoBag,
    /// <summary>Bag existed but every entry was an
    /// unrepresentable object value: storing the empty bag
    /// would erase the stored state, so skip like no bag.</summary>
    SkipAllDropped,
}

public static class OcxPropertySync
{
    /// <summary>Pure exit-capture decision (see
    /// <see cref="OcxExitCapture"/>). There is deliberately
    /// no "fall back to stream Save" outcome.</summary>
    public static OcxExitCapture DecideExitCapture(
        bool hasBag, int bagEntries, int droppedEntries)
    {
        if (!hasBag || bagEntries <= 0)
            return OcxExitCapture.SkipNoBag;
        if (droppedEntries >= bagEntries)
            return OcxExitCapture.SkipAllDropped;
        return OcxExitCapture.UsePropertyBag;
    }

    /// <summary>Runtime/volatile members that must never be
    /// persisted to .frm/.frx or read-back-synced, whatever the
    /// type library flags say: window handles, current-cell /
    /// selection / scroll state, edit state, command triggers
    /// (Spread's Action/InterfaceDesigner are write-only command
    /// properties). Re-applying them at design time is what made
    /// fpSpread activation fail (ActiveCol, HRESULT 0x8000FFFF).
    /// Generic names only — snapshot diffing is the main guard,
    /// this list is the belt to its braces.</summary>
    private static readonly HashSet<string> VolatileNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "hWnd", "hDC", "hDCPrinter", "Action",
            "InterfaceDesigner", "ActiveCol", "ActiveRow",
            "EditMode", "DataChanged", "ChangeMade",
            "IsBlockSelected", "SelectionCount", "MultiSelCount",
            "MultiSelIndex", "SelModeIndex", "SelModeSelCount",
            "SelModeSelected", "SelLength", "SelStart", "SelText",
            "Clip", "ClipValue", "DestCol", "DestRow",
            "SheetSendingEvent", "TypeComboBoxhWnd",
            "TypeComboBoxCount", "TypeComboBoxCurSel",
            "TypeComboBoxIndex", "TypeComboBoxString",
            "VirtualCurRowCount", "VirtualCurTop", "DataColCnt",
            "DataRowCnt", "MaxTextCellHeight", "MaxTextCellWidth",
            "VisibleCols", "VisibleRows", "PrintPageCount",
            "PrintNextPageBreakCol", "PrintNextPageBreakRow",
            "FileNum", "Position", "LeftCol", "TopRow",
            "Col", "Col2", "Row", "Row2",
        };

    /// <summary>True for a volatile runtime member (see
    /// <see cref="VolatileNames"/>). Design-time application of a
    /// stored .frm value skips these too, so a .frm already
    /// polluted by the pre-snapshot sync still opens hosted.</summary>
    public static bool IsVolatile(string name) =>
        VolatileNames.Contains(name);

    /// <summary>True when a read-back failure proves the property
    /// is write-only in practice, whatever the type library
    /// declares. vaSpread (FPSpread) declares propget for ~130
    /// cell-context properties (BlockMode, CellType, Type*,
    /// Print*, Font*, Value, Text, BackColor, ...) whose getter
    /// refuses at design time with DISP_E_EXCEPTION
    /// (0x80020009, "property is write-only" / 특성는 쓰기전용임):
    /// they apply to the current cell/block, so there is no
    /// design-time value to read. Such properties are remembered
    /// per control and never read again; their state persists
    /// only through the OleObjectBlob / property bag.</summary>
    public static bool IsWriteOnlyReadFailure(string failure) =>
        failure.Contains("0x80020009",
            StringComparison.OrdinalIgnoreCase) ||
        failure.Contains("DISP_E_EXCEPTION",
            StringComparison.OrdinalIgnoreCase) ||
        failure.Contains("write-only",
            StringComparison.OrdinalIgnoreCase) ||
        failure.Contains("write only",
            StringComparison.OrdinalIgnoreCase) ||
        failure.Contains("쓰기전용") ||
        failure.Contains("쓰기 전용");

    /// <summary>Whether a property may take part in read-back
    /// sync at all. Excluded: extender/persistence keys (the
    /// container owns them), indexed, write-only (never read),
    /// read-only, hidden/restricted/non-browsable (the type
    /// library says these are not design-time state; complex
    /// state belongs to the OleObjectBlob), and volatile
    /// runtime members. <paramref name="reason"/> names the
    /// exclusion for the sync report.</summary>
    public static bool IsSyncEligible(AxProperty property,
        out string? reason)
    {
        reason = null;
        if (AxExtender.IsHostOnly(property.Name) ||
            AxExtender.IsPersistenceKey(property.Name))
            reason = "extender (container) property";
        else if (property.IsIndexed)
            reason = "indexed property (code-only)";
        else if (!property.CanGet)
            reason = "write-only property";
        else if (!property.CanPut && !property.CanPutRef)
            reason = "read-only property";
        else if (IsVolatile(property.Name))
            reason = "volatile runtime property";
        else if (property.NonBrowsable)
            reason = "non-browsable property";
        else if (property.Hidden)
            reason = "hidden property";
        else if (property.Restricted)
            reason = "restricted property";
        return reason is null;
    }

    /// <summary>Capture the pre-dialog snapshot: every
    /// sync-eligible property, plus the persisted-state blob
    /// only when <paramref name="blobGetter"/> is supplied.
    /// The designer passes no blob getter (scalar-only
    /// snapshot — see OcxPropertySnapshot.BlobSkipped): the
    /// blob is captured once, at exit/close after
    /// UIDeactivate. Per-property isolation — a failing read
    /// is recorded in Failures and simply never syncs;
    /// capture itself never throws for a misbehaving
    /// member.</summary>
    public static OcxPropertySnapshot CaptureSnapshot(
        AxCoClass coclass,
        Func<AxProperty, object?> getter,
        Func<byte[]?>? blobGetter = null,
        IReadOnlySet<string>? excluded = null)
    {
        var values = new Dictionary<string, object?>(
            StringComparer.OrdinalIgnoreCase);
        var failures = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        var writeOnly = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var property in coclass.Props)
        {
            if (!IsSyncEligible(property, out _)) continue;
            // Remembered un-appliable (design-time set failed,
            // e.g. fpSpread TypeOwnerDrawStyle 0x8000FFFF): not
            // even read, so it can never re-sync/re-dirty.
            if (excluded is not null &&
                excluded.Contains(property.Name))
                continue;
            try
            {
                values[property.Name] = getter(property);
            }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                failures[property.Name] =
                    ex.Message.Split('\n')[0];
                if (IsWriteOnlyReadFailure(failures[property.Name]))
                    writeOnly.Add(property.Name);
            }
        }
        byte[]? blob = null;
        string? blobFailure = null;
        if (blobGetter is not null)
        {
            try { blob = blobGetter(); }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                blobFailure = ex.Message.Split('\n')[0];
            }
        }
        return new OcxPropertySnapshot(values, failures, blob,
            blobFailure, writeOnly,
            BlobSkipped: blobGetter is null);
    }

    /// <summary>Semantic equality of two live read-back values
    /// (snapshot vs post-dialog): numbers across box types,
    /// Font by its design fields, bytes/arrays elementwise.</summary>
    public static bool LiveValuesEqual(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is AxFontValue fa && b is AxFontValue fb)
            return fa.Name.Equals(fb.Name,
                       StringComparison.OrdinalIgnoreCase) &&
                   Math.Abs(fa.Size - fb.Size) < 0.001 &&
                   fa.Bold == fb.Bold && fa.Italic == fb.Italic &&
                   fa.Underline == fb.Underline &&
                   fa.Strikethrough == fb.Strikethrough;
        if (a is byte[] ba && b is byte[] bb)
            return ba.AsSpan().SequenceEqual(bb);
        if (a is Array aa && b is Array ab)
        {
            if (aa.Length != ab.Length) return false;
            for (var i = 0; i < aa.Length; i++)
                if (!LiveValuesEqual(aa.GetValue(i),
                        ab.GetValue(i)))
                    return false;
            return true;
        }
        if (a is string || b is string)
            return a is string sa && b is string sb && sa == sb;
        if (a is bool || b is bool) return a.Equals(b);
        if (a is DateTime || b is DateTime) return a.Equals(b);
        if (a is IConvertible && b is IConvertible)
        {
            try
            {
                return System.Convert.ToDecimal(a,
                           CultureInfo.InvariantCulture) ==
                       System.Convert.ToDecimal(b,
                           CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is FormatException or
                                           OverflowException or
                                           InvalidCastException)
            {
                return a.Equals(b);
            }
        }
        return a.Equals(b);
    }

    /// <summary>Plan the model edits that bring
    /// <paramref name="control"/> in sync with the live OCX.
    /// <paramref name="getter"/> reads one property from the live
    /// control (IDispatch get; may throw per property — isolated).
    /// Font-typed properties should return <see cref="AxFontValue"/>,
    /// Picture-typed ones the image bytes (byte[]), arrays an
    /// Array/object?[]; any other object (dispatch/unknown) is
    /// skipped with a diagnostic and covered by the blob.
    /// <paramref name="blobGetter"/> captures the persisted state
    /// (IPersistStream/IPersistPropertyBag); null result = the
    /// control has no persistence, existing blob left alone.
    /// <paramref name="existingBlob"/> resolves a stored .frx
    /// reference to its bytes for change comparison.
    /// <paramref name="snapshot"/> is the pre-dialog capture:
    /// with it, ONLY properties whose live value changed across
    /// the dialog are persisted (defaults/unchanged never reach
    /// the .frm). Without it (legacy callers/tests) the model
    /// comparison in Convert is the only guard.</summary>
    public static (IReadOnlyList<OcxSyncEdit> Edits,
        OcxSyncResult Result) Plan(
        FrmControl control,
        AxTypeLibrary? library,
        AxCoClass coclass,
        Func<AxProperty, object?> getter,
        Func<byte[]?>? blobGetter = null,
        Func<FrmProperty, byte[]?>? existingBlob = null,
        OcxPropertySnapshot? snapshot = null,
        IReadOnlySet<string>? excluded = null)
    {
        var edits = new List<OcxSyncEdit>();
        var changed = new List<string>();
        var skipped = new List<(string, string)>();
        var diagnostics = new List<string>();
        var readFailures = new List<(string Name, string Failure)>();
        var unchanged = 0;

        foreach (var property in coclass.Props)
        {
            var name = property.Name;
            // Extender, indexed, write-only, read-only, hidden/
            // restricted/non-browsable and volatile runtime
            // members never sync (IsSyncEligible). Host-forward
            // stock properties (BackColor/ForeColor/
            // MousePointer/Caption) DO read back: property pages
            // edit them on the control itself.
            if (!IsSyncEligible(property, out var ineligible))
            {
                skipped.Add((name, ineligible!));
                continue;
            }
            if (excluded is not null && excluded.Contains(name))
            {
                skipped.Add((name,
                    "design-time set failed before; not re-synced"));
                continue;
            }
            if (snapshot is not null &&
                !snapshot.Values.ContainsKey(name))
            {
                // Pre-dialog read failed (or property was not
                // captured): change cannot be proven, so the
                // value is never persisted. One diagnostic,
                // then skip — never an activation failure.
                if (snapshot.Failures.TryGetValue(name,
                        out var failure))
                    readFailures.Add((name, failure));
                skipped.Add((name,
                    "no pre-dialog snapshot value"));
                continue;
            }

            object? live;
            try
            {
                live = getter(property);
            }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                // Per-property isolation: a failing get (the
                // control refuses at design time, a member the
                // model over-declares) never loses the rest and
                // never fails activation / placeholders the
                // control.
                readFailures.Add((name,
                    ex.Message.Split('\n')[0]));
                skipped.Add((name, "read-back failed"));
                continue;
            }

            if (snapshot is not null &&
                LiveValuesEqual(snapshot.Values[name], live))
            {
                // Untouched by the dialog: the default/current
                // value is NOT written to the .frm.
                unchanged++;
                continue;
            }

            var edit = Convert(control, library, property, live,
                existingBlob, out var skipReason);
            if (skipReason is not null)
            {
                skipped.Add((name, skipReason));
                continue;
            }
            if (edit is null)
            {
                unchanged++;
                continue;
            }
            edits.Add(edit);
            changed.Add(name);
        }

        // Persisted state (OleObjectBlob): complex OCX state that
        // has no property-line form (Spread sheet layout, grid
        // column state, ...). Captured after the property reads
        // so it reflects the same post-dialog state. Capture
        // failure is a non-fatal diagnostic only (fpSpread
        // 0x80004005): property edits still apply and the
        // control stays hosted.
        //
        // The capture is ALWAYS attempted at sync time. The
        // entry/pre-dialog snapshot is scalar-only by design
        // (BlobSkipped): F1Book's IPersistStream Save faults
        // with ExecutionEngineException while UI-activated
        // (OleSaveToStream on internal-edit entry,
        // 2026-12-15), so no Save runs at entry; the designer
        // captures here, at exit/close AFTER UIDeactivate,
        // deactivated (UIDead=True; ambient UserMode still
        // True from internal edit, restored after capture —
        // the state property-page sync always
        // captured in). Sheet-internal edits change no
        // sync-eligible scalar, so "a property changed" must
        // not gate the blob when there is no snapshot blob to
        // diff against: a captured blob that differs from the
        // stored one is itself the proven change (F1Book
        // 2026-12-14: gating it discarded the typed input and
        // the rebuild recreated the control from the old .frx
        // blob). An open/close with no edits still does not
        // dirty when the captured blob equals the stored blob
        // (length-prefix aware, so a genuine VB6 .frx entry is
        // not rewritten merely for lacking MuseVB's raw form) or
        // equals a snapshot blob when one was captured.
        var blobChanged = false;
        var blobInSync = false;
        if (blobGetter is not null)
        {
            try
            {
                if (blobGetter() is { Length: > 0 } blob)
                {
                    var existing = control.GetProperty("OleObjectBlob");
                    var existingBytes = existing is not null
                        ? existingBlob?.Invoke(existing)
                        : null;
                    var differsFromModel = existingBytes is null ||
                        !OleObjectBlob.Candidates(existingBytes)
                            .Any(candidate => candidate.AsSpan()
                                .SequenceEqual(blob));
                    var differsFromSnapshot =
                        snapshot?.Blob is { } before &&
                        !before.AsSpan().SequenceEqual(blob);
                    var provenChange = snapshot is null ||
                        changed.Count > 0 || differsFromSnapshot ||
                        snapshot.Blob is null;
                    diagnostics.Add(
                        $"{control.Name}.OleObjectBlob: exit " +
                        $"capture {OleObjectBlob.Fingerprint(blob)}; " +
                        "snapshot " +
                        OleObjectBlob.Fingerprint(snapshot?.Blob) +
                        (snapshot is { BlobSkipped: true }
                            ? " (scalar-only snapshot; blob " +
                              "capture deferred to exit after " +
                              "UIDeactivate)"
                            : snapshot?.BlobFailure is { } blobFailure
                                ? $" (snapshot capture failed: " +
                                  $"{blobFailure})"
                                : "") +
                        "; stored " +
                        OleObjectBlob.Fingerprint(existingBytes) +
                        $"; differsFromModel={differsFromModel} " +
                        $"differsFromSnapshot=" +
                        $"{differsFromSnapshot} " +
                        $"provenChange={provenChange} " +
                        $"scalarChanged={changed.Count}");
                    if (differsFromModel && provenChange)
                    {
                        edits.Add(new OcxSyncEdit("OleObjectBlob",
                            OcxSyncAction.SetBlob, Blob: blob));
                        changed.Add("OleObjectBlob");
                        blobChanged = true;
                        diagnostics.Add(
                            $"{control.Name}.OleObjectBlob: " +
                            "captured state will be written to " +
                            ".frx (document dirty until save)");
                    }
                    else
                    {
                        unchanged++;
                        // Identical to stored = persistence
                        // proven; differs-but-unproven stays
                        // pending for the save-time capture.
                        blobInSync = !differsFromModel;
                        diagnostics.Add(
                            $"{control.Name}.OleObjectBlob: " +
                            "captured state NOT written (" +
                            (!differsFromModel
                                ? "identical to stored blob"
                                : "no proven change versus " +
                                  "snapshot") +
                            "); live host state is preserved " +
                            "in-session regardless");
                    }
                }
                else
                {
                    diagnostics.Add(
                        $"{control.Name}.OleObjectBlob: capture " +
                        "produced no state (no usable property " +
                        "bag; stream/storage/file Save is not " +
                        "called on the designer exit path — " +
                        "F1Book faults there, 2026-12-15); " +
                        "stored blob left alone, scalar sync " +
                        "and live host preserved in-session");
                    skipped.Add(("OleObjectBlob",
                        "no usable IPersistPropertyBag state " +
                        "(designer exit capture is bag-only)"));
                }
            }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                diagnostics.Add(
                    $"{control.Name}.OleObjectBlob: capture " +
                    $"failed: {ex.Message.Split('\n')[0]}");
                skipped.Add(("OleObjectBlob", "capture failed"));
            }
        }

        // Log hygiene: read-back failures are ONE summary line
        // per class, never one line per property (vaSpread
        // produced ~130 identical write-only lines).
        var writeOnlyObserved = readFailures
            .Where(f => IsWriteOnlyReadFailure(f.Failure))
            .Select(f => f.Name).Distinct(
                StringComparer.OrdinalIgnoreCase).ToList();
        if (snapshot?.WriteOnly is { } snapshotWriteOnly)
            foreach (var name in snapshotWriteOnly)
                if (!writeOnlyObserved.Contains(name,
                        StringComparer.OrdinalIgnoreCase))
                    writeOnlyObserved.Add(name);
        if (writeOnlyObserved.Count > 0)
            diagnostics.Add(
                $"{control.Name}: {writeOnlyObserved.Count} " +
                "properties are write-only at design time " +
                "(type library declares a getter that refuses, " +
                "0x80020009: " +
                string.Join(", ", writeOnlyObserved.Take(8)) +
                (writeOnlyObserved.Count > 8
                    ? $", +{writeOnlyObserved.Count - 8} more"
                    : "") +
                "); not read back again — their state " +
                "persists only via OleObjectBlob/property bag");
        var otherFailures = readFailures
            .Where(f => !IsWriteOnlyReadFailure(f.Failure))
            .ToList();
        if (otherFailures.Count == 1)
            diagnostics.Add(
                $"{control.Name}.{otherFailures[0].Name}: " +
                $"read-back failed: {otherFailures[0].Failure}");
        else if (otherFailures.Count > 1)
            diagnostics.Add(
                $"{control.Name}: read-back failed for " +
                $"{otherFailures.Count} properties (" +
                string.Join(", ",
                    otherFailures.Take(8).Select(f => f.Name)) +
                (otherFailures.Count > 8
                    ? $", +{otherFailures.Count - 8} more"
                    : "") + "); first: " +
                otherFailures[0].Failure);
        return (edits, new OcxSyncResult(changed, unchanged,
            skipped, diagnostics, blobChanged, writeOnlyObserved,
            BlobInSync: blobInSync));
    }

    /// <summary>Convert one live value to a planned edit, or null
    /// when the model already holds the same value.
    /// <paramref name="skipReason"/> set = value kind has no
    /// design-time storage form (covered by the blob).</summary>
    private static OcxSyncEdit? Convert(
        FrmControl control, AxTypeLibrary? library,
        AxProperty property, object? live,
        Func<FrmProperty, byte[]?>? existingBlob,
        out string? skipReason)
    {
        skipReason = null;
        var name = property.Name;
        var existing = control.GetProperty(name);

        if (live is null)
        {
            // Empty/Null read-back: back to default. Only an edit
            // when a value was stored.
            return existing is null
                ? null
                : new OcxSyncEdit(name, OcxSyncAction.Remove);
        }

        if (live is AxFontValue font)
        {
            if (existing is { IsBlock: true } &&
                FontEquals(existing, font))
                return null;
            return new OcxSyncEdit(name, OcxSyncAction.SetFont,
                Font: font);
        }

        if (live is byte[] bytes)
        {
            // Picture (or other opaque bytes): .frx blob.
            var existingBytes = existing is not null
                ? existingBlob?.Invoke(existing)
                : null;
            if (existingBytes is not null &&
                existingBytes.AsSpan().SequenceEqual(bytes))
                return null;
            return new OcxSyncEdit(name, OcxSyncAction.SetBlob,
                Blob: bytes);
        }

        if (live is Array array)
        {
            // SAFEARRAY property: MuseVB property-bag blob (the
            // codegen applies bag entries as typed assignments).
            var bag = new FrxPropertyBag();
            bag.Set(name, ArrayToFrx(property, array));
            var blob = bag.ToBytes();
            var existingBytes = existing is not null
                ? existingBlob?.Invoke(existing)
                : null;
            if (existingBytes is not null &&
                existingBytes.AsSpan().SequenceEqual(blob))
                return null;
            return new OcxSyncEdit(name, OcxSyncAction.SetBlob,
                Blob: blob);
        }

        var (value, comment) = ScalarToFrm(library, property, live);
        if (value is null)
        {
            skipReason =
                $"object value ({live.GetType().Name}) has no " +
                ".frm form; persisted via OleObjectBlob";
            return null;
        }
        if (existing is { IsBlock: false } &&
            FrmValuesEqual(existing.Value, value))
            return null;
        return new OcxSyncEdit(name, OcxSyncAction.SetValue,
            value, comment);
    }

    private static (FrmValue? Value, string? Comment) ScalarToFrm(
        AxTypeLibrary? library, AxProperty property, object live)
    {
        switch (live)
        {
            case bool flag:
                return (FrmValue.Number.OfBool(flag),
                    flag ? "True" : "False");
            case string text:
                return (new FrmValue.String(text), null);
            case DateTime date:
                // VB6 .frm date form; the bag bridge reads the
                // same shape back.
                return (new FrmValue.Raw("#" + date.ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture) + "#"), null);
            case float single:
                return (FrmValue.Number.Of(single), null);
            case double dbl:
                return (FrmValue.Number.Of(dbl), null);
            case decimal dec:
                // Exact source text; Value is the double the
                // rest of the pipeline carries.
                return (new FrmValue.Number((double)dec,
                    dec.ToString(CultureInfo.InvariantCulture)),
                    null);
            case sbyte or byte or short or ushort or int or uint
                or long or ulong:
            {
                var number = System.Convert.ToInt64(live,
                    CultureInfo.InvariantCulture);
                if (property.Type.IsColor)
                    return (new FrmValue.Number(
                        unchecked((int)number),
                        "&H" + unchecked((uint)number).ToString(
                            "X8", CultureInfo.InvariantCulture) +
                        "&"), null);
                string? comment = null;
                if (library?.FindEnum(property.Type.EnumName)
                        is { } enumDef)
                    comment = enumDef.MemberList
                        .FirstOrDefault(m => m.Value == number)
                        ?.Name;
                return (FrmValue.Number.Of(number), comment);
            }
            default:
                return (null, null);
        }
    }

    private static FrxValue ArrayToFrx(AxProperty property,
        Array array)
    {
        var elements = new object?[array.Length];
        for (var i = 0; i < array.Length; i++)
            elements[i] = array.GetValue(i);
        var elementKind = property.Type.ElementType?.Kind ??
            (elements.FirstOrDefault(e => e is not null) switch
            {
                string => AxVarType.String,
                bool => AxVarType.Boolean,
                double or float => AxVarType.Double,
                _ => AxVarType.Long,
            });
        // Normalize element boxes to the element kind so the bag
        // writer's conversions cannot throw on a mixed SAFEARRAY.
        for (var i = 0; i < elements.Length; i++)
        {
            if (elements[i] is null) continue;
            try
            {
                elements[i] = elementKind switch
                {
                    AxVarType.String => elements[i]!.ToString(),
                    AxVarType.Boolean => System.Convert.ToBoolean(
                        elements[i], CultureInfo.InvariantCulture),
                    AxVarType.Double or AxVarType.Single =>
                        System.Convert.ToDouble(elements[i],
                            CultureInfo.InvariantCulture),
                    AxVarType.Short => System.Convert.ToInt16(
                        elements[i], CultureInfo.InvariantCulture),
                    _ => System.Convert.ToInt32(elements[i],
                        CultureInfo.InvariantCulture),
                };
            }
            catch (Exception ex) when (ex is FormatException or
                                           OverflowException or
                                           InvalidCastException)
            {
                elements[i] = 0;
            }
        }
        return FrxValue.OfArray(elementKind, elements);
    }

    private static bool FontEquals(FrmProperty block, AxFontValue font)
    {
        var name = block.GetSubString("Name") ?? "";
        var size = block.GetSubNumber("Size") ?? 0;
        var bold = (block.GetSubNumber("Bold") ??
                    ((block.GetSubNumber("Weight") ?? 400) >= 700
                        ? -1 : 0)) != 0;
        var italic = (block.GetSubNumber("Italic") ?? 0) != 0;
        var underline = (block.GetSubNumber("Underline") ?? 0) != 0;
        var strike = (block.GetSubNumber("Strikethrough") ?? 0) != 0;
        return name.Equals(font.Name,
                   StringComparison.OrdinalIgnoreCase) &&
               Math.Abs(size - font.Size) < 0.001 &&
               bold == font.Bold && italic == font.Italic &&
               underline == font.Underline &&
               strike == font.Strikethrough;
    }

    /// <summary>MuseVB property-bag bytes from IPersistPropertyBag
    /// (name, VARIANT) pairs — the OleObjectBlob form for
    /// controls with property-bag persistence only. Codegen
    /// applies bag entries as typed assignments, so the state
    /// round-trips through Make; the designer applies them on
    /// reopen. Object/array values keep their bag forms;
    /// unrepresentable objects are named in
    /// <paramref name="diagnostics"/>, never silently dropped.</summary>
    public static byte[] BagBytesFromEntries(
        IEnumerable<(string Name, object? Value)> entries,
        List<string>? diagnostics = null)
    {
        var bag = new FrxPropertyBag();
        foreach (var (name, value) in entries)
        {
            switch (value)
            {
                case null:
                    bag.Set(name, FrxValue.OfEmpty());
                    break;
                case bool flag:
                    bag.Set(name, FrxValue.OfBool(flag));
                    break;
                case string text:
                    bag.Set(name, FrxValue.OfString(text));
                    break;
                case DateTime date:
                    bag.Set(name, FrxValue.OfDate(date));
                    break;
                case float single:
                    bag.Set(name, FrxValue.OfSingle(single));
                    break;
                case double dbl:
                    bag.Set(name, FrxValue.OfDouble(dbl));
                    break;
                case decimal dec:
                    bag.Set(name, FrxValue.OfDecimal(dec));
                    break;
                case byte[] bytes:
                    bag.Set(name, FrxValue.OfOpaque(bytes, name));
                    break;
                case IEnumerable<(string Name, object? Value)>
                    nested:
                    // Nested IPersistPropertyBag object
                    // (VbAxHost.ConvertBagEntries): stored as
                    // a BeginProperty-style block; designer
                    // and codegen re-apply each scalar via
                    // ApplyOcxNestedBagValue.
                    var nestedBag = FrxPropertyBag.TryParse(
                        BagBytesFromEntries(nested, diagnostics));
                    if (nestedBag is not null)
                        bag.Set(name, FrxValue.OfBlock(
                            name, nestedBag));
                    break;
                case Array array:
                    bag.Set(name, ArrayToFrx(
                        new AxProperty(name, 0, AxType.Variant),
                        array));
                    break;
                case sbyte or byte or short or ushort or int
                    or uint or long or ulong:
                    bag.Set(name, FrxValue.OfLong(
                        System.Convert.ToInt32(value,
                            CultureInfo.InvariantCulture)));
                    break;
                default:
                    diagnostics?.Add(
                        $"{name}: object value " +
                        $"({value.GetType().Name}) cannot be " +
                        "stored in the property bag");
                    break;
            }
        }
        return bag.ToBytes();
    }

    /// <summary>Semantic .frm value equality: numbers by value
    /// (3000 vs 3000.0 vs &amp;HBB8&amp; are the same stored
    /// value), strings ordinal, raw text trimmed.</summary>
    public static bool FrmValuesEqual(FrmValue? a, FrmValue? b)
    {
        return (a, b) switch
        {
            (null, null) => true,
            (FrmValue.Number x, FrmValue.Number y) =>
                x.Value.Equals(y.Value),
            (FrmValue.String x, FrmValue.String y) =>
                x.Value == y.Value,
            (FrmValue.Raw x, FrmValue.Raw y) =>
                x.Text.Trim().Equals(y.Text.Trim(),
                    StringComparison.OrdinalIgnoreCase),
            (FrmValue.FrxReference x, FrmValue.FrxReference y) =>
                x.File.Equals(y.File,
                    StringComparison.OrdinalIgnoreCase) &&
                x.Offset.Equals(y.Offset,
                    StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }
}
