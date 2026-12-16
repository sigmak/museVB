using MuseVB.Compiler;

namespace MuseVB.Designer;

// ---------------------------------------------------------------------
// Design-canvas mouse routing + gesture state machine (headless).
//
// 2026-12-14 Windows test: fpSpread finally hosted for real in the
// x86 IDE and resized fine, but could not be mouse-dragged to move
// it. Root cause: the canvas attached MouseDown/Move/Up to the
// VbAxHost wrapper, but the real OCX owns a child window that
// covers the whole host, so every mouse message goes to the OCX
// window and the designer's drag never starts. Resize worked only
// because the grips are overlay panels in front of the control.
//
// The same applies to any designed visual with foreign child
// windows (OCX hosts, custom .NET controls with inner windows,
// ComboBox/NumericUpDown/DataGridView parts): in design mode the
// control must be inert and the designer owns the mouse, exactly
// like the VS/Delphi designers. The shell therefore installs an
// Application message filter: messages whose target window is a
// foreign descendant of a designed visual are routed to the
// designer gesture handlers (select / drag-move / resize band /
// double-click handler / context menu) and swallowed, so the
// control never acts at design time. Messages to the designed
// visual itself, to designer surfaces/adornments, or outside the
// canvas pass through untouched — standard controls keep their
// existing handler path, so nothing double-fires.
//
// The decision logic and the gesture state machine live here so
// they are unit-tested headlessly; DesignCanvas only translates
// Win32 messages to/from these types.
//
// 2026-12-14 Windows retest: some OCXs showed the move (cross)
// cursor and dragged, others showed no cross and could not be
// moved. Two gaps made the affordance depend on the OCX's window
// structure instead of the designer:
//   1. WM_SETCURSOR was not intercepted. Setting Cursor.Current
//      on WM_MOUSEMOVE is not ownership: the OCX window then
//      answers WM_SETCURSOR itself and restores its own cursor
//      (arrow / I-beam / grid cursor). OCXs that do not handle
//      WM_SETCURSOR kept the designer's SizeAll — hence the
//      per-OCX difference.
//   2. The owner was found by HWND ancestry only. An OCX whose
//      in-place window is not a descendant of the AxHost wrapper
//      (parented to the site/client instead), is windowless, or
//      covers only part of the host bounds never routed its
//      mouse-down to the designer at all.
// The designer therefore owns BOTH the mouse and the cursor over
// the whole designed-control AREA (geometric hit test, innermost
// / front-most visual wins), whatever window the message was
// aimed at. Ancestry remains a fallback for child windows that
// extend outside the visual's bounds.
//
// Design time vs run time (VS-like, explicit): on the design
// surface a click/drag SELECTS and MOVES the control, handles
// resize, double-click opens the default event handler, and
// right-click shows the designer menu whose OCX verbs /
// property pages are the only entry into the control's own
// internal designer. The OCX's internal interaction (cell
// selection, editing, scrolling) never happens at design time;
// it is full and unrestricted at run time (F5 / made exe),
// where this routing does not exist.
// ---------------------------------------------------------------------

/// <summary>Mouse message kinds the designer cares about.</summary>
public enum DesignerMouseMessage
{
    Other,
    LeftDown,
    LeftUp,
    LeftDoubleClick,
    RightDown,
    RightUp,
    Move,
    Wheel,
    ContextMenu,

    /// <summary>WM_SETCURSOR: the window under the mouse is
    /// being asked which cursor to show. If the designer does
    /// not answer this itself, the OCX does — and the move
    /// affordance becomes whatever that OCX feels like.</summary>
    SetCursor,
}

/// <summary>Where a mouse message was aimed, relative to the
/// design canvas.</summary>
public enum DesignerMouseTarget
{
    /// <summary>Not inside this canvas at all.</summary>
    OutsideCanvas,

    /// <summary>Designer-owned surface (form client, header,
    /// tray, surface panel): existing surface handlers apply.</summary>
    CanvasSurface,

    /// <summary>The designed visual's own window: its MouseDown/
    /// Move/Up handlers already fire, pass through.</summary>
    DesignedVisual,

    /// <summary>A foreign child window inside a designed visual —
    /// the real OCX window inside VbAxHost, an inner edit/grid
    /// part of a custom/.NET control. The designed visual's
    /// handlers never see these messages; the designer must
    /// intercept them or the control eats the mouse.</summary>
    ForeignChildWindow,

    /// <summary>Selection frame/grip/guide overlay panel.</summary>
    Adornment,

    /// <summary>The mouse point is geometrically inside a
    /// designed control's area, whatever window it was aimed
    /// at: the visual itself, a foreign child, a window that is
    /// not a descendant of the host wrapper, a windowless
    /// control's site, or the designer surface showing through
    /// a transparent part. The designer owns mouse + cursor
    /// over the whole area, uniformly for every control kind
    /// and window shape.</summary>
    DesignedControlArea,
}

/// <summary>What the shell should do with the message.</summary>
public enum DesignerMouseAction
{
    /// <summary>Let WinForms deliver it normally.</summary>
    PassThrough,

    /// <summary>Feed it to the designer gesture handlers
    /// (down = select/drag/resize-band, move = drag/hover,
    /// up = finish) and swallow the original.</summary>
    DesignerGesture,

    /// <summary>Double-click: create/open the default event
    /// handler; swallow the original.</summary>
    DesignerDoubleClick,

    /// <summary>Right-click: select the control and show its
    /// designer context menu (OCX property pages); swallow.</summary>
    DesignerContextMenu,

    /// <summary>Swallow without acting, so the designed control
    /// stays inert at design time (paired up, wheel).</summary>
    Swallow,

    /// <summary>Set the designer cursor (move cross over a
    /// movable interior, resize shape over the handle band,
    /// default otherwise) and swallow, so neither the OCX nor
    /// WinForms replaces it.</summary>
    DesignerCursor,
}

/// <summary>Designed-control categories for cursor policy. The
/// move affordance must not depend on which of these a control
/// is.</summary>
public enum DesignerControlKind
{
    Standard,
    Custom,
    Ocx,
    NonVisual,
    Form,
    Menu,
    LayoutOwned,
}

/// <summary>How the control's window(s) are shaped. The move
/// affordance must not depend on this either: every shape is
/// designer-owned at design time.</summary>
public enum DesignerWindowShape
{
    /// <summary>Messages land on the visual's own window.</summary>
    OwnWindow,

    /// <summary>A foreign child window covers the host
    /// (classic in-place OCX).</summary>
    ForeignChild,

    /// <summary>The control's window exists but is not a
    /// descendant of the host wrapper (parented to the site /
    /// client area instead).</summary>
    NonDescendantChild,

    /// <summary>Windowless activation: messages land on the
    /// site/host, possibly only over part of the bounds.</summary>
    Windowless,
}

/// <summary>Designer cursor shapes (shell maps to Cursors.*).</summary>
public enum DesignerCursorKind
{
    Default,
    Move,
    ResizeNWSE,
    ResizeNESW,
    ResizeWE,
    ResizeNS,
}

/// <summary>One geometric hit-test candidate: a shown visual
/// containing the mouse point. Depth = designed-tree depth
/// (nested controls win), Area = screen-pixel area (smaller
/// wins), ZOrder = WinForms child index in its parent (lower
/// is front-most and wins among overlapping siblings).</summary>
public readonly record struct DesignerHitCandidate(
    int Depth, long Area, int ZOrder);

public static class CanvasMouseRouting
{
    /// <summary>Routing decision for one mouse message.
    /// <paramref name="gestureActive"/> is whether a drag/resize/
    /// rubber-band gesture is in progress.</summary>
    public static DesignerMouseAction Decide(
        DesignerMouseMessage message, DesignerMouseTarget target,
        bool gestureActive)
    {
        // While a gesture runs, the designer owns the mouse
        // outright — capture semantics, for every control kind.
        // 2026-12-14 Windows retest: OCX drag-move worked but felt
        // cumbersome/odd next to standard controls. The paths
        // differed: a standard control tracked through its own
        // captured window, while an OCX depended on capture
        // sticking to the AxHost wrapper plus per-message foreign-
        // child routing, so adornment/guide panels, the OCX window
        // moving under the mouse, or capture loss could drop or
        // reroute moves mid-drag. Now move/up are routed to the
        // gesture by screen position whatever window they were
        // aimed at (designed visual, foreign OCX child, adornment,
        // surface, even outside the canvas — the mouse may leave
        // the control while dragging), and other buttons are
        // swallowed so nothing else starts mid-gesture. One path
        // for standard, custom, and OCX controls alike.
        if (gestureActive)
            return message switch
            {
                DesignerMouseMessage.Move or
                DesignerMouseMessage.LeftUp =>
                    DesignerMouseAction.DesignerGesture,
                // Cursor stays locked to the gesture (move cross
                // / resize shape) wherever the mouse wanders.
                DesignerMouseMessage.SetCursor =>
                    DesignerMouseAction.DesignerCursor,
                DesignerMouseMessage.Other =>
                    DesignerMouseAction.PassThrough,
                _ => DesignerMouseAction.Swallow,
            };
        // Idle: the designer owns mouse + cursor over the whole
        // designed-control area and over foreign child windows,
        // whatever the control kind or window shape. The
        // visual's own window passes mouse messages to its
        // handlers (same gesture code), but its cursor is still
        // designer-owned: a standard/custom/OCX host must not
        // replace the move cross with its MousePointer cursor.
        if (target == DesignerMouseTarget.DesignedVisual)
            return message == DesignerMouseMessage.SetCursor
                ? DesignerMouseAction.DesignerCursor
                : DesignerMouseAction.PassThrough;
        if (target is not (DesignerMouseTarget.ForeignChildWindow
                or DesignerMouseTarget.DesignedControlArea))
            return DesignerMouseAction.PassThrough;
        return message switch
        {
            // Down starts select/drag (or the resize band when the
            // point is on the selection edge — the gesture handler
            // decides, same as a visual mouse-down).
            DesignerMouseMessage.LeftDown =>
                DesignerMouseAction.DesignerGesture,
            // Move: drag tracking while a gesture runs, hover
            // (resize cursor over the edge band) otherwise. Either
            // way the OCX must not react to design-time hover.
            DesignerMouseMessage.Move =>
                DesignerMouseAction.DesignerGesture,
            // Up finishes the gesture; without one it is the pair
            // of a swallowed down, still not the control's.
            DesignerMouseMessage.LeftUp =>
                DesignerMouseAction.Swallow,
            DesignerMouseMessage.SetCursor =>
                DesignerMouseAction.DesignerCursor,
            DesignerMouseMessage.LeftDoubleClick =>
                DesignerMouseAction.DesignerDoubleClick,
            DesignerMouseMessage.RightDown or
            DesignerMouseMessage.ContextMenu =>
                DesignerMouseAction.DesignerContextMenu,
            // Paired right-up and wheel: design surface is inert.
            DesignerMouseMessage.RightUp or
            DesignerMouseMessage.Wheel =>
                DesignerMouseAction.Swallow,
            _ => DesignerMouseAction.PassThrough,
        };
    }
    /// <summary>Hover cursor over a designed control. Uniform
    /// for every control kind and window shape, selected or
    /// not: a movable interior always shows the move cross (so
    /// an unselected control advertises the same click-select-
    /// then-drag gesture VS gives), the primary selection's
    /// resize band shows the resize shape, and form/menu/
    /// layout-owned or non-movable (locked/docked) interiors
    /// show the default cursor. Selection state deliberately
    /// does not gate the move cross.</summary>
    public static DesignerCursorKind HoverCursor(
        DesignerControlKind kind, DesignerWindowShape shape,
        bool selected, bool movable, string? resizeHandle)
    {
        _ = shape;     // window shape must not matter
        _ = selected;  // affordance precedes selection
        if (resizeHandle is not null)
            return resizeHandle switch
            {
                "nw" or "se" => DesignerCursorKind.ResizeNWSE,
                "ne" or "sw" => DesignerCursorKind.ResizeNESW,
                "n" or "s" => DesignerCursorKind.ResizeNS,
                _ => DesignerCursorKind.ResizeWE,
            };
        return movable && kind is DesignerControlKind.Standard
                or DesignerControlKind.Custom
                or DesignerControlKind.Ocx
                or DesignerControlKind.NonVisual
            ? DesignerCursorKind.Move
            : DesignerCursorKind.Default;
    }

    /// <summary>Cursor locked for a running gesture.</summary>
    public static DesignerCursorKind GestureCursor(
        CanvasGestureKind gesture, string? resizeHandle) =>
        gesture switch
        {
            CanvasGestureKind.Move => DesignerCursorKind.Move,
            CanvasGestureKind.Resize => HoverCursor(
                DesignerControlKind.Standard,
                DesignerWindowShape.OwnWindow,
                selected: true, movable: false, resizeHandle),
            _ => DesignerCursorKind.Default,
        };

    /// <summary>Index of the winning geometric hit candidate,
    /// or -1 for none: deepest designed control first (a child
    /// inside a Frame/TabPage/OCX host beats its container),
    /// then smallest area, then front-most z-order. This is
    /// what makes the mouse owner independent of HWND ancestry:
    /// the point decides, not the window tree.</summary>
    public static int ChooseHitCandidate(
        IReadOnlyList<DesignerHitCandidate> candidates)
    {
        var best = -1;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (best < 0 || IsBetter(candidates[i],
                    candidates[best]))
                best = i;
        }
        return best;

        static bool IsBetter(DesignerHitCandidate a,
            DesignerHitCandidate b) =>
            a.Depth != b.Depth ? a.Depth > b.Depth
            : a.Area != b.Area ? a.Area < b.Area
            : a.ZOrder < b.ZOrder;
    }
}

/// <summary>Which canvas gesture is in progress.</summary>
public enum CanvasGestureKind
{
    None,
    Move,
    Resize,
    RubberBand,
}

/// <summary>
/// Canvas gesture state machine: idle -> move/resize/rubber-band
/// -> idle (finish or Esc-cancel). One gesture at a time; a second
/// Begin while active is rejected so a stray mouse-down (e.g. the
/// second click of a double-click, or an intercepted OCX message
/// racing the visual's own) can never restart or corrupt the
/// running gesture. Start point/bounds/handle are captured at
/// Begin so drag math is absolute from the gesture start (no snap
/// drift) and Esc can restore the exact pre-gesture layout.
/// </summary>
public sealed class CanvasGestureMachine
{
    public CanvasGestureKind Kind { get; private set; } =
        CanvasGestureKind.None;

    public bool IsActive => Kind != CanvasGestureKind.None;
    public bool IsMoving => Kind == CanvasGestureKind.Move;
    public bool IsResizing => Kind == CanvasGestureKind.Resize;
    public bool IsRubberBand => Kind == CanvasGestureKind.RubberBand;

    /// <summary>Gesture start point, form-client pixels.</summary>
    public (int X, int Y) StartPx { get; private set; }

    /// <summary>Primary control bounds at gesture start, twips.</summary>
    public TwipRect StartBounds { get; private set; }

    /// <summary>Resize handle ("nw".."w") while resizing.</summary>
    public string ResizeHandle { get; private set; } = "";

    public bool BeginMove(int startPxX, int startPxY,
        TwipRect startBounds) =>
        Begin(CanvasGestureKind.Move, startPxX, startPxY,
            startBounds, "");

    public bool BeginResize(string handle, int startPxX,
        int startPxY, TwipRect startBounds) =>
        Begin(CanvasGestureKind.Resize, startPxX, startPxY,
            startBounds, handle);

    public bool BeginRubberBand(int startPxX, int startPxY) =>
        Begin(CanvasGestureKind.RubberBand, startPxX, startPxY,
            default, "");

    private bool Begin(CanvasGestureKind kind, int startPxX,
        int startPxY, TwipRect startBounds, string handle)
    {
        if (IsActive) return false;
        Kind = kind;
        StartPx = (startPxX, startPxY);
        StartBounds = startBounds;
        ResizeHandle = handle;
        return true;
    }

    /// <summary>Update the primary start bounds after selection
    /// settles (mouse-down selects first, then drag math anchors
    /// to the primary selection, which may differ from the
    /// clicked control in a multi-selection).</summary>
    public void AnchorStartBounds(TwipRect startBounds)
    {
        if (IsActive) StartBounds = startBounds;
    }

    /// <summary>End the gesture (mouse-up / lost capture). Returns
    /// the kind that ended, None if already idle.</summary>
    public CanvasGestureKind Finish() => End();

    /// <summary>Esc-cancel: same state transition as Finish; the
    /// caller restores the snapshot bounds. Returns the kind that
    /// was cancelled, None if already idle.</summary>
    public CanvasGestureKind Cancel() => End();

    private CanvasGestureKind End()
    {
        var ended = Kind;
        Kind = CanvasGestureKind.None;
        ResizeHandle = "";
        return ended;
    }
}

/// <summary>Why internal edit mode ended.</summary>
public enum OcxInternalEditExit
{
    Escape,
    ClickOutside,
    SessionChanged,
    Disposed,
    // Save All / build / close while still editing: exit
    // (and capture) instead of saving around the live edit.
    SaveRequested,
}

/// <summary>
/// Design-time OCX internal-edit mode (VB6-like, 2026-12-14):
/// default design mode is select/move with the OCX inert;
/// double-clicking a hosted OCX (or the context-menu
/// "내부 편집") enters internal edit, where mouse/keyboard go
/// to the OCX itself (sheet cell selection/editing); Esc or a
/// click outside exits and the shell syncs the live control
/// back (snapshot diff, one undo — same as property-page
/// close). One control at a time; standard/.NET controls never
/// enter (their double-click stays the default event handler).
/// Pure state machine, headless-tested; DesignCanvas owns the
/// Win32 translation, snapshot, adornment, and focus.
/// </summary>
public sealed class OcxInternalEditMachine
{
    public FrmControl? Control { get; private set; }
    public bool IsEditing => Control is not null;
    public bool IsEditingControl(FrmControl? control) =>
        control is not null && ReferenceEquals(Control, control);

    /// <summary>Enter for a hosted OCX. Rejected when already
    /// editing (exit first — one at a time) or when the control
    /// is not a real hosted OCX (placeholder/standard/custom).</summary>
    public bool TryEnter(FrmControl control, bool hostedOcx)
    {
        if (IsEditing || !hostedOcx) return false;
        Control = control;
        return true;
    }

    /// <summary>Exit; returns the control that was editing, or
    /// null when already in select mode (idempotent).</summary>
    public FrmControl? Exit(OcxInternalEditExit reason)
    {
        _ = reason; // shell logs/syncs the same way for all
        var exited = Control;
        Control = null;
        return exited;
    }

    /// <summary>Mouse routing while editing: messages over the
    /// edit control pass through to the OCX (including cursor
    /// and wheel — its own internal interaction); a button-down
    /// outside exits (shell syncs, then swallows that click so
    /// it cannot act on a just-rebuilt canvas); everything else
    /// outside passes normally.</summary>
    public DesignerMouseAction DecideWhileEditing(
        DesignerMouseMessage message, bool overEditControl)
    {
        if (!IsEditing)
            return CanvasMouseRouting.Decide(message,
                DesignerMouseTarget.DesignedControlArea,
                gestureActive: false);
        if (overEditControl)
            return DesignerMouseAction.PassThrough;
        return message is DesignerMouseMessage.LeftDown or
                DesignerMouseMessage.RightDown
            ? DesignerMouseAction.Swallow // exit click, consumed
            : DesignerMouseAction.PassThrough;
    }

    /// <summary>Double-click meaning per kind: hosted OCX enters
    /// internal edit; everything else opens the default event
    /// handler (unchanged). OCX handler stays reachable via
    /// context menu / inspector Events.</summary>
    public static bool DoubleClickEntersInternalEdit(
        DesignerControlKind kind, bool hostedOcx) =>
        kind == DesignerControlKind.Ocx && hostedOcx;
}

/// <summary>One step of entering/leaving OCX internal edit.
/// Passing mouse messages through is NOT enough (F1Book,
/// 2026-12-14: scrollbar worked, cells/header/sheet tabs did
/// not): a sheet-style OCX only processes client-area clicks
/// when it is in-place UI-activated and holds keyboard focus —
/// its scrollbar child window handles input regardless. The
/// designer swallows mouse-down in select mode, so AxHost
/// never UI-activates the control on its own; internal edit
/// must do the full OLE activation sequence explicitly.</summary>
public enum OcxInternalEditStep
{
    /// <summary>Scalar-only snapshot BEFORE activation. No
    /// persisted-state blob capture at entry: F1Book's
    /// IPersistStream Save faults while UI-activated
    /// (OleSaveToStream, 2026-12-15).</summary>
    ScalarSnapshot,
    /// <summary>Ambient UserMode (-709) flip to True BEFORE
    /// activation: with UserMode=False a sheet OCX's cells/
    /// header/sheet tabs stay dead even UI-activated (only
    /// the scrollbar child window works, F1Book
    /// 2026-12-15). Restored False after exit capture.</summary>
    NotifyUserModeOn,
    /// <summary>IOleObject.DoVerb(OLEIVERB_INPLACEACTIVATE=-5).</summary>
    InPlaceActivate,
    /// <summary>IOleObject.DoVerb(OLEIVERB_UIACTIVATE=-4).</summary>
    UiActivate,
    /// <summary>Ambient UIDead (-710) change notification:
    /// false on enter (UI live), true on exit.</summary>
    NotifyUiDead,
    /// <summary>Release any designer mouse capture so the OCX
    /// window receives the full click sequence.</summary>
    ReleaseCapture,
    /// <summary>SetFocus to the OCX's own window
    /// (IOleWindow.GetWindow), not the AxHost wrapper.</summary>
    FocusOcxWindow,
    /// <summary>IOleInPlaceObject.UIDeactivate on exit.</summary>
    UiDeactivate,
    /// <summary>Read-back sync incl. persisted-state blob
    /// capture, AFTER UIDeactivate (Save faults while
    /// UI-activated) but while ambient UserMode is still
    /// True — the mode the edit ran in; F1Book's Save
    /// faulted on Esc exit when the edit had run in
    /// design mode, and again (2026-12-15) when an
    /// incomplete property bag fell back to the stream
    /// chain. Property-bag ONLY: no in-process
    /// stream/storage/file Save on the designer exit
    /// path, incomplete bag accepted, no bag skips.</summary>
    CaptureAfterDeactivate,
    /// <summary>Ambient UserMode (-709) back to False
    /// after the exit capture: plain design state.</summary>
    RestoreUserMode,
}

public static class OcxInternalEditActivation
{
    public const int OleVerbInPlaceActivate = -5;
    public const int OleVerbUiActivate = -4;
    public const int AmbientUiDeadDispId = -710;
    public const int AmbientUserModeDispId = -709;

    /// <summary>Ordered steps. Enter: scalar-only snapshot
    /// (no blob Save), UserMode=True, in-place, UI,
    /// UIDead=false, capture release, focus OCX window.
    /// Exit: UI-deactivate, UIDead=true, read-back/blob
    /// capture deactivated (UserMode still True), THEN
    /// UserMode=False. Pure; DesignCanvas/VbAxHost
    /// execute.</summary>
    public static IReadOnlyList<OcxInternalEditStep> Plan(
        bool entering) => entering
        ? new[]
        {
            OcxInternalEditStep.ScalarSnapshot,
            OcxInternalEditStep.NotifyUserModeOn,
            OcxInternalEditStep.InPlaceActivate,
            OcxInternalEditStep.UiActivate,
            OcxInternalEditStep.NotifyUiDead,
            OcxInternalEditStep.ReleaseCapture,
            OcxInternalEditStep.FocusOcxWindow,
        }
        : new[]
        {
            OcxInternalEditStep.UiDeactivate,
            OcxInternalEditStep.NotifyUiDead,
            OcxInternalEditStep.CaptureAfterDeactivate,
            OcxInternalEditStep.RestoreUserMode,
        };

    /// <summary>Ambient UIDead value for the mode: live (false)
    /// while editing, dead (true) back in select mode.</summary>
    public static bool UiDeadWhile(bool editing) => !editing;

    /// <summary>Ambient UserMode value for the mode: user
    /// mode (true) while internal-editing so sheet cells
    /// accept input, design mode (false) in select mode
    /// and after the exit capture.</summary>
    public static bool UserModeWhile(bool editing) => editing;
}
