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
/// 1 = integer, 2 = boolean, 3 = string, 4 = real.
/// VtHint is the AxVarType of the type-library parameter so
/// the host marshals the exact width (F1Book Write's
/// FileType is VT_I2).</summary>
public sealed record VendorArg(
    int Kind, long IntValue = 0, bool BoolValue = false,
    string? TextValue = null, double RealValue = 0,
    int VtHint = 0)
{
    public const int FilePathKind = 0;
    public const int IntKind = 1;
    public const int BoolKind = 2;
    public const int TextKind = 3;
    public const int RealKind = 4;

    public static VendorArg FilePath() => new(FilePathKind);
    public static VendorArg Int(long value, int vtHint = 3) =>
        new(IntKind, value, VtHint: vtHint);
    public static VendorArg Bool(bool value) =>
        new(BoolKind, BoolValue: value, VtHint: 11);
    public static VendorArg Text(string value) =>
        new(TextKind, TextValue: value, VtHint: 8);
    public static VendorArg Real(double value, int vtHint = 5) =>
        new(RealKind, RealValue: value, VtHint: vtHint);

    /// <summary>CLR value for IDispatch marshaling, sized to
    /// the parameter's VARTYPE.</summary>
    public object? ToObject(string filePath) => Kind switch
    {
        FilePathKind => filePath,
        BoolKind => BoolValue,
        TextKind => TextValue ?? "",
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

    public string Describe() => Kind switch
    {
        FilePathKind => "<file>",
        BoolKind => BoolValue ? "True" : "False",
        TextKind => "\"" + (TextValue ?? "") + "\"",
        RealKind => RealValue.ToString(
            System.Globalization.CultureInfo.InvariantCulture),
        _ => IntValue.ToString(
            System.Globalization.CultureInfo.InvariantCulture),
    };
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
