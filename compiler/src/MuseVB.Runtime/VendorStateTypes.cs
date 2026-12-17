namespace MuseVB.Compiler.ActiveX;

// Vendor save-to-file persistence descriptors (2026-12-15).
// These live in MuseVB.Runtime — the one assembly Compiler.Core
// (discovery), MuseVB.WinForms (host capture/restore) and the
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
        int vtHint = 8, string? extension = null) =>
        new(FilePathKind, TextValue: extension,
            VtHint: vtHint, ByRef: byRef);

    /// <summary>File extension this attempt's temp path must
    /// carry (".vts", ".xls", ...), or null. Some controls
    /// (F1Book Write, 2026-12-16) silently write nothing
    /// when the filename extension does not match the
    /// FileType argument: type 1/2 with an extensionless
    /// path produced no file at all, and only the tabbed-
    /// text type 3 wrote a tiny current-sheet file, which
    /// then restored into the wrong sheet. The extension
    /// rides in TextValue, already a serialized blob field,
    /// so old blobs (empty) read back unchanged.</summary>
    public string? Extension =>
        Kind == FilePathKind && !string.IsNullOrEmpty(TextValue)
            ? TextValue : null;

    public VendorArg WithExtension(string? extension) =>
        Kind == FilePathKind
            ? this with { TextValue = extension } : this;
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
        FilePathKind => Extension is { } ext &&
            !filePath.EndsWith(ext,
                StringComparison.OrdinalIgnoreCase)
            ? filePath + ext : filePath,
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
            FilePathKind => "<file" + (Extension ?? "") + ">",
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
/// needs (load method, captured file name, load attempts).
/// LoadDispId is the exact overload discovery picked
/// (2026-12-16 audit): capture already invoked the save
/// overload by DispId, but restore called the load method
/// by name, so a control with load overloads could restore
/// through a different signature than discovery judged.
/// 0 = call by name (blobs written before the field).</summary>
public sealed record VendorStateBlob(
    string SaveMethod, string LoadMethod, string FileName,
    IReadOnlyList<IReadOnlyList<VendorArg>> LoadAttempts,
    byte[] Payload, int LoadDispId = 0);

/// <summary>Scoring for captured vendor files. Lives with
/// the descriptors in MuseVB.Runtime because the host
/// (MuseVB.WinForms) must score without referencing the
/// compiler, and discovery/tests share the same rule.</summary>
public static class VendorStateScoring
{
    /// <summary>How much a captured vendor file looks like
    /// full document state rather than a partial export.
    /// The host tries every attempt (until a strong result)
    /// and keeps the best score: F1Book's tabbed-text type
    /// produced an 8-22 byte current-sheet file that won
    /// by being first, while the workbook types produced
    /// nothing extensionless. OLE compound (Excel .xls /
    /// fpSpread) and ZIP (.xlsx) magics are decisive;
    /// workbook extensions and binary content outrank
    /// text; size breaks ties logarithmically so a larger
    /// export of the same kind wins without a huge text
    /// dump beating a compact workbook.</summary>
    public static double Score(byte[] payload,
        string fileName)
    {
        if (payload.Length == 0) return double.NegativeInfinity;
        var score = Math.Log2(payload.Length + 1) * 10;
        if (payload.Length >= 8 &&
            payload.AsSpan(0, 8).SequenceEqual(new byte[]
                { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }))
            score += 1000;
        else if (payload.Length >= 4 &&
                 payload[0] == (byte)'P' &&
                 payload[1] == (byte)'K' &&
                 payload[2] == 3 && payload[3] == 4)
            score += 900;
        var ext = System.IO.Path.GetExtension(fileName)
            .ToLowerInvariant();
        score += ext switch
        {
            ".vts" or ".xls" or ".xlsx" or ".ss8" or ".ss7"
                or ".bin" or ".dat" => 400,
            ".txt" or ".htm" or ".html" or ".csv" => -200,
            _ => 0,
        };
        var binaryRatio = BinaryRatio(payload);
        score += binaryRatio * 300;
        if (payload.Length < 64 && binaryRatio < 0.05)
            score -= 300; // tiny text: one cell/sheet export
        return score;
    }

    private static double BinaryRatio(byte[] payload)
    {
        var sample = payload.Take(4096).ToList();
        if (sample.Count == 0) return 0;
        var binary = sample.Count(b =>
            b == 0 || (b < 9) || (b > 13 && b < 32));
        return (double)binary / sample.Count;
    }

    /// <summary>Strong enough to stop trying further
    /// attempts: ANY non-empty file a workbook attempt
    /// produced. Every extra Write call is a fresh chance
    /// for the control to hang or fault the IDE — F1Book
    /// died on the type-5/.htm attempt (2026-12-16) after
    /// workbook attempts had already run — so once a
    /// workbook-shaped file exists, text/HTML export
    /// attempts must never run. Size/binary thresholds
    /// still let a small native workbook fall through to
    /// those attempts. Workbook attempts are ordered
    /// first, so stopping here keeps the native format.</summary>
    public static bool IsStrong(byte[] payload,
        string fileName)
    {
        if (payload.Length == 0) return false;
        if (Score(payload, fileName) >= 700) return true;
        var ext = System.IO.Path.GetExtension(fileName)
            .ToLowerInvariant();
        return ext is ".vts" or ".xls" or ".xlsx" or ".ss8"
                   or ".ss7" or ".bin" or ".dat";
    }
}

/// <summary>Restore-attempt ordering for a winning capture
/// (moved out of the host 2026-12-16 so it is headless-
/// testable). The attempt whose guessed Type/Format value
/// matches the winning save attempt goes first, with the
/// captured file's extension on its path: restoring
/// F1Book's text export with Read type 1 "succeeded" and
/// loaded it into the current sheet (sheet2's input landed
/// in sheet1, 2026-12-16), so restore must ask for the
/// format that was actually written, not the first guess.
/// Remaining attempts stay as fallbacks for a load that
/// throws/returns False.</summary>
public static class VendorRestore
{
    public static IReadOnlyList<IReadOnlyList<VendorArg>>
        OrderAttempts(VendorCaptureCandidate candidate,
            IReadOnlyList<VendorArg> winningSaveAttempt,
            string capturedFileName)
    {
        var extension =
            System.IO.Path.GetExtension(capturedFileName);
        // Match int values at the SAME argument index first
        // (2026-12-16 audit): matching any int anywhere let
        // an unrelated parameter pollute the ordering —
        // Save(file, FileType=2, Version=1) promoted every
        // Load(file, FileType, Version=1) attempt (all
        // contain 1), so type 1 restored first anyway.
        // Any-index matching stays as the secondary key for
        // save/load signatures whose type parameter sits at
        // different positions.
        int SameIndexMatches(IReadOnlyList<VendorArg> attempt)
        {
            var matches = 0;
            for (var i = 0; i < attempt.Count &&
                            i < winningSaveAttempt.Count; i++)
                if (attempt[i].Kind == VendorArg.IntKind &&
                    winningSaveAttempt[i].Kind ==
                        VendorArg.IntKind &&
                    attempt[i].IntValue ==
                        winningSaveAttempt[i].IntValue)
                    matches++;
            return matches;
        }
        var winningInts = winningSaveAttempt
            .Where(a => a.Kind == VendorArg.IntKind)
            .Select(a => a.IntValue).ToHashSet();
        return candidate.LoadAttempts
            .Select((attempt, index) => (attempt, index))
            .OrderByDescending(x => SameIndexMatches(x.attempt))
            .ThenByDescending(x => x.attempt.Count(a =>
                a.Kind == VendorArg.IntKind &&
                winningInts.Contains(a.IntValue)))
            .ThenBy(x => x.index)
            .Select(x => (IReadOnlyList<VendorArg>)x.attempt
                .Select(a => a.WithExtension(
                    extension.Length > 0 ? extension : null))
                .ToList())
            .ToList();
    }
}

/// <summary>One non-empty sheet cell captured by dispatch
/// (2026-12-16): F1Book vendor Write/Read is rejected (no
/// exact-token FileType constant; guessed types killed/hung
/// the IDE), IPersistPropertyBag QI missed on a wrong IID
/// (fixed 2026-12-17), and the isolated
/// Save helper never runs because its input is incomplete —
/// so internal-edit cell changes reset on save/close/reopen
/// again. The live control's cells ARE readable by dispatch
/// (EntryRC/TextRC/NumberRC/FormulaRC indexed properties),
/// so capture those directly. Kind: 0=Entry, 1=Formula,
/// 2=Text, 3=Number (TextValue carries the string kinds,
/// RealValue the number).</summary>
public sealed record SheetCellEntry(
    int Sheet, int Row, int Col, int Kind,
    string? TextValue = null, double RealValue = 0)
{
    public const int EntryKind = 0;
    public const int FormulaKind = 1;
    public const int TextKind = 2;
    public const int NumberKind = 3;
}

/// <summary>Sheet-cell state as stored in the .frx
/// OleObjectBlob ('C' tag): sheet count, active sheet,
/// optional sheet names (index 0 = sheet 1, "" = unknown),
/// and every non-empty cell. Restore (designer reopen and
/// generated runtime code, both via VbAxHost.LoadOcxBlob)
/// replays the cells by dispatch; formatting/objects the
/// dispatch surface cannot express are not carried — this
/// is the fallback when vendor/bag/helper capture cannot
/// run, not a replacement for them.</summary>
public sealed record SheetCellBlob(
    int NumSheets, int ActiveSheet,
    IReadOnlyList<string> SheetNames,
    IReadOnlyList<SheetCellEntry> Entries);
