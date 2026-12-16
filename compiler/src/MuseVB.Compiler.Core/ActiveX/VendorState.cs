namespace MuseVB.Compiler.ActiveX;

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
// with a filename parameter paired with a load-named method
// of the same shape. The designer captures through the pair
// to a temp file and stores the bytes in the .frx
// OleObjectBlob (OleObjectBlob.WrapVendorState); restore
// calls the load method, in the designer and in generated
// code.
//
// Deliberately conservative: exact known name pairs only (no
// fuzzy "contains Save"), a filename parameter is required,
// every other parameter must be fillable with a value we can
// construct, return must not be an object/array (String/
// Variant returns are ignored). Print/Export/Dialog-style
// names never match because they are not in the exact lists.
// Bare Save/Load is deliberately NOT a pair (2026-12-16):
// vendor capture runs before the property bag and the first
// save that leaves a non-empty file wins, so a generic Save
// that persists only a subset (settings, image, selection)
// would silently preempt a bag that carried the full state.
// The more specific pairs below (SaveData, SaveState,
// SaveGrid, ...) name document/state persistence plainly
// enough to accept that trade; a control whose only pair is
// Save/Load shows up by name in the discovery diagnostic so
// the pair can be added on evidence, not speculation.
//
// Accidental-rejection generalization (2026-12-16, after
// TTF160 F1Book's ByRef pFileType rejection lost internal-
// edit state — the user: per-OCX surprises like this must
// not keep happening). ByRef scalars ARE fillable: the
// attempt value fills the slot, the host passes
// VT_BYREF|VARTYPE and reads the value back after the call.
// The same pattern is applied to the rest of the signature
// shapes that used to reject or mis-pick for incidental
// reasons: filename selection prefers a file/path-named
// parameter over an earlier name-only one (SheetName before
// FileName), a lone string parameter is the filename
// wherever it sits, a Variant filename parameter is
// accepted with a VT_VARIANT hint, String/Variant returns
// are ignored, same-name overloads are searched for a
// usable signature instead of judging the first only, and
// optional object/array/ParamArray parameters are filled
// (Nothing / empty array, with an omitted-argument Missing
// alternate attempt) instead of rejecting the pair.
// Required object/array parameters still reject: inventing
// a required value could make a lossy save "succeed" and
// preempt the property bag.
//
// FileType/extension pairing (2026-12-16, user logs):
// F1Book Write(<extensionless>, 1) and Write(..., 2)
// produced NO file, Write(..., 3) produced an 8-22 byte
// current-sheet text file, guessed Write(<file.xls>, 4)
// killed the IDE, and then a type-library-NAMED constant
// with value 5, paired as Write(<file.vts>, 5), hung it.
// Broad format words in a constant name (Excel,
// FormulaOne, Native, Workbook) therefore proved NOT to
// be evidence that the value is a safe workbook format:
// the name we classified as workbook was not one, or the
// pairing was wrong, and either way the in-process call
// never returned. A Type/Format parameter is now attempted
// only when a type-library constant/enum member name
// contains the exact extension token VTS, XLS or XLSX
// (F1FileVTS, F1FileXLS, ...), paired with that extension,
// one attempt only. No exact-token constant (including a
// bare type-library default value with no exact-token name
// for it) rejects the vendor pair and the property bag
// fallback applies. Pairs with no Type/Format parameter
// (fpSpread SaveToFile(FileName, DataOnly)) are unaffected:
// no format value is invented for them.
// ---------------------------------------------------------------------

public static class VendorStateDiscovery
{
    // (save name, load name) exact pairs, best first. The pair
    // must match as a pair: a lone Write without Read (or vice
    // versa) is not persistence we can round-trip. Specific
    // document pairs first; the 2026-12-16 additions sit
    // behind them so a control offering both keeps capturing
    // through the pair that already worked.
    private static readonly (string Save, string Load)[] Pairs =
    {
        ("Write", "Read"),                       // F1Book (TTF16)
        ("SaveToFile", "LoadFromFile"),          // fpSpread
        ("WriteToFile", "ReadFromFile"),
        ("SaveFile", "LoadFile"),                // RichTextBox
        ("SaveWorkbook", "LoadWorkbook"),
        ("SaveSheet", "LoadSheet"),
        ("SaveAsFile", "LoadAsFile"),
        ("StoreToFile", "LoadFromFile"),
        ("ExportToFile", "ImportFromFile"),
        ("WriteFile", "ReadFile"),
        ("SaveFile", "OpenFile"),
        ("SaveData", "LoadData"),
        ("SaveState", "LoadState"),
        ("SaveState", "RestoreState"),
        ("SaveGrid", "LoadGrid"),                // vsFlexGrid
    };

    /// <summary>Vendor save/load candidates for a coclass,
    /// best pair first; empty when the type library offers no
    /// round-trippable pair.</summary>
    public static IReadOnlyList<VendorCaptureCandidate> Discover(
        AxCoClass coclass) => Discover(coclass, out _);

    /// <summary>Discover with the type library available, so
    /// a Type/Format parameter's values can come from the
    /// library's own enum/constants instead of guessing.</summary>
    public static IReadOnlyList<VendorCaptureCandidate> Discover(
        AxTypeLibrary library, AxCoClass coclass,
        out IReadOnlyList<string> diagnostics) =>
        Discover(coclass, out diagnostics, library);

    /// <summary>Discover plus a human-readable verdict per
    /// known pair that is present-but-rejected or half-present,
    /// for the Output log: internal-edit persistence was lost
    /// again on 2026-12-15 with no way to tell from the log
    /// whether the pair was missing, rejected for its
    /// signature, or captured but not restored.</summary>
    public static IReadOnlyList<VendorCaptureCandidate> Discover(
        AxCoClass coclass, out IReadOnlyList<string> diagnostics) =>
        Discover(coclass, out diagnostics, null);

    private static IReadOnlyList<VendorCaptureCandidate> Discover(
        AxCoClass coclass, out IReadOnlyList<string> diagnostics,
        AxTypeLibrary? library)
    {
        var result = new List<VendorCaptureCandidate>();
        var notes = new List<string>();
        foreach (var (saveName, loadName) in Pairs)
        {
            // Same-name overloads: judge every signature, not
            // just the first the reader listed — an unusable
            // first overload (object parameter, no filename)
            // must not hide a usable second one. The chosen
            // overload's DispId travels in the candidate, so
            // the host invokes that exact signature.
            var saves = coclass.Meths.Where(m => m.Name.Equals(
                saveName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var loads = coclass.Meths.Where(m => m.Name.Equals(
                loadName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (saves.Count == 0 && loads.Count == 0) continue;
            if (saves.Count == 0 || loads.Count == 0)
            {
                notes.Add(
                    $"{saveName}/{loadName}: only " +
                    $"{(saves.Count == 0 ? loadName : saveName)} " +
                    "exists; a lone method cannot round-trip");
                continue;
            }
            var (save, saveAttempts, saveWhy) = PickUsable(saves, library);
            var (load, loadAttempts, loadWhy) = PickUsable(loads, library);
            if (save is null || load is null)
            {
                notes.Add(
                    $"{saveName}/{loadName}: rejected (" +
                    string.Join("; ", new[]
                    {
                        save is null
                            ? $"{saveName}: {saveWhy}" : null,
                        load is null
                            ? $"{loadName}: {loadWhy}" : null,
                    }.Where(x => x is not null)) + ")");
                continue;
            }
            if (saveWhy is not null)
                notes.Add($"{saveName}/{loadName}: {saveWhy}");
            if (loadWhy is not null)
                notes.Add($"{saveName}/{loadName}: {loadWhy}");
            result.Add(new VendorCaptureCandidate(
                save.Name, save.DispId, saveAttempts!,
                load.Name, load.DispId, loadAttempts!));
        }
        if (result.Count == 0 && notes.Count == 0)
            notes.Add(
                "no known save/load pair (Write/Read, " +
                "SaveToFile/LoadFromFile, ...) among " +
                coclass.Meths.Count + " method(s): " +
                string.Join(", ", coclass.Meths
                    .Where(m => new[]
                        {
                            "Save", "Write", "Load", "Read",
                            "Open", "Restore", "Import",
                            "Export", "Store",
                        }.Any(word => m.Name.Contains(word,
                            StringComparison.OrdinalIgnoreCase)))
                    .Select(m => m.Name).Take(12)));
        diagnostics = notes;
        return result;
    }

    /// <summary>First usable signature among same-name
    /// overloads. The note is the rejection summary when
    /// none is usable, or which overloads were skipped when
    /// a later one was chosen (for the Output log).</summary>
    private static (AxMethod? Method,
        IReadOnlyList<IReadOnlyList<VendorArg>>? Attempts,
        string? Note) PickUsable(IReadOnlyList<AxMethod> overloads,
        AxTypeLibrary? library = null)
    {
        var rejections = new List<string>();
        for (var i = 0; i < overloads.Count; i++)
        {
            var attempts = Attempts(overloads[i], out var why,
                library);
            if (attempts is not null)
                return (overloads[i], attempts,
                    rejections.Count == 0 ? null
                    : $"{overloads[i].Name}: using overload " +
                      $"{i + 1} of {overloads.Count} (earlier " +
                      "rejected: " +
                      string.Join(" | ", rejections) + ")");
            rejections.Add(why ?? "unusable signature");
        }
        return (null, null, rejections.Count == 1
            ? rejections[0]
            : $"{overloads.Count} overloads rejected: " +
              string.Join(" | ", rejections.Take(3)) +
              (rejections.Count > 3 ? " | ..." : ""));
    }

    /// <summary>Argument attempts for one save/load method, or
    /// null when the signature is not safely callable with
    /// fill-in values. A FileType/Format value is never
    /// guessed: it must come from a constant/enum member
    /// whose name contains the exact VTS/XLS/XLSX token
    /// (a type-library default counts only when an
    /// exact-token name carries that same value), and only
    /// that one value is attempted. Other attempts vary an
    /// optional object/array fill (Nothing/empty, then
    /// omitted); capped so a pathological signature cannot
    /// fan out.</summary>
    internal static IReadOnlyList<IReadOnlyList<VendorArg>>?
        Attempts(AxMethod method) => Attempts(method, out _);

    internal static IReadOnlyList<IReadOnlyList<VendorArg>>?
        Attempts(AxMethod method, out string? rejection,
            AxTypeLibrary? library = null)
    {
        rejection = null;
        // String/Variant returns are ignored by capture and
        // restore (only a Boolean False counts as failure),
        // so they must not reject the pair. Object/array
        // returns stay rejected: a save returning the
        // document object instead of writing the file is
        // not the shape this capture can round-trip.
        if (method.ReturnType.IsArray ||
            method.ReturnType.Kind is AxVarType.Dispatch
                or AxVarType.Unknown)
        {
            rejection = "return type " +
                method.ReturnType.Kind +
                " is an object/array, not a status value";
            return null;
        }
        var parameters = method.Params;
        var fileIndex = FileParameterIndex(parameters);
        if (fileIndex < 0)
        {
            rejection = "no filename string parameter (" +
                string.Join(", ", parameters.Select(p =>
                    $"{p.Name} As {p.Type.Kind}")) + ")";
            return null;
        }

        // Per-parameter candidate values; first attempt =
        // first value of every parameter.
        var choices = new List<IReadOnlyList<VendorArg>>();
        var typeValueIndex = -1;
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            if (i == fileIndex)
            {
                // VtHint is the parameter's own VARTYPE:
                // VT_BSTR for String, VT_VARIANT for a
                // Variant filename (ByRef Variant storage
                // is a whole VARIANT, not a BSTR slot).
                choices.Add(new[]
                    { VendorArg.FilePath(p.Type.ByRef,
                        (int)p.Type.Kind) });
                continue;
            }
            if (UnfillableChoices(p) is { } unfillable)
            {
                if (unfillable.Count == 0)
                {
                    rejection = $"parameter '{p.Name}' (" +
                        (p.IsParamArray ? "ParamArray" :
                         p.Type.IsArray ? "array" :
                         (p.Type.ByRef ? "ByRef " : "") +
                         p.Type.Kind) +
                        ") is required and cannot be " +
                        "filled in safely";
                    return null;
                }
                choices.Add(unfillable);
                continue;
            }
            // A numeric Type/Format parameter is checked
            // BEFORE its type-library default is trusted:
            // a bare default is just another unnamed value,
            // and unnamed/broadly-named Write values are
            // exactly what killed/hung the IDE. TypeChoices
            // accepts the default only when an exact
            // VTS/XLS/XLSX-token constant carries it.
            var isTypeValue = IsNumericTypeParameter(p);
            if (isTypeValue) typeValueIndex = i;
            if (!isTypeValue &&
                p.HasDefault && p.DefaultValue is not null)
            {
                choices.Add(new[] { FromDefault(p) });
                continue;
            }
            var fills = FillChoices(p, library);
            if (fills.Count == 0)
            {
                rejection = $"parameter '{p.Name}' is a " +
                    "Type/Format value with no type-library " +
                    "constant whose name contains the exact " +
                    "VTS/XLS/XLSX token; not guessing values " +
                    "and not trusting broad format names " +
                    "(guessed Write(<file.xls>, 4) killed " +
                    "the IDE and a broadly-named Write" +
                    "(<file.vts>, 5) hung it, 2026-12-16) " +
                    "— property bag fallback applies";
                return null;
            }
            choices.Add(fills);
        }

        var attempts = new List<IReadOnlyList<VendorArg>>();
        void AddAttempt(List<VendorArg> attempt)
        {
            if (attempts.Count >= 24) return;
            var key = string.Join("|", attempt.Select(a =>
                a.Kind + ":" + a.IntValue + ":" +
                (a.TextValue ?? "") + ":" + a.BoolValue));
            if (attempts.Any(existing => string.Join("|",
                    existing.Select(a => a.Kind + ":" +
                        a.IntValue + ":" + (a.TextValue ?? "") +
                        ":" + a.BoolValue)) == key))
                return;
            attempts.Add(attempt);
        }
        List<VendorArg> Base() =>
            choices.Select(c => c[0]).ToList();
        if (typeValueIndex >= 0)
        {
            // The single exact-token type value pairs with
            // its token's filename extension (F1Book
            // silently writes nothing on a mismatch, and
            // mismatched/guessed pairings killed/hung the
            // IDE — there is no second pairing to try).
            foreach (var choice in choices[typeValueIndex])
            {
                var attempt = Base();
                attempt[typeValueIndex] = choice;
                attempt[fileIndex] = attempt[fileIndex]
                    .WithExtension(ExtensionForChoice(choice));
                AddAttempt(attempt);
            }
        }
        else
            AddAttempt(Base());
        // Vary one other guessed parameter at a time (never
        // the full cartesian product).
        for (var i = 0; i < choices.Count &&
                        attempts.Count < 24; i++)
        {
            if (i == typeValueIndex) continue;
            for (var j = 1; j < choices[i].Count &&
                            attempts.Count < 24; j++)
            {
                var attempt = Base();
                attempt[i] = choices[i][j];
                if (typeValueIndex >= 0)
                    attempt[fileIndex] = attempt[fileIndex]
                        .WithExtension(ExtensionForChoice(
                            attempt[typeValueIndex]));
                AddAttempt(attempt);
            }
        }
        return attempts;
    }

    /// <summary>Which parameter receives the temp file path,
    /// or -1. A file/path-named String or Variant parameter
    /// wins wherever it sits — an earlier SheetName/UserName
    /// string must not be mistaken for the filename just
    /// because it comes first or contains "name". Failing
    /// that, a name-named parameter, then a lone string
    /// parameter (position and name irrelevant: the only
    /// string a save/load method takes is its file), then a
    /// first-parameter string (the long-standing shape).
    /// A Variant parameter counts only when its name says
    /// file/path/name: an unnamed Variant is as likely an
    /// options bag as a filename.</summary>
    private static int FileParameterIndex(
        IReadOnlyList<AxParameter> parameters)
    {
        int First(Func<AxParameter, bool> match)
        {
            for (var i = 0; i < parameters.Count; i++)
                if (!parameters[i].IsParamArray &&
                    !parameters[i].Type.IsArray &&
                    match(parameters[i]))
                    return i;
            return -1;
        }
        var strong = First(p =>
            p.Type.Kind is AxVarType.String or AxVarType.Variant &&
            IsFilePathParameter(p.Name));
        if (strong >= 0) return strong;
        var weak = First(p =>
            p.Type.Kind is AxVarType.String or AxVarType.Variant &&
            IsNameParameter(p.Name));
        if (weak >= 0) return weak;
        var strings = Enumerable.Range(0, parameters.Count)
            .Where(i => !parameters[i].IsParamArray &&
                        !parameters[i].Type.IsArray &&
                        parameters[i].Type.Kind ==
                            AxVarType.String)
            .ToList();
        if (strings.Count == 1) return strings[0];
        return parameters.Count > 0 &&
               parameters[0].Type.Kind == AxVarType.String &&
               !parameters[0].Type.IsArray &&
               !parameters[0].IsParamArray
            ? 0 : -1;
    }

    /// <summary>Fill choices for a parameter shape we cannot
    /// construct a real value for, or null when the parameter
    /// is an ordinary scalar. Empty list = required and
    /// unfillable, reject the signature. Optional shapes get
    /// the value a VB6 caller omitting them passes — Nothing
    /// for an object, an empty array for an array/ParamArray
    /// — plus an omitted-argument (Missing) alternate
    /// attempt for controls that branch on IsMissing.</summary>
    private static IReadOnlyList<VendorArg>? UnfillableChoices(
        AxParameter p)
    {
        if (p.IsParamArray)
            return new[]
            {
                VendorArg.EmptyArray(ElementHint(p),
                    p.Type.ByRef),
                VendorArg.Missing(0x2000 | ElementHint(p),
                    p.Type.ByRef),
            };
        if (p.Type.IsArray)
            return p.Optional
                ? new[]
                {
                    VendorArg.EmptyArray(ElementHint(p),
                        p.Type.ByRef),
                    VendorArg.Missing(0x2000 | ElementHint(p),
                        p.Type.ByRef),
                }
                : Array.Empty<VendorArg>();
        if (p.Type.Kind is AxVarType.Dispatch
            or AxVarType.Unknown)
            return p.Optional
                ? new[]
                {
                    VendorArg.Nothing((int)p.Type.Kind,
                        p.Type.ByRef),
                    VendorArg.Missing((int)p.Type.Kind,
                        p.Type.ByRef),
                }
                : Array.Empty<VendorArg>();
        if (p.Type.Kind == AxVarType.Empty)
            // No type information: only an omitted optional
            // is safe to guess.
            return p.Optional
                ? new[] { VendorArg.Missing(12, p.Type.ByRef) }
                : Array.Empty<VendorArg>();
        return null;
    }

    private static int ElementHint(AxParameter p) =>
        p.Type.ElementType is { IsArray: false } element
            ? (int)element.Kind
            : (int)AxVarType.Variant;

    /// <summary>Fill choices for an ordinary scalar parameter.
    /// Numeric Type/Format parameters go through the
    /// exact-token constant check (TypeChoices, empty =
    /// reject the pair); everything else gets its zero
    /// value in its own VARTYPE so the host marshals the
    /// exact shape (Date/Currency/Decimal as real zero,
    /// Null as Nothing/VT_NULL).</summary>
    private static IReadOnlyList<VendorArg> FillChoices(
        AxParameter p, AxTypeLibrary? library = null) =>
        p.Type.Kind switch
    {
        AxVarType.Boolean => new[]
            { VendorArg.Bool(false, p.Type.ByRef) },
        AxVarType.String => new[]
            { VendorArg.Text("", p.Type.ByRef) },
        AxVarType.Single or AxVarType.Double or
        AxVarType.Date or AxVarType.Currency or
        AxVarType.Decimal => new[]
            { VendorArg.Real(0, (int)p.Type.Kind,
                p.Type.ByRef) },
        AxVarType.Null => new[]
            { VendorArg.Nothing((int)AxVarType.Null,
                p.Type.ByRef) },
        _ when IsNumericTypeParameter(p) =>
            TypeChoices(p, library),
        _ => new[]
            { VendorArg.Int(0, (int)p.Type.Kind,
                p.Type.ByRef) },
    };

    /// <summary>Attempt value from a type-library default.
    /// Never throws: a default whose CLR type does not match
    /// the parameter kind (Variant default "x", Date default
    /// as DateTime) used to fault discovery itself with
    /// Convert.ToInt64; it now degrades to the zero fill.</summary>
    private static VendorArg FromDefault(AxParameter p)
    {
        var value = p.DefaultValue!;
        var invariant =
            System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            return p.Type.Kind switch
            {
                AxVarType.Boolean => VendorArg.Bool(
                    Convert.ToBoolean(value, invariant),
                    p.Type.ByRef),
                AxVarType.String => VendorArg.Text(
                    value as string ??
                    Convert.ToString(value, invariant) ?? "",
                    p.Type.ByRef),
                AxVarType.Single or AxVarType.Double or
                AxVarType.Date or AxVarType.Currency or
                AxVarType.Decimal => VendorArg.Real(
                    value is DateTime date
                        ? date.ToOADate()
                        : Convert.ToDouble(value, invariant),
                    (int)p.Type.Kind, p.Type.ByRef),
                // Variant parameter: keep the default's own
                // type, hinted VT_VARIANT.
                AxVarType.Variant => value switch
                {
                    bool flag => VendorArg.Bool(flag,
                        p.Type.ByRef, (int)AxVarType.Variant),
                    string text => VendorArg.Text(text,
                        p.Type.ByRef, (int)AxVarType.Variant),
                    DateTime date => VendorArg.Real(
                        date.ToOADate(),
                        (int)AxVarType.Variant, p.Type.ByRef),
                    float or double or decimal =>
                        VendorArg.Real(
                            Convert.ToDouble(value, invariant),
                            (int)AxVarType.Variant,
                            p.Type.ByRef),
                    _ => VendorArg.Int(
                        Convert.ToInt64(value, invariant),
                        (int)AxVarType.Variant, p.Type.ByRef),
                },
                _ => VendorArg.Int(
                    Convert.ToInt64(value, invariant),
                    (int)p.Type.Kind, p.Type.ByRef),
            };
        }
        catch (Exception ex)
            when (ex is FormatException or InvalidCastException
                      or OverflowException)
        {
            var fills = FillChoices(p);
            return fills.Count > 0 ? fills[0]
                : VendorArg.Int(0, (int)p.Type.Kind,
                    p.Type.ByRef);
        }
    }


    /// <summary>Extension paired with one type choice: the
    /// exact extension token in the constant's own name,
    /// carried in the int arg's otherwise-unused TextValue
    /// by TypeChoices. There is deliberately NO numeric
    /// fallback pairing: pairing by value (1=.vts, 2=.xls,
    /// ...) is the guess that produced no file, then a
    /// text file, then a dead IDE. A choice without an
    /// exact-token extension does not exist by construction;
    /// if one ever appears, the temp path stays
    /// extensionless rather than inventing a pairing.</summary>
    private static string? ExtensionForChoice(
        VendorArg choice) =>
        string.IsNullOrEmpty(choice.TextValue)
            ? null : choice.TextValue;

    /// <summary>Extension a constant name EXACTLY names, or
    /// null. Only the literal tokens VTS, XLS and XLSX count,
    /// as a whole name segment (F1FileVTS, F1FileVts,
    /// file_xls, XLSFile, F1FileXLSX). Broad format words
    /// do NOT count — Excel, FormulaOne, Native and
    /// Workbook all return null: a broadly-named constant
    /// with value 5 was classified as a workbook, paired
    /// Write(<file.vts>, 5), and hung the IDE on Windows
    /// (2026-12-16). Substrings inside a longer segment do
    /// not count either (VTS1, MyXlsFormat): the token must
    /// be the segment, so the library is plainly naming
    /// the file extension itself.</summary>
    internal static string? ExtensionForFormatName(string name)
    {
        foreach (var token in NameTokens(name))
        {
            if (token.Equals("xlsx",
                    StringComparison.OrdinalIgnoreCase))
                return ".xlsx";
            if (token.Equals("xls",
                    StringComparison.OrdinalIgnoreCase))
                return ".xls";
            if (token.Equals("vts",
                    StringComparison.OrdinalIgnoreCase))
                return ".vts";
        }
        return null;
    }

    /// <summary>Name segments split on non-alphanumerics and
    /// camelCase/acronym boundaries: F1FileVTS -> F1, File,
    /// VTS; XLSFile -> XLS, File; F1FileVts -> F1, File,
    /// Vts; file_xls -> file, xls.</summary>
    private static IEnumerable<string> NameTokens(string name)
    {
        var start = -1;
        for (var i = 0; i <= name.Length; i++)
        {
            var boundary = i == name.Length ||
                !char.IsLetterOrDigit(name[i]) ||
                (start >= 0 && i > start &&
                 ((char.IsLower(name[i - 1]) ||
                   char.IsDigit(name[i - 1])) &&
                  char.IsUpper(name[i]) ||
                  char.IsUpper(name[i - 1]) &&
                  char.IsUpper(name[i]) &&
                  i + 1 < name.Length &&
                  char.IsLower(name[i + 1])));
            if (!boundary)
            {
                if (start < 0) start = i;
                continue;
            }
            if (start >= 0 && i > start)
                yield return name[start..i];
            start = i < name.Length &&
                    char.IsLetterOrDigit(name[i]) ? i : -1;
        }
    }

    /// <summary>The one safe value for a numeric Type/Format
    /// parameter, or empty (reject the pair). The value must
    /// come from a type-library constant/enum member whose
    /// NAME contains the exact VTS/XLS/XLSX token; the best
    /// such constant (native VTS first, then XLSX, then
    /// XLS) is the single attempt, paired with the token's
    /// extension. When the parameter carries a type-library
    /// default, the default is accepted only if an
    /// exact-token constant carries that same value — a
    /// bare default is an unnamed value, and unnamed or
    /// broadly-named Write values killed/hung the IDE
    /// (2026-12-16). No probing sequence ever runs: if the
    /// one attempt writes nothing, capture falls back to
    /// the property bag.</summary>
    private static IReadOnlyList<VendorArg> TypeChoices(
        AxParameter p, AxTypeLibrary? library)
    {
        if (library is null) return Array.Empty<VendorArg>();
        var named = new List<(string Name, long Value)>();
        if (library.FindEnum(p.Type.EnumName) is { } enumDef)
            named.AddRange(enumDef.MemberList.Select(m =>
                (m.Name, (long)m.Value)));
        else
            // Non-enum constants must also be file-related
            // by name/owner: an unrelated exact-token
            // constant elsewhere in the library is not
            // evidence about this parameter's format.
            named.AddRange(library.AllConstants
                .Where(c => c.Value is int or long or short
                    or byte &&
                    ExtensionForFormatName(c.Name)
                        is not null &&
                    (c.Name.Contains("File",
                         StringComparison
                             .OrdinalIgnoreCase) ||
                     (c.OwnerName?.Contains("File",
                          StringComparison
                              .OrdinalIgnoreCase)
                      ?? false)))
                .Select(c => (c.Name,
                    Convert.ToInt64(c.Value))));
        var exact = named
            .Where(n => ExtensionForFormatName(n.Name)
                is not null)
            .GroupBy(n => n.Value)
            .Select(g => g.OrderBy(n =>
                FormatNameScore(n.Name)).First())
            .OrderBy(n => FormatNameScore(n.Name))
            .ToList();
        if (exact.Count == 0) return Array.Empty<VendorArg>();
        (string Name, long Value) chosen;
        if (p.HasDefault && p.DefaultValue is not null)
        {
            long defaultValue;
            try
            {
                defaultValue = Convert.ToInt64(p.DefaultValue,
                    System.Globalization.CultureInfo
                        .InvariantCulture);
            }
            catch (Exception ex)
                when (ex is FormatException
                          or InvalidCastException
                          or OverflowException)
            {
                return Array.Empty<VendorArg>();
            }
            var match = exact.FirstOrDefault(n =>
                n.Value == defaultValue);
            if (match.Name is null)
                return Array.Empty<VendorArg>();
            chosen = match;
        }
        else
            chosen = exact[0];
        return new[]
        {
            VendorArg.Int(chosen.Value, (int)p.Type.Kind,
                    p.Type.ByRef)
                with
                {
                    TextValue =
                        ExtensionForFormatName(chosen.Name),
                },
        };
    }

    /// <summary>Native format before Excel formats when
    /// ordering exact-token constants.</summary>
    private static int FormatNameScore(string name) =>
        ExtensionForFormatName(name) switch
        {
            ".vts" => 0,
            ".xlsx" => 1,
            ".xls" => 2,
            _ => 3,
        };

    private static bool IsFilePathParameter(string name) =>
        // "Profile" contains "file" but is not a filename.
        name.Replace("profile", "",
                StringComparison.OrdinalIgnoreCase)
            .Contains("file", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("path", StringComparison.OrdinalIgnoreCase);

    private static bool IsNameParameter(string name) =>
        name.Contains("name", StringComparison.OrdinalIgnoreCase);

    private static bool IsTypeParameter(string name) =>
        name.Contains("type", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("format", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Type/Format-named parameter carrying an
    /// integer (or Variant) format value — the shape whose
    /// value must be exact-token-named, never guessed and
    /// never taken from a bare default. Boolean/String/real
    /// Type-named parameters are ordinary fills.</summary>
    private static bool IsNumericTypeParameter(AxParameter p) =>
        IsTypeParameter(p.Name) &&
        p.Type.Kind is not (AxVarType.Boolean or
            AxVarType.String or AxVarType.Single or
            AxVarType.Double or AxVarType.Date or
            AxVarType.Currency or AxVarType.Decimal or
            AxVarType.Null);
}
