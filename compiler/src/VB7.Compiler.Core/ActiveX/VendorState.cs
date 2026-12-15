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
// string, not ByRef, not array/object), return must be void/
// boolean/numeric. Print/Export/Dialog-style names never match
// because they are not in the exact lists.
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
        AxCoClass coclass)
    {
        var result = new List<VendorCaptureCandidate>();
        foreach (var (saveName, loadName) in Pairs)
        {
            var save = coclass.FindMethod(saveName);
            var load = coclass.FindMethod(loadName);
            if (save is null || load is null) continue;
            if (Attempts(save) is not { } saveAttempts) continue;
            if (Attempts(load) is not { } loadAttempts) continue;
            result.Add(new VendorCaptureCandidate(
                save.Name, save.DispId, saveAttempts,
                load.Name, load.DispId, loadAttempts));
        }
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
        Attempts(AxMethod method)
    {
        if (method.ReturnType.IsArray ||
            method.ReturnType.Kind is AxVarType.Dispatch
                or AxVarType.Unknown or AxVarType.String)
            return null;
        var parameters = method.Params;
        var fileIndex = -1;
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            if (p.IsParamArray || p.Type.IsArray ||
                p.Type.ByRef ||
                p.Type.Kind is AxVarType.Dispatch
                    or AxVarType.Unknown or AxVarType.Empty)
                return null;
            if (p.Type.Kind == AxVarType.String &&
                fileIndex < 0 &&
                (IsFileNameParameter(p.Name) || i == 0))
                fileIndex = i;
        }
        if (fileIndex < 0) return null;

        // Per-parameter candidate values; cartesian product,
        // first attempt = first value of every parameter.
        var choices = new List<IReadOnlyList<VendorArg>>();
        for (var i = 0; i < parameters.Count; i++)
        {
            if (i == fileIndex)
            {
                choices.Add(new[] { VendorArg.FilePath() });
                continue;
            }
            var p = parameters[i];
            if (p.HasDefault && p.DefaultValue is not null)
            {
                choices.Add(new[] { FromDefault(p) });
                continue;
            }
            choices.Add(p.Type.Kind switch
            {
                AxVarType.Boolean => new[]
                    { VendorArg.Bool(false) },
                AxVarType.String => new[]
                    { VendorArg.Text("") },
                AxVarType.Single or AxVarType.Double =>
                    new[] { VendorArg.Real(0, (int)p.Type.Kind) },
                _ when IsTypeParameter(p.Name) => new[]
                {
                    VendorArg.Int(1, (int)p.Type.Kind),
                    VendorArg.Int(0, (int)p.Type.Kind),
                    VendorArg.Int(2, (int)p.Type.Kind),
                    VendorArg.Int(3, (int)p.Type.Kind),
                },
                _ => new[]
                    { VendorArg.Int(0, (int)p.Type.Kind) },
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
                p.DefaultValue is bool b && b),
            AxVarType.String => VendorArg.Text(
                p.DefaultValue as string ?? ""),
            AxVarType.Single or AxVarType.Double =>
                VendorArg.Real(
                    Convert.ToDouble(p.DefaultValue,
                        System.Globalization
                            .CultureInfo.InvariantCulture),
                    (int)p.Type.Kind),
            _ => VendorArg.Int(
                Convert.ToInt64(p.DefaultValue,
                    System.Globalization
                        .CultureInfo.InvariantCulture),
                (int)p.Type.Kind),
        };

    private static bool IsFileNameParameter(string name) =>
        name.Contains("file", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("path", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("name", StringComparison.OrdinalIgnoreCase);

    private static bool IsTypeParameter(string name) =>
        name.Contains("type", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("format", StringComparison.OrdinalIgnoreCase);
}
