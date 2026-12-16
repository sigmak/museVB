namespace VB7.Compiler.ActiveX;

// Vendor save-to-file persistence descriptors (2026-12-15).
// These live in VB7.Runtime — the one assembly Compiler.Core
// (discovery), VB7.WinForms (host capture/restore) and the
// designer all reference — so a candidate discovered from the
// type library can be handed to the live host as data. The
// blob wrap/unwrap itself is OleObjectBlob (Compiler.Core,
// linked internal into WinForms).

/// <summary>One argument in a vendor save/load attempt.
/// Kind: 0 = temp file path (substituted at call time),
/// 1 = integer, 2 = boolean, 3 = string, 4 = real,
/// 5 = Nothing (optional object parameter), 6 = empty
/// array (optional array / ParamArray parameter),
/// 7 = Missing (omitted optional argument, the alternate
/// attempt for 5/6). VtHint is the AxVarType of the
/// type-library parameter so the host marshals the exact
/// width (F1Book Write's FileType is VT_I2); for kind 6
/// it carries VT_ARRAY|element VARTYPE. ByRef marks a
/// scalar [in,out] parameter (TTF160 F1Book Read's
/// pFileType is ByRef Integer): the host fills it with
/// the attempt value, passes VT_BYREF|VtHint, and reads
/// the value back after the call. Kinds 5-7 (2026-12-16)
/// ride in the same .frx blob fields as 0-4, so old
/// blobs read back unchanged; an older IDE reading a
/// 5-7 blob mis-marshals that attempt, logs it, and
/// falls back like any failed vendor attempt.</summary>
public sealed record VendorArg(
    int Kind, long IntValue = 0, bool BoolValue = false,
    string? TextValue = null, double RealValue = 0,
    int VtHint = 0, bool ByRef = false)
{
    /// <summary>IDispatch marshaling hint: the parameter
    /// VARTYPE plus VT_BYREF (0x4000) for ByRef scalars,
    /// the same convention generated facades use.</summary>
    public int DispatchHint =>
        VtHint | (ByRef ? 0x4000 : 0);

    public const int FilePathKind = 0;
    public const int IntKind = 1;
    public const int BoolKind = 2;
    public const int TextKind = 3;
    public const int RealKind = 4;
    public const int NothingKind = 5;
    public const int EmptyArrayKind = 6;
    public const int MissingKind = 7;

    /// <summary>Temp file path. VtHint is the filename
    /// parameter's own VARTYPE: VT_BSTR (8) for a String
    /// parameter, VT_VARIANT (12) for a Variant one — a
    /// ByRef Variant filename must arrive as
    /// VT_BYREF|VT_VARIANT (whole VARIANT storage), not
    /// VT_BYREF|VT_BSTR, or the control reads a BSTR
    /// pointer as a VARIANT struct.</summary>
    public static VendorArg FilePath(bool byRef = false,
        int vtHint = 8) =>
        new(FilePathKind, VtHint: vtHint, ByRef: byRef);
    public static VendorArg Int(long value, int vtHint = 3,
        bool byRef = false) =>
        new(IntKind, value, VtHint: vtHint, ByRef: byRef);
    public static VendorArg Bool(bool value,
        bool byRef = false, int vtHint = 11) =>
        new(BoolKind, BoolValue: value, VtHint: vtHint,
            ByRef: byRef);
    public static VendorArg Text(string value,
        bool byRef = false, int vtHint = 8) =>
        new(TextKind, TextValue: value, VtHint: vtHint,
            ByRef: byRef);
    public static VendorArg Real(double value, int vtHint = 5,
        bool byRef = false) =>
        new(RealKind, RealValue: value, VtHint: vtHint,
            ByRef: byRef);

    /// <summary>Nothing for an optional object parameter
    /// (VT_DISPATCH/VT_UNKNOWN/VT_NULL hint): exactly what
    /// a VB6 caller omitting it passes.</summary>
    public static VendorArg Nothing(int vtHint = 9,
        bool byRef = false) =>
        new(NothingKind, VtHint: vtHint, ByRef: byRef);

    /// <summary>Empty SAFEARRAY for an optional array or
    /// ParamArray parameter; VtHint carries
    /// VT_ARRAY|element VARTYPE.</summary>
    public static VendorArg EmptyArray(int elementVtHint = 12,
        bool byRef = false) =>
        new(EmptyArrayKind, VtHint: 0x2000 | elementVtHint,
            ByRef: byRef);

    /// <summary>Omitted optional argument (VT_ERROR /
    /// DISP_E_PARAMNOTFOUND at the host): the alternate
    /// attempt when Nothing/empty-array is refused.</summary>
    public static VendorArg Missing(int vtHint = 12,
        bool byRef = false) =>
        new(MissingKind, VtHint: vtHint, ByRef: byRef);

    /// <summary>CLR value for IDispatch marshaling, sized to
    /// the parameter's VARTYPE.</summary>
    public object? ToObject(string filePath) => Kind switch
    {
        FilePathKind => filePath,
        BoolKind => BoolValue,
        TextKind => TextValue ?? "",
        NothingKind => null,
        EmptyArrayKind => Array.Empty<object>(),
        // VbAxHost's marshaler recognises Missing.Value
        // (VbAxMissing.IsMissing) and emits VT_ERROR /
        // DISP_E_PARAMNOTFOUND, the omitted-optional form.
        MissingKind => System.Reflection.Missing.Value,
        RealKind => VtHint == 4
            ? (object)(float)RealValue : RealValue,
        // (object) casts: without them the switch arms
        // unify to long and every integer marshals VT_I8.
        _ => VtHint switch
        {
            2 => (object)(short)IntValue,
            17 => (object)(byte)IntValue,
            18 => (object)(ushort)IntValue,
            20 => (object)IntValue,
            _ => (object)(int)IntValue,
        },
    };

    public string Describe() =>
        (Kind switch
        {
            FilePathKind => "<file>",
            BoolKind => BoolValue ? "True" : "False",
            TextKind => "\"" + (TextValue ?? "") + "\"",
            NothingKind => "Nothing",
            EmptyArrayKind => "EmptyArray",
            MissingKind => "<Missing>",
            RealKind => RealValue.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            _ => IntValue.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
        }) + (ByRef ? " (ByRef)" : "");
}

/// <summary>A vendor save/load method pair discovered in the
/// type library (VendorStateDiscovery), with argument
/// attempts to try in order. Attempts differ only in
/// fill-in values for parameters the type library gives no
/// default for (e.g. F1Book Write's FileType).</summary>
public sealed record VendorCaptureCandidate(
    string SaveMethod, int SaveDispId,
    IReadOnlyList<IReadOnlyList<VendorArg>> SaveAttempts,
    string LoadMethod, int LoadDispId,
    IReadOnlyList<IReadOnlyList<VendorArg>> LoadAttempts);

/// <summary>Vendor save-to-file state as stored in the .frx
/// OleObjectBlob: payload bytes plus everything restore
/// needs (load method, captured file name, load attempts).</summary>
public sealed record VendorStateBlob(
    string SaveMethod, string LoadMethod, string FileName,
    IReadOnlyList<IReadOnlyList<VendorArg>> LoadAttempts,
    byte[] Payload);
