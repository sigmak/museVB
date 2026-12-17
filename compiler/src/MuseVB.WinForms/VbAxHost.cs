using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using MuseVB.Compiler.ActiveX;

namespace MuseVB.WinForms;

// ---------------------------------------------------------------------
// Real ActiveX (OCX) hosting (2026-12-13): the shared runtime host
// behind every generated OCX wrapper (MuseVB.Compiler.ActiveX.
// AxWrapperGenerator) and the designer canvas.
//
//   * AxHost does the OLE in-place activation (the hard part);
//     VbAxHost adds VB6 extender semantics (twips geometry, OLE
//     colors, Caption, Index, Move/ZOrder/SetFocus) matching the
//     other MuseVB.WinForms wrappers.
//   * Property/method access is late-bound IDispatch
//     (GetIDsOfNames + Invoke with manual VARIANT marshaling), so no
//     tlbimp/AxImp interop assembly is needed and the generated
//     facade stays thin. Dispids from the type library are used
//     directly; name resolution is the fallback (designer).
//   * Events arrive through IConnectionPointContainer with a generic
//     IDispatch sink (ICustomQueryInterface answers the event
//     interface IID with IDispatch, the standard dispinterface sink
//     trick), dispatched by dispid to the wrapper's typed events.
//   * Missing/unregistered/wrong-bitness OCX at run time
//     degrades gracefully (2026-12-14: unregistered F1Book OCX
//     killed a made exe with the raw JIT COMException dialog
//     from AxHost.CreateHandle during form show): activation
//     failure is caught, a clear Korean message names the
//     control/CLSID/OCX file/bitness + regsvr32 fix, the
//     control paints as a labeled placeholder, member access
//     becomes no-op/default, and the app keeps running. The
//     designer keeps its stricter contract (EnsureOcx throws,
//     DesignCanvas swaps in VbOcxPlaceholder with the reason).
//
// Container site contract audit (2026-12-14, part B). AxHost's
// private OleInterfaces object is the IOleClientSite the control
// is sited with; it also implements IOleInPlaceSite (+ IOleWindow),
// IOleControlSite, ISimpleFrameSite, IGetVBAObject, IVBGetControl
// and IPropertyNotifySink, and AxHost answers ambient properties
// through that site's IDispatch ([DISPID=-7xx] InvokeMember):
//   UserMode       Site == null || !Site.DesignMode
//   Back/ForeColor Parent.BackColor / Parent.ForeColor (OLE color)
//   Font           Parent.Font as IFont;  DisplayName via the
//                  AxContainer name for the host;  LocaleId
//                  Thread.CurrentCulture.LCID;  MessageReflect /
//                  AutoClip true;  UIDead / ShowGrabHandles /
//                  ShowHatching / DisplayAsDefault false;
//                  RightToLeft from the parent chain. Everything
//                  else (SupportsMnemonics, ScaleUnits, TextAlign,
//                  Appearance, CodePage, ...) is NOT answered
//                  (null -> member-not-found), although
//                  IQuickActivate's QACONTAINER flags do claim
//                  SUPPORTSMNEMONICS + MESSAGEREFLECT + AUTOCLIP.
// AxHost also advises its OWN IPropertyNotifySink (descriptor
// refresh + IComponentChangeService from Site.GetService) and
// freezes events while depersisting. None of that surfaces to the
// MuseVB designer, and two answers were wrong for us until now:
// Site was never set, so UserMode always answered TRUE in the
// designer, and the immediate parent's ForeColor/Font were the
// canvas theme, not the designed form's. What is OURS, below:
//   * a design ISite (DesignMode=true, Name=control name,
//     GetService -> null, deliberately: no IComponentChangeService,
//     so AxHost's sink never reads property values back through
//     descriptors — our sink + snapshot sync own that path),
//     applied when AmbientUserMode=false once parented (setting
//     Site makes AxHost create the OCX; unsited creation is what
//     fpSpread refuses, so parenting must come first);
//   * ambient mirror properties (UserMode/LocaleId/DisplayName/
//     Back/ForeColor/Font/SupportsMnemonics/MessageReflect) with
//     VB6 defaults, synced from the parent on siting and on
//     parent color/font change, each change notified via
//     IOleControl.OnAmbientPropertyChange with the CORRECT
//     DISPID_AMBIENT_* (the old table had MessageReflect=-710,
//     ScaleUnits=-706, TextAlign=-707, SupportsMnemonics=-712;
//     olectl.h says -706/-707/-708/-714);
//   * our own IPropertyNotifySink advise (a second sink on the
//     same connection point; OnChanged -> OcxPropertyChanged,
//     OnRequestEdit -> S_OK/allow) and an IOleObject IAdviseSink
//     advise (AxHost passes pAdviseSink=null to QuickActivate and
//     never advises one; OnDataChange/OnSave -> OcxPropertyChanged
//     with DISPID_UNKNOWN, view/rename/close are diagnostics only
//     — a view change is a repaint, not a document edit);
//   * ref-counted FreezeOcxEvents + suppression of our notify
//     dispatch while frozen / applying design-time state / inside
//     a property-page or verb dialog, so a control that fires
//     OnChanged from a property GET (the ASURT 20190 class) cannot
//     recurse into the designer or rebuild the canvas under a
//     modal dialog. The post-dialog snapshot sync persists edits.
// Honest limits: the site ANSWERS above belong to AxHost and
// cannot be overridden from a subclass; our ambient properties
// mirror/notify them and the designer makes the parent (form
// client area / container visual) carry the form's colors/font
// so the answers are the form's. SupportsMnemonics is claimed
// only via QuickActivate flags, not via the ambient dispid.
// ---------------------------------------------------------------------

/// <summary>Value conversions for generated OCX facades: IDispatch
/// results arrive as boxed VARIANTs (short/int/double/string/bool/
/// DateTime/decimal/object/VB.Empty/null) and are coerced to the
/// facade type with VB6-ish leniency (Empty/Null -> 0/""/False).</summary>
public static class VbAxConvert
{
    public static int ToInt32(object? value) => value switch
    {
        null => 0,
        MuseVB.VB.VBEmpty => 0,
        bool flag => flag ? -1 : 0,
        string text => int.TryParse(text, out var parsed) ? parsed : 0,
        IConvertible convertible =>
            Convert.ToInt32(convertible,
                System.Globalization.CultureInfo.InvariantCulture),
        _ => 0,
    };

    public static long ToInt64(object? value) => value switch
    {
        null => 0,
        MuseVB.VB.VBEmpty => 0,
        bool flag => flag ? -1 : 0,
        IConvertible convertible =>
            Convert.ToInt64(convertible,
                System.Globalization.CultureInfo.InvariantCulture),
        _ => 0,
    };

    public static double ToDouble(object? value) => value switch
    {
        null => 0,
        MuseVB.VB.VBEmpty => 0,
        bool flag => flag ? -1 : 0,
        IConvertible convertible =>
            Convert.ToDouble(convertible,
                System.Globalization.CultureInfo.InvariantCulture),
        _ => 0,
    };

    public static bool ToBoolean(object? value) => value switch
    {
        null => false,
        MuseVB.VB.VBEmpty => false,
        bool flag => flag,
        string text => bool.TryParse(text, out var parsed) && parsed,
        IConvertible convertible =>
            Convert.ToDouble(convertible,
                System.Globalization.CultureInfo.InvariantCulture) != 0,
        _ => false,
    };

    public static string ToStringValue(object? value) => value switch
    {
        null => "",
        MuseVB.VB.VBEmpty => "",
        string text => text,
        bool flag => flag ? "True" : "False",
        IConvertible convertible => Convert.ToString(convertible,
            System.Globalization.CultureInfo.InvariantCulture) ?? "",
        _ => value.ToString() ?? "",
    };

    public static DateTime ToDateTime(object? value) => value switch
    {
        DateTime date => date,
        double number => SafeFromOaDate(number),
        IConvertible convertible => SafeFromOaDate(
            Convert.ToDouble(convertible,
                System.Globalization.CultureInfo.InvariantCulture)),
        _ => MuseVB.VB.ZeroDate,
    };

    private static DateTime SafeFromOaDate(double value)
    {
        try { return DateTime.FromOADate(value); }
        catch (ArgumentException) { return MuseVB.VB.ZeroDate; }
    }

    public static decimal ToDecimal(object? value) => value switch
    {
        decimal number => number,
        IConvertible convertible => Convert.ToDecimal(convertible,
            System.Globalization.CultureInfo.InvariantCulture),
        _ => 0m,
    };

    /// <summary>Enum-typed facade value from a boxed VARIANT.</summary>
    public static T ToEnum<T>(object? value) where T : struct, Enum =>
        (T)Enum.ToObject(typeof(T), ToInt32(value));

    /// <summary>SAFEARRAY result -> typed array. The host already
    /// materializes VT_ARRAY as a CLR array (typed when the element
    /// VARTYPE is known, object[] for VT_VARIANT); this coerces
    /// element-wise so e.g. a VT_ARRAY|VT_I2 result still fills an
    /// int[] facade slot. Null/Empty -> empty array (VB6 arrays
    /// are never null).</summary>
    public static T[] ToArray<T>(object? value,
        Func<object?, T> convert)
    {
        switch (value)
        {
            case null:
            case MuseVB.VB.VBEmpty:
                return Array.Empty<T>();
            case T[] typed:
                return typed;
            case Array array:
            {
                var result = new T[array.Length];
                var i = 0;
                foreach (var item in array)
                    result[i++] = convert(item);
                return result;
            }
            default:
                return new[] { convert(value) };
        }
    }

    public static object?[] ToObjectArray(object? value) =>
        ToArray<object?>(value, item => item);
    public static string[] ToStringArray(object? value) =>
        ToArray(value, ToStringValue);
    public static int[] ToInt32Array(object? value) =>
        ToArray(value, ToInt32);
    public static long[] ToInt64Array(object? value) =>
        ToArray(value, ToInt64);
    public static double[] ToDoubleArray(object? value) =>
        ToArray(value, ToDouble);
    public static bool[] ToBooleanArray(object? value) =>
        ToArray(value, ToBoolean);
    public static DateTime[] ToDateTimeArray(object? value) =>
        ToArray(value, ToDateTime);
    public static decimal[] ToDecimalArray(object? value) =>
        ToArray(value, ToDecimal);
}

/// <summary>The VB6 "argument omitted" sentinel: an optional
/// parameter with no type-library default must reach the OCX as
/// VT_ERROR/DISP_E_PARAMNOTFOUND (Type.Missing semantics), not as
/// 0/"" — controls branch on IsMissing (Farpoint optional args).
/// Generated facades substitute this when the caller omits such an
/// argument; codegen may pass it directly too.</summary>
public static class VbAxMissing
{
    public static readonly object Value = new MissingSentinel();
    private sealed class MissingSentinel
    {
        public override string ToString() => "<Missing>";
    }
    public static bool IsMissing(object? value) =>
        ReferenceEquals(value, Value) || value is Type { } t &&
        t == typeof(System.Reflection.Missing) ||
        value == System.Reflection.Missing.Value;
}

/// <summary>Pure container-site contract logic: ambient dispids
/// and defaults, property-notify dispatch decision, freeze
/// pairing. No WinForms/COM types in any signature, so the
/// headless checks can load this one type from MuseVB.WinForms.dll
/// on Linux and drive it directly (the COM half cannot run
/// there). VbAxHost is the only caller; keep it that way.</summary>
public static class VbAxSiteContract
{
    // DISPID_AMBIENT_* (olectl.h). The pre-2026-12-14 table in
    // VbAxHost.AmbientDispId had MessageReflect/ScaleUnits/
    // TextAlign/SupportsMnemonics shifted; these are the header
    // values and AmbientDispId now aliases them.
    public const int AmbientBackColor = -701;
    public const int AmbientDisplayName = -702;
    public const int AmbientFont = -703;
    public const int AmbientForeColor = -704;
    public const int AmbientLocaleId = -705;
    public const int AmbientMessageReflect = -706;
    public const int AmbientScaleUnits = -707;
    public const int AmbientTextAlign = -708;
    public const int AmbientUserMode = -709;
    public const int AmbientUiDead = -710;
    public const int AmbientShowGrabHandles = -711;
    public const int AmbientShowHatching = -712;
    public const int AmbientDisplayAsDefault = -713;
    public const int AmbientSupportsMnemonics = -714;
    public const int AmbientAutoClip = -715;
    public const int AmbientAppearance = -716;
    public const int AmbientCodePage = -725;
    public const int AmbientPalette = -726;
    public const int AmbientCharset = -727;
    public const int AmbientRightToLeft = -732;

    /// <summary>DISPID_UNKNOWN: OnChanged/OnAmbientPropertyChange
    /// with this id means "an unspecified set changed".</summary>
    public const int DispIdUnknown = -1;

    // Container ambient defaults (VB6 container / AxHost site +
    // QuickActivate flags; see the audit at the top of the file).
    public const bool DefaultUserMode = true;
    public const bool DefaultSupportsMnemonics = true;
    public const bool DefaultMessageReflect = true;
    public const bool DefaultAutoClip = true;
    public const bool DefaultUiDead = false;
    public const bool DefaultShowGrabHandles = false;
    public const bool DefaultShowHatching = false;
    public const bool DefaultDisplayAsDefault = false;

    /// <summary>Effective ambient LocaleId: an explicitly set
    /// value wins; 0 (unset) means the current culture, which is
    /// also what AxHost's site answers.</summary>
    public static int ResolveLocaleId(int storedLocaleId,
        int currentCultureLocaleId) =>
        storedLocaleId != 0 ? storedLocaleId
                            : currentCultureLocaleId;

    /// <summary>What the host does with one IPropertyNotifySink
    /// OnChanged (or IAdviseSink data/save) notification.</summary>
    public enum NotifyAction
    {
        /// <summary>Raise OcxPropertyChanged(dispid).</summary>
        Raise,
        /// <summary>Events frozen (property page / verb /
        /// design-time apply): the snapshot sync owns edits.</summary>
        SuppressFrozen,
        /// <summary>Inside our own notify dispatch or design-time
        /// state application: a control firing OnChanged from a
        /// property get must not recurse into the designer.</summary>
        SuppressReentrant,
    }

    public static NotifyAction DecideNotify(int freezeDepth,
        int suppressDepth, bool inNotifyDispatch) =>
        inNotifyDispatch || suppressDepth > 0
            ? NotifyAction.SuppressReentrant
            : freezeDepth > 0
                ? NotifyAction.SuppressFrozen
                : NotifyAction.Raise;

    /// <summary>IAdviseSink callbacks: only data/save mean the
    /// persisted state changed. View change is a repaint, rename
    /// and close are lifecycle — none may dirty the document.</summary>
    public enum AdviseKind
    {
        DataChange, ViewChange, Rename, Save, Close,
    }

    public static bool AdviseMeansPropertyChanged(
        AdviseKind kind) =>
        kind is AdviseKind.DataChange or AdviseKind.Save;

    /// <summary>Ref-counted IOleControl.FreezeEvents pairing.
    /// FreezeEvents is a boolean on the control, but our callers
    /// nest (canvas dialog scope around host property-page scope
    /// around snapshot reads), so only the 0->1 and 1->0
    /// transitions may call COM. Unfreezing at depth 0 is an
    /// underflow: reported, never a COM call, depth stays 0.</summary>
    public struct FreezeCounter
    {
        public int Depth { get; private set; }
        public bool IsFrozen => Depth > 0;

        /// <summary>Enter a freeze scope; true when the caller
        /// must call FreezeEvents(true) on the control.</summary>
        public bool Freeze() => Depth++ == 0;

        /// <summary>Leave a freeze scope; true when the caller
        /// must call FreezeEvents(false). False also on
        /// underflow — check <see cref="Depth"/> via
        /// <see cref="TryUnfreeze"/> when it matters.</summary>
        public bool Unfreeze() => TryUnfreeze(out var callCom) &&
                                  callCom;

        public bool TryUnfreeze(out bool callCom)
        {
            callCom = false;
            if (Depth == 0) return false; // underflow
            callCom = --Depth == 0;
            return true;
        }
    }

    /// <summary>Ambient dispids to notify when the parent form's
    /// colors/font change (parent sync on siting passes all
    /// three true). Order is Back, Fore, Font.</summary>
    public static int[] ParentAmbientDispIds(bool backColorChanged,
        bool foreColorChanged, bool fontChanged)
    {
        var result = new List<int>(3);
        if (backColorChanged) result.Add(AmbientBackColor);
        if (foreColorChanged) result.Add(AmbientForeColor);
        if (fontChanged) result.Add(AmbientFont);
        return result.ToArray();
    }
}

/// <summary>StdFont values read back from an OCX Font property.</summary>
public sealed record VbAxFontInfo(
    string Name, double Size, bool Bold, bool Italic,
    bool Underline, bool Strikethrough, int Weight = 400,
    int Charset = 0);

/// <summary>AxHost-based ActiveX host with VB6 extender semantics and
/// late-bound IDispatch access. Generated wrappers derive from this;
/// the designer instantiates it directly when the type library is
/// known and the process bitness matches.</summary>
public class VbAxHost : AxHost, IVbControl
{
    private readonly string _clsid;
    private readonly string? _eventInterfaceId;
    private AxEventSink? _sink;
    private readonly List<(IConnectionPoint Point, int Cookie)>
        _connections = new();
    private bool _sinkAttached;
    // Design-time property sets (InitializeComponent) arrive before
    // the OCX is sited/activated; like AxHost BeginInit/EndInit they
    // are queued and applied when the OCX is created, instead of
    // forcing in-place activation without a parent. Method calls
    // and property reads force creation (VB6 Load semantics).
    private bool _ocxCreated;
    // True only after AxHost depersisted (InitNew/Load inside
    // ActivateAxControl, driven by EndInit/CreateHandle).
    // AttachInterfaces runs BEFORE depersist (GetOcxCreate ->
    // AttachInterfaces -> QuickActivate/SlowActivate ->
    // DepersistControl in AxHost.cs), so flushing the queued
    // design-time state there applied vendor Read/scalars and
    // then InitNew reset the workbook — restored internal-edit
    // state vanished on reopen, and the incoherent pre-InitNew
    // state is the prime suspect for Save faulting later.
    private bool _queueReady;
    private bool _flushingQueue;
    // Sheet-cell state applied before the host handle existed
    // (designer reopen: CreateVisual queues the blob,
    // EndInitOcx flushes it while the canvas is still
    // unparented from the form). In-place activation on
    // handle creation can re-initialize the workbook and
    // wipe dispatch-applied cells (2026-12-16: capture
    // 112 bytes, reopen reset, no restore line visible),
    // so the cells are replayed once more from
    // OnHandleCreated, after AxHost's own transition.
    private SheetCellBlob? _sheetCellsPreHandle;
    // Persisted dispatch state (VB6 chunked _0.._35 +
    // _count/_ver, binary .frx properties like fpSpread
    // SpreadDesigner, vendor/file blob loads) applied before
    // the host handle existed. Same wipe as sheet cells
    // above, wider: the designer constructor Rebuild queues
    // the chunks, EndInitOcx/EnsureOcx flushes them while
    // the canvas is still unparented (no handle anywhere,
    // AxHost not yet in-place activated — depersist/InitNew
    // may not even have run), and handle creation then
    // re-initializes the workbook over them (2026-12-17
    // calendar project: chunks queued at open, control
    // still initialized, only "live host preserved" lines
    // on later rebuilds). Replay the whole persisted
    // sequence once from OnHandleCreated, in original
    // order — chunks before _count/_ver, never _count
    // alone (that reassembles from a consumed buffer).
    private readonly List<QueuedOcxAction> _persistedPreHandle =
        new();
    private readonly List<QueuedOcxAction> _queue = new();
    // Site contract state (see audit at top): our property-notify
    // + advise sinks, freeze/suppress pairing, design site.
    private PropertyNotifySink? _notifySink;
    private IConnectionPoint? _notifyPoint;
    private int _notifyCookie;
    private AdviseSink? _adviseSink;
    private uint _adviseCookie;
    private VbAxSiteContract.FreezeCounter _freeze;
    private int _suppressNotifyDepth;
    private bool _inNotifyDispatch;
    private bool _designSitePending;
    // True once the designer sited this host
    // (AmbientUserMode=false). Internal edit flips ambient
    // UserMode to True temporarily; the host is still a
    // designer host, so activation failure must keep the
    // strict design-time contract, not degrade to the
    // runtime placeholder.
    private bool _isDesignerHost;
    private Control? _ambientParent;
    // Runtime activation-failure degrade state (see header).
    private bool _activationFailed;
    private string _activationFailureMessage = "";
    private string _activationFailureDetail = "";
    private int? _activationFailureHResult;
    private bool _failureMessagePending;
    private static readonly HashSet<string> FailureMessageShown =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly object FailureMessageLock = new();

    private sealed record QueuedOcxAction(
        string Kind, string Name, int DispId, object? Value,
        int VtHint, object?[]? IndexArgs, bool Strict,
        byte[]? Blob = null,
        (string Name, double Size, bool Bold, bool Italic,
         bool Underline, bool Strikethrough)? Font = null,
        bool Persisted = false,
        (string Name, object? Value)[]? BagEntries = null);

    public VbAxHost(string clsid)
        : this(clsid, "", null) { }

    public VbAxHost(string clsid, string ocxTypeName,
        string? eventInterfaceId)
        : this(clsid, ocxTypeName, eventInterfaceId, null, 0) { }

    public VbAxHost(string clsid, string ocxTypeName,
        string? eventInterfaceId, string? ocxFilePath,
        int ocxExpectedBitnessBits)
        : base(clsid)
    {
        _clsid = clsid;
        OcxTypeName = ocxTypeName;
        _eventInterfaceId = eventInterfaceId;
        OcxFilePath = ocxFilePath ?? "";
        OcxExpectedBitnessBits = ocxExpectedBitnessBits;
    }

    /// <summary>Original OCX type name, e.g.
    /// "MSFlexGridLib.MSFlexGrid".</summary>
    public string OcxTypeName { get; set; }

    public string Clsid => _clsid;

    /// <summary>OCX file the type library came from (generated
    /// wrappers pass it), named in the runtime missing-OCX
    /// message + regsvr32 command. Empty when unknown.</summary>
    public string OcxFilePath { get; set; } = "";

    /// <summary>Expected OCX bitness in bits (32/64, 0 =
    /// unknown), from the type library at compile time.</summary>
    public int OcxExpectedBitnessBits { get; set; }

    /// <summary>True after activation failed and this host
    /// degraded to the runtime placeholder (app keeps running;
    /// member access is no-op/default).</summary>
    public bool OcxActivationFailed => _activationFailed;

    /// <summary>Korean end-user failure message (empty until
    /// activation fails).</summary>
    public string OcxActivationFailureMessage =>
        _activationFailureMessage;

    public int Index { get; set; } = -1;

    /// <summary>Generic event notification for the designer/direct
    /// host use; generated wrappers override OnOcxEvent instead.
    /// Arguments are the event's VARIANTs boxed; ByRef write-back is
    /// only supported through the typed wrapper events.</summary>
    public event Action<int, object?[]>? OcxEventReceived;

    /// <summary>Non-fatal OCX diagnostics (a design-time/.frm
    /// property the control does not have, skipped instead of
    /// failing activation). The designer routes this to the
    /// Output log; Diagnostics keeps every line for inspection.</summary>
    public event Action<string>? OcxDiagnostic;

    /// <summary>A bindable property changed on the live control
    /// (IPropertyNotifySink.OnChanged), or its persisted data
    /// changed (IAdviseSink OnDataChange/OnSave, reported as
    /// DISPID_UNKNOWN=-1). The designer marks the document dirty
    /// and refreshes the inspector; generated runtime wrappers
    /// may subscribe too. Never raised while events are frozen
    /// (property page / verb dialog — the snapshot sync owns
    /// those edits), while design-time state is being applied,
    /// or reentrantly from inside this event. Subscriber
    /// exceptions are isolated into OcxDiagnostic: a sink
    /// callback must never unwind into the OCX.</summary>
    public event Action<int>? OcxPropertyChanged;

    /// <summary>A queued design-time property set failed when
    /// applied to the live control (property name + message).
    /// The designer remembers it so read-back sync does not
    /// re-persist/re-dirty an un-appliable value (fpSpread
    /// TypeOwnerDrawStyle, 0x8000FFFF) on every menu action.</summary>
    public event Action<string, string>? OcxApplyFailed;

    private readonly List<string> _diagnostics = new();
    public IReadOnlyList<string> Diagnostics => _diagnostics;

    internal void ReportDiagnostic(string line)
    {
        _diagnostics.Add(line);
        try { OcxDiagnostic?.Invoke(line); }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // A diagnostic subscriber must never take the host
            // (or, via a COM sink callback, the OCX) down with it.
            _diagnostics.Add(
                "ActiveX: diagnostic subscriber failed: " +
                ex.Message.Split('\n')[0]);
        }
    }

    // ---- VB6 extender surface (twips / OLE colors) --------------------

    public new int Left
    {
        get => VbConvert.PxToTwips(base.Left);
        set => base.Left = VbConvert.TwipsToPx(value);
    }
    public new int Top
    {
        get => VbConvert.PxToTwips(base.Top);
        set => base.Top = VbConvert.TwipsToPx(value);
    }
    public new int Width
    {
        get => VbConvert.PxToTwips(base.Width);
        set => base.Width = VbConvert.TwipsToPx(value);
    }
    public new int Height
    {
        get => VbConvert.PxToTwips(base.Height);
        set => base.Height = VbConvert.TwipsToPx(value);
    }

    /// <summary>OLE BackColor: forwarded to the OCX BackColor
    /// property when it has one (VB6 behavior), else the WinForms
    /// background. Sets before the OCX is created are queued and
    /// applied at creation (InitializeComponent order); a missing
    /// OCX fails clearly when the form loads, as in VB6.</summary>
    public new int BackColor
    {
        get => TryGetOcxProperty("BackColor") is { } value
            ? VbAxConvert.ToInt32(value)
            : VbConvert.ToOle(base.BackColor);
        set
        {
            base.BackColor = VbConvert.FromOle(value);
            TrySetOcxProperty("BackColor", value, VtUInt32);
        }
    }

    public new int ForeColor
    {
        get => TryGetOcxProperty("ForeColor") is { } value
            ? VbAxConvert.ToInt32(value)
            : VbConvert.ToOle(base.ForeColor);
        set
        {
            base.ForeColor = VbConvert.FromOle(value);
            TrySetOcxProperty("ForeColor", value, VtUInt32);
        }
    }

    /// <summary>Caption forwards to the OCX Caption property when it
    /// has one; generated wrappers with a Caption property hide this
    /// with their typed member.</summary>
    public string Caption
    {
        get => TryGetOcxProperty("Caption") is { } value
            ? VbAxConvert.ToStringValue(value)
            : Text ?? "";
        set
        {
            Text = value;
            TrySetOcxProperty("Caption", value, VtBstr);
        }
    }

    private int _mousePointer;
    public int MousePointer
    {
        get => _mousePointer;
        set
        {
            _mousePointer = value;
            Cursor = VbConvert.MousePointerToCursor(value);
            TrySetOcxProperty("MousePointer", value, VtI4);
        }
    }

    // Container extender properties (AxExtender.HostOnlyMembers):
    // provided by the host, never dispatched to the OCX. Geometry
    // above (twips), Name/Index/TabIndex/TabStop/Enabled/Visible/
    // Tag/Parent come from Control; these complete the VB6 set so
    // code access compiles and behaves like VB6.
    public string ToolTipText { get; set; } = "";
    public int HelpContextID { get; set; }
    public bool WhatsThisHelpID { get; set; }
    public int DragMode { get; set; }
    public object? DragIcon { get; set; }

    /// <summary>VB6 Container extender: the containing control.
    /// Setting it reparents, as in VB6.</summary>
    public new Control? Container
    {
        get => Parent;
        set => Parent = value;
    }

    public void SetFocus() => Focus();
    public new void Move(params object?[] args) => VbMove.Apply(this, args);
    public void ZOrder(params object?[] args) => VbMove.ZOrder(this, args);

    // ---- OCX creation / failure reporting -------------------------------

    /// <summary>Sentinel returned by EnsureOcx after a runtime
    /// activation failure: interface probes (IOleObject,
    /// ISpecifyPropertyPages, IPersist*) all miss, so verbs /
    /// property pages / blob paths return empty instead of
    /// throwing into user code.</summary>
    private sealed class MissingOcx
    {
        public static readonly MissingOcx Instance = new();
        public override string ToString() => "<missing OCX>";
    }

    private bool IsDesignTime => _isDesignerHost ||
        !_ambientUserMode || Site is { DesignMode: true };

    /// <summary>The underlying OCX object, created on demand.
    /// Design time: throws InvalidOperationException with the
    /// CLSID/cause/fix (the designer swaps in its placeholder).
    /// Run time: activation failure degrades to the placeholder
    /// (Korean message + log, app keeps running) and this
    /// returns a sentinel instead of throwing — a missing OCX
    /// must never kill a made program with a raw JIT dialog.</summary>
    public object EnsureOcx()
    {
        if (_activationFailed)
        {
            if (IsDesignTime)
                throw new InvalidOperationException(
                    _activationFailureDetail);
            return MissingOcx.Instance;
        }
        object? ocx;
        try
        {
            ApplyLicenseKey();
            ocx = GetOcx();
            if (ocx is not null && !_queueReady &&
                Parent is not null)
            {
                // Drive AxHost to OC_RUNNING (depersist) before
                // applying queued state; GetOcx alone does not
                // create/activate anything.
                ((System.ComponentModel.ISupportInitialize)this)
                    .EndInit();
                _queueReady = true;
            }
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            MarkActivationFailed(ex);
            if (IsDesignTime) throw CreationFailure(ex);
            return MissingOcx.Instance;
        }
        if (ocx is null)
        {
            MarkActivationFailed(null);
            if (IsDesignTime) throw CreationFailure(null);
            return MissingOcx.Instance;
        }
        _ocxCreated = true;
        if (_queueReady) FlushQueue();
        return ocx;
    }

    private AxBitness ExpectedBitness =>
        OcxExpectedBitnessBits switch
        {
            32 => AxBitness.X86,
            64 => AxBitness.X64,
            _ => AxBitness.Unknown,
        };

    /// <summary>Record an activation failure once: compose the
    /// Korean user message + English log detail, report the
    /// detail (diagnostics + Trace), paint as placeholder, and
    /// schedule the one-time (per CLSID) message dialog at run
    /// time. Never throws.</summary>
    private void MarkActivationFailed(Exception? inner,
        int? hresultOverride = null)
    {
        if (_activationFailed) return;
        _activationFailed = true;
        _ocxCreated = false;
        try
        {
            var server = RegisteredServer(_clsid);
            var hresult = hresultOverride ??
                          AxActivation.ExtractHResult(inner);
            _activationFailureHResult = hresult;
            _activationFailureDetail =
                AxActivation.ComposeCreationFailure(
                    DisplayName(), _clsid,
                    PeBitness.CurrentProcess, server, hresult,
                    inner?.Message);
            _activationFailureMessage =
                AxActivation.ComposeRuntimeFailureKorean(
                    Name, OcxTypeName, _clsid,
                    OcxFilePath.Length > 0 ? OcxFilePath : null,
                    ExpectedBitness, PeBitness.CurrentProcess,
                    server, hresult, inner?.Message);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Diagnosis itself must never take the app down.
            _activationFailureDetail =
                $"Cannot create {DisplayName()} (CLSID {_clsid}): " +
                (inner?.Message ?? "activation failed") +
                $" (diagnosis failed: {ex.Message})";
            _activationFailureMessage =
                "ActiveX 컨트롤을 불러올 수 없습니다.\n\n" +
                $"컨트롤: {DisplayName()}\nCLSID: {_clsid}\n\n" +
                "OCX를 제공하는 제품을 설치하거나 regsvr32로 " +
                "등록하세요. 이 컨트롤은 자리표시자로 표시되며 " +
                "프로그램은 계속 실행됩니다.";
        }
        ReportDiagnostic("ActiveX: " + _activationFailureDetail);
        System.Diagnostics.Trace.WriteLine(
            "[MuseVB] " + _activationFailureDetail);
        if (inner is not null)
            System.Diagnostics.Trace.WriteLine(
                "[MuseVB] activation exception: " + inner);
        TabStop = false;
        if (IsHandleCreated) Invalidate();
        if (!IsDesignTime)
        {
            _failureMessagePending = true;
            ScheduleFailureMessage();
        }
    }

    private void ScheduleFailureMessage()
    {
        if (!_failureMessagePending || IsDesignTime) return;
        Control? host = IsHandleCreated ? this
            : Parent is { IsHandleCreated: true } parent
                ? parent : null;
        if (host is null) return; // OnHandleCreated retries
        _failureMessagePending = false;
        try
        {
            host.BeginInvoke(new Action(ShowFailureMessage));
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or
                       System.ComponentModel.InvalidAsynchronousStateException)
        {
            _failureMessagePending = true;
        }
    }

    private void ShowFailureMessage()
    {
        lock (FailureMessageLock)
        {
            // One dialog per CLSID per process: a form full of
            // the same missing OCX must not stack dialogs; every
            // instance still paints its placeholder + logs.
            if (!FailureMessageShown.Add(_clsid)) return;
        }
        try
        {
            MessageBox.Show(FindForm(), _activationFailureMessage,
                "ActiveX 컨트롤 오류", MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            ReportDiagnostic(
                "ActiveX: failure message dialog failed: " +
                ex.Message.Split('\n')[0]);
        }
    }

    // Non-virtual Control method calls, for the placeholder
    // state: AxHost overrides (CreateHandle/WndProc/
    // OnVisibleChanged/OnHandleDestroyed/Dispose) drive OLE
    // state transitions that re-attempt creation and throw
    // again. Once activation failed, this host is a plain
    // Control window and must use Control's implementations.
    private delegate void WndProcDelegate(Control control,
        ref Message message);

    private static readonly Action<Control> PlainCreateHandle =
        BuildPlainCall<Action<Control>>("CreateHandle",
            typeof(void), Type.EmptyTypes,
            il => il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0));
    private static readonly WndProcDelegate PlainWndProc =
        BuildPlainCall<WndProcDelegate>("WndProc", typeof(void),
            new[] { typeof(Message).MakeByRefType() },
            il =>
            {
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
            });
    private static readonly Action<Control, EventArgs>
        PlainOnVisibleChanged =
            BuildPlainCall<Action<Control, EventArgs>>(
                "OnVisibleChanged", typeof(void),
                new[] { typeof(EventArgs) },
                il =>
                {
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
                });
    private static readonly Action<Control, EventArgs>
        PlainOnHandleDestroyed =
            BuildPlainCall<Action<Control, EventArgs>>(
                "OnHandleDestroyed", typeof(void),
                new[] { typeof(EventArgs) },
                il =>
                {
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
                });
    private static readonly Action<Control, EventArgs>
        PlainOnHandleCreated =
            BuildPlainCall<Action<Control, EventArgs>>(
                "OnHandleCreated", typeof(void),
                new[] { typeof(EventArgs) },
                il =>
                {
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
                });
    private static readonly Action<Control, PaintEventArgs>
        PlainOnPaint =
            BuildPlainCall<Action<Control, PaintEventArgs>>(
                "OnPaint", typeof(void),
                new[] { typeof(PaintEventArgs) },
                il =>
                {
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
                });
    private static readonly Action<Control, bool> PlainDispose =
        BuildPlainCall<Action<Control, bool>>("Dispose",
            typeof(void), new[] { typeof(bool) },
            il =>
            {
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
            });

    private static TDelegate BuildPlainCall<TDelegate>(
        string methodName, Type returnType, Type[] parameters,
        Action<System.Reflection.Emit.ILGenerator> emitArgs)
        where TDelegate : Delegate
    {
        var method = typeof(Control).GetMethod(methodName,
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic,
            binder: null, types: parameters, modifiers: null)
            ?? throw new InvalidOperationException(
                $"Control.{methodName} not found");
        var delegateParams = new List<Type> { typeof(Control) };
        delegateParams.AddRange(parameters);
        var dynamic = new System.Reflection.Emit.DynamicMethod(
            "VbAxPlain_" + methodName, returnType,
            delegateParams.ToArray(), typeof(VbAxHost),
            skipVisibility: true);
        var il = dynamic.GetILGenerator();
        emitArgs(il);
        // OpCodes.Call (not Callvirt): Control's implementation,
        // bypassing the AxHost override.
        il.Emit(System.Reflection.Emit.OpCodes.Call, method);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        return dynamic.CreateDelegate<TDelegate>();
    }

    /// <summary>Handle creation is where an unregistered OCX
    /// used to kill the made exe (AxHost.CreateHandle ->
    /// TransitionUpTo -> CreateInstance -> COMException
    /// 0x80040154, unhandled during form show). Preflight the
    /// registration in this process's registry view, catch any
    /// other activation failure, and fall back to a plain
    /// Control handle that paints the placeholder.</summary>
    protected override void CreateHandle()
    {
        if (_activationFailed)
        {
            PlainCreateHandle(this);
            return;
        }
        if (!_ocxCreated && PreflightActivationFailure() is { } hr)
        {
            MarkActivationFailed(null, hr);
            PlainCreateHandle(this);
            return;
        }
        try
        {
            ApplyLicenseKey();
            base.CreateHandle();
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            MarkActivationFailed(ex);
            if (!IsHandleCreated) PlainCreateHandle(this);
        }
    }

    /// <summary>HRESULT when activation provably cannot succeed
    /// in this process (no registration in the matching registry
    /// view, registered file gone, or bitness mismatch), else
    /// null and AxHost gets its normal attempt. Design time
    /// skips preflight: the designer's own decision/placeholder
    /// flow owns that path.</summary>
    private int? PreflightActivationFailure()
    {
        if (IsDesignTime) return null;
        try
        {
            var matchingView =
                AxActivation.ViewsToProbe(
                    PeBitness.CurrentProcess)[0];
            var server = RegisteredServerInView(_clsid,
                matchingView);
            if (server is null)
                return unchecked((int)0x80040154);
            if (!server.FileExists)
                return unchecked((int)0x80070002);
            if (server.ServerBitness != AxBitness.Unknown &&
                server.ServerBitness != PeBitness.CurrentProcess)
                return unchecked((int)0x80040154);
            return null;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            return null; // diagnosis failure: let AxHost try
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (_activationFailed)
        {
            PlainWndProc(this, ref m);
            return;
        }
        try
        {
            base.WndProc(ref m);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException &&
                  !_ocxCreated)
        {
            // OLE transition triggered by a window message
            // (show/activate) failed activation: degrade
            // instead of unwinding into the message loop.
            MarkActivationFailed(ex);
            PlainWndProc(this, ref m);
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (_activationFailed)
        {
            PlainOnVisibleChanged(this, e);
            return;
        }
        try { base.OnVisibleChanged(e); }
        catch (Exception ex)
            when (ex is not OutOfMemoryException &&
                  !_ocxCreated)
        {
            MarkActivationFailed(ex);
            PlainOnVisibleChanged(this, e);
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_activationFailed)
        {
            PlainOnHandleDestroyed(this, e);
            return;
        }
        base.OnHandleDestroyed(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (!_activationFailed)
        {
            base.OnPaint(e);
            return;
        }
        // Runtime placeholder: labeled rectangle, same spirit
        // as the designer's VbOcxPlaceholder.
        PlainOnPaint(this, e);
        using var back = new SolidBrush(SystemColors.ControlLight);
        e.Graphics.FillRectangle(back, ClientRectangle);
        ControlPaint.DrawBorder(e.Graphics, ClientRectangle,
            SystemColors.ControlDark, ButtonBorderStyle.Solid);
        TextRenderer.DrawText(e.Graphics,
            AxActivation.ComposePlaceholderLabel(
                Name, OcxTypeName, _activationFailureHResult),
            Font, ClientRectangle, SystemColors.GrayText,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.WordBreak);
    }

    protected override void AttachInterfaces()
    {
        if (_activationFailed) return;
        base.AttachInterfaces();
        _ocxCreated = true;
        // Our sinks advise as soon as the object exists, before
        // queued design-time state is applied (FlushQueue
        // suppresses notify dispatch while applying it).
        AttachPropertyNotify();
        AttachAdviseSink();
        // A freeze taken before creation (dialog scope around
        // EnsureOcx) tracked depth only; apply it to the real
        // control now so event firing is actually frozen.
        if (_freeze.IsFrozen) CallFreezeEvents(true);
        // NO FlushQueue here: AttachInterfaces precedes
        // DepersistControl (InitNew/Load) in AxHost creation.
        // Queued state flushes from OnHandleCreated/EnsureOcx
        // after depersist (see _queueReady).
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        // Ambient Back/ForeColor/Font are answered by AxHost's
        // site from the immediate parent, so siting is when the
        // mirror syncs from the parent form/container and the
        // control is told. Parent changes after siting notify
        // through the parent's Changed events (subscribed here,
        // unsubscribed from the previous parent).
        if (_ambientParent is not null)
            SubscribeAmbientParent(_ambientParent, subscribe: false);
        _ambientParent = Parent;
        if (_ambientParent is not null)
        {
            SubscribeAmbientParent(_ambientParent, subscribe: true);
            SyncAmbientFromParent(notify: true);
            // AmbientUserMode=false was set before parenting
            // (designer order): now that a parent exists, the
            // design site can be applied without forcing unsited
            // OCX creation.
            if (_designSitePending) ApplyDesignSite();
        }
    }

    private void SubscribeAmbientParent(Control parent,
        bool subscribe)
    {
        // AxHost hides BackColorChanged/FontChanged/etc. with
        // add-accessors that throw NotSupportedException, so a
        // host nested inside another OCX host cannot subscribe;
        // the siting sync still ran, later parent changes then
        // reach the control only via AxHost's own ambient notify.
        try
        {
            if (subscribe)
            {
                parent.BackColorChanged +=
                    OnAmbientParentBackColorChanged;
                parent.ForeColorChanged +=
                    OnAmbientParentForeColorChanged;
                parent.FontChanged +=
                    OnAmbientParentFontChanged;
            }
            else
            {
                parent.BackColorChanged -=
                    OnAmbientParentBackColorChanged;
                parent.ForeColorChanged -=
                    OnAmbientParentForeColorChanged;
                parent.FontChanged -=
                    OnAmbientParentFontChanged;
            }
        }
        catch (NotSupportedException) { /* AxHost parent: above */ }
    }

    private void OnAmbientParentBackColorChanged(
        object? sender, EventArgs e) =>
        SyncAmbientFromParent(back: true);

    private void OnAmbientParentForeColorChanged(
        object? sender, EventArgs e) =>
        SyncAmbientFromParent(fore: true);

    private void OnAmbientParentFontChanged(
        object? sender, EventArgs e) =>
        SyncAmbientFromParent(font: true);

    protected override void OnHandleCreated(EventArgs e)
    {
        if (_activationFailed)
        {
            // Plain placeholder handle: Control's
            // OnHandleCreated (event/accessibility) without
            // AxHost OCX probing, then schedule the dialog.
            PlainOnHandleCreated(this, e);
            ScheduleFailureMessage();
            Invalidate();
            return;
        }
        // Handle creation can trigger OCX creation inside AxHost;
        // the license key must be in place before that.
        ApplyLicenseKey();
        base.OnHandleCreated(e);
        if (_activationFailed)
        {
            ScheduleFailureMessage();
            return;
        }
        try
        {
            if (GetOcx() is not null)
            {
                _ocxCreated = true;
                _queueReady = true;
                FlushQueue();
                // Cells applied pre-handle may have been
                // wiped by in-place activation above; replay
                // them now that the OCX window exists.
                if (_sheetCellsPreHandle is { } cells)
                {
                    _sheetCellsPreHandle = null;
                    var failures = new List<string>();
                    if (!TryLoadSheetCells(cells, failures))
                        PersistLog(
                            "sheet-cell restore after handle " +
                            "creation failed: " +
                            string.Join("; ", failures));
                }
                // Persisted dispatch state flushed pre-handle
                // (chunks/_count/_ver, SpreadDesigner, vendor
                // load) may have been wiped by the in-place
                // activation above; replay it once, in
                // order, now that the OCX window exists.
                if (_persistedPreHandle.Count > 0)
                {
                    var replay = _persistedPreHandle.ToList();
                    _persistedPreHandle.Clear();
                    PersistLog(
                        $"replaying {replay.Count} persisted " +
                        "member(s) applied before handle " +
                        "creation (" +
                        string.Join(", ", replay
                            .Select(a => a.Name.Length > 0
                                ? a.Name : a.Kind)
                            .Take(4)) +
                        (replay.Count > 4 ? ", ..." : "") +
                        ")");
                    _suppressNotifyDepth++;
                    try
                    {
                        foreach (var action in replay)
                            ApplyQueuedAction(action);
                    }
                    finally { _suppressNotifyDepth--; }
                }
            }
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            MarkActivationFailed(ex);
            ScheduleFailureMessage();
        }
    }

    private void FlushQueue()
    {
        if (_activationFailed || _flushingQueue ||
            !_queueReady || _queue.Count == 0) return;
        _flushingQueue = true;
        // Applying stored design-time state is not a user edit:
        // OnChanged fired by these sets must not dirty the
        // document or recurse into the designer.
        _suppressNotifyDepth++;
        try
        {
            var queued = _queue.ToList();
            _queue.Clear();
            foreach (var action in queued)
            {
                // Persisted state flushed before the handle
                // exists is recorded for one replay from
                // OnHandleCreated (see _persistedPreHandle).
                if (action.Persisted && !IsHandleCreated)
                    _persistedPreHandle.Add(action);
                ApplyQueuedAction(action);
            }
        }
        finally
        {
            _suppressNotifyDepth--;
            _flushingQueue = false;
        }
    }

    /// <summary>Apply one queued design-time/stored-state
    /// action; failures log-and-skip, never fail activation.
    /// Shared by FlushQueue and the pre-handle persisted
    /// replay in OnHandleCreated.</summary>
    private void ApplyQueuedAction(QueuedOcxAction action)
    {
                try
                {
                    switch (action.Kind)
                    {
                        case "put":
                            SetOcxProperty(action.Name, action.DispId,
                                action.Value, action.VtHint,
                                action.IndexArgs);
                            break;
                        case "putref":
                            SetOcxPropertyRef(action.Name,
                                action.DispId, action.Value,
                                action.VtHint, action.IndexArgs);
                            break;
                        case "tryput":
                            TrySetOcxProperty(action.Name,
                                action.Value, action.VtHint);
                            break;
                        case "trymember":
                            TrySetMemberNow(action.Name,
                                action.Value, action.VtHint);
                            break;
                        case "blob":
                            LoadOcxBlob(action.Blob!);
                            break;
                        case "propbag":
                            LoadPersistedPropertyBagNow(
                                action.BagEntries!);
                            break;
                        case "font":
                            var font = action.Font!.Value;
                            SetOcxFontProperty(
                                action.Name.Length > 0
                                    ? action.Name : "Font",
                                font.Name, font.Size, font.Bold,
                                font.Italic, font.Underline,
                                font.Strikethrough);
                            break;
                        case "picture":
                            SetOcxPicture(action.Name, action.Blob!);
                            break;
                    }
                }
                catch (Exception ex)
                    when (ex is not OutOfMemoryException)
                {
                    // Queued design-time/stored-state application
                    // NEVER fails activation: every failure is
                    // log-and-skip. Extender/unknown members
                    // (fpSpread 'Height'), volatile runtime state
                    // a polluted .frm stored (fpSpread
                    // 'ActiveCol', HRESULT 0x8000FFFF), a blob
                    // the control refuses — none of these may
                    // drop a successfully created control to a
                    // placeholder (2026-12-14). Direct runtime
                    // sets after creation stay strict; only the
                    // pre-creation queue is forgiving, like the
                    // VB6/VS designers applying stored state.
                    if (AxExtender.IsUnknownMemberFailure(
                            (ex as COMException)?.ErrorCode,
                            ex.Message))
                        ReportDiagnostic(
                            $"ActiveX: {DisplayName()} has no member " +
                            $"'{action.Name}' — design-time value " +
                            "skipped (extender/unknown property, " +
                            "not an activation failure).");
                    else
                    {
                        ReportDiagnostic(
                            $"ActiveX: {DisplayName()}." +
                            $"{action.Name} stored value not " +
                            $"applied: " +
                            ex.Message.Split('\n')[0] +
                            " (skipped; not an activation " +
                            "failure).");
                        if (action.Name.Length > 0)
                            OcxApplyFailed?.Invoke(action.Name,
                                ex.Message.Split('\n')[0]);
                    }
                }
    }

    private InvalidOperationException CreationFailure(Exception? inner)
    {
        // Evidence-based diagnosis (AxActivation): both bitnesses
        // from the registered server's PE header, the registry
        // view it was found in, and the real HRESULT. The old
        // message guessed "bitness" whenever anything was
        // registered — wrong for licensed controls (Farpoint
        // Spread) and useless for missing dependencies.
        var name = OcxTypeName.Length > 0 ? OcxTypeName : "ActiveX control";
        return new InvalidOperationException(
            AxActivation.ComposeCreationFailure(
                name, _clsid, PeBitness.CurrentProcess,
                RegisteredServer(_clsid),
                AxActivation.ExtractHResult(inner),
                inner?.Message),
            inner);
    }

    /// <summary>True when the CLSID has an InprocServer32 registered
    /// (either registry view). Designer placeholder decision.</summary>
    public static bool IsRegistered(string clsid) =>
        RegisteredServerPath(clsid) is not null;

    /// <summary>Registered in-process server path for a CLSID,
    /// normalized (quotes stripped, environment variables
    /// expanded), from the registry view matching this process
    /// first — a same-CLSID registration in the other view must
    /// not shadow the one COM activation here can actually use.</summary>
    public static string? RegisteredServerPath(string clsid) =>
        RegisteredServer(clsid)?.Path;

    /// <summary>Full registration facts for a CLSID: server path,
    /// registry view, ThreadingModel, file existence and the
    /// server file's PE bitness.</summary>
    internal static AxRegisteredServer? RegisteredServer(
        string clsid)
    {
        foreach (var view in AxActivation.ViewsToProbe(
                     PeBitness.CurrentProcess))
            if (RegisteredServerInView(clsid, view) is { } server)
                return server;
        return null;
    }

    /// <summary>Registration facts from ONE registry view (the
    /// runtime preflight must know whether the view this
    /// process can actually activate from has the CLSID; the
    /// other view is diagnostic only).</summary>
    internal static AxRegisteredServer? RegisteredServerInView(
        string clsid, AxRegistryView view)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(
                RegistryHive.ClassesRoot,
                view == AxRegistryView.Registry32
                    ? RegistryView.Registry32
                    : RegistryView.Registry64);
            using var key = root.OpenSubKey(
                $@"CLSID\{clsid}\InprocServer32");
            if (key?.GetValue(null) is not string raw ||
                raw.Length == 0)
                return null;
            var path = AxActivation.NormalizeServerPath(raw);
            var exists = File.Exists(path);
            return new AxRegisteredServer(
                path, view,
                key.GetValue("ThreadingModel") as string,
                exists,
                exists ? PeBitness.ReadFile(path)
                       : AxBitness.Unknown);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException
                                       or UnauthorizedAccessException
                                       or IOException)
        {
            return null; // registry view unavailable
        }
    }

    // ---- late-bound IDispatch -------------------------------------------

    private const int VtI4 = 3;
    private const int VtBstr = 8;
    private const int VtUInt32 = 19;
    private const int DispIdPropertyPut = -3;

    internal IDispatch Dispatch =>
        (IDispatch)EnsureOcx();

    internal int ResolveDispId(IDispatch dispatch, string name, int dispid)
    {
        if (dispid != 0) return dispid;
        var hr = TryResolveDispId(dispatch, name, out var id);
        if (hr < 0)
            throw new InvalidOperationException(
                $"{DisplayName()} has no member '{name}' " +
                $"(GetIDsOfNames HRESULT 0x{hr:X8}; VB6 error 438).");
        return id;
    }

    /// <summary>IDispatch::GetIDsOfNames with manual buffers:
    /// rgNames is LPOLESTR* and rgDispId is DISPID*, plain C
    /// arrays — NOT SAFEARRAYs. The previous declaration
    /// (string[] + [Out] int[]) sent the [Out] array through
    /// MngdSafeArrayMarshaler, which walked a SAFEARRAY descriptor
    /// the callee had overwritten with raw DISPIDs and killed the
    /// x86 IDE designer with Internal CLR error 0x80131506
    /// (Farpoint fpSpread, FlushQueue, 2026-12-13). Same class as
    /// the ITypeInfo::GetNames helper crash: no array parameters
    /// on COM declarations, buffers via ComBuffers.</summary>
    internal static int TryResolveDispId(IDispatch dispatch,
        string name, out int dispid)
    {
        dispid = 0;
        var names = ComBuffers.AllocNameArray(
            new[] { name }, out var strings);
        var ids = ComBuffers.AllocInt32Buffer(1);
        try
        {
            OcxBreadcrumb.Mark(
                $"IDispatch.GetIDsOfNames('{name}')");
            var hr = dispatch.GetIDsOfNames(Guid.Empty, names, 1,
                0, ids);
            if (hr >= 0)
                dispid = ComBuffers.ReadInt32Buffer(ids, 1)[0];
            return hr;
        }
        finally
        {
            ComBuffers.FreeNameArray(names, strings);
            Marshal.FreeHGlobal(ids);
        }
    }

    /// <summary>Enumerate every connection point with a manual
    /// IConnectionPoint** buffer (Next's rgp is a C array of
    /// interface pointers, not a SAFEARRAY). Returned points are
    /// owned by the caller (Unadvise + ReleaseComObject).</summary>
    internal static List<IConnectionPoint> EnumConnectionPoints(
        IConnectionPointContainer container)
    {
        var points = new List<IConnectionPoint>();
        if (container.EnumConnectionPoints(out var enumerator) < 0 ||
            enumerator is null)
            return points;
        try
        {
            const int capacity = 4;
            var buffer = ComBuffers.AllocPointerBuffer(capacity);
            try
            {
                while (true)
                {
                    // Zero the slots: only fetched entries hold
                    // references we own.
                    for (var i = 0; i < capacity; i++)
                        Marshal.WriteIntPtr(buffer,
                            i * IntPtr.Size, IntPtr.Zero);
                    var hr = enumerator.Next(capacity, buffer,
                        out var fetched);
                    foreach (var ptr in ComBuffers.ReadPointerBuffer(
                                 buffer, fetched, capacity))
                    {
                        if (ptr == IntPtr.Zero) continue;
                        try
                        {
                            if (Marshal.GetTypedObjectForIUnknown(ptr,
                                    typeof(IConnectionPoint)) is
                                IConnectionPoint point)
                                points.Add(point);
                        }
                        finally { Marshal.Release(ptr); }
                    }
                    if (hr != 0 || fetched == 0) break;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
        return points;
    }

    /// <summary>IStream::Write with a manual pv buffer (void*,
    /// not a SAFEARRAY).</summary>
    internal static int StreamWrite(IStream stream, byte[] bytes,
        out int written)
    {
        var buffer = ComBuffers.AllocByteBuffer(bytes);
        try
        {
            written = 0;
            return stream.Write(buffer, bytes.Length, ref written);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>IStream::Read with a manual pv buffer; returns
    /// the bytes actually read.</summary>
    internal static byte[] StreamRead(IStream stream, int length)
    {
        var buffer = ComBuffers.AllocZeroed(length);
        try
        {
            var read = 0;
            stream.Read(buffer, length, ref read);
            return ComBuffers.ReadByteBuffer(buffer,
                Math.Clamp(read, 0, Math.Max(0, length)));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal string DisplayName() =>
        OcxTypeName.Length > 0 ? OcxTypeName : "ActiveX control " + _clsid;

    // ---- extender routing safety net -----------------------------------
    // Every property path (designer, .frm, inspector, generated
    // code, late-bound SetMember) funnels through the methods
    // below. A container extender name is applied to / read from
    // this host control here, so no caller can accidentally
    // dispatch Height/Visible/TabIndex/... to the OCX, which
    // correctly has no such member (DISP_E_UNKNOWNNAME).

    internal bool TryApplyExtender(string name, object? value)
    {
        switch (name.ToLowerInvariant())
        {
            case "left": Left = VbAxConvert.ToInt32(value); return true;
            case "top": Top = VbAxConvert.ToInt32(value); return true;
            case "width": Width = VbAxConvert.ToInt32(value); return true;
            case "height": Height = VbAxConvert.ToInt32(value); return true;
            case "name": Name = VbAxConvert.ToStringValue(value); return true;
            case "index": Index = VbAxConvert.ToInt32(value); return true;
            case "tabindex":
                TabIndex = VbAxConvert.ToInt32(value); return true;
            case "tabstop":
                TabStop = VbAxConvert.ToBoolean(value); return true;
            case "enabled":
                Enabled = VbAxConvert.ToBoolean(value); return true;
            case "visible":
                Visible = VbAxConvert.ToBoolean(value); return true;
            case "tag": Tag = value; return true;
            case "tooltiptext":
                ToolTipText = VbAxConvert.ToStringValue(value);
                return true;
            case "helpcontextid":
                HelpContextID = VbAxConvert.ToInt32(value); return true;
            case "whatsthishelpid":
                WhatsThisHelpID = VbAxConvert.ToBoolean(value);
                return true;
            case "dragmode":
                DragMode = VbAxConvert.ToInt32(value); return true;
            case "dragicon": DragIcon = value; return true;
            case "container":
            case "parent":
                if (value is Control container) Parent = container;
                return true;
            case "dock":
                base.Dock = (DockStyle)Math.Clamp(
                    VbAxConvert.ToInt32(value), 0, 5);
                return true;
            case "anchor":
            case "anchors":
                return true; // layout applied by designer/codegen
            default:
                return false;
        }
    }

    internal bool TryGetExtender(string name, out object? value)
    {
        value = name.ToLowerInvariant() switch
        {
            "left" => Left,
            "top" => Top,
            "width" => Width,
            "height" => Height,
            "name" => Name,
            "index" => Index,
            "tabindex" => TabIndex,
            "tabstop" => TabStop,
            "enabled" => Enabled,
            "visible" => Visible,
            "tag" => Tag,
            "tooltiptext" => ToolTipText,
            "helpcontextid" => HelpContextID,
            "whatsthishelpid" => WhatsThisHelpID,
            "dragmode" => DragMode,
            "dragicon" => DragIcon,
            "container" => Container,
            "parent" => Parent,
            _ => null,
        };
        return AxExtender.IsHostOnly(name);
    }

    /// <summary>Property get by dispid (0 = resolve by name), with
    /// optional index arguments for indexed properties. Extender
    /// names read from the host, never the OCX.</summary>
    public object? GetOcxProperty(string name, int dispid = 0,
        object?[]? indexArgs = null)
    {
        if ((indexArgs is null or { Length: 0 }) &&
            TryGetExtender(name, out var extender))
            return extender;
        if (!_ocxCreated && indexArgs is null or { Length: 0 })
        {
            // Read-back of a queued design-time set.
            var queued = _queue.LastOrDefault(a =>
                a.Kind is "put" or "putref" or "tryput" &&
                a.Name.Equals(name,
                    StringComparison.OrdinalIgnoreCase));
            if (queued is not null) return queued.Value;
        }
        return InvokeDispatch(name, dispid,
            DispatchFlags.PropertyGet,
            indexArgs ?? Array.Empty<object?>(), null);
    }

    /// <summary>Property put (DISPATCH_PROPERTYPUT). vtHint is the
    /// type-library VARTYPE (0 = infer from the value).</summary>
    public void SetOcxProperty(string name, int dispid, object? value,
        int vtHint = 0, object?[]? indexArgs = null)
    {
        if ((indexArgs is null or { Length: 0 }) &&
            TryApplyExtender(name, value))
            return;
        if (!_ocxCreated)
        {
            _queue.Add(new QueuedOcxAction("put", name, dispid, value,
                vtHint, indexArgs, Strict: true));
            return;
        }
        var args = new List<object?>(indexArgs ?? Array.Empty<object?>())
        {
            value,
        };
        var hints = new int[args.Count];
        hints[^1] = vtHint;
        InvokeDispatch(name, dispid, DispatchFlags.PropertyPut,
            args.ToArray(), hints);
    }

    /// <summary>Property put by reference (DISPATCH_PROPERTYPUTREF,
    /// for object-valued properties).</summary>
    public void SetOcxPropertyRef(string name, int dispid, object? value,
        int vtHint = 0, object?[]? indexArgs = null)
    {
        if ((indexArgs is null or { Length: 0 }) &&
            TryApplyExtender(name, value))
            return;
        if (!_ocxCreated)
        {
            _queue.Add(new QueuedOcxAction("putref", name, dispid,
                value, vtHint, indexArgs, Strict: true));
            return;
        }
        var args = new List<object?>(indexArgs ?? Array.Empty<object?>())
        {
            value,
        };
        var hints = new int[args.Count];
        hints[^1] = vtHint;
        InvokeDispatch(name, dispid, DispatchFlags.PropertyPutRef,
            args.ToArray(), hints);
    }

    /// <summary>Method call; args is mutated in place for ByRef
    /// parameters (the generated facade reads them back).</summary>
    public object? InvokeOcxMethod(string name, int dispid,
        int[] vtHints, object?[] args) =>
        InvokeDispatch(name, dispid, DispatchFlags.Method, args, vtHints);

    /// <summary>Designer/extender probe: property get that returns
    /// null instead of throwing when the OCX is missing or has no
    /// such property. Never creates the OCX just to probe.</summary>
    public object? TryGetOcxProperty(string name)
    {
        try
        {
            if (!_ocxCreated)
                return _queue.LastOrDefault(a =>
                    a.Name.Equals(name,
                        StringComparison.OrdinalIgnoreCase))?.Value;
            return GetOcxProperty(name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or
                                       COMException)
        {
            return null;
        }
    }

    /// <summary>Extender property set that is a no-op when the OCX
    /// has no such property (BackColor on a control without one),
    /// but still fails clearly when the OCX itself cannot be
    /// created — that distinction is the runtime missing-OCX error.</summary>
    public void TrySetOcxProperty(string name, object? value, int vtHint)
    {
        if (TryApplyExtender(name, value)) return;
        if (!_ocxCreated)
        {
            _queue.Add(new QueuedOcxAction("tryput", name, 0, value,
                vtHint, null, Strict: false));
            return;
        }
        var dispatch = Dispatch; // throws the clear creation error
        if (TryResolveDispId(dispatch, name, out var id) < 0)
            return; // control has no such property: extender no-op
        SetOcxProperty(name, id, value, vtHint);
    }

    // ---- public late-bound API (any member, incl. hidden) -------------
    // The generated facade covers the type library; this is the
    // escape hatch for everything else (members the facade cannot
    // express, name-based designer access, VB6 CallByName-style
    // code). Args arrays are mutated in place for ByRef slots when
    // vtHints mark them (hint | 0x4000); pass VbAxMissing.Value for
    // an omitted optional argument.

    /// <summary>Dispid of a member by name (throws VB6-438-style
    /// when absent). Hidden/restricted members resolve too.</summary>
    public int GetDispId(string name) =>
        _activationFailed ? 0 : ResolveDispId(Dispatch, name, 0);

    public bool TryGetDispId(string name, out int dispid)
    {
        dispid = 0;
        if (!_ocxCreated) return false;
        return TryResolveDispId(Dispatch, name, out dispid) >= 0;
    }

    /// <summary>True when the OCX has a member of this name
    /// (creates the OCX; false when it cannot be created).</summary>
    public bool HasMember(string name)
    {
        if (_activationFailed) return false;
        try { GetDispId(name); return true; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Call any method by name. The args array is mutated
    /// for ByRef parameters when vtHints are supplied.</summary>
    public object? CallMember(string name, object?[] args,
        int[]? vtHints = null) =>
        InvokeDispatch(name, 0, DispatchFlags.Method, args, vtHints);

    public object? CallMember(string name, params object?[] args) =>
        CallMember(name, args, null);

    /// <summary>Call any method by dispid (hidden members and
    /// standard dispids included; -4 is _NewEnum).</summary>
    public object? CallMemberByDispId(int dispid, object?[] args,
        int[]? vtHints = null) =>
        _activationFailed ? null
        : InvokeDispatchCore(Dispatch, DisplayName(),
            "dispid " + dispid, dispid, DispatchFlags.Method, args,
            vtHints);

    /// <summary>Get any property by name, indexed when indexArgs
    /// are given.</summary>
    public object? GetMember(string name,
        params object?[] indexArgs) =>
        GetOcxProperty(name, 0,
            indexArgs.Length == 0 ? null : indexArgs);

    public object? GetMemberByDispId(int dispid,
        params object?[] indexArgs) =>
        _activationFailed ? null
        : InvokeDispatchCore(Dispatch, DisplayName(),
            "dispid " + dispid, dispid,
            DispatchFlags.PropertyGet, indexArgs, null);

    /// <summary>Set any property by name (indexed when indexArgs
    /// precede the value in the overload below).</summary>
    public void SetMember(string name, object? value,
        int vtHint = 0) =>
        SetOcxProperty(name, 0, value, vtHint);

    public void SetMember(string name, object?[] indexArgs,
        object? value, int vtHint = 0) =>
        SetOcxProperty(name, 0, value, vtHint, indexArgs);

    public void SetMemberRef(string name, object? value,
        int vtHint = 0) =>
        SetOcxPropertyRef(name, 0, value, vtHint);

    /// <summary>Design-time/.frm property application: extender
    /// names go to the host, real members dispatch, and a member
    /// the OCX does not have is logged (OcxDiagnostic) and
    /// skipped — never an activation failure. Generated code for
    /// unknown .frm properties and the designer use this; explicit
    /// user-code SetMember stays strict (VB6 error 438).</summary>
    public void TrySetMember(string name, object? value,
        int vtHint = 0)
    {
        if (TryApplyExtender(name, value)) return;
        if (AxExtender.IsPersistenceKey(name)) return;
        if (!_ocxCreated)
        {
            _queue.Add(new QueuedOcxAction("trymember", name, 0,
                value, vtHint, null, Strict: false));
            return;
        }
        TrySetMemberNow(name, value, vtHint);
    }

    /// <summary>Stored persistence member: bypasses the
    /// extender persistence-key skip. NOT for VB6 chunked
    /// _0.._N / _count / _ver or binary .frx properties —
    /// those are not IDispatch members at all (2026-12-17
    /// calendar log: "has no member '_0'" x38, SpreadDesigner
    /// DISP_E_TYPEMISMATCH); they load through
    /// LoadPersistedPropertyBag, the VB6 container path.</summary>
    public void TrySetPersistedMember(string name, object? value)
    {
        if (!_ocxCreated)
        {
            _queue.Add(new QueuedOcxAction("trymember", name, 0,
                value, 0, null, Strict: false, Persisted: true));
            return;
        }
        // Created but no handle yet (designer constructor
        // Rebuild flushed the queue pre-handle): record for
        // the OnHandleCreated replay, then apply now too —
        // reads before handle creation should still see it.
        if (!IsHandleCreated)
            _persistedPreHandle.Add(new QueuedOcxAction(
                "trymember", name, 0, value, 0, null,
                Strict: false, Persisted: true));
        TrySetMemberNow(name, value, 0);
    }

    /// <summary>VB6 property-bag persistence load: the .frm
    /// property set of one OCX control (chunked _0.._N $
    /// string state + _count/_ver, binary .frx properties
    /// like fpSpread SpreadDesigner, _ExtentX/_Version/
    /// _StockProps, Font block, plain scalars) served to the
    /// control through IPersistPropertyBag::Load(IPropertyBag)
    /// — exactly how the VB6 container loads it. These names
    /// are NOT IDispatch members; dispatch puts answered
    /// DISP_E_MEMBERNOTFOUND / DISP_E_TYPEMISMATCH and the
    /// control stayed initialized (2026-12-17 calendar
    /// project). Values: string -> VT_BSTR, int -> VT_I4,
    /// double -> VT_R8, bool -> VT_BOOL, byte[] ->
    /// VT_ARRAY|VT_UI1 (or a reconstructed dispatch object
    /// when the payload is the VB6 object form GUID+size+
    /// stream data), VbAxFontInfo -> StdFont dispatch.
    /// Queued/replayed like other persisted state; the
    /// result (HRESULT, served/missed reads) is logged, and
    /// success is claimed only on a success HRESULT.</summary>
    public void LoadPersistedPropertyBag(string[] names,
        object?[] values)
    {
        var entries = new (string Name, object? Value)[
            Math.Min(names.Length, values.Length)];
        for (var i = 0; i < entries.Length; i++)
            entries[i] = (names[i], values[i]);
        if (entries.Length == 0) return;
        var action = new QueuedOcxAction("propbag", "", 0,
            null, 0, null, Strict: false, Persisted: true,
            BagEntries: entries);
        if (!_ocxCreated)
        {
            _queue.Add(action);
            return;
        }
        if (!IsHandleCreated)
            _persistedPreHandle.Add(action);
        LoadPersistedPropertyBagNow(entries);
    }

    private void LoadPersistedPropertyBagNow(
        (string Name, object? Value)[] entries)
    {
        var ocx = EnsureOcx();
        if (ocx is MissingOcx) return;
        var described = string.Join(", ",
            entries.Take(4).Select(e => e.Name)) +
            (entries.Length > 4
                ? $", +{entries.Length - 4} more" : "");
        if (_persistPoisoned.Contains("IPersistPropertyBag"))
        {
            PersistLog(
                "IPersistPropertyBag.Load skipped (faulted " +
                $"earlier); persisted state NOT applied " +
                $"({entries.Length} entries: {described})");
            return;
        }
        if (ocx is not IPersistPropertyBag persist)
        {
            PersistLog(
                "IPersistPropertyBag not implemented; " +
                "persisted state NOT applied " +
                $"({entries.Length} entries: {described})");
            return;
        }
        var bag = new ServingPropertyBag(entries, this);
        var errorLog = new CollectingErrorLog();
        int hr;
        Crumb("IPersistPropertyBag.Load(bag, errorLog) " +
              $"({entries.Length} entries)");
        try
        {
            hr = persist.Load(bag, errorLog);
            Crumb($"IPersistPropertyBag.Load returned {Hr(hr)} " +
                  $"(served {bag.ServedReads.Count}, " +
                  $"missed {bag.MissedReads.Count})");
        }
        catch (AccessViolationException ex)
        {
            _persistPoisoned.Add("IPersistPropertyBag");
            PersistLog(
                "IPersistPropertyBag.Load faulted " +
                "(AccessViolation); interface disabled, " +
                "persisted state NOT applied: " +
                ex.Message.Split('\n')[0]);
            return;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            PersistLog(
                "IPersistPropertyBag.Load threw " +
                $"{ex.GetType().Name}: " +
                ex.Message.Split('\n')[0] +
                "; persisted state NOT applied");
            return;
        }
        var served = bag.ServedReads.Count == 0
            ? "none"
            : string.Join(", ", bag.ServedReads.Take(8)) +
              (bag.ServedReads.Count > 8
                  ? $", +{bag.ServedReads.Count - 8} more"
                  : "");
        var missed = bag.MissedReads.Count == 0
            ? ""
            : $"; missed reads: " +
              string.Join(", ", bag.MissedReads.Take(8)) +
              (bag.MissedReads.Count > 8
                  ? $", +{bag.MissedReads.Count - 8} more"
                  : "");
        var errors = errorLog.Errors.Count == 0
            ? ""
            : $"; error log: " +
              string.Join("; ", errorLog.Errors.Take(4));
        PersistLog(hr >= 0
            ? $"IPersistPropertyBag.Load -> {Hr(hr)}; " +
              $"served {bag.ServedReads.Count} read(s): " +
              $"{served}{missed}{errors}"
            : $"IPersistPropertyBag.Load -> {Hr(hr)}; " +
              "persisted state NOT applied; served " +
              $"{bag.ServedReads.Count} read(s): " +
              $"{served}{missed}{errors}");
    }

    private void TrySetMemberNow(string name, object? value,
        int vtHint)
    {
        if (TryApplyExtender(name, value)) return;
        var dispatch = Dispatch; // creation failure stays clear
        if (TryResolveDispId(dispatch, name, out var id) < 0)
        {
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} has no member '{name}' " +
                "— design-time value skipped (extender/unknown " +
                "property, not an activation failure).");
            return;
        }
        SetOcxProperty(name, id, value, vtHint);
    }

    public void SetMemberByDispId(int dispid, object? value,
        int vtHint = 0, bool byRef = false)
    {
        if (_activationFailed) return;
        var args = new object?[] { value };
        InvokeDispatchCore(Dispatch, DisplayName(),
            "dispid " + dispid, dispid,
            byRef ? DispatchFlags.PropertyPutRef
                  : DispatchFlags.PropertyPut,
            args, new[] { vtHint });
    }

    /// <summary>Full-control invoke: method/get/put/putref by name
    /// or dispid (dispid 0 resolves by name; name may be "" when a
    /// dispid is given). Args mutated for ByRef hints.</summary>
    public object? InvokeMember(string name, int dispid,
        VbAxInvokeKind kind, object?[] args, int[]? vtHints = null) =>
        InvokeDispatch(name.Length > 0 ? name : "dispid " + dispid,
            dispid, kind switch
            {
                VbAxInvokeKind.PropertyGet =>
                    DispatchFlags.PropertyGet,
                VbAxInvokeKind.PropertyPut =>
                    DispatchFlags.PropertyPut,
                VbAxInvokeKind.PropertyPutRef =>
                    DispatchFlags.PropertyPutRef,
                _ => DispatchFlags.Method,
            }, args, vtHints);

    /// <summary>_NewEnum (DISPID -4) as a CLR enumerator for
    /// VB6 For Each over the control. Throws a clear error when
    /// the control is not enumerable.</summary>
    public System.Collections.IEnumerator GetOcxEnumerator()
    {
        if (_activationFailed)
            return Array.Empty<object?>().GetEnumerator();
        var result = CallMemberByDispId(-4, Array.Empty<object?>());
        return VbAxEnumerator.FromObject(result, DisplayName());
    }

    // ---- property pages (ISpecifyPropertyPages) ------------------------

    /// <summary>Property-page CLSIDs the control offers
    /// (ISpecifyPropertyPages); empty when it has none.</summary>
    public Guid[] GetPropertyPageClsids()
    {
        var ocx = EnsureOcx();
        if (ocx is not ISpecifyPropertyPages specify)
            return Array.Empty<Guid>();
        Crumb("ISpecifyPropertyPages.GetPages");
        var hr = specify.GetPages(out var pages);
        if (hr < 0 || pages.Count == 0 || pages.Elements == IntPtr.Zero)
            return Array.Empty<Guid>();
        try
        {
            var result = new Guid[pages.Count];
            for (var i = 0; i < pages.Count; i++)
                result[i] = Marshal.PtrToStructure<Guid>(
                    pages.Elements + i * Marshal.SizeOf<Guid>());
            return result;
        }
        finally { Marshal.FreeCoTaskMem(pages.Elements); }
    }

    /// <summary>True when the control offers property pages
    /// (AxHost.HasPropertyPages is the same probe on the base).</summary>
    public bool HasOcxPropertyPages =>
        GetPropertyPageClsids().Length > 0;

    /// <summary>Show the control's own property pages (the VB6
    /// design-time "(Custom)" dialog) via OleCreatePropertyFrame.
    /// Returns false when the control offers no pages; the
    /// designer then falls back to the Object Inspector. Edits
    /// apply to the live control; the designer re-reads property
    /// values afterwards. Events are frozen for the dialog:
    /// edits inside it are persisted by the designer's
    /// post-dialog snapshot sync, not by notify dispatch (which
    /// would rebuild the canvas under the modal frame).</summary>
    public bool ShowPropertyPages(IWin32Window? owner = null,
        string? caption = null)
    {
        var pages = GetPropertyPageClsids();
        if (pages.Length == 0) return false;
        using var frozen = FreezeOcxEventScope();
        var ocx = EnsureOcx();
        var unknown = Marshal.GetIUnknownForObject(ocx);
        var objects = Marshal.AllocHGlobal(IntPtr.Size);
        var pageIds = Marshal.AllocHGlobal(
            pages.Length * Marshal.SizeOf<Guid>());
        try
        {
            Marshal.WriteIntPtr(objects, unknown);
            for (var i = 0; i < pages.Length; i++)
                Marshal.StructureToPtr(pages[i],
                    pageIds + i * Marshal.SizeOf<Guid>(),
                    fDeleteOld: false);
            Crumb("OleCreatePropertyFrame");
            var hr = OleCreatePropertyFrame(
                owner?.Handle ?? Handle, 0, 0,
                caption ?? (OcxTypeName.Length > 0
                    ? OcxTypeName : Name),
                1, objects, (uint)pages.Length, pageIds,
                0, 0, IntPtr.Zero);
            if (hr < 0)
                throw new InvalidOperationException(
                    $"{DisplayName()}: OleCreatePropertyFrame " +
                    $"failed (HRESULT 0x{hr:X8}).");
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(objects);
            Marshal.FreeHGlobal(pageIds);
            Marshal.Release(unknown);
        }
    }


    // ---- verbs (IOleObject::EnumVerbs / DoVerb) ------------------------
    //
    // The control's own designer entries (About, a custom designer
    // verb, Properties) for the designer's right-click menu, like
    // VB6/VS. Enumeration mapping (which verbs are menu items) is
    // OcxVerbMapping, headless-tested; this is only the COM call.
    // OLEVERB entries are read through a manual buffer — an array
    // parameter would marshal as SAFEARRAY and crash the CLR (the
    // 2026-12-13 GetIDsOfNames lesson; the IdeCheck scan forbids
    // array parameters on every COM interface).

    /// <summary>Menu-ready verbs the control offers; empty when it
    /// has none or does not implement IOleObject verbs.</summary>
    public IReadOnlyList<(int VerbId, string Name, bool Enabled,
        bool Checked)> GetOcxVerbs()
    {
        var raw = new List<OcxVerbRaw>();
        try
        {
            if (EnsureOcx() is not IOleObject oleObject)
                return Array.Empty<(int, string, bool, bool)>();
            Crumb("IOleObject.EnumVerbs");
            var hr = oleObject.EnumVerbs(out var enumerator);
            if (hr < 0 || enumerator is null)
                return Array.Empty<(int, string, bool, bool)>();
            try
            {
                var entrySize = Marshal.SizeOf<OleVerb>();
                var buffer = Marshal.AllocHGlobal(entrySize);
                try
                {
                    while (true)
                    {
                        Marshal.WriteIntPtr(buffer, IntPtr.Zero);
                        Crumb("IEnumOleVerb.Next(1)");
                        hr = enumerator.Next(1, buffer, out var fetched);
                        if (hr < 0 || fetched == 0) break;
                        var entry = Marshal.PtrToStructure<OleVerb>(
                            buffer);
                        var name = entry.Name == IntPtr.Zero
                            ? null
                            : Marshal.PtrToStringUni(entry.Name);
                        if (entry.Name != IntPtr.Zero)
                            Marshal.FreeCoTaskMem(entry.Name);
                        raw.Add(new OcxVerbRaw(entry.VerbId, name,
                            entry.Flags, entry.Attribs));
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException
                                       or COMException)
        {
            return Array.Empty<(int, string, bool, bool)>();
        }
        return OcxVerbMapping.Map(raw, HasOcxPropertyPages)
            .Select(v => (v.VerbId, v.Name, v.Enabled, v.Checked))
            .ToList();
    }

    /// <summary>Execute one verb (IOleObject::DoVerb) — About
    /// boxes, custom designer windows, Properties. Throws
    /// InvalidOperationException naming the HRESULT on failure;
    /// the designer logs it and stays up.</summary>
    public void ExecuteOcxVerb(int verbId, IWin32Window? owner = null)
    {
        // Frozen like property pages: a verb dialog's edits are
        // persisted by the post-dialog snapshot sync.
        using var frozen = FreezeOcxEventScope();
        if (EnsureOcx() is not IOleObject oleObject)
            throw new InvalidOperationException(
                $"{DisplayName()}: control does not implement " +
                "IOleObject verbs.");
        // DoVerb needs the REAL client site: passing a null
        // pActiveSite (the old code) makes many controls
        // silently do nothing — fpSpread's designer/About verbs
        // never opened, only the generic property frame (Font
        // page) worked (2026-12-14). AxHost sited the control,
        // so ask the object for its site and hand it back.
        var site = IntPtr.Zero;
        Crumb($"ExecuteOcxVerb({verbId}) -> " +
            "IOleObject.GetClientSite");
        oleObject.GetClientSite(out site);
        try
        {
            // hwndParent owns any dialog the verb opens;
            // lprcPosRect is in that window's client coords.
            var parent = owner as Control ?? Parent;
            var bounds = Bounds;
            if (parent is not null && Parent is not null &&
                !ReferenceEquals(parent, Parent))
            {
                var screen = Parent.RectangleToScreen(Bounds);
                bounds = parent.RectangleToClient(screen);
            }
            var rect = new OleRect
            {
                Left = bounds.Left, Top = bounds.Top,
                Right = bounds.Right, Bottom = bounds.Bottom,
            };
            Crumb($"IOleObject.DoVerb({verbId}, site=0x{site:X})");
            var hr = oleObject.DoVerb(verbId, IntPtr.Zero, site,
                0, parent?.Handle ?? Handle, ref rect);
            if (hr < 0)
                throw new InvalidOperationException(
                    $"{DisplayName()}: DoVerb({verbId}) failed " +
                    $"(HRESULT 0x{hr:X8}).");
        }
        finally
        {
            if (site != IntPtr.Zero) Marshal.Release(site);
        }
    }

    private bool _internalEditActive;

    /// <summary>True between internal-edit entry activation
    /// and UIDeactivate.</summary>
    public bool OcxInternalEditActive => _internalEditActive;

    /// <summary>UI-deactivate the OCX unconditionally and
    /// return it to plain design state: IOleInPlaceObject.
    /// UIDeactivate + ambient UIDead=True. Ambient UserMode
    /// is deliberately LEFT as internal edit set it (True):
    /// the exit capture runs next, still in user mode, and
    /// RestoreDesignAmbientUserMode flips it back to False
    /// only after the capture (see SetOcxInternalEditActive).
    /// The designer calls this
    /// BEFORE any exit/close persisted-state capture:
    /// F1Book's IPersistStream Save faults with
    /// ExecutionEngineException while UI-activated
    /// (OleSaveToStream, 2026-12-15), so capture must run
    /// deactivated, exactly as property-page sync always
    /// did. Unconditional (not gated on the internal-edit
    /// flag) because a verb/designer window can UI-activate
    /// the control itself; UIDeactivate on a control that
    /// was never UI-activated is a harmless no-op for a
    /// well-behaved OCX. No-op before creation (never forces
    /// creation). Failures are diagnostics, never crashes.</summary>
    public bool DeactivateOcxUi()
    {
        _internalEditActive = false;
        if (!_ocxCreated) return true;
        var ok = true;
        try
        {
            Crumb("DeactivateOcxUi -> GetOcx");
            if (GetOcx() is IOleInPlaceObject inPlace)
            {
                Crumb("IOleInPlaceObject.UIDeactivate");
                var hr = inPlace.UIDeactivate();
                if (hr < 0)
                {
                    ok = false;
                    ReportDiagnostic(
                        $"ActiveX: {DisplayName()} " +
                        "UIDeactivate failed (HRESULT " +
                        $"0x{hr:X8}); persisted-state capture " +
                        "still attempted deactivated.");
                }
            }
            // UserMode stays True through the exit capture:
            // F1Book's Save faulted even after UIDeactivate
            // when the whole edit ran in design mode
            // (2026-12-15 Esc exit, OleSaveToStream
            // ExecutionEngineException) — the control was
            // UI-activated in a mode where its cells are
            // dead, so its internal state was never a
            // coherent user-mode workbook. Capture in the
            // mode the edit ran in; the designer restores
            // UserMode=False after sync
            // (RestoreDesignAmbientUserMode).
            Crumb("IOleControl.OnAmbientPropertyChange" +
                $"({AmbientDispId.UiDead}) [deactivate]");
            NotifyAmbientPropertyChange(AmbientDispId.UiDead);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            ok = false;
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} UIDeactivate " +
                $"failed: {ex.Message.Split('\n')[0]}");
        }
        return ok;
    }

    /// <summary>Restore ambient UserMode=False after an
    /// internal-edit exit capture (or entry rollback):
    /// internal edit flips it True so the sheet accepts
    /// cell input, the exit capture runs deactivated but
    /// still in user mode, and only then does the host
    /// return to plain design state. No-op at run time
    /// (never a designer host) and when already False.
    /// Notifies -709 via the setter.</summary>
    public void RestoreDesignAmbientUserMode()
    {
        if (!_isDesignerHost || !_ambientUserMode) return;
        Crumb("AmbientUserMode=false [restore design]");
        AmbientUserMode = false;
    }

    /// <summary>Design-time internal edit activation (F1Book
    /// 2026-12-14: mouse pass-through alone left cells/header/
    /// sheet tabs dead, only the scrollbar worked). A sheet OCX
    /// processes client-area clicks only when in-place
    /// UI-activated with focus on its own window; select mode
    /// swallows mouse-down, so AxHost never UI-activates it.
    /// Enter: DoVerb INPLACEACTIVATE(-5) + UIACTIVATE(-4) with
    /// the real client site, ambient UIDead=false notify,
    /// capture release, SetFocus to the OCX window. Exit is
    /// DeactivateOcxUi (UIDeactivate + UIDead=true), which
    /// the designer runs BEFORE the exit persisted-state
    /// capture — Save faults while UI-activated (F1Book
    /// 2026-12-15). Ambient UserMode is flipped to True
    /// BEFORE activation and restored to False only AFTER
    /// the exit capture: with UserMode=False the sheet's
    /// cells/header/sheet tabs stay dead even UI-activated
    /// (only the scrollbar child window worked, F1Book
    /// 2026-12-15) — design mode is exactly the ambient
    /// answer that tells a sheet OCX not to accept cell
    /// input. VB6's container answers UserMode=False on
    /// the form but the control's own designer verb is how
    /// cells were edited there; our in-place internal edit
    /// needs the user-mode answer while it lasts. Step
    /// order is
    /// OcxInternalEditActivation (Designer.Core, tested);
    /// failures are diagnostics, never designer crashes.
    /// Returns true when the full sequence succeeded.</summary>
    public bool SetOcxInternalEditActive(bool active)
    {
        if (!active)
        {
            var deactivated = DeactivateOcxUi();
            RestoreDesignAmbientUserMode();
            return deactivated;
        }
        if (_internalEditActive) return true;
        var ok = true;
        try
        {
            Crumb($"SetOcxInternalEditActive({active}) -> EnsureOcx");
            var ocx = EnsureOcx();
            // User mode BEFORE in-place/UI activation: the
            // control decides at activation whether its
            // client area accepts cell input, and ambient
            // UserMode=False answers "design time, no
            // editing" (F1Book cells dead, scrollbar only).
            // The setter toggles the design site's
            // DesignMode (AxHost's ambient answer) and
            // notifies -709; exit restores False after the
            // persisted-state capture.
            Crumb("AmbientUserMode=true [internal edit]");
            AmbientUserMode = true;
            {
                if (ocx is IOleObject oleObject)
                {
                    var site = IntPtr.Zero;
                    Crumb("IOleObject.GetClientSite");
                    oleObject.GetClientSite(out site);
                    try
                    {
                        var parent = Parent;
                        var bounds = Bounds;
                        var rect = new OleRect
                        {
                            Left = bounds.Left, Top = bounds.Top,
                            Right = bounds.Right,
                            Bottom = bounds.Bottom,
                        };
                        foreach (var verb in new[] { -5, -4 })
                        {
                            Crumb($"IOleObject.DoVerb({verb}, " +
                                $"site=0x{site:X}, hwndParent=" +
                                $"0x{(parent?.Handle ?? Handle):X}, " +
                                $"rect={rect.Left},{rect.Top}," +
                                $"{rect.Right},{rect.Bottom})");
                            var hr = oleObject.DoVerb(verb,
                                IntPtr.Zero, site, 0,
                                parent?.Handle ?? Handle,
                                ref rect);
                            if (hr < 0)
                            {
                                ok = false;
                                ReportDiagnostic(
                                    $"ActiveX: {DisplayName()} " +
                                    $"internal-edit DoVerb({verb})" +
                                    $" failed (HRESULT " +
                                    $"0x{hr:X8}); cell clicks may " +
                                    "not reach the control.");
                            }
                        }
                    }
                    finally
                    {
                        if (site != IntPtr.Zero)
                            Marshal.Release(site);
                    }
                }
                Crumb("IOleControl.OnAmbientPropertyChange" +
                    $"({AmbientDispId.UiDead}) [enter]");
                NotifyAmbientPropertyChange(
                    AmbientDispId.UiDead);
                ReleaseCapture();
                // Focus the OCX's own window, not the wrapper:
                // keyboard + cell selection live there.
                Crumb("IOleInPlaceObject.GetWindow + SetFocus");
                if (ocx is IOleInPlaceObject inPlace &&
                    inPlace.GetWindow(out var hwnd) >= 0 &&
                    hwnd != IntPtr.Zero)
                    SetFocus(hwnd);
                else
                    Focus();
            }
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Any managed failure (COMException, cast, disposed
            // handle, ...) is a diagnostic, never an IDE crash.
            ok = false;
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} internal-edit " +
                $"activation failed: {ex.Message.Split('\n')[0]}");
        }
        _internalEditActive = active;
        return ok;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [ComImport]
    [Guid("00000113-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleInPlaceObject
    {
        // IOleWindow first, then IOleInPlaceObject. No array
        // parameters (SAFEARRAY marshaling crash class).
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp(int enterMode);
        [PreserveSig] int InPlaceDeactivate();
        [PreserveSig] int UIDeactivate();
        [PreserveSig] int SetObjectRects(IntPtr posRect,
            IntPtr clipRect);
        [PreserveSig] int ReactivateAndShow();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OleVerb
    {
        public int VerbId;
        public IntPtr Name; // LPWSTR, caller frees (CoTaskMem)
        public uint Flags;
        public uint Attribs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OleRect
    {
        public int Left, Top, Right, Bottom;
    }

    [ComImport]
    [Guid("00000112-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleObject
    {
        // Full vtable order; only DoVerb/EnumVerbs are called, the
        // rest are IntPtr-shaped placeholders. No array parameters
        // anywhere (SAFEARRAY marshaling crash class).
        [PreserveSig] int SetClientSite(IntPtr clientSite);
        [PreserveSig] int GetClientSite(out IntPtr clientSite);
        [PreserveSig] int SetHostNames(
            [MarshalAs(UnmanagedType.LPWStr)] string containerApp,
            [MarshalAs(UnmanagedType.LPWStr)] string containerObj);
        [PreserveSig] int Close(uint saveOption);
        [PreserveSig] int SetMoniker(uint whichMoniker, IntPtr moniker);
        [PreserveSig] int GetMoniker(uint assign, uint whichMoniker,
            out IntPtr moniker);
        [PreserveSig] int InitFromData(IntPtr dataObject, int fCreation,
            uint reserved);
        [PreserveSig] int GetClipboardData(uint reserved,
            out IntPtr dataObject);
        [PreserveSig] int DoVerb(int verbId, IntPtr message,
            IntPtr clientSite, int index, IntPtr hwndParent,
            ref OleRect posRect);
        [PreserveSig] int EnumVerbs(out IEnumOleVerb? enumerator);
        [PreserveSig] int Update();
        [PreserveSig] int IsUpToDate();
        [PreserveSig] int GetUserClassID(out Guid clsid);
        [PreserveSig] int GetUserType(uint formOfType,
            out IntPtr userType);
        [PreserveSig] int SetExtent(uint drawAspect, IntPtr size);
        [PreserveSig] int GetExtent(uint drawAspect, IntPtr size);
        [PreserveSig] int Advise(IntPtr adviseSink, out uint connection);
        [PreserveSig] int Unadvise(uint connection);
        [PreserveSig] int EnumAdvise(out IntPtr enumerator);
        [PreserveSig] int GetMiscStatus(uint aspect, out uint status);
        [PreserveSig] int SetColorScheme(IntPtr logPalette);
    }

    [ComImport]
    [Guid("00000104-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumOleVerb
    {
        [PreserveSig] int Next(uint count, IntPtr verbs,
            out uint fetched);
        [PreserveSig] int Skip(uint count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumOleVerb? enumerator);
    }

    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode)]
    private static extern int OleCreatePropertyFrame(
        IntPtr hwndOwner, int x, int y, string caption,
        uint objectCount, IntPtr objects, uint pageCount,
        IntPtr pageClsids, int lcid, uint reserved,
        IntPtr reservedPtr);

    [StructLayout(LayoutKind.Sequential)]
    private struct Cauuid
    {
        public uint Count;
        public IntPtr Elements;
    }

    [ComImport]
    [Guid("B196B28B-BAB4-101A-B69C-00AA00341D07")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpecifyPropertyPages
    {
        [PreserveSig] int GetPages(out Cauuid pages);
    }

    // ---- ambient properties ---------------------------------------------
    // AxHost's site answers ambient queries (audit at top of
    // file): UserMode from Site.DesignMode, Back/ForeColor/Font
    // from the immediate parent, LocaleId from the current
    // culture, DisplayName from the container name. The
    // properties below mirror those answers with VB6 defaults,
    // keep them in sync (design site for UserMode, parent sync
    // for colors/font), and notify the control via
    // IOleControl.OnAmbientPropertyChange on every change.
    // Honest limit: the answers themselves belong to AxHost and
    // cannot be overridden from here; SupportsMnemonics is
    // claimed only through QuickActivate flags, not the ambient
    // dispid, so its mirror is container state + notification.

    /// <summary>DISPID_AMBIENT_* constants (olectl.h; aliases of
    /// VbAxSiteContract, which the headless checks drive).</summary>
    public static class AmbientDispId
    {
        public const int BackColor =
            VbAxSiteContract.AmbientBackColor;
        public const int DisplayName =
            VbAxSiteContract.AmbientDisplayName;
        public const int Font = VbAxSiteContract.AmbientFont;
        public const int ForeColor =
            VbAxSiteContract.AmbientForeColor;
        public const int LocaleId =
            VbAxSiteContract.AmbientLocaleId;
        public const int MessageReflect =
            VbAxSiteContract.AmbientMessageReflect;
        public const int ScaleUnits =
            VbAxSiteContract.AmbientScaleUnits;
        public const int TextAlign =
            VbAxSiteContract.AmbientTextAlign;
        public const int UserMode =
            VbAxSiteContract.AmbientUserMode;
        public const int UiDead = VbAxSiteContract.AmbientUiDead;
        public const int ShowGrabHandles =
            VbAxSiteContract.AmbientShowGrabHandles;
        public const int ShowHatching =
            VbAxSiteContract.AmbientShowHatching;
        public const int DisplayAsDefault =
            VbAxSiteContract.AmbientDisplayAsDefault;
        public const int SupportsMnemonics =
            VbAxSiteContract.AmbientSupportsMnemonics;
        public const int AutoClip =
            VbAxSiteContract.AmbientAutoClip;
        public const int Appearance =
            VbAxSiteContract.AmbientAppearance;
        public const int CodePage =
            VbAxSiteContract.AmbientCodePage;
        public const int Palette =
            VbAxSiteContract.AmbientPalette;
        public const int Charset =
            VbAxSiteContract.AmbientCharset;
        public const int RightToLeft =
            VbAxSiteContract.AmbientRightToLeft;
    }

    private bool _ambientUserMode =
        VbAxSiteContract.DefaultUserMode;
    private int _ambientLocaleId; // 0 = current culture
    private string _ambientDisplayName = "";
    private int? _ambientBackColor;
    private int? _ambientForeColor;
    private Font? _ambientFont;
    private bool _ambientSupportsMnemonics =
        VbAxSiteContract.DefaultSupportsMnemonics;
    private bool _ambientMessageReflect =
        VbAxSiteContract.DefaultMessageReflect;

    /// <summary>Ambient UserMode: false in the designer, true at
    /// run time — and true TEMPORARILY during design-time
    /// internal edit, so a sheet OCX accepts cell input
    /// in place (F1Book 2026-12-15). AxHost's site answers
    /// this from Site.DesignMode, so false installs our
    /// design site (deferred until parented — setting Site
    /// makes AxHost create the OCX, and unsited creation is
    /// what fpSpread refuses) and a later flip toggles that
    /// site's DesignMode in place instead of removing the
    /// site (removing it mid-life risks AxHost teardown;
    /// the site object and its Name stay put). Changing it
    /// notifies the control (-709).</summary>
    public bool AmbientUserMode
    {
        get => _ambientUserMode;
        set
        {
            if (_ambientUserMode == value) return;
            _ambientUserMode = value;
            if (!value) _isDesignerHost = true;
            if (Site is VbAxDesignSite designSite)
            {
                _designSitePending = false;
                designSite.DesignMode = !value;
            }
            else if (value)
                _designSitePending = false;
            else if (Parent is not null)
                ApplyDesignSite();
            else
                _designSitePending = true;
            NotifyAmbientPropertyChange(AmbientDispId.UserMode);
        }
    }

    /// <summary>Ambient LocaleId (-705): defaults to the current
    /// culture's LCID, exactly what AxHost's site answers;
    /// setting 0 restores that default.</summary>
    public int AmbientLocaleId
    {
        get => VbAxSiteContract.ResolveLocaleId(_ambientLocaleId,
            System.Globalization.CultureInfo.CurrentCulture.LCID);
        set
        {
            if (_ambientLocaleId == value) return;
            _ambientLocaleId = value;
            NotifyAmbientPropertyChange(AmbientDispId.LocaleId);
        }
    }

    /// <summary>Ambient DisplayName (-702): the control's design
    /// name. Also carried by the design site's Name (AxHost
    /// answers DisplayName from the container name, which falls
    /// back to Site.Name / host Name).</summary>
    public string AmbientDisplayName
    {
        get => _ambientDisplayName;
        set
        {
            value ??= "";
            if (_ambientDisplayName == value) return;
            _ambientDisplayName = value;
            if (Site is VbAxDesignSite site) site.Name = value;
            NotifyAmbientPropertyChange(AmbientDispId.DisplayName);
        }
    }

    /// <summary>Ambient SupportsMnemonics (-714): the VB6/MuseVB
    /// container processes mnemonics, so true. AxHost claims
    /// this only via QuickActivate flags and does not answer
    /// the ambient dispid (audit at top); this mirror + change
    /// notification is the part that is ours.</summary>
    public bool AmbientSupportsMnemonics
    {
        get => _ambientSupportsMnemonics;
        set
        {
            if (_ambientSupportsMnemonics == value) return;
            _ambientSupportsMnemonics = value;
            NotifyAmbientPropertyChange(
                AmbientDispId.SupportsMnemonics);
        }
    }

    /// <summary>Ambient MessageReflect (-706): reflected
    /// WM_CTLCOLOR/WM_DRAWITEM-style messages reach the control,
    /// as in VB6; AxHost's site answers true and its
    /// QuickActivate flags claim it too.</summary>
    public bool AmbientMessageReflect
    {
        get => _ambientMessageReflect;
        set
        {
            if (_ambientMessageReflect == value) return;
            _ambientMessageReflect = value;
            NotifyAmbientPropertyChange(
                AmbientDispId.MessageReflect);
        }
    }

    /// <summary>Ambient BackColor (OLE color, -701): the
    /// container/form background the control should blend with.
    /// AxHost's site answers the immediate parent's BackColor;
    /// this mirror syncs from the parent on siting and on parent
    /// change, and an explicit set also paints the host
    /// background. It never forces the OCX's own BackColor
    /// property (that is the BackColor extender above).</summary>
    public int AmbientBackColor
    {
        get => _ambientBackColor ??
               VbConvert.ToOle(Parent?.BackColor ?? base.BackColor);
        set => SetAmbientColor(ref _ambientBackColor, value,
            AmbientDispId.BackColor, applyToHost: true);
    }

    /// <summary>Ambient ForeColor (OLE color, -704): container
    /// text color; same contract as AmbientBackColor.</summary>
    public int AmbientForeColor
    {
        get => _ambientForeColor ??
               VbConvert.ToOle(Parent?.ForeColor ?? base.ForeColor);
        set => SetAmbientColor(ref _ambientForeColor, value,
            AmbientDispId.ForeColor, applyToHost: true);
    }

    private void SetAmbientColor(ref int? stored, int value,
        int dispid, bool applyToHost)
    {
        if (stored == value) return;
        stored = value;
        if (applyToHost)
        {
            // Host background/foreground: also fires AxHost's own
            // AmbientChanged via OnBack/ForeColorChanged. The
            // explicit notify below covers the same-color case
            // where no Changed event fires; a duplicate ambient
            // notification is harmless (control re-queries).
            if (dispid == AmbientDispId.BackColor)
                base.BackColor = VbConvert.FromOle(value);
            else
                base.ForeColor = VbConvert.FromOle(value);
        }
        NotifyAmbientPropertyChange(dispid);
    }

    /// <summary>Ambient Font (-703): the container/form font.
    /// AxHost's site answers the immediate parent's Font as
    /// IFont; this mirror syncs from the parent on siting and on
    /// parent change, and an explicit set also sets the host
    /// Font (firing AxHost's ambient notify). The OCX's own Font
    /// property is separate (SetOcxFont).</summary>
    public Font AmbientFont
    {
        get => _ambientFont ?? Parent?.Font ?? base.Font;
        set
        {
            if (value is null ||
                Equals(_ambientFont, value)) return;
            _ambientFont = value;
            base.Font = value;
            NotifyAmbientPropertyChange(AmbientDispId.Font);
        }
    }

    /// <summary>Sync the ambient color/font mirrors from the
    /// immediate parent (the designed form's client area or
    /// container visual in the designer; the form/container at
    /// run time) and notify the control for each value that
    /// actually changed. Mirror-only: the host's own
    /// Back/ForeColor/Font (the control's design properties)
    /// are not overwritten.</summary>
    private void SyncAmbientFromParent(bool notify = false,
        bool back = false, bool fore = false, bool font = false)
    {
        if (Parent is not { } parent) return;
        if (notify) back = fore = font = true;
        if (back)
            SetAmbientColor(ref _ambientBackColor,
                VbConvert.ToOle(parent.BackColor),
                AmbientDispId.BackColor, applyToHost: false);
        if (fore)
            SetAmbientColor(ref _ambientForeColor,
                VbConvert.ToOle(parent.ForeColor),
                AmbientDispId.ForeColor, applyToHost: false);
        if (font && !Equals(_ambientFont, parent.Font))
        {
            _ambientFont = parent.Font;
            NotifyAmbientPropertyChange(AmbientDispId.Font);
        }
    }

    /// <summary>Install the design site (DesignMode=true) so
    /// AxHost's site answers UserMode=false and DisplayName
    /// correctly. Isolated: a siting failure is a diagnostic,
    /// never a designer crash — the control then simply keeps
    /// AxHost's runtime-mode answers, as before this fix.</summary>
    private void ApplyDesignSite()
    {
        _designSitePending = false;
        if (Site is VbAxDesignSite own)
        {
            own.DesignMode = true;
            return;
        }
        // Never overwrite a foreign site (a real WinForms
        // designer sited us already; its DesignMode answer is
        // authoritative).
        if (Site is not null) return;
        try
        {
            Site = new VbAxDesignSite(this,
                _ambientDisplayName.Length > 0
                    ? _ambientDisplayName : Name);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Setting Site makes AxHost create the OCX, so this
            // can also be a creation failure; EndInitOcx /
            // EnsureOcx then produce the specific placeholder
            // reason. Either way the designer stays up.
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} design site/creation " +
                $"failed: {ex.Message.Split('\n')[0]} " +
                "(ambient UserMode may answer True)");
        }
    }

    /// <summary>Minimal design-time ISite: DesignMode drives
    /// AxHost's ambient UserMode answer, Name its DisplayName.
    /// GetService returns null for everything — deliberately no
    /// IComponentChangeService/ISelectionService, so AxHost's
    /// own property-notify sink only refreshes descriptors and
    /// never reads values back or drives selection; our sink
    /// and the designer's snapshot sync own those paths.</summary>
    private sealed class VbAxDesignSite : System.ComponentModel.ISite
    {
        public VbAxDesignSite(System.ComponentModel.IComponent component,
            string name)
        {
            Component = component;
            Name = name;
        }

        public System.ComponentModel.IComponent Component { get; }
        public System.ComponentModel.IContainer? Container => null;
        // Mutable: internal edit flips ambient UserMode by
        // toggling this (AxHost answers UserMode from
        // Site.DesignMode) without unsiting the control.
        public bool DesignMode { get; internal set; } = true;
        public string? Name { get; set; }
        public object? GetService(Type serviceType) => null;
    }

    /// <summary>Notify the control that an ambient property
    /// changed (DISPID_UNKNOWN=-1, the default here, = an
    /// unspecified set; the old default 0 was not a valid
    /// ambient dispid). No-op before creation or when the
    /// control does not implement IOleControl. A failing
    /// control is a diagnostic, never an exception into the
    /// designer.</summary>
    public void NotifyAmbientPropertyChange(
        int dispid = VbAxSiteContract.DispIdUnknown)
    {
        if (!_ocxCreated) return;
        try
        {
            if (GetOcx() is IOleControl oleControl)
            {
                Crumb("IOleControl.OnAmbientPropertyChange" +
                    $"({dispid})");
                var hr = oleControl.OnAmbientPropertyChange(dispid);
                if (hr < 0)
                    ReportDiagnostic(
                        $"ActiveX: {DisplayName()} " +
                        "OnAmbientPropertyChange(" +
                        $"{dispid}) failed " +
                        $"(HRESULT 0x{hr:X8})");
            }
        }
        catch (Exception ex)
            when (ex is COMException or InvalidOperationException)
        {
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} ambient notify " +
                $"failed: {ex.Message.Split('\n')[0]}");
        }
    }

    [ComImport]
    [Guid("B196B288-BAB4-101A-B69C-00AA00341D07")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleControl
    {
        [PreserveSig] int GetControlInfo(IntPtr info);
        [PreserveSig] int OnMnemonic(IntPtr message);
        [PreserveSig] int OnAmbientPropertyChange(int dispid);
        [PreserveSig] int FreezeEvents(
            [MarshalAs(UnmanagedType.Bool)] bool freeze);
    }

    /// <summary>Freeze/unfreeze the control's event firing
    /// (IOleControl.FreezeEvents), ref-counted: nested freezes
    /// (canvas dialog scope around host property-page scope)
    /// call COM only on the 0->1 / 1->0 transitions, and our
    /// property-notify dispatch is suppressed while frozen.
    /// Returns false when the control does not implement
    /// IOleControl, the COM call fails (diagnostic logged), or
    /// an unfreeze underflows (diagnostic logged, no COM call).
    /// Before creation the depth is still tracked, so a freeze
    /// taken pre-creation pairs with its unfreeze; the COM call
    /// itself is skipped until the object exists.</summary>
    public bool FreezeOcxEvents(bool freeze)
    {
        if (freeze)
        {
            return !_freeze.Freeze() || CallFreezeEvents(true);
        }
        if (!_freeze.TryUnfreeze(out var callCom))
        {
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} FreezeOcxEvents(false) " +
                "without a matching freeze (ignored)");
            return false;
        }
        return !callCom || CallFreezeEvents(false);
    }

    private bool CallFreezeEvents(bool freeze)
    {
        if (!_ocxCreated) return true; // depth tracked; see above
        try
        {
            if (GetOcx() is not IOleControl oleControl)
                return false;
            Crumb($"IOleControl.FreezeEvents({freeze})");
            var hr = oleControl.FreezeEvents(freeze);
            if (hr >= 0) return true;
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} FreezeEvents({freeze}) " +
                $"failed (HRESULT 0x{hr:X8})");
            return false;
        }
        catch (Exception ex)
            when (ex is COMException or InvalidOperationException)
        {
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} FreezeEvents({freeze}) " +
                $"failed: {ex.Message.Split('\n')[0]}");
            return false;
        }
    }

    /// <summary>Current freeze nesting depth (0 = events live).</summary>
    public int OcxFreezeDepth => _freeze.Depth;

    /// <summary>Freeze scope: freeze on entry, unfreeze on
    /// Dispose, pairing guaranteed even when the dialog throws.
    /// Used around property pages / verbs here and around the
    /// whole snapshot+dialog+sync in the designer.</summary>
    public IDisposable FreezeOcxEventScope()
    {
        FreezeOcxEvents(true);
        return new FreezeScope(this);
    }

    private sealed class FreezeScope(VbAxHost host) : IDisposable
    {
        private VbAxHost? _host = host;
        public void Dispose()
        {
            _host?.FreezeOcxEvents(false);
            _host = null;
        }
    }

    /// <summary>Suppress our property-notify dispatch without
    /// freezing the control's events (design-time state
    /// application in the designer). Ref-counted scope.</summary>
    public IDisposable SuppressOcxPropertyNotify()
    {
        _suppressNotifyDepth++;
        return new SuppressScope(this);
    }

    private sealed class SuppressScope(VbAxHost host) : IDisposable
    {
        private VbAxHost? _host = host;
        public void Dispose()
        {
            if (_host is not null) _host._suppressNotifyDepth--;
            _host = null;
        }
    }

    // ---- property-notify + advise sinks ---------------------------------
    //
    // Our own IPropertyNotifySink advise, in addition to AxHost's
    // (connection points take multiple sinks; AxHost's only
    // refreshes descriptors). OnChanged -> OcxPropertyChanged
    // with freeze/reentrancy suppression; OnRequestEdit -> S_OK
    // (allow: the designer has no read-only lock on bindable
    // properties, and refusing would silently break edits).
    // IAdviseSink via IOleObject.Advise covers controls whose
    // persisted state changes without a bindable-property
    // notification. Every failure here is a diagnostic: a
    // control without these connection points is normal, not a
    // placeholder reason.

    private void AttachPropertyNotify()
    {
        if (_notifySink is not null) return;
        try
        {
            if (GetOcx() is not IConnectionPointContainer container)
                return;
            var iid = typeof(IPropertyNotifySink).GUID;
            if (container.FindConnectionPoint(ref iid,
                    out var point) < 0 || point is null)
                return; // no bindable properties: normal
            _notifySink = new PropertyNotifySink(this);
            var sinkPtr = Marshal.GetComInterfaceForObject(
                _notifySink, typeof(IPropertyNotifySink));
            try
            {
                var hr = point.Advise(sinkPtr, out var cookie);
                if (hr < 0)
                {
                    ReportDiagnostic(
                        $"ActiveX: {DisplayName()} " +
                        "IPropertyNotifySink advise failed " +
                        $"(HRESULT 0x{hr:X8}); property-change " +
                        "notifications unavailable");
                    _notifySink = null;
                    Marshal.ReleaseComObject(point);
                    return;
                }
                _notifyPoint = point;
                _notifyCookie = cookie;
            }
            finally { Marshal.Release(sinkPtr); }
        }
        catch (Exception ex)
            when (ex is COMException or InvalidOperationException)
        {
            _notifySink = null;
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} IPropertyNotifySink " +
                $"advise failed: {ex.Message.Split('\n')[0]}");
        }
    }

    private void DetachPropertyNotify()
    {
        if (_notifyPoint is not null)
        {
            try { _notifyPoint.Unadvise(_notifyCookie); }
            catch (COMException) { /* control already gone */ }
            Marshal.ReleaseComObject(_notifyPoint);
            _notifyPoint = null;
        }
        _notifySink = null;
    }

    private void AttachAdviseSink()
    {
        if (_adviseSink is not null) return;
        try
        {
            if (GetOcx() is not IOleObject oleObject) return;
            _adviseSink = new AdviseSink(this);
            var sinkPtr = Marshal.GetComInterfaceForObject(
                _adviseSink, typeof(IAdviseSink));
            try
            {
                var hr = oleObject.Advise(sinkPtr,
                    out _adviseCookie);
                if (hr < 0)
                {
                    // E_NOTIMPL-class answers are common for
                    // controls with no advise support; only a
                    // diagnostic, hosting continues.
                    ReportDiagnostic(
                        $"ActiveX: {DisplayName()} IAdviseSink " +
                        $"advise failed (HRESULT 0x{hr:X8}); " +
                        "data-change notifications unavailable");
                    _adviseSink = null;
                    _adviseCookie = 0;
                }
            }
            finally { Marshal.Release(sinkPtr); }
        }
        catch (Exception ex)
            when (ex is COMException or InvalidOperationException)
        {
            _adviseSink = null;
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} IAdviseSink advise " +
                $"failed: {ex.Message.Split('\n')[0]}");
        }
    }

    private void DetachAdviseSink()
    {
        if (_adviseSink is not null && _adviseCookie != 0)
        {
            try
            {
                if (GetOcx() is IOleObject oleObject)
                    oleObject.Unadvise(_adviseCookie);
            }
            catch (Exception ex)
                when (ex is COMException
                           or InvalidOperationException)
            { /* control already gone */ }
        }
        _adviseSink = null;
        _adviseCookie = 0;
    }

    /// <summary>Dispatch one property-change notification to
    /// subscribers with freeze/reentrancy suppression and
    /// exception isolation. Returns the HRESULT for the sink:
    /// always S_OK — a container must not fail the control's
    /// property set because its own handler misbehaved.</summary>
    internal int RaiseOcxPropertyChanged(int dispid)
    {
        switch (VbAxSiteContract.DecideNotify(_freeze.Depth,
                    _suppressNotifyDepth, _inNotifyDispatch))
        {
            case VbAxSiteContract.NotifyAction.SuppressFrozen:
            case VbAxSiteContract.NotifyAction.SuppressReentrant:
                return 0;
        }
        _inNotifyDispatch = true;
        try
        {
            OcxPropertyChanged?.Invoke(dispid);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} property-change " +
                $"handler failed (dispid {dispid}): " +
                ex.Message.Split('\n')[0]);
        }
        finally { _inNotifyDispatch = false; }
        return 0;
    }

    internal void RaiseAdvise(
        VbAxSiteContract.AdviseKind kind)
    {
        if (VbAxSiteContract.AdviseMeansPropertyChanged(kind))
            RaiseOcxPropertyChanged(
                VbAxSiteContract.DispIdUnknown);
        // View/rename/close: no document consequence (see
        // VbAxSiteContract.AdviseMeansPropertyChanged).
    }

    [ComImport]
    [Guid("9BFBBC02-EFF1-101A-84ED-00AA00341D07")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyNotifySink
    {
        [PreserveSig] int OnChanged(int dispid);
        [PreserveSig] int OnRequestEdit(int dispid);
    }

    [ComVisible(true)]
    private sealed class PropertyNotifySink(VbAxHost host)
        : IPropertyNotifySink
    {
        public int OnChanged(int dispid) =>
            host.RaiseOcxPropertyChanged(dispid);

        // Allow the edit (S_OK): see section comment.
        public int OnRequestEdit(int dispid) => 0;
    }

    [ComImport]
    [Guid("0000010F-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAdviseSink
    {
        // FORMATETC*/STGMEDIUM* and IMoniker* are opaque here:
        // bare IntPtr, never marshaled structs/arrays.
        void OnDataChange(IntPtr formatEtc, IntPtr stgMedium);
        void OnViewChange(uint aspect, int index);
        void OnRename(IntPtr moniker);
        void OnSave();
        void OnClose();
    }

    [ComVisible(true)]
    private sealed class AdviseSink(VbAxHost host) : IAdviseSink
    {
        public void OnDataChange(IntPtr formatEtc,
            IntPtr stgMedium) =>
            host.RaiseAdvise(
                VbAxSiteContract.AdviseKind.DataChange);
        public void OnViewChange(uint aspect, int index) =>
            host.RaiseAdvise(
                VbAxSiteContract.AdviseKind.ViewChange);
        public void OnRename(IntPtr moniker) =>
            host.RaiseAdvise(
                VbAxSiteContract.AdviseKind.Rename);
        public void OnSave() =>
            host.RaiseAdvise(VbAxSiteContract.AdviseKind.Save);
        public void OnClose() =>
            host.RaiseAdvise(VbAxSiteContract.AdviseKind.Close);
    }

    // ---- license ---------------------------------------------------------

    /// <summary>Design-time license key for licensed controls
    /// (TYPEFLAG_FLICENSED, e.g. Farpoint Spread). When set — or
    /// when a key is registered under HKCR\Licenses\&lt;CLSID&gt;,
    /// where control installers put the developer license —
    /// AxHost creates the control through
    /// IClassFactory2.CreateInstanceLic instead of plain
    /// CoCreateInstance, which licensed controls refuse with
    /// CLASS_E_NOTLICENSED (0x80040112).</summary>
    public string? OcxLicenseKey { get; set; }

    /// <summary>Hand the license key to AxHost before creation.
    /// AxHost exposes no public license hook (its licenseKey is a
    /// private field normally filled from the serialized OcxState
    /// by AxImp-generated wrappers), so set it by reflection —
    /// the documented KB326652 approach. No-op when no key is
    /// known or the field shape changes.</summary>
    private void ApplyLicenseKey()
    {
        var license = OcxLicenseKey ?? RegisteredLicenseKey(_clsid);
        if (license is null) return;
        try
        {
            for (var type = typeof(AxHost); type is not null;
                 type = type.BaseType)
            {
                var field = type.GetField("licenseKey",
                        System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Instance) ??
                    type.GetField("_licenseKey",
                        System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Instance);
                if (field is null) continue;
                if (field.GetValue(this) is null)
                    field.SetValue(this, license);
                return;
            }
        }
        catch (Exception ex) when (ex is
            System.Reflection.TargetException or
            FieldAccessException or MemberAccessException)
        {
            // Creation will fail with the licensed-control
            // diagnosis instead of a reflection error.
        }
    }

    /// <summary>Developer license key from HKCR\Licenses\&lt;CLSID&gt;
    /// (process-matching registry view first), or null when the
    /// control installer registered none.</summary>
    internal static string? RegisteredLicenseKey(string clsid)
    {
        foreach (var view in AxActivation.ViewsToProbe(
                     PeBitness.CurrentProcess))
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(
                    RegistryHive.ClassesRoot,
                    view == AxRegistryView.Registry32
                        ? RegistryView.Registry32
                        : RegistryView.Registry64);
                foreach (var keyName in new[]
                         {
                             $@"Licenses\{clsid}",
                             $@"Licenses\{clsid.Trim('{', '}')}",
                         })
                {
                    using var key = root.OpenSubKey(keyName);
                    if (key?.GetValue(null) is string license &&
                        license.Length > 0)
                        return license;
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException
                                           or UnauthorizedAccessException
                                           or IOException)
            {
                // No readable license in this view.
            }
        }
        return null;
    }

    private object? InvokeDispatch(string name, int dispid,
        DispatchFlags flags, object?[] args, int[]? vtHints)
    {
        // Runtime placeholder: member access is no-op/default
        // (generated facades convert null to 0/""/False).
        if (_activationFailed) return null;
        var dispatch = Dispatch; // may degrade via EnsureOcx
        if (_activationFailed) return null;
        return InvokeDispatchCore(dispatch, DisplayName(), name,
            ResolveDispId(dispatch, name, dispid), flags, args,
            vtHints);
    }

    /// <summary>Shared IDispatch invoke (host + VbComObject):
    /// VARIANT marshaling with type-library hints, ByRef write-back
    /// into args, SAFEARRAY/missing/enum handling in Variant.</summary>
    internal static object? InvokeDispatchCore(IDispatch dispatch,
        string displayName, string name, int id,
        DispatchFlags flags, object?[] args, int[]? vtHints)
    {
        var isPut = flags is DispatchFlags.PropertyPut or
                    DispatchFlags.PropertyPutRef;
        // DISPPARAMS.rgvarg is in reverse order.
        var variants = new Variant[args.Length];
        var byRefInners = new IntPtr[args.Length];
        for (var i = 0; i < args.Length; i++)
        {
            var hint = vtHints is not null && i < vtHints.Length
                ? vtHints[i] : 0;
            variants[args.Length - 1 - i] =
                Variant.FromObject(args[i], hint,
                    byRef: (hint & Variant.ByRefFlag) != 0,
                    out byRefInners[i]);
        }
        // Zeroed: VARIANT reserved words (offset 2..7) and the
        // union tail must be 0 — AllocHGlobal garbage there is
        // read by controls that VariantCopy the whole struct.
        var argsPtr = ComBuffers.AllocZeroed(
            Math.Max(1, variants.Length) * Marshal.SizeOf<Variant>());
        var namedPtr = IntPtr.Zero;
        try
        {
            for (var i = 0; i < variants.Length; i++)
                Marshal.StructureToPtr(variants[i],
                    argsPtr + i * Marshal.SizeOf<Variant>(),
                    fDeleteOld: false);
            if (isPut)
            {
                namedPtr = Marshal.AllocHGlobal(sizeof(int));
                Marshal.WriteInt32(namedPtr, DispIdPropertyPut);
            }
            var parameters = new DispParams
            {
                Args = variants.Length > 0 ? argsPtr : IntPtr.Zero,
                NamedArgs = namedPtr,
                ArgCount = (uint)variants.Length,
                NamedArgCount = isPut ? 1u : 0u,
            };
            var result = new Variant();
            var exception = new ExcepInfo();
            OcxBreadcrumb.Mark(
                $"{displayName}: IDispatch.Invoke('{name}', " +
                $"dispid={id}, flags={flags}, args={args.Length})");
            var hr = dispatch.Invoke(id, Guid.Empty, 0,
                (ushort)flags, ref parameters, ref result,
                ref exception, out var argError);
            if (hr < 0)
            {
                var detail = exception.DeferredFillIn == IntPtr.Zero &&
                             exception.DescriptionPtr != IntPtr.Zero
                    ? Marshal.PtrToStringBSTR(exception.DescriptionPtr)
                    : null;
                FreeExcepInfo(ref exception);
                throw new InvalidOperationException(
                    $"{displayName}.{name} failed " +
                    $"(HRESULT 0x{hr:X8}" +
                    (detail is null ? "" : ": " + detail) +
                    (argError != 0xFFFFFFFF
                        ? $", argument {argError}" : "") +
                    ").");
            }
            // ByRef write-back into the caller's array. The
            // storage holds the pointed-to data itself
            // (short for VT_BYREF|VT_I2, BSTR* slot for
            // VT_BYREF|VT_BSTR, a whole VARIANT only for
            // VT_BYREF|VT_VARIANT) — see Variant.FromObject.
            for (var i = 0; i < args.Length; i++)
            {
                if (byRefInners[i] == IntPtr.Zero) continue;
                var effective = (ushort)(
                    variants[args.Length - 1 - i].VarType &
                    ~Variant.ByRefFlag);
                args[i] = Variant.ReadByRefValue(
                    byRefInners[i], effective);
                Variant.ClearByRefValue(
                    byRefInners[i], effective);
            }
            var value = result.ToObject();
            Variant.Clear(ref result);
            return value;
        }
        finally
        {
            for (var i = 0; i < variants.Length; i++)
            {
                if (byRefInners[args.Length - 1 - i] != IntPtr.Zero)
                {
                    // Pointed-to payload (BSTR/SAFEARRAY/
                    // interface/VARIANT) is ours unless the
                    // write-back loop already cleared it;
                    // ClearByRefValue zeroes the storage, so
                    // clearing again is a no-op.
                    Variant.ClearByRefValue(
                        byRefInners[args.Length - 1 - i],
                        (ushort)(variants[i].VarType &
                                 ~Variant.ByRefFlag));
                    Marshal.FreeHGlobal(byRefInners[args.Length - 1 - i]);
                }
                else
                {
                    var variant = Marshal.PtrToStructure<Variant>(
                        argsPtr + i * Marshal.SizeOf<Variant>());
                    Variant.Clear(ref variant);
                }
            }
            Marshal.FreeHGlobal(argsPtr);
            if (namedPtr != IntPtr.Zero) Marshal.FreeHGlobal(namedPtr);
        }
    }

    internal static void FreeExcepInfo(ref ExcepInfo exception)
    {
        // pfnDeferredFillIn non-null: every other field is
        // UNDEFINED until the callback fills it. Reading/freeing
        // those pointers is a native crash; we never call the
        // callback, so there is nothing of ours to free.
        if (exception.DeferredFillIn != IntPtr.Zero)
        {
            exception = new ExcepInfo();
            return;
        }
        if (exception.SourcePtr != IntPtr.Zero)
            Marshal.FreeBSTR(exception.SourcePtr);
        if (exception.DescriptionPtr != IntPtr.Zero)
            Marshal.FreeBSTR(exception.DescriptionPtr);
        if (exception.HelpFilePtr != IntPtr.Zero)
            Marshal.FreeBSTR(exception.HelpFilePtr);
    }

    // ---- design-time state (.frx OleObjectBlob / Font) -------------------

    // Persisted-state capture/load (OleObjectBlob). A sheet
    // OCX's document state is NOT always behind
    // IPersistStreamInit: fpSpread refuses stream Save with
    // E_FAIL (0x80004005, clear-dirty retry included — user log
    // 2026-12-14, 148 write-only cell properties whose state
    // exists only in persisted form), and workbook controls
    // (F1Book) keep the sheet behind IPersistStorage /
    // IPersistFile while the stream holds properties only.
    // Capture therefore tries, in order, IPersistStorage,
    // IPersistStreamInit/IPersistStream, IPersistFile (the
    // designer then falls back to IPersistPropertyBag), and
    // EVERY attempt is logged with its HRESULT + byte count +
    // fingerprint so the Output log shows exactly which
    // interface carried (or refused) the state. Load mirrors
    // it: MuseVB-tagged file state, compound-file storage state,
    // stream candidates (genuine VB6 length prefix stripped),
    // then storage/file attempts on the raw bytes.

    private void PersistLog(string line) =>
        ReportDiagnostic($"ActiveX: {DisplayName()} persist: {line}");

    /// <summary>Crash breadcrumb: flushed to
    /// %LOCALAPPDATA%\MuseVB\ocx-breadcrumb.log BEFORE a risky COM
    /// call, so a native crash inside it still names the call
    /// (2026-12-14 internal-edit entry termination).</summary>
    private void Crumb(string step) =>
        OcxBreadcrumb.Mark($"{DisplayName()}: {step}");

    private static string Hr(int hr) => $"HRESULT 0x{hr:X8}";

    // AxHost.State storage types (private constants in
    // AxHost.cs: STG_STREAM=0, STG_STREAMINIT=1,
    // STG_STORAGE=2). The public State(Stream, storageType,
    // manualUpdate, licKey) constructor is what AxImp/VS
    // generated code ultimately feeds via OcxState.
    private const int AxStateStreamInit = 1;
    private const int AxStateStorage = 2;

    private bool TrySetOcxStateBeforeCreate(byte[] blob)
    {
        try
        {
            ApplyLicenseKey();
            var compound = OleObjectBlob.CompoundPayload(blob);
            // Candidate choice matters here and only here:
            // AxHost depersist swallows Load failures
            // (Debug.WriteLine only), so feeding it the
            // wrong slice resets the control silently —
            // a genuine VB6 project opening with its OCX
            // state reset (2026-12-16). Candidates()[0]
            // is the length-prefix-stripped payload only
            // when the DWORD exactly accounts for the
            // slice; when the .frx slice runs past the
            // entry (unreferenced gap before the next
            // referenced offset) Candidates()[0] was the
            // slice WITH its length prefix and the
            // declared-size payload came last. Prefer
            // the declared-size payload in that case,
            // and log the arithmetic so the Output log
            // shows exactly what was handed to AxHost.
            var declared = blob.Length > 4
                ? BitConverter.ToUInt32(blob, 0) : 0;
            var payload = compound ??
                (declared > 0 &&
                 declared < blob.Length - 4
                    ? blob[4..(4 + (int)declared)]
                    : OleObjectBlob.Candidates(blob)[0]);
            PersistLog(
                $"OcxState-before-create: slice " +
                $"{blob.Length} bytes, declared " +
                $"{declared}, payload {payload.Length} " +
                "bytes, " +
                (compound is null
                    ? "streaminit" : "storage"));
            // Stream state in .frx is Save data alone (VB6
            // OleObjectBlob / our capture strips the CLSID
            // OleSaveToStream wrote); IPersistStreamInit.Load
            // wants exactly that. Strip a CLSID prefix if a
            // foreign blob carries one.
            if (compound is null && payload.Length > 16 &&
                Guid.TryParse(_clsid, out var clsid) &&
                new Guid(payload.AsSpan(0, 16)) == clsid)
                payload = payload[16..];
            Crumb("OcxState set before create (" +
                  (compound is null ? "streaminit" : "storage") +
                  $", {payload.Length} bytes)");
            OcxState = new AxHost.State(
                new MemoryStream(payload),
                compound is null
                    ? AxStateStreamInit : AxStateStorage,
                manualUpdate: false,
                licKey: OcxLicenseKey ??
                        RegisteredLicenseKey(_clsid));
            PersistLog(
                "load via AxHost.OcxState before create " +
                OleObjectBlob.Fingerprint(payload));
            return true;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            PersistLog(
                "OcxState-before-create failed: " +
                ex.Message.Split('\n')[0] +
                "; falling back to queued Load");
            return false;
        }
    }

    /// <summary>Load persisted design-time state (.frx
    /// OleObjectBlob) through whichever persistence interface
    /// the blob came from. Failure is a clear error naming
    /// every attempt, never a silent ignore.</summary>
    public void LoadOcxBlob(byte[] blob)
    {
        if (!_ocxCreated)
        {
            // VS/VB6 container order (2026-12-15 audit): the
            // persisted state is handed to AxHost BEFORE
            // creation (BeginInit -> OcxState -> EndInit), so
            // AxHost depersists with IPersistStreamInit.Load
            // INSTEAD of InitNew. Our old path created the
            // control (AxHost InitNew), then called Load on
            // the already-initialized workbook — a sequence
            // no real container performs, and the prime
            // suspect for F1Book's Save faulting later.
            // File-tagged state has no AxHost storage type;
            // it keeps the queued manual load.
            if (OleObjectBlob.UnwrapFileState(blob) is null &&
                OleObjectBlob.UnwrapVendorState(blob) is null &&
                OleObjectBlob.UnwrapSheetCells(blob) is null &&
                TrySetOcxStateBeforeCreate(blob))
                return;
            _queue.Add(new QueuedOcxAction("blob", "", 0, null, 0,
                null, Strict: true, Blob: blob));
            return;
        }
        Crumb($"LoadOcxBlob({blob.Length} bytes) -> EnsureOcx");
        var ocx = EnsureOcx();
        var failures = new List<string>();
        PersistLog(
            $"load {OleObjectBlob.Fingerprint(blob)}; interfaces: " +
            $"storage={ocx is IPersistStorage} " +
            $"streamInit={ocx is IPersistStreamInit} " +
            $"stream={ocx is IPersistStream} " +
            $"propertyBag={ocx is IPersistPropertyBag} " +
            $"file={ocx is IPersistFile}");

        // MuseVB-tagged sheet-cell state (2026-12-16):
        // replay captured cells by dispatch.
        if (OleObjectBlob.UnwrapSheetCells(blob) is { } cells)
        {
            if (!IsHandleCreated)
                _sheetCellsPreHandle = cells;
            if (TryLoadSheetCells(cells, failures))
                return;
            throw LoadFailure(failures);
        }
        // MuseVB-tagged vendor save-to-file state (F1Book
        // Write/Read, fpSpread SaveToFile/LoadFromFile):
        // restore through the control's own load method.
        if (OleObjectBlob.UnwrapVendorState(blob) is { } vendor)
        {
            // Dispatch load pre-handle can be wiped by
            // in-place activation, like sheet cells/chunks:
            // replay once from OnHandleCreated.
            if (!IsHandleCreated)
                _persistedPreHandle.Add(new QueuedOcxAction(
                    "blob", "", 0, null, 0, null, Strict: true,
                    Blob: blob, Persisted: true));
            if (TryLoadVendorState(vendor, failures))
                return;
            throw LoadFailure(failures);
        }
        // MuseVB-tagged IPersistFile state.
        if (OleObjectBlob.UnwrapFileState(blob) is { } fileBytes)
        {
            if (!IsHandleCreated)
                _persistedPreHandle.Add(new QueuedOcxAction(
                    "blob", "", 0, null, 0, null, Strict: true,
                    Blob: blob, Persisted: true));
            if (TryLoadPersistFile(ocx, fileBytes, failures))
                return;
            throw LoadFailure(failures);
        }
        // Compound-file state goes to IPersistStorage first:
        // feeding it to the stream is what left F1Book blank.
        if (OleObjectBlob.CompoundPayload(blob) is { } compound &&
            TryLoadPersistStorage(ocx, compound, failures))
            return;
        // Stream candidates (VB6 length prefix stripped first).
        if (ocx is IPersistStreamInit or IPersistStream)
        {
            foreach (var candidate in
                     OleObjectBlob.Candidates(blob))
            {
                var hr = LoadStreamCandidate(ocx, candidate);
                PersistLog(
                    $"IPersistStream.Load {candidate.Length} " +
                    $"bytes -> {Hr(hr)}");
                if (hr >= 0) return;
                failures.Add(
                    $"IPersistStream.Load {candidate.Length} " +
                    $"bytes {Hr(hr)}");
            }
        }
        else
            failures.Add("no IPersistStreamInit/IPersistStream");
        // Last resorts on the raw bytes.
        if (OleObjectBlob.CompoundPayload(blob) is null &&
            TryLoadPersistStorage(ocx,
                OleObjectBlob.Candidates(blob)[0], failures))
            return;
        if (TryLoadPersistFile(ocx,
                OleObjectBlob.Candidates(blob)[0], failures))
            return;
        throw LoadFailure(failures);
    }

    private InvalidOperationException LoadFailure(
        List<string> failures) => new(
        $"{DisplayName()}: loading the .frx OleObjectBlob " +
        $"failed ({string.Join("; ", failures)}); the blob " +
        "may be from a different version of the control.");

    private int LoadStreamCandidate(object ocx, byte[] candidate)
    {
        var hr = CreateStreamOnHGlobal(IntPtr.Zero, true,
            out var streamObject);
        if (hr < 0 || streamObject is null) return hr;
        try
        {
            hr = StreamWrite(streamObject, candidate, out _);
            if (hr < 0) return hr;
            streamObject.Seek(0, 0, out _);
            Crumb($"IPersistStream.Load({candidate.Length} bytes)");
            return ocx is IPersistStreamInit persistInit
                ? persistInit.Load(streamObject)
                : ((IPersistStream)ocx).Load(streamObject);
        }
        finally { Marshal.ReleaseComObject(streamObject); }
    }

    private bool TryLoadPersistStorage(object ocx, byte[] bytes,
        List<string> failures)
    {
        if (ocx is not IPersistStorage persist)
        {
            failures.Add("no IPersistStorage");
            return false;
        }
        var path = TempPersistPath(".ole");
        try
        {
            File.WriteAllBytes(path, bytes);
            Crumb($"StgOpenStorage({bytes.Length} bytes)");
            var hr = StgOpenStorage(path, null,
                StgmRead | StgmShareExclusive, IntPtr.Zero, 0,
                out var storage);
            PersistLog($"StgOpenStorage {bytes.Length} bytes " +
                       $"-> {Hr(hr)}");
            if (hr < 0 || storage is null)
            {
                failures.Add($"StgOpenStorage {Hr(hr)}");
                return false;
            }
            try
            {
                Crumb("IPersistStorage.Load");
                hr = persist.Load(storage);
                PersistLog($"IPersistStorage.Load -> {Hr(hr)}");
                if (hr >= 0) return true;
                failures.Add($"IPersistStorage.Load {Hr(hr)}");
                return false;
            }
            finally { Marshal.ReleaseComObject(storage); }
        }
        catch (AccessViolationException ex)
        {
            // Native fault inside the control's Save: poison
            // this interface for the host's lifetime, fall
            // through to the next persistence interface.
            _persistPoisoned.Add("IPersistStorage");
            PersistLog("IPersistStorage faulted (AccessViolation); " +
                       "interface disabled for this control");
            failures.Add("IPersistStorage: AccessViolationException: " +
                         ex.Message.Split('\n')[0]);
            return false;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            failures.Add("IPersistStorage: " +
                         ex.GetType().Name + ": " +
                         ex.Message.Split('\n')[0]);
            return false;
        }
        finally { TryDeleteTemp(path); }
    }

    private bool TryLoadPersistFile(object ocx, byte[] bytes,
        List<string> failures)
    {
        if (ocx is not IPersistFile persist)
        {
            failures.Add("no IPersistFile");
            return false;
        }
        var path = TempPersistPath(".bin");
        try
        {
            File.WriteAllBytes(path, bytes);
            Crumb($"IPersistFile.Load({bytes.Length} bytes)");
            var hr = persist.Load(path, 0);
            PersistLog($"IPersistFile.Load {bytes.Length} " +
                       $"bytes -> {Hr(hr)}");
            if (hr >= 0) return true;
            failures.Add($"IPersistFile.Load {Hr(hr)}");
            return false;
        }
        catch (AccessViolationException ex)
        {
            // Native fault inside the control's Save: poison
            // this interface for the host's lifetime, fall
            // through to the next persistence interface.
            _persistPoisoned.Add("IPersistFile");
            PersistLog("IPersistFile faulted (AccessViolation); " +
                       "interface disabled for this control");
            failures.Add("IPersistFile: AccessViolationException: " +
                         ex.Message.Split('\n')[0]);
            return false;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            failures.Add("IPersistFile: " +
                         ex.GetType().Name + ": " +
                         ex.Message.Split('\n')[0]);
            return false;
        }
        finally { TryDeleteTemp(path); }
    }

    /// <summary>Capture persisted state through the first
    /// interface that carries it: IPersistStreamInit/
    /// IPersistStream, IPersistStorage, IPersistFile. Null
    /// when the control implements none of them; throws an
    /// aggregate naming every HRESULT when interfaces exist
    /// but all refuse — the fpSpread E_FAIL case must not
    /// look like "no state". NOT called on the designer
    /// exit/close path any more (2026-12-15): F1Book's
    /// stream Save faults with uncatchable
    /// ExecutionEngineException on Esc exit, so designer
    /// capture is property-bag only
    /// (OcxPropertySync.DecideExitCapture). Kept for
    /// runtime/host callers that accept that risk.</summary>
    /// <summary>Persistence interfaces that faulted with an
    /// AccessViolationException on this host: never called
    /// again (entry snapshot faulting must not repeat at exit
    /// sync). Keyed by interface name.</summary>
    private readonly HashSet<string> _persistPoisoned = new();

    public byte[]? SaveOcxBlob()
    {
        Crumb("SaveOcxBlob -> EnsureOcx");
        var ocx = EnsureOcx();
        var failures = new List<string>();
        PersistLog(
            "capture; interfaces: " +
            $"storage={ocx is IPersistStorage} " +
            $"streamInit={ocx is IPersistStreamInit} " +
            $"stream={ocx is IPersistStream} " +
            $"propertyBag={ocx is IPersistPropertyBag} " +
            $"file={ocx is IPersistFile}");
        // Stream FIRST — the VB6/AxHost container order
        // (IPersistStreamInit, then property bag). Trying
        // IPersistStorage first put MSACAL.Calendar into
        // no-scribble mode and its subsequent
        // IPersistStream.Save faulted with
        // AccessViolationException on internal-edit entry
        // (breadcrumb 2026-12-15). Storage/file are fallbacks
        // for controls whose stream Save refuses (fpSpread
        // E_FAIL) or is absent. Stop at first success.
        if (TrySavePersistStream(ocx, failures) is { } stream)
            return stream;
        if (TrySavePersistStorage(ocx, failures) is { } storage)
            return storage;
        if (TrySavePersistFile(ocx, failures) is { } file)
            return OleObjectBlob.WrapFileState(file);
        if (failures.Count == 0) return null;
        throw new InvalidOperationException(
            $"{DisplayName()}: saving the OleObjectBlob " +
            $"failed ({string.Join("; ", failures)}).");
    }

    private byte[]? TrySavePersistStorage(object ocx,
        List<string> failures)
    {
        if (_persistPoisoned.Contains("IPersistStorage"))
        { failures.Add("IPersistStorage skipped (faulted earlier)"); return null; }
        if (ocx is not IPersistStorage persist) return null;
        var path = TempPersistPath(".ole");
        try
        {
            Crumb("IPersistStorage.IsDirty");
            PersistLog("IPersistStorage.IsDirty -> " +
                       Hr(persist.IsDirty()));
            Crumb("StgCreateDocfile");
            var hr = StgCreateDocfile(path,
                StgmCreate | StgmReadWrite | StgmShareExclusive,
                0, out var storage);
            if (hr < 0 || storage is null)
            {
                PersistLog($"StgCreateDocfile -> {Hr(hr)}");
                failures.Add($"StgCreateDocfile {Hr(hr)}");
                return null;
            }
            try
            {
                Crumb("IPersistStorage.Save(storage, " +
                    "sameAsLoad=false)");
                hr = persist.Save(storage, false);
                PersistLog($"IPersistStorage.Save -> {Hr(hr)}");
                if (hr >= 0)
                {
                    // OLE protocol order: container commits the
                    // storage, THEN SaveCompleted ends the
                    // no-scribble mode. Pass the storage itself,
                    // not null: null is legal ("same storage")
                    // but controls in the wild dereference it.
                    Crumb("IStorage.Commit(0)");
                    var commit = storage.Commit(0);
                    Crumb("IPersistStorage.SaveCompleted(storage)");
                    var completed = persist.SaveCompleted(storage);
                    PersistLog(
                        $"IStorage.Commit -> {Hr(commit)}; " +
                        $"IPersistStorage.SaveCompleted -> " +
                        Hr(completed));
                }
                else
                {
                    failures.Add(
                        $"IPersistStorage.Save {Hr(hr)}");
                    // Even on failure, SaveCompleted ends the
                    // no-scribble mode Save entered; skipping
                    // it left controls faulting on the next
                    // persistence call (MSACAL 2026-12-15).
                    try
                    {
                        Crumb("IPersistStorage.SaveCompleted" +
                              "(storage) after failed Save");
                        PersistLog(
                            "IPersistStorage.SaveCompleted " +
                            "after failed Save -> " +
                            Hr(persist.SaveCompleted(storage)));
                    }
                    catch (Exception ex)
                        when (ex is not OutOfMemoryException)
                    {
                        PersistLog(
                            "SaveCompleted after failed Save " +
                            "threw " + ex.GetType().Name);
                    }
                }
            }
            finally { Marshal.ReleaseComObject(storage); }
            if (hr < 0) return null;
            var bytes = File.ReadAllBytes(path);
            PersistLog("IPersistStorage captured " +
                       OleObjectBlob.Fingerprint(bytes));
            return bytes.Length > 0 ? bytes : null;
        }
        catch (AccessViolationException ex)
        {
            // Native fault inside the control's Save: poison
            // this interface for the host's lifetime, fall
            // through to the next persistence interface.
            _persistPoisoned.Add("IPersistStorage");
            PersistLog("IPersistStorage faulted (AccessViolation); " +
                       "interface disabled for this control");
            failures.Add("IPersistStorage: AccessViolationException: " +
                         ex.Message.Split('\n')[0]);
            return null;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            failures.Add("IPersistStorage: " +
                         ex.GetType().Name + ": " +
                         ex.Message.Split('\n')[0]);
            return null;
        }
        finally { TryDeleteTemp(path); }
    }

    private byte[]? TrySavePersistStream(object ocx,
        List<string> failures)
    {
        if (_persistPoisoned.Contains("IPersistStream"))
        { failures.Add("IPersistStream skipped (faulted earlier)"); return null; }
        if (ocx is not IPersistStreamInit &&
            ocx is not IPersistStream)
            return null;
        var persistPtr = IntPtr.Zero;
        var streamPtr = IntPtr.Zero;
        try
        {
            Crumb("IPersistStream.IsDirty");
            var isDirty = ocx is IPersistStreamInit init
                ? init.IsDirty()
                : ((IPersistStream)ocx).IsDirty();
            PersistLog("IPersistStream.IsDirty -> " + Hr(isDirty));
            // Raw pointers only from here (see the P/Invoke
            // comment at CreateStreamOnHGlobalRaw): QI the
            // persist interface ourselves instead of trusting
            // the RCW cast, create the stream as a raw
            // pointer instead of an Interface-marshaled RCW,
            // and let ole32's OleSaveToStream drive the Save
            // exactly as AxHost.GetOcxState does.
            var unknown = Marshal.GetIUnknownForObject(ocx);
            try
            {
                var iid = typeof(IPersistStreamInit).GUID;
                var qi = Marshal.QueryInterface(unknown, in iid,
                    out persistPtr);
                if (qi < 0 || persistPtr == IntPtr.Zero)
                {
                    iid = typeof(IPersistStream).GUID;
                    qi = Marshal.QueryInterface(unknown, in iid,
                        out persistPtr);
                }
                if (qi < 0 || persistPtr == IntPtr.Zero)
                {
                    failures.Add(
                        $"QueryInterface(IPersistStream) {Hr(qi)}");
                    return null;
                }
            }
            finally { Marshal.Release(unknown); }
            Crumb("CreateStreamOnHGlobal (raw)");
            var hr = CreateStreamOnHGlobalRaw(IntPtr.Zero, true,
                out streamPtr);
            if (hr < 0 || streamPtr == IntPtr.Zero)
            {
                failures.Add($"CreateStreamOnHGlobal {Hr(hr)}");
                return null;
            }
            Crumb("OleSaveToStream(persist, stream)");
            PersistLog(
                $"OleSaveToStream persist=0x{persistPtr:X} " +
                $"stream=0x{streamPtr:X}");
            hr = OleSaveToStream(persistPtr, streamPtr);
            PersistLog($"OleSaveToStream -> {Hr(hr)}");
            if (hr < 0)
            {
                failures.Add($"OleSaveToStream {Hr(hr)}");
                return null;
            }
            // OleSaveToStream wrote the CLSID (16 bytes)
            // before the control's Save data; the stored
            // blob is the Save data alone (the VB6 .frx
            // OleObjectBlob shape LoadOcxBlob feeds back to
            // IPersistStreamInit.Load), so strip the prefix
            // when it matches this control's CLSID.
            hr = GetHGlobalFromStream(streamPtr, out var global);
            if (hr < 0 || global == IntPtr.Zero)
            {
                failures.Add($"GetHGlobalFromStream {Hr(hr)}");
                return null;
            }
            var length = (int)GlobalSize(global);
            var locked = GlobalLock(global);
            if (locked == IntPtr.Zero || length <= 0)
            {
                failures.Add("OleSaveToStream: empty stream");
                return null;
            }
            byte[] bytes;
            try
            {
                bytes = new byte[length];
                Marshal.Copy(locked, bytes, 0, length);
            }
            finally { GlobalUnlock(global); }
            if (bytes.Length > 16 &&
                Guid.TryParse(_clsid, out var clsid) &&
                new Guid(bytes.AsSpan(0, 16)) == clsid)
                bytes = bytes[16..];
            PersistLog("IPersistStream captured " +
                       OleObjectBlob.Fingerprint(bytes));
            return bytes.Length > 0 ? bytes : null;
        }
        catch (AccessViolationException ex)
        {
            // Native fault inside the control's Save: poison
            // this interface for the host's lifetime, fall
            // through to the next persistence interface.
            _persistPoisoned.Add("IPersistStream");
            PersistLog("IPersistStream faulted (AccessViolation); " +
                       "interface disabled for this control");
            failures.Add("IPersistStream: AccessViolationException: " +
                         ex.Message.Split('\n')[0]);
            return null;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            failures.Add("IPersistStream: " +
                         ex.GetType().Name + ": " +
                         ex.Message.Split('\n')[0]);
            return null;
        }
        finally
        {
            if (streamPtr != IntPtr.Zero)
                Marshal.Release(streamPtr);
            if (persistPtr != IntPtr.Zero)
                Marshal.Release(persistPtr);
        }
    }

    private byte[]? TrySavePersistFile(object ocx,
        List<string> failures)
    {
        if (_persistPoisoned.Contains("IPersistFile"))
        { failures.Add("IPersistFile skipped (faulted earlier)"); return null; }
        if (ocx is not IPersistFile persist) return null;
        var path = TempPersistPath(".bin");
        try
        {
            Crumb("IPersistFile.IsDirty");
            PersistLog("IPersistFile.IsDirty -> " +
                       Hr(persist.IsDirty()));
            Crumb("IPersistFile.Save(tempPath, remember=false)");
            var hr = persist.Save(path, false);
            PersistLog($"IPersistFile.Save -> {Hr(hr)}");
            if (hr >= 0)
            {
                Crumb("IPersistFile.SaveCompleted(tempPath)");
                PersistLog("IPersistFile.SaveCompleted -> " +
                           Hr(persist.SaveCompleted(path)));
            }
            else
            {
                failures.Add($"IPersistFile.Save {Hr(hr)}");
                return null;
            }
            if (!File.Exists(path))
            {
                failures.Add("IPersistFile.Save wrote no file");
                return null;
            }
            var bytes = File.ReadAllBytes(path);
            PersistLog("IPersistFile captured " +
                       OleObjectBlob.Fingerprint(bytes));
            return bytes.Length > 0 ? bytes : null;
        }
        catch (AccessViolationException ex)
        {
            // Native fault inside the control's Save: poison
            // this interface for the host's lifetime, fall
            // through to the next persistence interface.
            _persistPoisoned.Add("IPersistFile");
            PersistLog("IPersistFile faulted (AccessViolation); " +
                       "interface disabled for this control");
            failures.Add("IPersistFile: AccessViolationException: " +
                         ex.Message.Split('\n')[0]);
            return null;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            failures.Add("IPersistFile: " +
                         ex.GetType().Name + ": " +
                         ex.Message.Split('\n')[0]);
            return null;
        }
        finally { TryDeleteTemp(path); }
    }

    private static string TempPersistPath(string extension) =>
        Path.Combine(Path.GetTempPath(),
            "musevb-ocx-" + Guid.NewGuid().ToString("N") + extension);

    private static void TryDeleteTemp(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Temp cleanup must never mask the persist result.
        }
    }

    private const uint StgmRead = 0x00000000;
    private const uint StgmReadWrite = 0x00000002;
    private const uint StgmShareExclusive = 0x00000010;
    private const uint StgmCreate = 0x00001000;

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int StgCreateDocfile(string path,
        uint mode, uint reserved,
        [MarshalAs(UnmanagedType.Interface)] out IStorage? storage);

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int StgOpenStorage(string path,
        [MarshalAs(UnmanagedType.Interface)] IStorage? priority,
        uint mode, IntPtr exclude, uint reserved,
        [MarshalAs(UnmanagedType.Interface)] out IStorage? storage);

    /// <summary>Set a Picture/Icon property from image bytes:
    /// OleLoadPicture builds the StdPicture, putref assigns it.
    /// No-op (false) when the control has no such property.</summary>
    public bool SetOcxPicture(string propertyName, byte[] imageBytes)
    {
        if (!_ocxCreated)
        {
            // Designer applies stored properties before siting;
            // queue like every other design-time set instead of
            // forcing unsited activation.
            _queue.Add(new QueuedOcxAction("picture",
                propertyName, 0, null, 0, null, Strict: false,
                Blob: imageBytes));
            return true;
        }
        var dispatch = Dispatch;
        if (TryResolveDispId(dispatch, propertyName, out var id) < 0)
            return false;
        var hr = CreateStreamOnHGlobal(IntPtr.Zero, true,
            out var streamObject);
        if (hr < 0 || streamObject is null)
            throw new InvalidOperationException(
                $"{DisplayName()}: cannot create a stream for " +
                "the picture.");
        try
        {
            StreamWrite(streamObject, imageBytes, out _);
            streamObject.Seek(0, 0, out _);
            var iidPicture = new Guid(
                "7BF80980-BF32-101A-8BBB-00AA00300CAB");
            Crumb("OleLoadPicture");
            hr = OleLoadPicture(streamObject, imageBytes.Length,
                false, ref iidPicture, out var picture);
            if (hr < 0 || picture is null)
                throw new InvalidOperationException(
                    $"{DisplayName()}: OleLoadPicture failed " +
                    $"(HRESULT 0x{hr:X8}); the bytes may not be " +
                    "a supported image (bmp/gif/jpg/ico/wmf).");
            try
            {
                SetOcxPropertyRef(propertyName, id, picture, 9);
            }
            finally { Marshal.ReleaseComObject(picture); }
            return true;
        }
        finally
        {
            Marshal.ReleaseComObject(streamObject);
        }
    }

    [DllImport("oleaut32.dll")]
    private static extern int OleLoadPicture(
        [MarshalAs(UnmanagedType.Interface)] IStream stream,
        int size, [MarshalAs(UnmanagedType.Bool)] bool keepOriginal,
        ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out object? picture);

    /// <summary>Read back a Picture property as image bytes
    /// (IPicture::SaveAsFile into a stream — the bytes the
    /// designer stores in the .frx). Null when the control has
    /// no such property or no picture set.</summary>
    /// <summary>Picture capture faulted (AccessViolation) on
    /// this host: never call IPicture.SaveAsFile again — the
    /// entry snapshot fault must not repeat at exit sync or
    /// on every re-entry.</summary>
    private bool _pictureCapturePoisoned;

    public byte[]? GetOcxPictureBytes(string name, int dispid = 0)
    {
        if (_pictureCapturePoisoned) return null;
        object? value;
        try
        {
            value = GetOcxProperty(name, dispid);
        }
        catch (Exception ex) when (ex is InvalidOperationException
                                       or COMException)
        {
            return null;
        }
        if (value is not IPicture picture)
        {
            if (value is not null && Marshal.IsComObject(value))
                Marshal.ReleaseComObject(value);
            return null;
        }
        try
        {
            return PictureBytes(picture, name);
        }
        finally
        {
            if (Marshal.IsComObject(value))
                Marshal.ReleaseComObject(value);
        }
    }

    /// <summary>IPicture -> image bytes with the empty-picture
    /// guard; shared by the Picture property read-back and
    /// property-bag object conversion. Caller owns the
    /// picture RCW.</summary>
    private byte[]? PictureBytes(IPicture picture, string name)
    {
        if (_pictureCapturePoisoned) return null;
        try
        {
            // Empty picture guard: an unset MouseIcon/Picture
            // still returns a non-null StdPicture whose type is
            // PICTYPE_NONE (0) with a zero handle, and some
            // implementations fault inside SaveAsFile on it
            // (F1Book internal-edit entry, ExecutionEngine-
            // Exception, breadcrumb last line
            // IPicture.SaveAsFile('MouseIcon'), 2026-12-15).
            // The declaration itself is correct — flattened
            // IDispatch slots, then get_Handle..get_Attributes
            // in olectl.h order, SaveAsFile(IStream*, BOOL,
            // LONG*) — so check emptiness instead of calling.
            Crumb($"IPicture.GetType('{name}')");
            var hr = picture.GetType(out var pictureType);
            if (hr < 0 || pictureType == 0) return null;
            Crumb($"IPicture.GetHandle('{name}')");
            hr = picture.GetHandle(out var handle);
            if (hr < 0 || handle == IntPtr.Zero) return null;

            hr = CreateStreamOnHGlobal(IntPtr.Zero, true,
                out var streamObject);
            if (hr < 0 || streamObject is null) return null;
            try
            {
                Crumb($"IPicture.SaveAsFile('{name}')");
                hr = picture.SaveAsFile(streamObject, true,
                    out var size);
                if (hr < 0 || size <= 0) return null;
                streamObject.Seek(0, 0, out _);
                return StreamRead(streamObject, size);
            }
            finally
            {
                Marshal.ReleaseComObject(streamObject);
            }
        }
        catch (AccessViolationException ex)
        {
            _pictureCapturePoisoned = true;
            PersistLog(
                $"IPicture capture of '{name}' faulted " +
                "(AccessViolation); picture capture disabled " +
                "for this control: " +
                ex.Message.Split('\n')[0]);
            return null;
        }
    }

    /// <summary>ByRef read-back values after a vendor
    /// save/load call, for the persist log ("" when the
    /// attempt has no ByRef slot). The control may rewrite
    /// e.g. pFileType to the format it actually used;
    /// seeing that in the log distinguishes "filled value
    /// accepted" from "silently coerced".</summary>
    private static string VendorReadBack(
        IReadOnlyList<VendorArg> attempt, object?[] args)
    {
        var parts = new List<string>();
        for (var i = 0; i < attempt.Count && i < args.Length; i++)
        {
            if (!attempt[i].ByRef) continue;
            parts.Add($"arg{i}=" + (args[i] switch
            {
                null => "Nothing",
                bool flag => flag ? "True" : "False",
                string text => "\"" + text + "\"",
                IFormattable number => number.ToString(null,
                    System.Globalization
                        .CultureInfo.InvariantCulture),
                var other => other.ToString()?
                    .Split('\n')[0] ?? "",
            }));
        }
        return parts.Count == 0 ? ""
            : "; ByRef read-back: " + string.Join(", ", parts);
    }

    /// <summary>Capture design-time state through the
    /// control's own save-to-file dispatch method (F1Book
    /// Write, fpSpread SaveToFile — discovered generically
    /// from the type library by VendorStateDiscovery in
    /// Compiler.Core; candidates arrive as data because the
    /// runtime host must not reference the compiler). This
    /// is the only capture that carries cell data for
    /// F1Book: its property bag does not, and every
    /// in-process IPersistStream Save form faults with
    /// uncatchable ExecutionEngineException (2026-12-15).
    /// Each attempt calls the method with a temp file path
    /// (carrying the attempt's extension — F1Book Write
    /// silently writes nothing when the extension does not
    /// match its FileType, 2026-12-16); attempts are only
    /// 1/.vts, 2/.xls, 3/.txt, 4/.txt and capture stops at
    /// the first file produced — further Write calls are
    /// not safe to probe with (Write(<file.vts>, 5) killed
    /// the IDE, 2026-12-16). Workbook pairings come first,
    /// so a text export wins only when neither workbook
    /// format wrote anything. The winning bytes + restore
    /// recipe become
    /// the .frx
    /// OleObjectBlob (OleObjectBlob.WrapVendorState).
    /// Failures are logged per attempt and return null —
    /// never throw into the designer exit path.
    /// Crash blacklist (2026-12-16): a vendor save attempt can
    /// kill the IDE natively (F1Book Write(<file.htm>, 5) on
    /// sheet2 internal-edit exit), and removing that one
    /// attempt per OCX is whack-a-mole. Each attempt therefore
    /// writes a breadcrumb begin marker before the call and a
    /// done marker after it returns or throws managed; a
    /// begin left unmatched in the log means a process died
    /// inside that exact attempt, and it is skipped from then
    /// on (OcxBreadcrumb). The first crash remains possible —
    /// the guarantee is only that it never repeats.</summary>
    public byte[]? TryCaptureVendorState(
        IReadOnlyList<VendorCaptureCandidate> candidates)
    {
        if (candidates.Count == 0) return null;
        // Scan before EnsureOcx so even a capture that ends up
        // skipping everything has read the evidence; the scan
        // itself never throws (empty set on any I/O problem).
        var crashedAttempts =
            OcxBreadcrumb.CrashedVendorSaveAttempts();
        // Identity: the CLSID, the most stable name this host
        // has — same across projects, instances and sessions,
        // unlike the instance Name; OcxTypeName is progid-like
        // but can be empty and is version-flavoured. Display
        // name only as a fallback if no CLSID was supplied.
        var controlIdentity = string.IsNullOrWhiteSpace(_clsid)
            ? DisplayName() : _clsid;
        EnsureOcx();
        // First file produced wins and stops everything:
        // probing further vendor Write values killed the
        // IDE (Write(<file.vts>, 5), 2026-12-16), so no
        // scoring pass may call the control again once a
        // file exists. Attempts are workbook-first.
        (double Score, byte[] Payload, string FileName,
            IReadOnlyList<VendorArg> Attempt,
            VendorCaptureCandidate Candidate)? best = null;
        foreach (var candidate in candidates)
        {
            PersistLog(
                $"vendor capture candidate: " +
                $"{candidate.SaveMethod}/{candidate.LoadMethod} " +
                $"({candidate.SaveAttempts.Count} attempt(s))");
            foreach (var attempt in candidate.SaveAttempts)
            {
                var described = string.Join(", ",
                    attempt.Select(a => a.Describe()));
                if (crashedAttempts.Contains(
                        OcxBreadcrumb.VendorSaveKey(
                            controlIdentity,
                            candidate.SaveMethod, described)))
                {
                    PersistLog(
                        $"vendor {candidate.SaveMethod}" +
                        $"({described}) skipped: this exact " +
                        "attempt killed the IDE in an earlier " +
                        "session (breadcrumb begin with no " +
                        "done); not trying it again");
                    continue;
                }
                var dir = Path.Combine(Path.GetTempPath(),
                    "musevb-ocx-vendor-" +
                    Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(dir);
                    // Base name only: the attempt's FilePath
                    // arg appends its extension (.vts/.xls/
                    // ...) in ToObject. Controls that append
                    // their own extension still work — whatever
                    // file appears is the state, and its name
                    // is stored so restore recreates it exactly.
                    var path = Path.Combine(dir, "state");
                    var args = attempt
                        .Select(a => a.ToObject(path)).ToArray();
                    // ByRef scalar slots (TTF160 pFileType)
                    // need VT_BYREF|VARTYPE hints or the
                    // control sees a by-value variant where
                    // it expects a pointer; args is mutated
                    // in place with the read-back values.
                    var hints = attempt
                        .Select(a => a.DispatchHint).ToArray();
                    Crumb($"vendor {candidate.SaveMethod}" +
                          $"({described})");
                    // Begin marker last before the call, so a
                    // native death inside it leaves exactly
                    // this line unmatched (see blacklist note
                    // on TryCaptureVendorState).
                    OcxBreadcrumb.MarkVendorSaveBegin(
                        controlIdentity, candidate.SaveMethod,
                        described);
                    object? result;
                    try
                    {
                        result = candidate.SaveDispId != 0
                            ? CallMemberByDispId(
                                candidate.SaveDispId, args, hints)
                            : CallMember(candidate.SaveMethod,
                                args, hints);
                    }
                    catch (Exception ex)
                        when (ex is not OutOfMemoryException)
                    {
                        // Managed throw = the process survived
                        // the attempt; close the marker so it
                        // is not blacklisted.
                        OcxBreadcrumb.MarkVendorSaveDone(
                            controlIdentity,
                            candidate.SaveMethod, described);
                        PersistLog(
                            $"vendor {candidate.SaveMethod}" +
                            $"({described}) threw " +
                            $"{ex.GetType().Name}: " +
                            ex.Message.Split('\n')[0]);
                        continue;
                    }
                    OcxBreadcrumb.MarkVendorSaveDone(
                        controlIdentity, candidate.SaveMethod,
                        described);
                    var files = Directory.GetFiles(dir)
                        .Select(f => new FileInfo(f))
                        .Where(f => f.Length > 0)
                        .OrderByDescending(f => f.Length)
                        .ToList();
                    PersistLog(
                        $"vendor {candidate.SaveMethod}" +
                        $"({described}) -> " +
                        $"{result ?? "void"}" +
                        VendorReadBack(attempt, args) +
                        "; files: " +
                        (files.Count == 0
                            ? "none"
                            : string.Join(", ", files.Select(
                                f => $"{f.Name} {f.Length}B"))));
                    if (files.Count == 0) continue;
                    if (result is bool ok && !ok) continue;
                    // The attempt as the control actually
                    // executed it: a ByRef int the control
                    // rewrote (pFileType coerced to the
                    // format it really wrote) is the format
                    // restore must ask for, not the value we
                    // requested (2026-12-16 audit — read-back
                    // was log-only, so a coerced capture
                    // recorded the wrong restore type).
                    var effectiveAttempt = attempt
                        .Select((a, i) =>
                            a.ByRef &&
                            a.Kind == VendorArg.IntKind &&
                            i < args.Length &&
                            args[i] is IConvertible readBack &&
                            args[i] is not bool
                                ? a with
                                {
                                    IntValue =
                                        Convert.ToInt64(readBack),
                                }
                                : a)
                        .ToList();
                    foreach (var file in files)
                    {
                        var payload = File.ReadAllBytes(
                            file.FullName);
                        var score =
                            VendorStateScoring.Score(
                                payload, file.Name);
                        PersistLog(
                            $"vendor {candidate.SaveMethod}" +
                            $"({described}) produced " +
                            $"{file.Name} {payload.Length}B " +
                            $"score {score:0}");
                        if (best is null || score > best.Value.Score)
                            best = (score, payload, file.Name,
                                effectiveAttempt, candidate);
                    }
                    // First file produced: stop. No further
                    // vendor call for scoring or comparison.
                    break;
                }
                catch (Exception ex)
                    when (ex is not OutOfMemoryException)
                {
                    PersistLog(
                        $"vendor capture attempt failed: " +
                        $"{ex.GetType().Name}: " +
                        ex.Message.Split('\n')[0]);
                }
                finally
                {
                    try { Directory.Delete(dir, recursive: true); }
                    catch (Exception ex)
                        when (ex is not OutOfMemoryException)
                    {
                        // Temp cleanup never masks the result.
                    }
                }
            }
            if (best is not null) break;
        }
        if (best is { } winner)
        {
            var blob = OleObjectBlob.WrapVendorState(
                new VendorStateBlob(
                    winner.Candidate.SaveMethod,
                    winner.Candidate.LoadMethod,
                    winner.FileName,
                    VendorRestore.OrderAttempts(
                        winner.Candidate,
                        winner.Attempt, winner.FileName),
                    winner.Payload,
                    winner.Candidate.LoadDispId));
            PersistLog(
                $"vendor capture via " +
                $"{winner.Candidate.SaveMethod} succeeded: " +
                OleObjectBlob.Fingerprint(winner.Payload) +
                $" ({winner.FileName}, score " +
                $"{winner.Score:0}); restore via " +
                winner.Candidate.LoadMethod);
            return blob;
        }
        PersistLog("vendor capture: no candidate produced state");
        return null;
    }

    // ---- sheet-cell dispatch capture (2026-12-16) ------------------
    // F1Book after the vendor rejection: Write/Read has no
    // exact-token FileType constant (guessed Write types
    // killed/hung the IDE), IPersistPropertyBag QI missed
    // on a wrong IID (fixed 2026-12-17), and the isolated
    // Save helper is gated off
    // because its input is incomplete — so nothing captured
    // the cells and internal-edit changes reset on
    // save/close/reopen (the symptom vendor capture had
    // fixed before it was rejected). The cells themselves
    // are ordinary dispatch state: indexed EntryRC/TextRC/
    // NumberRC/FormulaRC properties (Formula One surface),
    // with NumSheets/Sheet/LastRow/LastCol bounding the
    // scan. Capture every non-empty cell; restore replays
    // them. Formatting, objects and print setup are NOT
    // carried — scalar .frm sync covers properties, and
    // vendor/bag/helper capture still win when they run.

    private static int SheetInt(object? value, int fallback = 0)
    {
        try
        {
            return value is IConvertible convertible &&
                   value is not bool
                ? Convert.ToInt32(convertible) : fallback;
        }
        catch (Exception ex) when (ex is FormatException or
                                       OverflowException or
                                       InvalidCastException)
        {
            return fallback;
        }
    }

    // Sheet selection must be verified, never assumed
    // (2026-12-16: sheet1/sheet2 contents swapped on
    // reopen, with sheet-name dialogs). If SetMember
    // ("Sheet", n) does not stick — design-mode refusal,
    // a different index base, a control that clamps —
    // capturing/applying anyway reads/writes the WRONG
    // sheet and the swap looks like an ordering bug.
    private bool SelectSheetVerified(int sheet)
    {
        SetMember("Sheet", sheet);
        return SheetInt(GetMember("Sheet"), -1) == sheet;
    }

    // Current sheet's name without assuming SheetName's
    // index base: the plain (no-index) get answers for
    // the SELECTED sheet on controls that support it;
    // only when that fails/empties do we fall back to
    // the indexed get. Capture previously read
    // SheetName(sheet) blind — if that index is 0-based
    // the stored names shift by one, restore then
    // renames sheet1 to sheet2's name (duplicate-name
    // dialog from the control) and contents appear
    // swapped under their tab names.
    private string CurrentSheetName(int sheet, bool hasSheetName)
    {
        if (!hasSheetName) return "";
        try
        {
            if (GetMember("SheetName") is string plain &&
                plain.Length > 0)
                return plain;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Indexed-only SheetName: fall through.
        }
        try
        {
            return GetMember("SheetName", sheet)
                as string ?? "";
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            PersistLog(
                $"sheet-cell: SheetName({sheet}) read " +
                "failed (" +
                ex.Message.Split('\n')[0] + ")");
            return "";
        }
    }

    // Rename the SELECTED sheet, plain put first (no
    // index-base assumption), indexed put as fallback.
    // Callers skip no-op renames and route through
    // temporary names, so the control never sees a
    // duplicate sheet name — that duplicate is what
    // popped its sheet-name dialog on reopen.
    private bool RenameSelectedSheet(int sheet, string name)
    {
        try
        {
            SetMember("SheetName", name);
            return true;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            try
            {
                SetMember("SheetName",
                    new object?[] { sheet }, name);
                return true;
            }
            catch (Exception ex2)
                when (ex2 is not OutOfMemoryException)
            {
                PersistLog(
                    $"sheet-cell restore: rename sheet " +
                    $"{sheet} to '{name}' refused (" +
                    ex2.Message.Split('\n')[0] + ")");
                return false;
            }
        }
    }

    /// <summary>Capture non-empty sheet cells by dispatch.
    /// Null (logged) when the control has no sheet-cell
    /// surface or the scan fails partway — a partial cell
    /// set must never replace stored state. The live
    /// sheet/cursor are restored afterwards.</summary>
    public SheetCellBlob? TryCaptureSheetCells()
    {
        if (!_ocxCreated || _activationFailed) return null;
        // Surface probe by name only (no invocation): a
        // control without the sheet surface is not an error,
        // capture simply does not apply.
        string[] required =
            { "NumSheets", "Sheet", "LastRow", "LastCol" };
        foreach (var name in required)
            if (!TryGetDispId(name, out _))
            {
                // Silent for non-sheet controls (this runs
                // on every OCX exit); a sheet-like control
                // missing part of the surface is logged.
                if (name != "NumSheets")
                    PersistLog(
                        $"sheet-cell capture: no {name} " +
                        "member; skipped");
                return null;
            }
        var hasEntry = TryGetDispId("EntryRC", out _);
        var hasFormula = TryGetDispId("FormulaRC", out _);
        var hasText = TryGetDispId("TextRC", out _);
        var hasNumber = TryGetDispId("NumberRC", out _);
        if (!hasEntry && !hasFormula && !hasText && !hasNumber)
        {
            PersistLog(
                "sheet-cell capture: no EntryRC/FormulaRC/" +
                "TextRC/NumberRC member; skipped");
            return null;
        }
        var hasSheetName = TryGetDispId("SheetName", out _);
        var originalSheet = 0;
        try
        {
            var numSheets = Math.Clamp(
                SheetInt(GetMember("NumSheets"), 1), 1, 64);
            originalSheet = Math.Clamp(
                SheetInt(GetMember("Sheet"), 1), 1, numSheets);
            Crumb(
                $"sheet-cell capture begin ({numSheets} " +
                $"sheet(s), EntryRC={hasEntry} " +
                $"FormulaRC={hasFormula} TextRC={hasText} " +
                $"NumberRC={hasNumber})");
            var entries = new List<SheetCellEntry>();
            var names = new List<string>();
            long scanned = 0;
            using (OcxBreadcrumb.SuppressMarks())
            {
                for (var sheet = 1; sheet <= numSheets; sheet++)
                {
                    if (!SelectSheetVerified(sheet))
                    {
                        // Reading cells now would label
                        // another sheet's contents as this
                        // sheet's — the swap symptom.
                        // Refuse the whole capture; stored
                        // state stays untouched.
                        PersistLog(
                            "sheet-cell capture: Sheet=" +
                            $"{sheet} did not stick (read " +
                            "back " +
                            $"{SheetInt(GetMember("Sheet"), -1)}" +
                            "); capture refused");
                        return null;
                    }
                    names.Add(CurrentSheetName(
                        sheet, hasSheetName));
                    var lastRow = SheetInt(GetMember("LastRow"));
                    var lastCol = SheetInt(GetMember("LastCol"));
                    // LastRow/LastCol can report the formatted
                    // extent, not the data extent. A scan past
                    // the cap would stall exit for minutes;
                    // refuse rather than capture partially.
                    if (lastRow is < 0 or > 100_000 ||
                        lastCol is < 0 or > 1_024 ||
                        scanned + (long)lastRow * lastCol >
                            250_000)
                    {
                        PersistLog(
                            "sheet-cell capture: sheet " +
                            $"{sheet} extent {lastRow}x" +
                            $"{lastCol} exceeds the scan cap; " +
                            "capture refused (partial cells " +
                            "must not replace stored state)");
                        return null;
                    }
                    for (var row = 1; row <= lastRow; row++)
                    for (var col = 1; col <= lastCol; col++)
                    {
                        scanned++;
                        if (hasEntry)
                        {
                            var entry = GetMember(
                                "EntryRC", row, col) as string;
                            if (!string.IsNullOrEmpty(entry))
                                entries.Add(new SheetCellEntry(
                                    sheet, row, col,
                                    SheetCellEntry.EntryKind,
                                    entry));
                            continue;
                        }
                        var formula = hasFormula
                            ? GetMember("FormulaRC", row, col)
                                as string : null;
                        if (!string.IsNullOrEmpty(formula))
                        {
                            entries.Add(new SheetCellEntry(
                                sheet, row, col,
                                SheetCellEntry.FormulaKind,
                                formula));
                            continue;
                        }
                        var text = hasText
                            ? GetMember("TextRC", row, col)
                                as string : null;
                        if (!string.IsNullOrEmpty(text))
                        {
                            entries.Add(new SheetCellEntry(
                                sheet, row, col,
                                SheetCellEntry.TextKind, text));
                            continue;
                        }
                        if (hasNumber &&
                            GetMember("NumberRC", row, col)
                                is IConvertible number &&
                            number is not bool &&
                            Convert.ToDouble(number) != 0)
                            entries.Add(new SheetCellEntry(
                                sheet, row, col,
                                SheetCellEntry.NumberKind,
                                RealValue:
                                    Convert.ToDouble(number)));
                    }
                }
            }
            Crumb(
                $"sheet-cell capture done ({entries.Count} " +
                $"non-empty cell(s), {scanned} scanned)");
            PersistLog(
                $"sheet-cell capture: {entries.Count} " +
                $"non-empty cell(s) across {numSheets} " +
                $"sheet(s) [{string.Join(", ", names)}], " +
                $"{scanned} scanned");
            return new SheetCellBlob(numSheets, originalSheet,
                names, entries);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            PersistLog(
                "sheet-cell capture failed (" +
                ex.Message.Split('\n')[0] +
                "); stored blob untouched");
            return null;
        }
        finally
        {
            // Capture moved the active sheet; put it back so
            // exit sync/rebuild see the sheet the user left.
            if (originalSheet > 0)
            {
                try
                {
                    using (OcxBreadcrumb.SuppressMarks())
                        SetMember("Sheet", originalSheet);
                }
                catch (Exception ex)
                    when (ex is not OutOfMemoryException)
                {
                    PersistLog(
                        "sheet-cell capture: restoring " +
                        $"Sheet={originalSheet} failed (" +
                        ex.Message.Split('\n')[0] + ")");
                }
            }
        }
    }

    /// <summary>Restore sheet-cell state by dispatch:
    /// grow NumSheets when needed, replay names + cells,
    /// land on the captured active sheet. Per-cell failures
    /// are counted and logged; total failure (no cell
    /// applied) reports through failures like other loads.</summary>
    private bool TryLoadSheetCells(SheetCellBlob state,
        List<string> failures)
    {
        // A sheet OCX in design mode (ambient UserMode=
        // False) refuses cell input — that is exactly why
        // internal edit flips UserMode on entry
        // (2026-12-15). EntryRC puts during designer
        // reopen therefore did not stick even though no
        // exception surfaced. Flip UserMode for the replay
        // only, then restore the design ambient.
        var restoreUserMode = _isDesignerHost &&
                              !_ambientUserMode;
        try
        {
            if (restoreUserMode)
            {
                Crumb("AmbientUserMode=true " +
                      "[sheet-cell restore]");
                AmbientUserMode = true;
            }
            Crumb(
                $"sheet-cell restore begin " +
                $"({state.Entries.Count} cell(s), " +
                $"{state.NumSheets} sheet(s))");
            var applied = 0;
            var failed = 0;
            string? firstFailure = null;
            using (OcxBreadcrumb.SuppressMarks())
            {
                var current = Math.Max(1,
                    SheetInt(GetMember("NumSheets"), 1));
                if (current < state.NumSheets)
                {
                    try
                    {
                        SetMember("NumSheets", state.NumSheets);
                    }
                    catch (Exception ex)
                        when (ex is not OutOfMemoryException)
                    {
                        PersistLog(
                            "sheet-cell restore: NumSheets=" +
                            $"{state.NumSheets} refused (" +
                            ex.Message.Split('\n')[0] +
                            "); applying to existing sheets");
                    }
                }
                // Names, in sheet order, dialog-free:
                // read current names first, skip sheets
                // already correctly named (the pre-handle
                // restore + OnHandleCreated replay runs
                // this twice; a no-op rename must not
                // re-trigger the control's sheet-name
                // dialog), and route real renames through
                // temporary names so a name swap never
                // presents a duplicate to the control.
                var hasSheetName =
                    TryGetDispId("SheetName", out _);
                var sheetCount = Math.Max(state.NumSheets,
                    SheetInt(GetMember("NumSheets"), 1));
                var currentNames = new List<string>();
                for (var i = 1; i <= sheetCount; i++)
                    currentNames.Add(
                        SelectSheetVerified(i)
                            ? CurrentSheetName(i, hasSheetName)
                            : "");
                var renames = new List<(int Sheet, string Name)>();
                for (var i = 0;
                     i < state.SheetNames.Count &&
                     i < sheetCount; i++)
                {
                    var target = state.SheetNames[i];
                    if (target.Length == 0 ||
                        string.Equals(target, currentNames[i],
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    renames.Add((i + 1, target));
                }
                if (renames.Count > 0)
                    PersistLog(
                        "sheet-cell restore: sheets [" +
                        string.Join(", ", currentNames) +
                        "] -> [" +
                        string.Join(", ", state.SheetNames) +
                        "]");
                foreach (var (sheet, _) in renames)
                    if (SelectSheetVerified(sheet))
                        RenameSelectedSheet(sheet,
                            $"MuseVBTemp{sheet}_" +
                            Guid.NewGuid().ToString("N")[..8]);
                foreach (var (sheet, name) in renames)
                    if (SelectSheetVerified(sheet))
                        RenameSelectedSheet(sheet, name);
                var activeSheet = 0;
                // Sheet order, then row/col: entries are
                // captured in that order, sort defensively
                // so a hand-edited/older blob cannot apply
                // sheet2 cells while sheet1 is selected
                // through a stale activeSheet shortcut.
                foreach (var entry in state.Entries
                             .OrderBy(e => e.Sheet)
                             .ThenBy(e => e.Row)
                             .ThenBy(e => e.Col))
                {
                    try
                    {
                        if (entry.Sheet != activeSheet)
                        {
                            if (!SelectSheetVerified(
                                    entry.Sheet))
                                throw new
                                    InvalidOperationException(
                                        "Sheet=" +
                                        $"{entry.Sheet} did not " +
                                        "stick; cells not " +
                                        "applied to the wrong " +
                                        "sheet");
                            activeSheet = entry.Sheet;
                        }
                        var member = entry.Kind switch
                        {
                            SheetCellEntry.FormulaKind =>
                                "FormulaRC",
                            SheetCellEntry.TextKind => "TextRC",
                            SheetCellEntry.NumberKind =>
                                "NumberRC",
                            _ => "EntryRC",
                        };
                        object? value =
                            entry.Kind ==
                                SheetCellEntry.NumberKind
                                ? entry.RealValue
                                : entry.TextValue ?? "";
                        SetMember(member,
                            new object?[] { entry.Row, entry.Col },
                            value);
                        applied++;
                    }
                    catch (Exception ex)
                        when (ex is not OutOfMemoryException)
                    {
                        failed++;
                        firstFailure ??=
                            $"sheet {entry.Sheet} " +
                            $"R{entry.Row}C{entry.Col}: " +
                            ex.Message.Split('\n')[0];
                    }
                }
                try
                {
                    SetMember("Sheet",
                        Math.Clamp(state.ActiveSheet, 1,
                            Math.Max(1, state.NumSheets)));
                }
                catch (Exception ex)
                    when (ex is not OutOfMemoryException)
                {
                    PersistLog(
                        "sheet-cell restore: active Sheet=" +
                        $"{state.ActiveSheet} refused (" +
                        ex.Message.Split('\n')[0] + ")");
                }
            }
            Crumb(
                $"sheet-cell restore done ({applied} " +
                $"applied, {failed} failed)");
            PersistLog(
                $"sheet-cell restore: {applied} cell(s) " +
                $"applied, {failed} failed" +
                (firstFailure is null
                    ? "" : $"; first: {firstFailure}"));
            if (applied == 0 && state.Entries.Count > 0)
            {
                failures.Add(
                    "sheet-cell restore applied no cells (" +
                    (firstFailure ?? "unknown") + ")");
                return false;
            }
            return true;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            failures.Add("sheet-cell restore: " +
                         ex.Message.Split('\n')[0]);
            return false;
        }
        finally
        {
            if (restoreUserMode)
                RestoreDesignAmbientUserMode();
        }
    }

    /// <summary>Restore vendor save-to-file state: write the
    /// payload to a temp file with its captured name and
    /// call the load method with each stored attempt until
    /// one succeeds (no exception, not False).</summary>
    private bool TryLoadVendorState(VendorStateBlob state,
        List<string> failures)
    {
        var dir = Path.Combine(Path.GetTempPath(),
            "musevb-ocx-vendor-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var fileName = Path.GetFileName(state.FileName);
            if (fileName.Length == 0) fileName = "state";
            var path = Path.Combine(dir, fileName);
            File.WriteAllBytes(path, state.Payload);
            foreach (var attempt in state.LoadAttempts)
            {
                var args = attempt
                    .Select(a => a.ToObject(path)).ToArray();
                // ByRef scalar slots (TTF160 Read's
                // pFileType): fill with the attempt value,
                // pass VT_BYREF|VARTYPE, read back after.
                var hints = attempt
                    .Select(a => a.DispatchHint).ToArray();
                var described = string.Join(", ",
                    attempt.Select(a => a.Describe()));
                Crumb($"vendor {state.LoadMethod}({described})");
                try
                {
                    // Exact overload discovery picked, when
                    // the blob carries its DispId (capture
                    // already invoked save by DispId; restore
                    // by name could land on a different
                    // overload). Older blobs: DispId 0, name.
                    var result = state.LoadDispId != 0
                        ? CallMemberByDispId(state.LoadDispId,
                            args, hints)
                        : CallMember(state.LoadMethod,
                            args, hints);
                    PersistLog(
                        $"vendor {state.LoadMethod}" +
                        $"({described}) -> {result ?? "void"}" +
                        VendorReadBack(attempt, args));
                    // A ByRef int read back different from
                    // the requested value means the control
                    // auto-detected/coerced the format (the
                    // 2026-12-16 log: Read type 1, read-back
                    // 3, text loaded into the current sheet).
                    // It may still have loaded correctly, so
                    // do not retry on top of it — but say so
                    // plainly in the log instead of a clean
                    // success line.
                    for (var i = 0; i < attempt.Count &&
                                    i < args.Length; i++)
                        if (attempt[i].ByRef &&
                            attempt[i].Kind ==
                                VendorArg.IntKind &&
                            args[i] is IConvertible readBack &&
                            args[i] is not bool &&
                            Convert.ToInt64(readBack) !=
                                attempt[i].IntValue)
                            PersistLog(
                                $"vendor {state.LoadMethod}: " +
                                $"ByRef arg{i} requested " +
                                $"{attempt[i].IntValue}, " +
                                "control read back " +
                                $"{Convert.ToInt64(readBack)} " +
                                "— format was auto-detected/" +
                                "coerced, verify the restored " +
                                "state (sheets/cells) is whole");
                    if (result is bool ok && !ok)
                    {
                        failures.Add(
                            $"{state.LoadMethod}({described}) " +
                            "returned False");
                        continue;
                    }
                    return true;
                }
                catch (Exception ex)
                    when (ex is not OutOfMemoryException)
                {
                    PersistLog(
                        $"vendor {state.LoadMethod}" +
                        $"({described}) threw " +
                        $"{ex.GetType().Name}: " +
                        ex.Message.Split('\n')[0]);
                    failures.Add(
                        $"{state.LoadMethod}({described}): " +
                        ex.Message.Split('\n')[0]);
                }
            }
            return false;
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
            }
        }
    }

    /// <summary>Capture design-time state through
    /// IPersistPropertyBag when the control has no stream
    /// persistence: the (name, value) pairs it writes. The
    /// designer stores them as a MuseVB property-bag .frx blob
    /// (codegen applies bag entries as typed assignments, so
    /// the state round-trips). Null when unsupported.</summary>
    public IReadOnlyList<(string Name, object? Value)>?
        TrySaveOcxPropertyBag()
    {
        var ocx = EnsureOcx();
        if (_persistPoisoned.Contains("IPersistPropertyBag"))
        {
            PersistLog("IPersistPropertyBag skipped (faulted earlier)");
            return null;
        }
        if (ocx is not IPersistPropertyBag persist)
        {
            PersistLog("IPersistPropertyBag not implemented");
            return null;
        }
        var bag = new CollectingPropertyBag(this);
        int hr;
        Crumb("IPersistPropertyBag.Save(bag, clearDirty=false, " +
            "saveAllProperties=true)");
        try
        {
            hr = persist.Save(bag, false, true);
            Crumb($"IPersistPropertyBag.Save returned {Hr(hr)} " +
                  $"({bag.Entries.Count} entries)");
        }
        catch (AccessViolationException ex)
        {
            _persistPoisoned.Add("IPersistPropertyBag");
            PersistLog(
                "IPersistPropertyBag.Save faulted " +
                "(AccessViolation); interface disabled: " +
                ex.Message.Split('\n')[0]);
            return null;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            PersistLog(
                "IPersistPropertyBag.Save threw " +
                $"{ex.GetType().Name}: " +
                ex.Message.Split('\n')[0]);
            return null;
        }
        PersistLog(
            $"IPersistPropertyBag.Save(saveAllProperties=true) " +
            $"-> {Hr(hr)}; {bag.Entries.Count} entries written" +
            (bag.Entries.Count > 0
                ? ": " + string.Join(", ",
                    bag.Entries.Take(12).Select(e => e.Name)) +
                  (bag.Entries.Count > 12
                      ? $", +{bag.Entries.Count - 12} more" : "")
                : ""));
        if (hr < 0)
        {
            // Diagnostic, not an exception: the designer
            // treats null as "no bag state" and continues.
            PersistLog(
                "IPersistPropertyBag.Save refused; " +
                "no bag state captured");
            return null;
        }
        return ConvertBagEntries(bag.Entries, depth: 0);
    }

    /// <summary>Make bag object values representable without
    /// ever calling the control's stream/storage Save (which
    /// faults uncatchably for F1Book in every in-process
    /// form, OcxState getter included, 2026-12-15):
    /// IPicture -> image bytes (empty-guarded), a nested
    /// IPersistPropertyBag object -> its own entries as a
    /// nested list (BagBytesFromEntries stores it as a
    /// BeginProperty-style block; designer/codegen re-apply
    /// via ApplyOcxNestedBagValue). Anything else passes
    /// through and is named as dropped by the bag writer.
    /// Depth-capped so a self-referencing object cannot
    /// recurse forever.</summary>
    private List<(string Name, object? Value)> ConvertBagEntries(
        IReadOnlyList<(string Name, object? Value)> entries,
        int depth)
    {
        var result = new List<(string, object?)>();
        foreach (var (name, value) in entries)
        {
            var converted = value;
            try
            {
                if (value is IPicture picture)
                    converted = PictureBytes(picture, name);
                else if (depth < 3 &&
                         value is IPersistPropertyBag nested)
                {
                    var nestedBag = new CollectingPropertyBag(this);
                    Crumb($"IPersistPropertyBag.Save nested " +
                          $"('{name}')");
                    var hr = nested.Save(nestedBag, false, true);
                    if (hr >= 0 && nestedBag.Entries.Count > 0)
                    {
                        converted = ConvertBagEntries(
                            nestedBag.Entries, depth + 1);
                        PersistLog(
                            $"bag object '{name}' captured " +
                            $"as nested property bag " +
                            $"({nestedBag.Entries.Count} " +
                            "entries)");
                    }
                }
            }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                PersistLog(
                    $"bag object '{name}' conversion failed: " +
                    ex.Message.Split('\n')[0]);
                converted = value;
            }
            result.Add((name, converted));
        }
        return result;
    }

    /// <summary>Re-apply one nested-bag value captured by
    /// ConvertBagEntries: get the object property, set the
    /// nested scalar on it late-bound, putref it back.
    /// Designer reopen and generated code both call this;
    /// failures are diagnostics, never crashes.</summary>
    public void ApplyOcxNestedBagValue(string objectName,
        string propertyName, object? value)
    {
        try
        {
            if (GetOcxProperty(objectName, 0) is not
                    IDispatch dispatch)
                return;
            try
            {
                if (TryResolveDispId(dispatch, propertyName,
                        out var id) >= 0)
                {
                    var variant = Variant.FromObject(value,
                        0, false, out _);
                    var argsPtr = Marshal.AllocHGlobal(
                        Marshal.SizeOf<Variant>());
                    var namedPtr = Marshal.AllocHGlobal(
                        sizeof(int));
                    try
                    {
                        Marshal.StructureToPtr(variant, argsPtr,
                            fDeleteOld: false);
                        Marshal.WriteInt32(namedPtr,
                            DispIdPropertyPut);
                        var parameters = new DispParams
                        {
                            Args = argsPtr,
                            NamedArgs = namedPtr,
                            ArgCount = 1,
                            NamedArgCount = 1,
                        };
                        var result = new Variant();
                        var exception = new ExcepInfo();
                        dispatch.Invoke(id, Guid.Empty, 0,
                            (ushort)DispatchFlags.PropertyPut,
                            ref parameters, ref result,
                            ref exception, out _);
                        Variant.Clear(ref result);
                        FreeExcepInfo(ref exception);
                    }
                    finally
                    {
                        var stored =
                            Marshal.PtrToStructure<Variant>(
                                argsPtr);
                        Variant.Clear(ref stored);
                        Marshal.FreeHGlobal(argsPtr);
                        Marshal.FreeHGlobal(namedPtr);
                    }
                }
            }
            finally
            {
                if (Marshal.IsComObject(dispatch))
                    Marshal.ReleaseComObject(dispatch);
            }
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            ReportDiagnostic(
                $"ActiveX: {DisplayName()} nested bag " +
                $"{objectName}.{propertyName} not applied: " +
                ex.Message.Split('\n')[0]);
        }
    }

    [ComImport]
    [Guid("7BF80980-BF32-101A-8BBB-00AA00300CAB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPicture
    {
        // IPicture derives from IDispatch (olectl.h): the four
        // IDispatch slots come first, REDECLARED here.
        // [ComImport] does NOT interact with managed interface
        // inheritance (Microsoft .NET COM interop docs): writing
        // `IPicture : IDispatch` with InterfaceIsIUnknown leaves
        // GetHandle at slot 3, so SaveAsFile landed on
        // SelectPicture's slot (stream pointer as hDCIn) — a
        // native crash whenever a Picture property was non-null.
        // Base-interface methods must be duplicated in
        // declaration order; only SaveAsFile is called.
        [PreserveSig] int GetTypeInfoCount(out int count);
        [PreserveSig] int GetTypeInfo(int index, int lcid,
            out IntPtr typeInfo);
        [PreserveSig] int GetIDsOfNames(
            [MarshalAs(UnmanagedType.LPStruct)] Guid iid,
            IntPtr names, int count, int lcid, IntPtr dispIds);
        [PreserveSig] int Invoke(int dispId,
            [MarshalAs(UnmanagedType.LPStruct)] Guid iid, int lcid,
            ushort flags, ref DispParams parameters,
            ref Variant result, ref ExcepInfo exception,
            out uint argError);
        [PreserveSig] int GetHandle(out IntPtr handle);
        [PreserveSig] int GetHPal(out IntPtr palette);
        [PreserveSig] int GetType(out short type);
        [PreserveSig] int GetWidth(out int width);
        [PreserveSig] int GetHeight(out int height);
        [PreserveSig] int Render(IntPtr dc, int x, int y,
            int cx, int cy, int xSrc, int ySrc, int cxSrc,
            int cySrc, IntPtr rect);
        [PreserveSig] int SetHPal(IntPtr palette);
        [PreserveSig] int GetCurDC(out IntPtr dc);
        [PreserveSig] int SelectPicture(IntPtr dcIn,
            out IntPtr dcOut, out IntPtr bitmap);
        [PreserveSig] int GetKeepOriginalFormat(
            [MarshalAs(UnmanagedType.Bool)] out bool keep);
        [PreserveSig] int SetKeepOriginalFormat(
            [MarshalAs(UnmanagedType.Bool)] bool keep);
        [PreserveSig] int PictureChanged();
        [PreserveSig] int SaveAsFile(
            [MarshalAs(UnmanagedType.Interface)] IStream stream,
            [MarshalAs(UnmanagedType.Bool)] bool saveMemCopy,
            out int size);
        [PreserveSig] int GetAttributes(out int attributes);
    }

    [ComImport]
    [Guid("37D84F60-42CB-11CE-8135-00AA004BB851")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    // IID_IPersistPropertyBag (ocidl.h). The previous value
    // 2240B3B0-91F9-11CE-9E35-00AA004BB851 is not this
    // interface, so every QI missed and F1Book/fpSpread
    // reported "IPersistPropertyBag not implemented" while
    // VB6 loads their _0.._N / SpreadDesigner state through
    // exactly this interface (2026-12-17 calendar project).
    // IPersistPropertyBag derives from IPersist: GetClassID is
    // the first vtable slot after IUnknown, REDECLARED here —
    // [ComImport] ignores managed inheritance, so
    // `: IPersist` alone left InitNew at GetClassID's slot and
    // Save actually invoked Load (the property-bag fallback
    // never worked; see IPersistStream below).
    private interface IPersistPropertyBag
    {
        [PreserveSig] int GetClassID(out Guid clsid);
        [PreserveSig] int InitNew();
        // errorLog is typed IErrorLog, not object: marshaling
        // a managed sink as UnmanagedType.Interface object
        // hands the control an IUnknown CCW and relies on it
        // QueryInterface-ing back to IErrorLog; the typed
        // parameter passes the IErrorLog pointer directly.
        [PreserveSig] int Load(
            [MarshalAs(UnmanagedType.Interface)]
            IPropertyBag propertyBag,
            [MarshalAs(UnmanagedType.Interface)]
            IErrorLog? errorLog);
        [PreserveSig] int Save(
            [MarshalAs(UnmanagedType.Interface)]
            IPropertyBag propertyBag,
            [MarshalAs(UnmanagedType.Bool)] bool clearDirty,
            [MarshalAs(UnmanagedType.Bool)] bool saveAllProperties);
    }

    [ComImport]
    [Guid("55272A00-42CB-11CE-8135-00AA004BB851")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    // IID_IPropertyBag (ocidl.h). The VARIANT parameters are
    // bare IntPtr, NEVER `ref object` with
    // MarshalAs(UnmanagedType.Struct): IPropertyBag::Read is
    // [in,out] where on entry ONLY pVar->vt is valid (the
    // type the control wants); the payload union is
    // uninitialized or a zeroed VariantInit. The runtime
    // marshaler for ref object converts the incoming
    // VARIANT to a CLR object and VariantClears it on the
    // way back — with vt=VT_BSTR/VT_DISPATCH/VT_ARRAY and a
    // garbage payload pointer that frees a wild pointer:
    // heap corruption 0xc0000374, IDE died opening the
    // 2021 calendar project (2026-12-17). Write is [in]
    // only; ref object likewise rewrites (and clears) the
    // caller's VARIANT, which the caller then VariantClears
    // again. Both directions are therefore manual:
    // FillBagVariant overwrites the whole 16-byte VARIANT
    // without touching the incoming payload (ownership of
    // the new BSTR/SAFEARRAY/interface reference passes to
    // the caller, who VariantClears it), and
    // ReadBagVariant copies the caller's VARIANT out
    // without clearing it (caller keeps ownership).
    private interface IPropertyBag
    {
        [PreserveSig] int Read(
            [MarshalAs(UnmanagedType.LPWStr)] string propertyName,
            IntPtr value,
            IntPtr errorLog);
        [PreserveSig] int Write(
            [MarshalAs(UnmanagedType.LPWStr)] string propertyName,
            IntPtr value);
    }

    /// <summary>Marker for a VB6 object-form .frx payload
    /// (CLSID + size + stream data) whose class could not be
    /// reconstructed (e.g. fpSpread SpreadDesigner payload
    /// GUID {F6F07540-42EC-11CE-8135-00AA004BB851} is not a
    /// registered coclass on the test PC, REGDB_E_CLASSNOTREG
    /// 2026-12-17 — that GUID is the payload header, not
    /// StdFont, whose CLSID 0BE35203-... is registered by
    /// oleaut32). Serving the raw bytes as a SAFEARRAY to a
    /// control that asked for VT_DISPATCH would hand it a
    /// SAFEARRAY pointer to call through as an IDispatch
    /// vtable; FillBagVariant therefore answers
    /// DISP_E_TYPEMISMATCH for object/empty requests and
    /// only serves the bytes to an explicit array request.</summary>
    private sealed class UnreconstructedBagObject(byte[] bytes)
    {
        public byte[] Bytes { get; } = bytes;
    }

    /// <summary>Fill a caller VARIANT (IPropertyBag::Read
    /// [in,out]) with a resolved bag value, honoring the
    /// requested vt in the first word and never reading or
    /// clearing the incoming payload (see IPropertyBag).
    /// Returns DISP_E_TYPEMISMATCH, leaving the VARIANT
    /// untouched, when the stored value cannot honestly be
    /// the requested type — a wrong-typed pointer payload
    /// (SAFEARRAY served as VT_DISPATCH, a CCW for a string
    /// served as an object) is how a control ends up
    /// calling through a bogus vtable.</summary>
    private static int FillBagVariant(IntPtr pVar,
        object? resolved, out ushort requested)
    {
        requested = 0;
        if (pVar == IntPtr.Zero)
            return unchecked((int)0x80004003); // E_POINTER
        requested = (ushort)Marshal.ReadInt16(pVar);
        if (!TryMakeBagVariant(resolved, requested,
                out var variant))
            return unchecked((int)0x80020005);
        // DISP_E_TYPEMISMATCH above; success overwrites all
        // 16 bytes, ownership passes to the caller.
        Marshal.StructureToPtr(variant, pVar,
            fDeleteOld: false);
        return 0;
    }

    private static bool TryMakeBagVariant(object? resolved,
        ushort requested, out Variant variant)
    {
        variant = default;
        const ushort vtEmpty = 0, vtNull = 1, vtVariant = 12,
            vtDispatch = 9, vtUnknown = 13, vtBstr = 8,
            vtArray = 0x2000, vtByRef = 0x4000;
        if ((requested & vtByRef) != 0) return false;
        if (resolved is UnreconstructedBagObject unbuilt)
        {
            // Only an explicit byte-array request may have
            // the raw payload; object/empty/variant requests
            // get a clean type mismatch, not a SAFEARRAY
            // masquerading as the object VB6 would serve.
            if (requested != (vtArray | 17)) return false;
            variant = Variant.FromObject(unbuilt.Bytes,
                requested, false, out _);
            return true;
        }
        if (requested is vtEmpty or vtVariant)
        {
            variant = Variant.FromObject(resolved, 0, false,
                out _);
            return true;
        }
        if ((requested & vtArray) != 0)
        {
            if (resolved is not Array array) return false;
            var element = requested & ~vtArray;
            var elementOk = array switch
            {
                byte[] => element is 17 or vtVariant,
                string[] => element is vtBstr or vtVariant,
                int[] => element is 3 or 22 or vtVariant,
                short[] => element is 2 or vtVariant,
                double[] => element is 5 or vtVariant,
                object[] => element is vtVariant,
                _ => element is vtVariant,
            };
            if (!elementOk) return false;
            variant = Variant.FromObject(array, requested,
                false, out _);
            return true;
        }
        if (requested is vtDispatch or vtUnknown)
        {
            // Only a real COM object (StdFont, a reconstructed
            // bag object, a live dispatch) or null may be
            // served as an interface pointer; primitives,
            // strings and arrays would become CCWs the
            // control does not expect.
            if (resolved is not null &&
                (resolved is string or Array or VbAxFontInfo ||
                 resolved.GetType().IsPrimitive ||
                 resolved is decimal or DateTime))
                return false;
            variant = Variant.FromObject(resolved, requested,
                false, out _);
            return true;
        }
        if (resolved is Array or VbAxFontInfo) return false;
        if (resolved is not null &&
            Marshal.IsComObject(resolved))
            return false; // dispatch object, scalar requested
        switch (requested)
        {
            case vtBstr:
            case 2 or 3 or 4 or 5 or 6 or 7 or 10 or 11 or
                 14 or 17 or 18 or 19 or 20 or 21 or 22 or 23:
                variant = Variant.FromObject(resolved,
                    requested, false, out _);
                // FromObject normalizes VT_INT->VT_I4 and
                // VT_UINT->VT_UI4; restore the requested tag
                // (identical payload layout).
                if (requested is 22 or 23)
                    variant.VarType = requested;
                return true;
            case 16: // VT_I1, no FromObject hint case
                variant = new Variant
                {
                    VarType = 16,
                    ByteValue = unchecked((byte)
                        VbAxConvert.ToInt32(resolved)),
                };
                return true;
            case vtNull:
                variant = new Variant { VarType = vtNull };
                return true;
            default:
                return false;
        }
    }

    /// <summary>Copy a caller-owned VARIANT out
    /// (IPropertyBag::Write [in]) without clearing or
    /// modifying it: BSTR/SAFEARRAY payloads are copied,
    /// interface payloads come back as an RCW holding its
    /// own reference. The caller VariantClears its copy.</summary>
    private static object? ReadBagVariant(IntPtr pVar)
    {
        if (pVar == IntPtr.Zero) return null;
        var variant = Marshal.PtrToStructure<Variant>(pVar);
        return variant.ToObject();
    }

    /// <summary>IPropertyBag sink for IPersistPropertyBag.Save:
    /// collects every (name, VARIANT) the control writes. Read
    /// answers from the same store (controls probe defaults).</summary>
    [ComVisible(true)]
    private sealed class CollectingPropertyBag(VbAxHost? host)
        : IPropertyBag
    {
        public List<(string Name, object? Value)> Entries { get; } =
            new();

        public int Read(string propertyName, IntPtr value,
            IntPtr errorLog)
        {
            foreach (var (name, stored) in Entries)
                if (name.Equals(propertyName,
                        StringComparison.OrdinalIgnoreCase))
                    return FillBagVariant(value, stored,
                        out _);
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        public int Write(string propertyName, IntPtr value)
        {
            var vt = value == IntPtr.Zero
                ? 0 : (ushort)Marshal.ReadInt16(value);
            host?.Crumb(
                $"IPropertyBag.Write('{propertyName}', " +
                $"vt=0x{vt:X4})");
            Entries.RemoveAll(e => e.Name.Equals(propertyName,
                StringComparison.OrdinalIgnoreCase));
            Entries.Add((propertyName, ReadBagVariant(value)));
            return 0;
        }
    }

    [ComImport]
    [Guid("3127CA40-446E-11CE-8135-00AA004BB851")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    // IID_IErrorLog (ocidl.h); IUnknown base only, no
    // managed inheritance to flatten.
    private interface IErrorLog
    {
        [PreserveSig] int AddError(
            [MarshalAs(UnmanagedType.LPWStr)] string propertyName,
            IntPtr excepInfo);
    }

    /// <summary>IErrorLog sink for IPersistPropertyBag.Load:
    /// collects the property names the control reports as
    /// failed, so the load log names them. The EXCEPINFO
    /// pointer is never dereferenced (its BSTR fields are
    /// caller-owned; the property name is the evidence).</summary>
    [ComVisible(true)]
    private sealed class CollectingErrorLog : IErrorLog
    {
        public List<string> Errors { get; } = new();

        public int AddError(string propertyName,
            IntPtr excepInfo)
        {
            if (!Errors.Contains(propertyName,
                    StringComparer.OrdinalIgnoreCase))
                Errors.Add(propertyName);
            return 0;
        }
    }

    /// <summary>IPropertyBag source for
    /// IPersistPropertyBag.Load: serves the .frm property
    /// set the designer/codegen collected. Read records
    /// served/missed names for the honest load log; a miss
    /// answers E_INVALIDARG (the control then uses its
    /// default, as with a VB6 bag that lacks the entry),
    /// and a stored value that cannot be the requested
    /// VARTYPE answers DISP_E_TYPEMISMATCH (recorded as a
    /// missed read naming the requested vt). Values serve
    /// by requested type: string VT_BSTR, int VT_I4,
    /// double VT_R8, bool VT_BOOL, byte[]
    /// VT_ARRAY|VT_UI1 — except the VB6 object form
    /// (GUID + DWORD size + stream data, e.g. fpSpread
    /// SpreadDesigner payload), reconstructed as a dispatch
    /// object when its class is creatable, and
    /// VbAxFontInfo, served as StdFont.</summary>
    [ComVisible(true)]
    private sealed class ServingPropertyBag : IPropertyBag
    {
        private readonly (string Name, object? Value)[] _entries;
        private readonly VbAxHost _host;
        private readonly Dictionary<string, object?> _resolved =
            new(StringComparer.OrdinalIgnoreCase);

        public ServingPropertyBag(
            (string Name, object? Value)[] entries,
            VbAxHost host)
        {
            _entries = entries;
            _host = host;
        }

        public List<string> ServedReads { get; } = new();
        public List<string> MissedReads { get; } = new();

        public int Read(string propertyName, IntPtr value,
            IntPtr errorLog)
        {
            var requested = value == IntPtr.Zero
                ? (ushort)0
                : (ushort)Marshal.ReadInt16(value);
            _host.Crumb(
                $"IPropertyBag.Read('{propertyName}', " +
                $"requested vt=0x{requested:X4})");
            foreach (var (name, stored) in _entries)
                if (name.Equals(propertyName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (!_resolved.TryGetValue(name,
                            out var resolved))
                        _resolved[name] = resolved =
                            _host.ResolveBagValue(name, stored);
                    var hr = FillBagVariant(value, resolved,
                        out _);
                    if (hr >= 0)
                    {
                        if (!ServedReads.Contains(name,
                                StringComparer
                                    .OrdinalIgnoreCase))
                            ServedReads.Add(name);
                    }
                    else
                        MissedReads.Add(
                            $"{name} (vt=0x{requested:X4} " +
                            $"-> {Hr(hr)})");
                    return hr;
                }
            if (!MissedReads.Contains(propertyName,
                    StringComparer.OrdinalIgnoreCase))
                MissedReads.Add(propertyName);
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        public int Write(string propertyName, IntPtr value)
        {
            // A control should not Write during Load; accept
            // a copy and serve it back on a later Read. The
            // caller's VARIANT stays caller-owned.
            _resolved[propertyName] = ReadBagVariant(value);
            return 0;
        }
    }

    /// <summary>Resolve one collected bag entry to the CLR
    /// value whose VARIANT form the control expects:
    /// VbAxFontInfo -> StdFont dispatch; byte[] in VB6
    /// object form (CLSID GUID + DWORD data size + stream
    /// data) -> reconstructed object (create + persist
    /// Load); when reconstruction fails the payload is
    /// wrapped in UnreconstructedBagObject so it is never
    /// served as a SAFEARRAY where an object was asked
    /// for. Everything else passes through.</summary>
    private object? ResolveBagValue(string name, object? value)
    {
        if (value is VbAxFontInfo font)
        {
            try { return CreateStdFont(font); }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                PersistLog(
                    $"property bag '{name}': StdFont " +
                    "creation failed: " +
                    ex.Message.Split('\n')[0]);
                return null;
            }
        }
        if (value is byte[] { Length: >= 20 } bytes)
        {
            var clsid = new Guid(bytes.AsSpan(0, 16));
            var dataSize = BitConverter.ToInt32(bytes, 16);
            if (clsid != Guid.Empty &&
                dataSize == bytes.Length - 20)
            {
                var reconstructed = TryReconstructBagObject(
                    name, clsid, bytes[20..]);
                if (reconstructed is not null)
                    return reconstructed;
                return new UnreconstructedBagObject(bytes);
            }
        }
        return value;
    }

    private object? TryReconstructBagObject(string name,
        Guid clsid, byte[] data)
    {
        object? instance = null;
        try
        {
            var type = Type.GetTypeFromCLSID(clsid);
            if (type is null ||
                Activator.CreateInstance(type) is not { } created)
            {
                PersistLog(
                    $"property bag '{name}': object form " +
                    $"CLSID {clsid:B} not creatable; serving " +
                    "object state not served (DISP_E_TYPEMISMATCH " +
                    "unless a byte array is requested)");
                return null;
            }
            instance = created;
            if (instance is IPersistStreamInit or IPersistStream)
            {
                var hr = LoadStreamCandidate(instance, data);
                PersistLog(
                    $"property bag '{name}': object form " +
                    $"CLSID {clsid:B}, stream load " +
                    $"{data.Length} bytes -> {Hr(hr)}" +
                    (hr >= 0
                        ? "; serving dispatch object"
                        : "; object state not served"));
                if (hr < 0)
                {
                    Marshal.ReleaseComObject(instance);
                    return null;
                }
            }
            else
                PersistLog(
                    $"property bag '{name}': object form " +
                    $"CLSID {clsid:B} has no persist stream; " +
                    "serving dispatch object as created");
            return instance;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            PersistLog(
                $"property bag '{name}': object " +
                $"reconstruction failed ({ex.GetType().Name}: " +
                ex.Message.Split('\n')[0] +
                "); object state not served");
            if (instance is not null &&
                Marshal.IsComObject(instance))
                Marshal.ReleaseComObject(instance);
            return null;
        }
    }

    /// <summary>Create a StdFont dispatch object from
    /// BeginProperty Font values (property-bag Font entry
    /// and SetOcxFontProperty share this).</summary>
    private object CreateStdFont(VbAxFontInfo info)
    {
        var stdFontType = Type.GetTypeFromCLSID(
            new Guid("0BE35203-8F91-11CE-9DE3-00AA004BB851"));
        if (stdFontType is null ||
            Activator.CreateInstance(stdFontType) is not { } font)
            throw new InvalidOperationException(
                $"{DisplayName()}: cannot create StdFont for " +
                "the design-time Font property.");
        var fontDispatch = (IDispatch)font;
        SetDispatchProperty(fontDispatch, "Name", info.Name,
            VtBstr);
        SetDispatchProperty(fontDispatch, "Size", info.Size, 5);
        SetDispatchProperty(fontDispatch, "Bold", info.Bold, 11);
        SetDispatchProperty(fontDispatch, "Italic",
            info.Italic, 11);
        SetDispatchProperty(fontDispatch, "Underline",
            info.Underline, 11);
        SetDispatchProperty(fontDispatch, "Strikethrough",
            info.Strikethrough, 11);
        if (info.Weight != 0)
            SetDispatchProperty(fontDispatch, "Weight",
                info.Weight, 3);
        if (info.Charset != 0)
            SetDispatchProperty(fontDispatch, "Charset",
                info.Charset, 2);
        return font;
    }

    /// <summary>Read back the OCX Font property as StdFont values;
    /// null when the control has no Font property.</summary>
    public VbAxFontInfo? GetOcxFont() => GetOcxFont("Font", 0);

    /// <summary>Read back any Font-typed property (HeaderFont,
    /// TitleFont, ...) as StdFont values by name/dispid.</summary>
    public VbAxFontInfo? GetOcxFont(string name, int dispid)
    {
        object? font;
        try
        {
            font = GetOcxProperty(name, dispid);
        }
        catch (Exception ex) when (ex is InvalidOperationException
                                       or COMException)
        {
            return null;
        }
        if (font is not IDispatch dispatch) return null;
        object? Get(string name)
        {
            if (TryResolveDispId(dispatch, name, out var id) < 0)
                return null;
            return InvokeDispatchCore(dispatch, "StdFont", name,
                id, DispatchFlags.PropertyGet,
                Array.Empty<object?>(), null);
        }
        return new VbAxFontInfo(
            VbAxConvert.ToStringValue(Get("Name")),
            VbAxConvert.ToDouble(Get("Size")),
            VbAxConvert.ToBoolean(Get("Bold")),
            VbAxConvert.ToBoolean(Get("Italic")),
            VbAxConvert.ToBoolean(Get("Underline")),
            VbAxConvert.ToBoolean(Get("Strikethrough")),
            VbAxConvert.ToInt32(Get("Weight")),
            VbAxConvert.ToInt32(Get("Charset")));
    }

    /// <summary>Apply a VB6 BeginProperty Font block: create a
    /// StdFont, set its properties late-bound, and put it into the
    /// control's Font property. No-op when the control has no Font
    /// property.</summary>
    public void SetOcxFont(string name, double size, bool bold,
        bool italic, bool underline, bool strikethrough) =>
        SetOcxFontProperty("Font", name, size, bold, italic,
            underline, strikethrough);

    /// <summary>Apply a BeginProperty Font block to any
    /// Font-typed property (HeaderFont, TitleFont, ...).</summary>
    public void SetOcxFontProperty(string propertyName, string name,
        double size, bool bold, bool italic, bool underline,
        bool strikethrough)
    {
        if (!_ocxCreated)
        {
            _queue.Add(new QueuedOcxAction("font", propertyName,
                0, null, 0, null, Strict: false,
                Font: (name, size, bold, italic, underline,
                       strikethrough)));
            return;
        }
        var dispatch = Dispatch;
        if (TryResolveDispId(dispatch, propertyName, out var id) < 0)
            return;
        var font = CreateStdFont(new VbAxFontInfo(
            name, size, bold, italic, underline, strikethrough));
        try
        {
            SetOcxPropertyRef(propertyName, id, font, 9);
        }
        finally
        {
            Marshal.ReleaseComObject(font);
        }
    }

    private void SetDispatchProperty(IDispatch dispatch, string name,
        object value, int vtHint)
    {
        if (TryResolveDispId(dispatch, name, out var id) < 0)
            return;
        var variant = Variant.FromObject(value, vtHint, false, out _);
        var argsPtr = Marshal.AllocHGlobal(Marshal.SizeOf<Variant>());
        var namedPtr = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.StructureToPtr(variant, argsPtr, fDeleteOld: false);
            Marshal.WriteInt32(namedPtr, DispIdPropertyPut);
            var parameters = new DispParams
            {
                Args = argsPtr,
                NamedArgs = namedPtr,
                ArgCount = 1,
                NamedArgCount = 1,
            };
            var result = new Variant();
            var exception = new ExcepInfo();
            dispatch.Invoke(id, Guid.Empty, 0,
                (ushort)DispatchFlags.PropertyPut, ref parameters,
                ref result, ref exception, out _);
            Variant.Clear(ref result);
            FreeExcepInfo(ref exception);
        }
        finally
        {
            var stored = Marshal.PtrToStructure<Variant>(argsPtr);
            Variant.Clear(ref stored);
            Marshal.FreeHGlobal(argsPtr);
            Marshal.FreeHGlobal(namedPtr);
        }
    }

    // ---- event sink --------------------------------------------------------

    /// <summary>Typed-event dispatch point for generated wrappers.
    /// Return the (possibly ByRef-modified) argument array, or null
    /// when the dispid was not handled.</summary>
    protected virtual object?[]? OnOcxEvent(int dispid, object?[] args) =>
        null;

    internal object?[]? RaiseOcxEvent(int dispid, object?[] args)
    {
        var handled = OnOcxEvent(dispid, args);
        OcxEventReceived?.Invoke(dispid, args);
        return handled;
    }

    protected override void CreateSink()
    {
        base.CreateSink();
        AttachSink();
    }

    protected override void DetachSink()
    {
        DetachPropertyNotify();
        DetachAdviseSink();
        DetachEventSink();
        base.DetachSink();
    }

    private void AttachSink()
    {
        if (_sinkAttached) return;
        object? ocx;
        try { ocx = GetOcx(); }
        catch { return; } // creation failure surfaces via EnsureOcx
        if (ocx is not IConnectionPointContainer container) return;
        // Advise EVERY event connection point, not just the
        // default source interface: controls with secondary
        // source interfaces fire those events too, and VB6 sinks
        // the default one — advising all exposes strictly more,
        // dispatched by dispid. EXCEPT IPropertyNotifySink: it
        // is not a dispinterface, and AxEventSink answers every
        // IID with IDispatch, so advising it here would hand the
        // control an IDispatch vtable to call OnChanged(dispid)
        // through (slot 3 = GetTypeInfoCount writing through a
        // dispid-as-pointer). That point gets our real
        // PropertyNotifySink in AttachPropertyNotify instead.
        var points = EnumConnectionPoints(container)
            .Where(point =>
            {
                var isNotify = point.GetConnectionInterface(
                        out var iid) >= 0 &&
                    iid == typeof(IPropertyNotifySink).GUID;
                if (isNotify) Marshal.ReleaseComObject(point);
                return !isNotify;
            })
            .ToList();
        if (points.Count == 0 && _eventInterfaceId is not null &&
            Guid.TryParse(_eventInterfaceId, out var eventIid) &&
            container.FindConnectionPoint(ref eventIid,
                out var found) >= 0 && found is not null)
            points.Add(found);
        if (points.Count == 0) return;
        _sink = new AxEventSink(RaiseOcxEvent, DisplayName);
        var sinkPtr = Marshal.GetComInterfaceForObject(_sink,
            typeof(IDispatch));
        try
        {
            foreach (var point in points)
            {
                if (point.Advise(sinkPtr, out var cookie) >= 0)
                    _connections.Add((point, cookie));
                else
                    Marshal.ReleaseComObject(point);
            }
        }
        finally
        {
            Marshal.Release(sinkPtr);
        }
        _sinkAttached = _connections.Count > 0;
        if (!_sinkAttached) _sink = null;
    }

    private void DetachEventSink()
    {
        if (!_sinkAttached) return;
        _sinkAttached = false;
        foreach (var (point, cookie) in _connections)
        {
            try { point.Unadvise(cookie); }
            catch (COMException) { /* control already gone */ }
            Marshal.ReleaseComObject(point);
        }
        _connections.Clear();
        _sink = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DetachPropertyNotify();
            DetachAdviseSink();
            DetachEventSink();
            if (_ambientParent is not null)
                SubscribeAmbientParent(_ambientParent,
                    subscribe: false);
            _ambientParent = null;
        }
        // Placeholder state: Control.Dispose only — AxHost
        // disposal drives OLE transitions on a control that
        // never activated.
        if (_activationFailed) PlainDispose(this, disposing);
        else base.Dispose(disposing);
    }

    // ---- COM interop ---------------------------------------------------------

    [Flags]
    internal enum DispatchFlags : ushort
    {
        Method = 1,
        PropertyGet = 2,
        PropertyPut = 4,
        PropertyPutRef = 8,
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DispParams
    {
        public IntPtr Args;
        public IntPtr NamedArgs;
        public uint ArgCount;
        public uint NamedArgCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ExcepInfo
    {
        public ushort Code;
        public ushort Reserved;
        public IntPtr SourcePtr;
        public IntPtr DescriptionPtr;
        public IntPtr HelpFilePtr;
        public uint HelpContext;
        public IntPtr ReservedPtr;
        public IntPtr DeferredFillIn;
        public int SCode;
    }

    /// <summary>VARIANT (16 bytes): vt + reserved + 8-byte union.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    internal struct Variant
    {
        public const int ByRefFlag = 0x4000;
        public const int ArrayFlag = 0x2000;

        /// <summary>A generated non-control wrapper (VbComObject)
        /// or host passed where the OCX expects the object itself:
        /// hand over the underlying COM object.</summary>
        internal static object UnwrapDispatch(object value) =>
            value is VbComObject com ? com.DispatchObject : value;

        private static Variant DecimalVariant(decimal number) =>
            NativeVariant(number);

        /// <summary>CLR object -> native VARIANT via the runtime
        /// marshaler (SAFEARRAYs, VT_DECIMAL). Payload ownership
        /// moves to the returned variant (VariantClear frees).</summary>
        internal static Variant NativeVariant(object value)
        {
            var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<Variant>());
            try
            {
                Marshal.StructureToPtr(new Variant(), ptr,
                    fDeleteOld: false);
                Marshal.GetNativeVariantForObject(value, ptr);
                return Marshal.PtrToStructure<Variant>(ptr);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        [FieldOffset(0)] public ushort VarType;
        [FieldOffset(8)] public short ShortValue;
        [FieldOffset(8)] public int LongValue;
        [FieldOffset(8)] public long Int64Value;
        [FieldOffset(8)] public float SingleValue;
        [FieldOffset(8)] public double DoubleValue;
        [FieldOffset(8)] public byte ByteValue;
        [FieldOffset(8)] public IntPtr Pointer;

        public static Variant FromObject(object? value, int vtHint,
            bool byRef, out IntPtr byRefInner)
        {
            byRefInner = IntPtr.Zero;
            var baseHint = vtHint & ~ByRefFlag;
            var variant = FromObjectCore(value, baseHint);
            if (!byRef) return variant;
            // VT_BYREF|VT_x points at data of type x itself:
            // a short for VT_I2, a BSTR slot for VT_BSTR, a
            // SAFEARRAY slot for VT_ARRAY|elem — a whole
            // VARIANT only for VT_BYREF|VT_VARIANT. The old
            // shape (pointer to a VARIANT struct for every
            // type) made a ByRef Integer parameter read the
            // inner vt field (2) as its value, so F1Book
            // Read's pFileType could never receive the
            // filled attempt value (2026-12-16).
            var effective = EffectiveByRefType(baseHint, variant);
            byRefInner = ComBuffers.AllocZeroed(
                Marshal.SizeOf<Variant>());
            WriteByRefPayload(byRefInner, effective, variant);
            return new Variant
            {
                VarType = (ushort)(effective | ByRefFlag),
                Pointer = byRefInner,
            };
        }

        /// <summary>Base VARTYPE of a ByRef slot: VT_VARIANT
        /// when the parameter is Variant-typed (or the value
        /// is Empty/Null with no typed hint), else the
        /// coerced variant's own type (array flag included).</summary>
        private static ushort EffectiveByRefType(
            int baseHint, Variant variant) =>
            baseHint == 12 ||
            (baseHint == 0 && variant.VarType is 0 or 1)
                ? (ushort)12
                : variant.VarType;

        /// <summary>Write a coerced variant's payload into
        /// ByRef storage in pointed-to form (value at
        /// offset 0, not the VARIANT union offset).</summary>
        private static void WriteByRefPayload(
            IntPtr storage, ushort effective, Variant variant)
        {
            if (effective == 12)
            {
                Marshal.StructureToPtr(variant, storage,
                    fDeleteOld: false);
                return;
            }
            if (effective == 14)
            {
                // DECIMAL*: same 16 bytes as the VT_DECIMAL
                // variant except the leading vt word is
                // DECIMAL.wReserved (0); scale/sign/Hi32/
                // Lo64 already sit at the same offsets.
                Marshal.StructureToPtr(variant, storage,
                    fDeleteOld: false);
                Marshal.WriteInt16(storage, 0);
                return;
            }
            if (IsPointerPayload(effective))
            {
                Marshal.WriteIntPtr(storage, variant.Pointer);
                return;
            }
            switch (effective)
            {
                case 17: // VT_UI1
                    Marshal.WriteByte(storage, variant.ByteValue);
                    break;
                case 2 or 11 or 18: // VT_I2/VT_BOOL/VT_UI2
                    Marshal.WriteInt16(storage,
                        variant.ShortValue);
                    break;
                case 4: // VT_R4
                    Marshal.WriteInt32(storage,
                        BitConverter.SingleToInt32Bits(
                            variant.SingleValue));
                    break;
                case 5 or 7: // VT_R8/VT_DATE
                    Marshal.WriteInt64(storage,
                        BitConverter.DoubleToInt64Bits(
                            variant.DoubleValue));
                    break;
                case 6 or 20 or 21: // VT_CY/VT_I8/VT_UI8
                    Marshal.WriteInt64(storage,
                        variant.Int64Value);
                    break;
                default: // VT_I4/VT_INT/VT_UINT/VT_UI4/VT_ERROR
                    Marshal.WriteInt32(storage,
                        variant.LongValue);
                    break;
            }
        }

        private static bool IsPointerPayload(ushort effective) =>
            (effective & ArrayFlag) != 0 ||
            effective is 8 or 9 or 13; // BSTR/DISPATCH/UNKNOWN

        /// <summary>Read pointed-to ByRef data back as a CLR
        /// value (the inverse of WriteByRefPayload).</summary>
        internal static object? ReadByRefValue(
            IntPtr storage, ushort effective)
        {
            if (storage == IntPtr.Zero) return null;
            if (effective == 12)
                return Marshal.PtrToStructure<Variant>(storage)
                    .ToObject();
            var variant = new Variant { VarType = effective };
            if (effective == 14)
            {
                variant = Marshal.PtrToStructure<Variant>(storage);
                variant.VarType = 14;
                return variant.ToObject();
            }
            if (IsPointerPayload(effective))
            {
                variant.Pointer = Marshal.ReadIntPtr(storage);
                return variant.ToObject();
            }
            switch (effective)
            {
                case 17:
                    variant.ByteValue = Marshal.ReadByte(storage);
                    break;
                case 2 or 11 or 18:
                    variant.ShortValue =
                        Marshal.ReadInt16(storage);
                    break;
                case 4:
                    variant.SingleValue =
                        BitConverter.Int32BitsToSingle(
                            Marshal.ReadInt32(storage));
                    break;
                case 5 or 7:
                    variant.DoubleValue =
                        BitConverter.Int64BitsToDouble(
                            Marshal.ReadInt64(storage));
                    break;
                case 6 or 20 or 21:
                    variant.Int64Value =
                        Marshal.ReadInt64(storage);
                    break;
                default:
                    variant.LongValue =
                        Marshal.ReadInt32(storage);
                    break;
            }
            return variant.ToObject();
        }

        /// <summary>Free pointed-to ByRef payload (BSTR/
        /// SAFEARRAY/interface/VARIANT) and null its slot so
        /// a second clear is a no-op. Scalar payloads own
        /// nothing. Only the payload slot itself is touched:
        /// foreign storage (event sink) may be exactly one
        /// short wide.</summary>
        internal static void ClearByRefValue(
            IntPtr storage, ushort effective)
        {
            if (storage == IntPtr.Zero) return;
            if (effective == 12)
            {
                var inner =
                    Marshal.PtrToStructure<Variant>(storage);
                Clear(ref inner);
                Marshal.StructureToPtr(new Variant(), storage,
                    fDeleteOld: false);
            }
            else if (IsPointerPayload(effective))
            {
                var variant = new Variant
                {
                    VarType = effective,
                    Pointer = Marshal.ReadIntPtr(storage),
                };
                Clear(ref variant);
                Marshal.WriteIntPtr(storage, IntPtr.Zero);
            }
        }

        /// <summary>Replace pointed-to ByRef data with a new
        /// value (event-sink write-back: handler-modified
        /// Cancel etc.). Frees the old payload first, per
        /// [in,out] ownership.</summary>
        internal static void ReplaceByRefValue(
            IntPtr storage, ushort effective, object? value)
        {
            if (storage == IntPtr.Zero) return;
            ClearByRefValue(storage, effective);
            // Array slots keep their VT_ARRAY hint so the
            // replacement marshals as a SAFEARRAY.
            var variant = FromObjectCore(value, effective);
            WriteByRefPayload(storage,
                EffectiveByRefType(effective, variant), variant);
        }

        private static Variant FromObjectCore(object? value, int vtHint)
        {
            // Omitted optional argument: VT_ERROR with
            // DISP_E_PARAMNOTFOUND, exactly Type.Missing.
            if (VbAxMissing.IsMissing(value))
                return new Variant
                {
                    VarType = 10, // VT_ERROR
                    LongValue = unchecked((int)0x80020004),
                };
            // SAFEARRAY slot (hint carries VT_ARRAY) or any CLR
            // array value: Marshal builds the SAFEARRAY with the
            // element VARTYPE from the array type; VariantClear
            // frees it. A null array is an empty SAFEARRAY, not
            // VT_NULL (controls index it).
            if ((vtHint & ArrayFlag) != 0 || value is Array)
            {
                var array = value as Array ??
                    Array.Empty<object>();
                return NativeVariant(array);
            }
            if (value is Enum enumValue)
                value = Convert.ToInt32(enumValue,
                    System.Globalization.CultureInfo.InvariantCulture);
            // Coerce to the type-library VARTYPE when known: many
            // controls check the VARIANT type strictly.
            switch (vtHint)
            {
                case 2: return new Variant { VarType = 2,
                    ShortValue = (short)VbAxConvert.ToInt32(value) };
                case 3 or 22: return new Variant { VarType = 3,
                    LongValue = VbAxConvert.ToInt32(value) };
                case 4: return new Variant { VarType = 4,
                    SingleValue = (float)VbAxConvert.ToDouble(value) };
                case 5: return new Variant { VarType = 5,
                    DoubleValue = VbAxConvert.ToDouble(value) };
                case 6: return new Variant { VarType = 6,
                    Int64Value = (long)Math.Round(
                        VbAxConvert.ToDecimal(value) * 10000m) };
                case 7: return new Variant { VarType = 7,
                    DoubleValue = VbAxConvert.ToDateTime(value)
                        .ToOADate() };
                case 8: return new Variant { VarType = 8,
                    Pointer = Marshal.StringToBSTR(
                        VbAxConvert.ToStringValue(value)) };
                case 11: return new Variant { VarType = 11,
                    ShortValue = VbAxConvert.ToBoolean(value)
                        ? (short)-1 : (short)0 };
                case 17: return new Variant { VarType = 17,
                    ByteValue = (byte)VbAxConvert.ToInt32(value) };
                case 18: return new Variant { VarType = 18,
                    ShortValue = (short)VbAxConvert.ToInt32(value) };
                case 19 or 23: return new Variant { VarType = 19,
                    LongValue = VbAxConvert.ToInt32(value) };
                case 20: return new Variant { VarType = 20,
                    Int64Value = VbAxConvert.ToInt64(value) };
                case 21: return new Variant { VarType = 21,
                    Int64Value = VbAxConvert.ToInt64(value) };
                case 9 or 13:
                    return value is null
                        ? new Variant { VarType = (ushort)vtHint }
                        : new Variant { VarType = (ushort)vtHint,
                            Pointer = vtHint == 9
                                ? Marshal.GetIDispatchForObject(
                                    UnwrapDispatch(value))
                                : Marshal.GetIUnknownForObject(
                                    UnwrapDispatch(value)) };
                case 10: // VT_ERROR
                    return new Variant { VarType = 10,
                        LongValue = VbAxConvert.ToInt32(value) };
                case 12: // VT_VARIANT: keep the value's own type
                    break;
                case 14: // VT_DECIMAL (16-byte inline layout)
                    return NativeVariant(
                        VbAxConvert.ToDecimal(value));
            }
            return value switch
            {
                null => new Variant { VarType = 1 }, // VT_NULL
                DBNull => new Variant { VarType = 1 },
                MuseVB.VB.VBEmpty => new Variant { VarType = 0 },
                bool flag => new Variant { VarType = 11,
                    ShortValue = flag ? (short)-1 : (short)0 },
                short number => new Variant { VarType = 2,
                    ShortValue = number },
                int number => new Variant { VarType = 3,
                    LongValue = number },
                long number => new Variant { VarType = 20,
                    Int64Value = number },
                float number => new Variant { VarType = 4,
                    SingleValue = number },
                double number => new Variant { VarType = 5,
                    DoubleValue = number },
                decimal number => new Variant { VarType = 6,
                    Int64Value = (long)Math.Round(number * 10000m) },
                DateTime date => new Variant { VarType = 7,
                    DoubleValue = date.ToOADate() },
                string text => new Variant { VarType = 8,
                    Pointer = Marshal.StringToBSTR(text) },
                byte number => new Variant { VarType = 17,
                    ByteValue = number },
                ushort number => new Variant { VarType = 18,
                    ShortValue = unchecked((short)number) },
                uint number => new Variant { VarType = 19,
                    LongValue = unchecked((int)number) },
                ulong number => new Variant { VarType = 21,
                    Int64Value = unchecked((long)number) },
                char ch => new Variant { VarType = 8,
                    Pointer = Marshal.StringToBSTR(ch.ToString()) },
                _ => new Variant { VarType = 9,
                    Pointer = Marshal.GetIDispatchForObject(
                        UnwrapDispatch(value)) },
            };
        }

        public object? ToObject()
        {
            if ((VarType & ByRefFlag) != 0)
                return ReadByRefValue(Pointer,
                    (ushort)(VarType & ~ByRefFlag));
            if ((VarType & ArrayFlag) != 0)
            {
                // SAFEARRAY -> CLR array (typed by element VARTYPE,
                // object[] for VT_VARIANT). Copy through unmanaged
                // memory; ownership stays with this variant
                // (VariantClear frees the SAFEARRAY).
                if (Pointer == IntPtr.Zero) return Array.Empty<object>();
                var copy = this;
                var ptr = Marshal.AllocHGlobal(
                    Marshal.SizeOf<Variant>());
                try
                {
                    Marshal.StructureToPtr(copy, ptr,
                        fDeleteOld: false);
                    return Marshal.GetObjectForNativeVariant(ptr);
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }
            return VarType switch
            {
                0 => MuseVB.VB.Empty,
                1 => null,
                2 => (int)ShortValue,
                3 or 22 => LongValue,
                4 => (double)SingleValue,
                5 => DoubleValue,
                6 => Int64Value / 10000m,
                7 => VbAxConvert.ToDateTime(DoubleValue),
                8 => Pointer == IntPtr.Zero
                    ? "" : Marshal.PtrToStringBSTR(Pointer) ?? "",
                9 or 13 => Pointer == IntPtr.Zero
                    ? null
                    : Marshal.GetObjectForIUnknown(Pointer),
                11 => ShortValue != 0,
                17 => (int)ByteValue,
                18 => (int)(ushort)ShortValue,
                19 or 23 => LongValue,
                20 or 21 => Int64Value,
                12 => Pointer == IntPtr.Zero
                    ? null
                    : Marshal.PtrToStructure<Variant>(Pointer)
                        .ToObject(),
                10 => LongValue, // VT_ERROR code
                14 => DecimalFromVariant(),
                _ => null,
            };
        }

        private object DecimalFromVariant()
        {
            var copy = this;
            var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<Variant>());
            try
            {
                Marshal.StructureToPtr(copy, ptr, fDeleteOld: false);
                return Marshal.GetObjectForNativeVariant(ptr) ?? 0m;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        public static void Clear(ref Variant variant)
        {
            // VariantClear frees BSTR/interface/array payloads; the
            // ByRef outer variant owns nothing (caller frees inner).
            if ((variant.VarType & ByRefFlag) == 0)
                VariantClear(ref variant);
            variant = new Variant();
        }

        [DllImport("oleaut32.dll")]
        private static extern int VariantClear(ref Variant variant);
    }

    [ComImport]
    [Guid("00020400-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDispatch
    {
        [PreserveSig] int GetTypeInfoCount(out int count);
        [PreserveSig] int GetTypeInfo(int index, int lcid,
            out IntPtr typeInfo);
        // rgNames is LPOLESTR* and rgDispId is DISPID*: caller-
        // allocated C arrays, NOT SAFEARRAYs. Array parameters
        // here ([Out] int[] especially) route through
        // MngdSafeArrayMarshaler and crash the process with
        // Internal CLR error 0x80131506 (Farpoint fpSpread in the
        // x86 IDE designer, 2026-12-13). Bare IntPtr buffers via
        // ComBuffers only; see TryResolveDispId.
        [PreserveSig] int GetIDsOfNames(
            [MarshalAs(UnmanagedType.LPStruct)] Guid iid,
            IntPtr names, int count, int lcid, IntPtr dispIds);
        [PreserveSig] int Invoke(int dispId,
            [MarshalAs(UnmanagedType.LPStruct)] Guid iid, int lcid,
            ushort flags, ref DispParams parameters,
            ref Variant result, ref ExcepInfo exception,
            out uint argError);
    }

    [ComImport]
    [Guid("B196B284-BAB4-101A-B69C-00AA00341D07")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IConnectionPointContainer
    {
        [PreserveSig] int EnumConnectionPoints(
            [MarshalAs(UnmanagedType.Interface)]
            out IEnumConnectionPoints? enumerator);
        [PreserveSig] int FindConnectionPoint(ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)]
            out IConnectionPoint? point);
    }

    [ComImport]
    [Guid("B196B286-BAB4-101A-B69C-00AA00341D07")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IConnectionPoint
    {
        [PreserveSig] int GetConnectionInterface(out Guid iid);
        [PreserveSig] int GetConnectionPointContainer(
            [MarshalAs(UnmanagedType.Interface)]
            out IConnectionPointContainer? container);
        [PreserveSig] int Advise(IntPtr sink, out int cookie);
        [PreserveSig] int Unadvise(int cookie);
        [PreserveSig] int EnumConnections(out IntPtr enumerator);
    }

    [ComImport]
    [Guid("B196B285-BAB4-101A-B69C-00AA00341D07")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumConnectionPoints
    {
        // rgp is IConnectionPoint**: caller-allocated C array of
        // interface pointers, not a SAFEARRAY (see GetIDsOfNames).
        [PreserveSig] int Next(int count, IntPtr points,
            out int fetched);
        [PreserveSig] int Skip(int count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(
            [MarshalAs(UnmanagedType.Interface)]
            out IEnumConnectionPoints? clone);
    }

    [ComImport]
    // IID_IPersist. (Was 0000010A — that is IPersistStorage;
    // the shifted GUIDs below made `ocx is IPersistStorage`
    // actually QueryInterface IPersistFile, so IsDirty() called
    // IPersistFile::Load with a storage pointer as the filename
    // and the process died natively on internal-edit entry,
    // 2026-12-14. IdeCheck pins every COM IID now.)
    [Guid("0000010C-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPersist
    {
        [PreserveSig] int GetClassID(out Guid clsid);
    }

    [ComImport]
    [Guid("00000109-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPersistStream
    {
        // GetClassID REDECLARED (see below): [ComImport] does
        // not interact with managed interface inheritance, so
        // `IPersistStream : IPersist` put IsDirty at
        // GetClassID's slot, Load at IsDirty's, and Save at
        // Load's — Save(stream, false) actually called
        // Load(empty stream): MSACAL.Calendar faulted with
        // AccessViolationException and fpSpread refused with
        // E_FAIL, both on internal-edit entry (2026-12-15
        // breadcrumb, stream-first included). Every
        // IPersist-derived interface below duplicates
        // GetClassID as its first method; IdeCheck pins the
        // flattened order and forbids ComImport bases.
        [PreserveSig] int GetClassID(out Guid clsid);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load(
            [MarshalAs(UnmanagedType.Interface)] IStream stream);
        [PreserveSig] int Save(
            [MarshalAs(UnmanagedType.Interface)] IStream stream,
            [MarshalAs(UnmanagedType.Bool)] bool clearDirty);
        [PreserveSig] int GetSizeMax(out long size);
    }

    [ComImport]
    [Guid("7FD52380-4E07-101B-AE2D-08002B2EC713")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPersistStreamInit
    {
        [PreserveSig] int GetClassID(out Guid clsid);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load(
            [MarshalAs(UnmanagedType.Interface)] IStream stream);
        [PreserveSig] int Save(
            [MarshalAs(UnmanagedType.Interface)] IStream stream,
            [MarshalAs(UnmanagedType.Bool)] bool clearDirty);
        [PreserveSig] int GetSizeMax(out long size);
        [PreserveSig] int InitNew();
    }

    [ComImport]
    [Guid("0000010A-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPersistStorage
    {
        [PreserveSig] int GetClassID(out Guid clsid);
        [PreserveSig] int InitNew(
            [MarshalAs(UnmanagedType.Interface)] IStorage storage);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load(
            [MarshalAs(UnmanagedType.Interface)] IStorage storage);
        [PreserveSig] int Save(
            [MarshalAs(UnmanagedType.Interface)] IStorage storage,
            [MarshalAs(UnmanagedType.Bool)] bool sameAsLoad);
        [PreserveSig] int SaveCompleted(
            [MarshalAs(UnmanagedType.Interface)] IStorage? storage);
        [PreserveSig] int HandsOffStorage();
    }

    [ComImport]
    [Guid("0000000B-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    // IStorage (only Commit is called; full vtable declared so
    // the slot is right). Pointer parameters only — no arrays.
    internal interface IStorage
    {
        [PreserveSig] int CreateStream(IntPtr name, uint mode,
            uint reserved1, uint reserved2, out IntPtr stream);
        [PreserveSig] int OpenStream(IntPtr name, IntPtr reserved1,
            uint mode, uint reserved2, out IntPtr stream);
        [PreserveSig] int CreateStorage(IntPtr name, uint mode,
            uint reserved1, uint reserved2, out IntPtr storage);
        [PreserveSig] int OpenStorage(IntPtr name,
            IntPtr priority, uint mode, IntPtr exclude,
            uint reserved, out IntPtr storage);
        [PreserveSig] int CopyTo(uint count, IntPtr exclude,
            IntPtr excludeStorage, IntPtr destination);
        [PreserveSig] int MoveElementTo(IntPtr name,
            IntPtr destination, IntPtr newName, uint flags);
        [PreserveSig] int Commit(uint flags);
        [PreserveSig] int Revert();
        [PreserveSig] int EnumElements(uint reserved1,
            IntPtr reserved2, uint reserved3, out IntPtr enumerator);
        [PreserveSig] int DestroyElement(IntPtr name);
        [PreserveSig] int RenameElement(IntPtr oldName,
            IntPtr newName);
        [PreserveSig] int SetElementTimes(IntPtr name,
            IntPtr created, IntPtr accessed, IntPtr modified);
        [PreserveSig] int SetClass(ref Guid clsid);
        [PreserveSig] int SetStateBits(uint bits, uint mask);
        [PreserveSig] int Stat(IntPtr stat, uint flags);
    }

    [ComImport]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPersistFile
    {
        [PreserveSig] int GetClassID(out Guid clsid);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load(
            [MarshalAs(UnmanagedType.LPWStr)] string path,
            uint mode);
        [PreserveSig] int Save(
            [MarshalAs(UnmanagedType.LPWStr)] string? path,
            [MarshalAs(UnmanagedType.Bool)] bool remember);
        [PreserveSig] int SaveCompleted(
            [MarshalAs(UnmanagedType.LPWStr)] string? path);
        [PreserveSig] int GetCurFile(out IntPtr path);
    }

    [ComImport]
    [Guid("0000000C-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IStream
    {
        // pv is void*: caller-allocated byte buffer, not a
        // SAFEARRAY (see GetIDsOfNames).
        [PreserveSig] int Read(IntPtr buffer, int count,
            ref int read);
        [PreserveSig] int Write(IntPtr buffer, int count,
            ref int written);
        [PreserveSig] int Seek(long offset, int origin,
            out long newPosition);
        [PreserveSig] int SetSize(long size);
        [PreserveSig] int CopyTo(
            [MarshalAs(UnmanagedType.Interface)] IStream destination,
            long count, IntPtr read, IntPtr written);
        [PreserveSig] int Commit(int flags);
        [PreserveSig] int Revert();
        [PreserveSig] int LockRegion(long offset, long count, int type);
        [PreserveSig] int UnlockRegion(long offset, long count,
            int type);
        [PreserveSig] int Stat(IntPtr stat, int flags);
        [PreserveSig] int Clone(
            [MarshalAs(UnmanagedType.Interface)] out IStream? clone);
    }

    [DllImport("ole32.dll")]
    private static extern int CreateStreamOnHGlobal(IntPtr global,
        [MarshalAs(UnmanagedType.Bool)] bool deleteOnRelease,
        [MarshalAs(UnmanagedType.Interface)] out IStream? stream);

    // Raw-pointer forms for the persist-stream capture: the
    // managed RCW-cast + Interface-marshaling form of
    // IPersistStreamInit.Save faulted with
    // ExecutionEngineException inside the control
    // (2026-12-15, after the vtable flattening — IsDirty on
    // the same interface returned fine, so the slot order
    // was right and the fault was in what Save received or
    // how it was reached). AxHost itself never calls Save
    // through a managed interface: GetOcxState uses
    // OleSaveToStream with raw interface pointers. Do the
    // same: QueryInterface the persist pointer ourselves,
    // create the stream as a raw pointer, and let ole32
    // drive GetClassID + WriteClassStm + Save(clearDirty:
    // TRUE). No RCW identity, no Interface marshaling, no
    // BOOL marshaling anywhere on the path.
    [DllImport("ole32.dll", EntryPoint = "CreateStreamOnHGlobal")]
    private static extern int CreateStreamOnHGlobalRaw(
        IntPtr global,
        [MarshalAs(UnmanagedType.Bool)] bool deleteOnRelease,
        out IntPtr stream);

    [DllImport("ole32.dll")]
    private static extern int OleSaveToStream(
        IntPtr persistStream, IntPtr stream);

    [DllImport("ole32.dll")]
    private static extern int GetHGlobalFromStream(
        IntPtr stream, out IntPtr global);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr global);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr global);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalSize(IntPtr global);

    /// <summary>Generic dispinterface event sink. The control asks
    /// for its event interface IID; ICustomQueryInterface answers
    /// with IDispatch, so events arrive as IDispatch::Invoke(dispid)
    /// — the same shape VB6's sink has, without a generated sink
    /// class per control.</summary>
    [ComVisible(true)]
    internal sealed class AxEventSink : IDispatch, ICustomQueryInterface
    {
        private readonly Func<int, object?[], object?[]?> _raise;
        private readonly Func<string> _displayName;

        public AxEventSink(Func<int, object?[], object?[]?> raise,
            Func<string> displayName)
        {
            _raise = raise;
            _displayName = displayName;
        }

        public CustomQueryInterfaceResult GetInterface(
            ref Guid iid, out IntPtr ppv)
        {
            // Answer every IID (the event interface included) with
            // IDispatch; IUnknown/IDispatch themselves go through
            // the normal CCW path.
            if (iid == typeof(IDispatch).GUID ||
                iid == Guid.Empty)
            {
                ppv = IntPtr.Zero;
                return CustomQueryInterfaceResult.NotHandled;
            }
            ppv = Marshal.GetComInterfaceForObject(this,
                typeof(IDispatch));
            return CustomQueryInterfaceResult.Handled;
        }

        int IDispatch.GetTypeInfoCount(out int count)
        {
            count = 0;
            return 0;
        }

        int IDispatch.GetTypeInfo(int index, int lcid,
            out IntPtr typeInfo)
        {
            typeInfo = IntPtr.Zero;
            return unchecked((int)0x80004001); // E_NOTIMPL
        }

        int IDispatch.GetIDsOfNames(Guid iid, IntPtr names,
            int count, int lcid, IntPtr dispIds) =>
            unchecked((int)0x80020006); // DISP_E_UNKNOWNNAME

        int IDispatch.Invoke(int dispId, Guid iid, int lcid,
            ushort flags, ref DispParams parameters,
            ref Variant result, ref ExcepInfo exception,
            out uint argError)
        {
            argError = 0xFFFFFFFF;
            var count = (int)parameters.ArgCount;
            var args = new object?[count];
            var variants = new Variant[count];
            for (var i = 0; i < count; i++)
            {
                // rgvarg is reverse order; present in VB6 order.
                variants[i] = Marshal.PtrToStructure<Variant>(
                    parameters.Args +
                    (count - 1 - i) * Marshal.SizeOf<Variant>());
                args[i] = variants[i].ToObject();
            }
            object?[]? modified;
            try
            {
                modified = _raise(dispId, args);
            }
            catch (Exception ex)
            {
                // An exception in a VB6 event handler must not unwind
                // into the OCX; report it as a dispatch exception.
                exception.Code = 1001;
                exception.SourcePtr = Marshal.StringToBSTR(
                    _displayName());
                exception.DescriptionPtr = Marshal.StringToBSTR(
                    ex.Message);
                return unchecked((int)0x80020009); // DISP_E_EXCEPTION
            }
            if (modified is not null)
            {
                for (var i = 0; i < count && i < modified.Length; i++)
                {
                    var variant = variants[i];
                    if ((variant.VarType & Variant.ByRefFlag) == 0 ||
                        variant.Pointer == IntPtr.Zero)
                        continue;
                    // Pointed-to data in its own type's form
                    // (short for VT_BYREF|VT_I2 Cancel, whole
                    // VARIANT only for VT_BYREF|VT_VARIANT).
                    Variant.ReplaceByRefValue(variant.Pointer,
                        (ushort)(variant.VarType &
                                 ~Variant.ByRefFlag),
                        modified[i]);
                }
            }
            result = new Variant { VarType = 0 };
            return 0;
        }
    }
}

/// <summary>Invoke kind for VbAxHost.InvokeMember /
/// VbComObject.InvokeMember (DISPATCH_* flags).</summary>
public enum VbAxInvokeKind
{
    Method,
    PropertyGet,
    PropertyPut,
    PropertyPutRef,
}

/// <summary>IEnumVARIANT adapter for VB6 For Each over an OCX
/// collection (_NewEnum, DISPID -4).</summary>
public static class VbAxEnumerator
{
    [ComImport]
    [Guid("00020404-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumVariant
    {
        // rgVar is VARIANT*: caller-allocated C array, not a
        // SAFEARRAY (see VbAxHost IDispatch.GetIDsOfNames).
        [PreserveSig] int Next(uint count, IntPtr items,
            out uint fetched);
        [PreserveSig] int Skip(uint count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(
            [MarshalAs(UnmanagedType.Interface)]
            out IEnumVariant? clone);
    }

    /// <summary>Wrap a _NewEnum result (IEnumVARIANT dispatch, a
    /// CLR enumerable, or a SAFEARRAY) as an IEnumerator.</summary>
    public static System.Collections.IEnumerator FromObject(
        object? value, string displayName)
    {
        switch (value)
        {
            case null:
                throw new InvalidOperationException(
                    $"{displayName} is not enumerable " +
                    "(_NewEnum returned Nothing).");
            case System.Collections.IEnumerable enumerable:
                return enumerable.GetEnumerator();
            case System.Collections.IEnumerator enumerator:
                return enumerator;
        }
        // COM object: QueryInterface for IEnumVARIANT through the
        // RCW (Marshal.GetTypedObjectForIUnknown does the QI).
        var unknown = Marshal.GetIUnknownForObject(value);
        try
        {
            var typed = Marshal.GetTypedObjectForIUnknown(unknown,
                typeof(IEnumVariant));
            if (typed is IEnumVariant enumVariant)
                return new Enumerator(enumVariant);
        }
        catch (COMException) { /* fall through to clear error */ }
        finally { Marshal.Release(unknown); }
        throw new InvalidOperationException(
            $"{displayName} is not enumerable (_NewEnum result " +
            "does not implement IEnumVARIANT).");
    }

    private sealed class Enumerator : System.Collections.IEnumerator
    {
        private readonly IEnumVariant _enum;
        public Enumerator(IEnumVariant enumVariant) =>
            _enum = enumVariant;
        public object? Current { get; private set; }

        public bool MoveNext()
        {
            var buffer = ComBuffers.AllocZeroed(
                Marshal.SizeOf<VbAxHost.Variant>());
            try
            {
                var hr = _enum.Next(1, buffer, out var fetched);
                if (hr != 0 || fetched == 0)
                {
                    Current = null;
                    return false;
                }
                var item = Marshal.PtrToStructure<VbAxHost.Variant>(
                    buffer);
                Current = item.ToObject();
                VbAxHost.Variant.Clear(ref item);
                return true;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public void Reset()
        {
            _enum.Reset();
            Current = null;
        }
    }
}

/// <summary>Base for generated wrappers over non-control coclasses
/// (helper objects: Dim x As New Lib.Class). Late-bound IDispatch
/// over a COM object created by CLSID — or wrapping an existing
/// dispatch handed back by another member — with the same member
/// API as VbAxHost and event sinking on every connection point.
/// Generated subclasses add the typed facade; this base is also
/// directly usable for fully late-bound access.</summary>
public class VbComObject : IDisposable
{
    private object? _dispatchObject;
    private VbAxHost.AxEventSink? _sink;
    private readonly List<(VbAxHost.IConnectionPoint Point,
        int Cookie)> _connections = new();
    private bool _disposed;

    /// <summary>Create by CLSID ("{...}"). Creation is lazy:
    /// first member access creates, so a missing/wrong-bitness
    /// server fails with a clear message at use, like VB6.</summary>
    public VbComObject(string clsid, string typeName = "",
        string? eventInterfaceId = null)
        : this(clsid, typeName, eventInterfaceId, null, 0) { }

    public VbComObject(string clsid, string typeName,
        string? eventInterfaceId, string? ocxFilePath,
        int ocxExpectedBitnessBits)
    {
        Clsid = clsid;
        TypeName = typeName;
        EventInterfaceId = eventInterfaceId;
        OcxFilePath = ocxFilePath ?? "";
        OcxExpectedBitnessBits = ocxExpectedBitnessBits;
    }

    /// <summary>Wrap an existing COM dispatch object (returned by
    /// another member). Takes ownership of the reference.</summary>
    public VbComObject(object dispatchObject, string typeName = "",
        string? eventInterfaceId = null)
    {
        _dispatchObject = dispatchObject;
        Clsid = "";
        TypeName = typeName;
        EventInterfaceId = eventInterfaceId;
        AttachEvents();
    }

    public string Clsid { get; }
    public string TypeName { get; }
    public string? EventInterfaceId { get; }
    public string OcxFilePath { get; set; } = "";
    public int OcxExpectedBitnessBits { get; set; }

    /// <summary>Generic event notification (dispid + boxed args);
    /// generated wrappers override OnComEvent for typed events.</summary>
    public event Action<int, object?[]>? ComEventReceived;

    protected virtual object?[]? OnComEvent(int dispid,
        object?[] args) => null;

    internal object?[]? RaiseComEvent(int dispid, object?[] args)
    {
        var handled = OnComEvent(dispid, args);
        ComEventReceived?.Invoke(dispid, args);
        return handled;
    }

    private string DisplayName() =>
        TypeName.Length > 0 ? TypeName : "COM object " + Clsid;

    /// <summary>The underlying COM object, created on demand.
    /// Throws InvalidOperationException naming the CLSID and the
    /// likely cause (not registered / wrong bitness).</summary>
    public object DispatchObject
    {
        get
        {
            if (_dispatchObject is not null) return _dispatchObject;
            object? created = null;
            try
            {
                if (Guid.TryParse(Clsid, out var clsid))
                {
                    var type = Type.GetTypeFromCLSID(clsid);
                    if (type is not null)
                        created = Activator.CreateInstance(type);
                }
                else if (Type.GetTypeFromProgID(Clsid) is { } progType)
                {
                    created = Activator.CreateInstance(progType);
                }
            }
            catch (Exception ex) when (ex is COMException or
                System.Reflection.TargetInvocationException)
            {
                throw CreationFailure(ex);
            }
            _dispatchObject = created ?? throw CreationFailure(null);
            AttachEvents();
            return _dispatchObject;
        }
    }

    private InvalidOperationException CreationFailure(
        Exception? inner) =>
        new(AxActivation.ComposeCreationFailure(
                DisplayName(), Clsid, PeBitness.CurrentProcess,
                Clsid.Length > 0
                    ? VbAxHost.RegisteredServer(Clsid) : null,
                AxActivation.ExtractHResult(inner),
                inner?.Message, kind: "COM object"),
            inner);

    private VbAxHost.IDispatch Dispatch =>
        (VbAxHost.IDispatch)DispatchObject;

    private int ResolveDispId(string name, int dispid)
    {
        if (dispid != 0) return dispid;
        var hr = VbAxHost.TryResolveDispId(Dispatch, name,
            out var id);
        if (hr < 0)
            throw new InvalidOperationException(
                $"{DisplayName()} has no member '{name}' " +
                $"(GetIDsOfNames HRESULT 0x{hr:X8}; VB6 error 438).");
        return id;
    }

    public int GetDispId(string name) => ResolveDispId(name, 0);

    public bool HasMember(string name)
    {
        try { GetDispId(name); return true; }
        catch (InvalidOperationException) { return false; }
    }

    public object? GetMember(string name,
        params object?[] indexArgs) =>
        InvokeMember(name, 0, VbAxInvokeKind.PropertyGet, indexArgs);

    public object? GetMemberByDispId(int dispid,
        params object?[] indexArgs) =>
        InvokeMember("", dispid, VbAxInvokeKind.PropertyGet,
            indexArgs);

    public void SetMember(string name, object? value,
        int vtHint = 0) =>
        InvokeMember(name, 0, VbAxInvokeKind.PropertyPut,
            new object?[] { value }, new[] { vtHint });

    public void SetMember(string name, object?[] indexArgs,
        object? value, int vtHint = 0)
    {
        var args = new List<object?>(indexArgs) { value };
        var hints = new int[args.Count];
        hints[^1] = vtHint;
        InvokeMember(name, 0, VbAxInvokeKind.PropertyPut,
            args.ToArray(), hints);
    }

    public void SetMemberRef(string name, object? value,
        int vtHint = 0) =>
        InvokeMember(name, 0, VbAxInvokeKind.PropertyPutRef,
            new object?[] { value }, new[] { vtHint });

    public object? CallMember(string name, object?[] args,
        int[]? vtHints = null) =>
        InvokeMember(name, 0, VbAxInvokeKind.Method, args, vtHints);

    public object? CallMember(string name,
        params object?[] args) => CallMember(name, args, null);

    public object? CallMemberByDispId(int dispid, object?[] args,
        int[]? vtHints = null) =>
        InvokeMember("", dispid, VbAxInvokeKind.Method, args,
            vtHints);

    /// <summary>Full-control invoke by name or dispid; args
    /// mutated for ByRef hints (hint | 0x4000).</summary>
    public object? InvokeMember(string name, int dispid,
        VbAxInvokeKind kind, object?[] args, int[]? vtHints = null) =>
        VbAxHost.InvokeDispatchCore(Dispatch, DisplayName(),
            name.Length > 0 ? name : "dispid " + dispid,
            ResolveDispId(name, dispid), kind switch
            {
                VbAxInvokeKind.PropertyGet =>
                    VbAxHost.DispatchFlags.PropertyGet,
                VbAxInvokeKind.PropertyPut =>
                    VbAxHost.DispatchFlags.PropertyPut,
                VbAxInvokeKind.PropertyPutRef =>
                    VbAxHost.DispatchFlags.PropertyPutRef,
                _ => VbAxHost.DispatchFlags.Method,
            }, args, vtHints);

    /// <summary>_NewEnum enumerator for For Each.</summary>
    public System.Collections.IEnumerator GetComEnumerator() =>
        VbAxEnumerator.FromObject(
            CallMemberByDispId(-4, Array.Empty<object?>()),
            DisplayName());

    private void AttachEvents()
    {
        if (_dispatchObject is not
                VbAxHost.IConnectionPointContainer container)
            return;
        var points = VbAxHost.EnumConnectionPoints(container);
        if (points.Count == 0 && EventInterfaceId is not null &&
            Guid.TryParse(EventInterfaceId, out var iid) &&
            container.FindConnectionPoint(ref iid, out var found) >= 0 &&
            found is not null)
            points.Add(found);
        if (points.Count == 0) return;
        _sink = new VbAxHost.AxEventSink(RaiseComEvent, DisplayName);
        var sinkPtr = Marshal.GetComInterfaceForObject(_sink,
            typeof(VbAxHost.IDispatch));
        try
        {
            foreach (var point in points)
            {
                if (point.Advise(sinkPtr, out var cookie) >= 0)
                    _connections.Add((point, cookie));
                else
                    Marshal.ReleaseComObject(point);
            }
        }
        finally { Marshal.Release(sinkPtr); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var (point, cookie) in _connections)
        {
            try { point.Unadvise(cookie); }
            catch (COMException) { /* server already gone */ }
            Marshal.ReleaseComObject(point);
        }
        _connections.Clear();
        _sink = null;
        if (_dispatchObject is not null &&
            Marshal.IsComObject(_dispatchObject))
            Marshal.ReleaseComObject(_dispatchObject);
        _dispatchObject = null;
        GC.SuppressFinalize(this);
    }
}
