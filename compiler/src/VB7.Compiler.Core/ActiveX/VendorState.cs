namespace VB7.Compiler.ActiveX;

// ---------------------------------------------------------------------
// Vendor save-to-file persistence discovery (2026-12-15).
//
// F1Book internal-edit changes were lost on Save All -> close ->
// reopen: its property bag does not carry cell data and every
// in-process IPersistStream Save form faults with uncatchable
// ExecutionEngineException (stream, raw OleSaveToStream, AxHost
// OcxState getter — all confirmed on Windows). Sheet/grid
// controls expose their document persistence as ordinary
// dispatch methods instead — F1Book Write(FileName, FileType) /
// Read(FileName, FileType), fpSpread SaveToFile(FileName,
// DataOnly) / LoadFromFile(FileName) — the same methods VB6
// user code calls at run time, which do not fault. Discovery
// is generic over the type-library model: a save-named method
// with a filename string parameter paired with a load-named
// method of the same shape. The designer captures through the
// pair to a temp file and stores the bytes in the .frx
// OleObjectBlob (OleObjectBlob.WrapVendorState); restore calls
// the load method, in the designer and in generated code.
//
// Deliberately conservative: exact known name pairs only (no
// fuzzy "contains Save"), filename must be a string parameter,
// every other parameter must be fillable (numeric/boolean/
// string scalar, not array/object), return must be void/
// boolean/numeric. Print/Export/Dialog-style names never match
// because they are not in the exact lists.
//
// ByRef scalar parameters ARE fillable (2026-12-16: TTF160
// F1Book Read(pFileName, pFileType As Integer) declares
// pFileType ByRef — VB6's default — and rejecting it left
// no vendor pair at all, so internal-edit state was never
// captured). The attempt value fills the slot, the host
// passes VT_BYREF|VARTYPE and reads the value back after
// the call; ByRef array/object parameters stay rejected.
// ---------------------------------------------------------------------

public static class VendorStateDiscovery
{
    // (save name, load name) exact pairs, best first. The pair
    // must match as a pair: a lone Write without Read (or vice
    // versa) is not persistence we can round-trip.
    private static readonly (string Save, string Load)[] Pairs =
    {
        ("Write", "Read"),                       // F1Book (TTF16)
        ("SaveToFile", "LoadFromFile"),          // fpSpread
        ("WriteToFile", "ReadFromFile"),
        ("SaveFile", "LoadFile"),
        ("SaveWorkbook", "LoadWorkbook"),
        ("SaveSheet", "LoadSheet"),
        ("SaveAsFile", "LoadAsFile"),
        ("StoreToFile", "LoadFromFile"),
        ("ExportToFile", "ImportFromFile"),
    };

    /// <summary>Vendor save/load candidates for a coclass,
    /// best pair first; empty when the type library offers no
    /// round-trippable pair.</summary>
    public static IReadOnlyList<VendorCaptureCandidate> Discover(
        AxCoClass coclass) => Discover(coclass, out _);

    /// <summary>Discover plus a human-readable verdict per
    /// known pair that is present-but-rejected or half-present,
    /// for the Output log: internal-edit persistence was lost
    /// again on 2026-12-15 with no way to tell from the log
    /// whether the pair was missing, rejected for its
    /// signature, or captured but not restored.</summary>
    public static IReadOnlyList<VendorCaptureCandidate> Discover(
        AxCoClass coclass, out IReadOnlyList<string> diagnostics)
    {
        var result = new List<VendorCaptureCandidate>();
        var notes = new List<string>();
        foreach (var (saveName, loadName) in Pairs)
        {
            var save = coclass.FindMethod(saveName);
            var load = coclass.FindMethod(loadName);
            if (save is null && load is null) continue;
            if (save is null || load is null)
            {
                notes.Add(
                    $"{saveName}/{loadName}: only " +
                    $"{(save is null ? loadName : saveName)} " +
                    "exists; a lone method cannot round-trip");
                continue;
            }
            var saveAttempts = Attempts(save, out var saveWhy);
            var loadAttempts = Attempts(load, out var loadWhy);
            if (saveAttempts is null || loadAttempts is null)
            {
                notes.Add(
                    $"{saveName}/{loadName}: rejected (" +
                    string.Join("; ", new[]
                    {
                        saveAttempts is null
                            ? $"{saveName}: {saveWhy}" : null,
                        loadAttempts is null
                            ? $"{loadName}: {loadWhy}" : null,
                    }.Where(x => x is not null)) + ")");
                continue;
            }
            result.Add(new VendorCaptureCandidate(
                save.Name, save.DispId, saveAttempts,
                load.Name, load.DispId, loadAttempts));
        }
        if (result.Count == 0 && notes.Count == 0)
            notes.Add(
                "no known save/load pair (Write/Read, " +
                "SaveToFile/LoadFromFile, ...) among " +
                coclass.Meths.Count + " method(s): " +
                string.Join(", ", coclass.Meths
                    .Where(m => m.Name.Contains("Save",
                        StringComparison.OrdinalIgnoreCase) ||
                        m.Name.Contains("Write",
                            StringComparison.OrdinalIgnoreCase) ||
                        m.Name.Contains("Load",
                            StringComparison.OrdinalIgnoreCase) ||
                        m.Name.Contains("Read",
                            StringComparison.OrdinalIgnoreCase))
                    .Select(m => m.Name).Take(12)));
        diagnostics = notes;
        return result;
    }

    /// <summary>Argument attempts for one save/load method, or
    /// null when the signature is not safely callable with
    /// fill-in values. Attempts vary only parameters with no
    /// type-library default whose value we must guess (a
    /// FileType/Format enum: 1, 0, 2, 3 — F1Book's native
    /// format first); capped so a pathological signature
    /// cannot fan out.</summary>
    internal static IReadOnlyList<IReadOnlyList<VendorArg>>?
        Attempts(AxMethod method) => Attempts(method, out _);

    internal static IReadOnlyList<IReadOnlyList<VendorArg>>?
        Attempts(AxMethod method, out string? rejection)
    {
        rejection = null;
        if (method.ReturnType.IsArray ||
            method.ReturnType.Kind is AxVarType.Dispatch
                or AxVarType.Unknown or AxVarType.String)
        {
            rejection = "return type " +
                method.ReturnType.Kind + " is not void/bool/numeric";
            return null;
        }
        var parameters = method.Params;
        var fileIndex = -1;
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            // ByRef scalars (TTF160 pFileType) are fillable:
            // the attempt value goes in, VT_BYREF carries
            // it, the host reads the slot back. Only shapes
            // we cannot construct a value for are rejected.
            if (p.IsParamArray || p.Type.IsArray ||
                p.Type.Kind is AxVarType.Dispatch
                    or AxVarType.Unknown or AxVarType.Empty)
            {
                rejection = $"parameter '{p.Name}' (" +
                    (p.IsParamArray ? "ParamArray" :
                     p.Type.IsArray ? "array" :
                     (p.Type.ByRef ? "ByRef " : "") +
                     p.Type.Kind) +
                    ") cannot be filled in safely";
                return null;
            }
            if (p.Type.Kind == AxVarType.String &&
                fileIndex < 0 &&
                (IsFileNameParameter(p.Name) || i == 0))
                fileIndex = i;
        }
        if (fileIndex < 0)
        {
            rejection = "no filename string parameter (" +
                string.Join(", ", parameters.Select(p =>
                    $"{p.Name} As {p.Type.Kind}")) + ")";
            return null;
        }

        // Per-parameter candidate values; cartesian product,
        // first attempt = first value of every parameter.
        var choices = new List<IReadOnlyList<VendorArg>>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            if (i == fileIndex)
            {
                choices.Add(new[]
                    { VendorArg.FilePath(p.Type.ByRef) });
                continue;
            }
            if (p.HasDefault && p.DefaultValue is not null)
            {
                choices.Add(new[] { FromDefault(p) });
                continue;
            }
            choices.Add(p.Type.Kind switch
            {
                AxVarType.Boolean => new[]
                    { VendorArg.Bool(false, p.Type.ByRef) },
                AxVarType.String => new[]
                    { VendorArg.Text("", p.Type.ByRef) },
                AxVarType.Single or AxVarType.Double =>
                    new[] { VendorArg.Real(0, (int)p.Type.Kind,
                        p.Type.ByRef) },
                _ when IsTypeParameter(p.Name) => new[]
                {
                    VendorArg.Int(1, (int)p.Type.Kind,
                        p.Type.ByRef),
                    VendorArg.Int(0, (int)p.Type.Kind,
                        p.Type.ByRef),
                    VendorArg.Int(2, (int)p.Type.Kind,
                        p.Type.ByRef),
                    VendorArg.Int(3, (int)p.Type.Kind,
                        p.Type.ByRef),
                },
                _ => new[]
                    { VendorArg.Int(0, (int)p.Type.Kind,
                        p.Type.ByRef) },
            });
        }

        var attempts = new List<IReadOnlyList<VendorArg>>
            { choices.Select(c => c[0]).ToList() };
        // Vary one guessed parameter at a time (never the full
        // cartesian product): FileType is the only realistic
        // guess, and each extra attempt is a live COM call.
        for (var i = 0; i < choices.Count && attempts.Count < 8; i++)
            for (var j = 1; j < choices[i].Count &&
                            attempts.Count < 8; j++)
            {
                var attempt = choices.Select(c => c[0]).ToList();
                attempt[i] = choices[i][j];
                attempts.Add(attempt);
            }
        return attempts;
    }

    private static VendorArg FromDefault(AxParameter p) =>
        p.Type.Kind switch
        {
            AxVarType.Boolean => VendorArg.Bool(
                p.DefaultValue is bool b && b, p.Type.ByRef),
            AxVarType.String => VendorArg.Text(
                p.DefaultValue as string ?? "", p.Type.ByRef),
            AxVarType.Single or AxVarType.Double =>
                VendorArg.Real(
                    Convert.ToDouble(p.DefaultValue,
                        System.Globalization
                            .CultureInfo.InvariantCulture),
                    (int)p.Type.Kind, p.Type.ByRef),
            _ => VendorArg.Int(
                Convert.ToInt64(p.DefaultValue,
                    System.Globalization
                        .CultureInfo.InvariantCulture),
                (int)p.Type.Kind, p.Type.ByRef),
        };

    private static bool IsFileNameParameter(string name) =>
        name.Contains("file", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("path", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("name", StringComparison.OrdinalIgnoreCase);

    private static bool IsTypeParameter(string name) =>
        name.Contains("type", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("format", StringComparison.OrdinalIgnoreCase);
}
