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
// FileType/extension pairing (2026-12-16, user log): F1Book
// Write(<extensionless>, 1) and Write(..., 2) produced NO
// file, Write(..., 3) produced an 8-22 byte file — the
// tabbed-text format, current sheet only — and restoring
// it put sheet2's input into sheet1. Formula One's formats
// are .vts (native workbook), .xls (Excel), .txt (tabbed
// text, then values-only), .htm (HTML, then data-only);
// the control apparently refuses (silently) when the
// filename extension does not match the FileType. So a
// guessed Type/Format parameter now varies TOGETHER with
// the temp filename extension: only 1/.vts, 2/.xls,
// 3/.txt and 4/.txt, in that order, and the host stops
// at the first file produced. Values above 4 are never
// guessed or taken from library names: the next Formula
// One formats are HTML exports, and Write(<file.vts>, 5)
// killed the IDE on Windows (2026-12-16 breadcrumb).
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
    /// fill-in values. Attempts vary only parameters with no
    /// type-library default whose value we must guess (a
    /// FileType/Format enum: 1, 2, 3, 4 only — F1Book's
    /// native format first; an optional object/array filled Nothing/
    /// empty, then omitted); capped so a pathological
    /// signature cannot fan out.</summary>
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
        var guessedTypeIndex = -1;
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
            if (p.HasDefault && p.DefaultValue is not null)
            {
                choices.Add(new[] { FromDefault(p) });
                continue;
            }
            if (IsTypeParameter(p.Name) &&
                p.Type.Kind is not (AxVarType.Boolean or
                    AxVarType.String or AxVarType.Single or
                    AxVarType.Double or AxVarType.Date or
                    AxVarType.Currency or AxVarType.Decimal or
                    AxVarType.Null))
                guessedTypeIndex = i;
            var fills = FillChoices(p, library);
            if (fills.Count == 0)
            {
                rejection = $"parameter '{p.Name}' is a " +
                    "Type/Format value with no type-library-" +
                    "named workbook constant; not guessing " +
                    "values (guessed Write types produced no " +
                    "file and Write(<file.xls>, 4) killed " +
                    "the IDE, 2026-12-16) — property bag " +
                    "fallback applies";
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
        if (guessedTypeIndex >= 0)
        {
            // Type value and filename extension vary
            // together (F1Book silently writes nothing on a
            // mismatch), workbook pairings first. The host
            // stops at the first file produced, so text
            // pairings are reached only when neither
            // workbook pairing wrote anything.
            foreach (var choice in choices[guessedTypeIndex])
            {
                var attempt = Base();
                attempt[guessedTypeIndex] = choice;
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
            if (i == guessedTypeIndex) continue;
            for (var j = 1; j < choices[i].Count &&
                            attempts.Count < 24; j++)
            {
                var attempt = Base();
                attempt[i] = choices[i][j];
                if (guessedTypeIndex >= 0)
                    attempt[fileIndex] = attempt[fileIndex]
                        .WithExtension(ExtensionForChoice(
                            attempt[guessedTypeIndex]));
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

    /// <summary>Fill choices for an ordinary scalar parameter
    /// with no type-library default. Type/Format-named
    /// numerics are guessed (1, 0, 2, 3); everything else
    /// gets its zero value in its own VARTYPE so the host
    /// marshals the exact shape (Date/Currency/Decimal as
    /// real zero, Null as Nothing/VT_NULL).</summary>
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
        _ when IsTypeParameter(p.Name) =>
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
            return FillChoices(p)[0];
        }
    }


    /// <summary>Filename extension paired with a guessed
    /// Type/Format value. Formula One's format order
    /// (.vts native workbook, .xls Excel, .txt tabbed text,
    /// .txt values-only, .htm HTML, .htm data-only) is the
    /// only documented mapping we have; values beyond it
    /// alternate the two workbook extensions. This is a
    /// pairing guess, not a claim about any one control:
    /// cross pairings and result scoring cover a swapped
    /// or different mapping.</summary>
    internal static string ExtensionForTypeValue(long value) =>
        value switch
        {
            1 => ".vts",
            2 => ".xls",
            3 or 4 => ".txt",
            5 or 6 => ".htm",
            _ => value % 2 == 1 ? ".vts" : ".xls",
        };

    /// <summary>Values for a guessed Type/Format parameter.
    /// The type library's own names win: an enum-typed
    /// parameter's members, or FileType/FileFormat
    /// constants, ordered workbook-first by name. Otherwise
    /// a wider guess range than the original 1/0/2/3 —
    /// F1Book's workbook formats produced no file at all
    /// extensionless, so the range was never actually
    /// probed — ordered so workbook-shaped values (and
    /// their extensions) are tried before text/HTML ones.
    /// 0 last: F1Book rejects it outright.</summary>
    /// <summary>Extension paired with one type choice: the
    /// extension the library's own format NAME implies
    /// (carried in the int arg's otherwise-unused TextValue
    /// by TypeChoices), else the numeric guess. Pairing by
    /// number alone (2026-12-16 audit) misnamed every
    /// attempt for a control whose enum values differ from
    /// F1Book's (0=Excel, 1=Text, 2=Native would write the
    /// text export as .vts) — and a control that refuses
    /// extension/type mismatches, the exact F1Book
    /// behavior, would then produce no file on any
    /// attempt despite the library naming the formats.</summary>
    private static string ExtensionForChoice(VendorArg choice) =>
        !string.IsNullOrEmpty(choice.TextValue)
            ? choice.TextValue
            : ExtensionForTypeValue(choice.IntValue);

    /// <summary>Extension a format name plainly implies, or
    /// null when the name says nothing usable (the numeric
    /// pairing then applies).</summary>
    internal static string? ExtensionForFormatName(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("xlsx")) return ".xlsx";
        if (n.Contains("excel") || n.Contains("xls"))
            return ".xls";
        if (n.Contains("html") || n.Contains("htm"))
            return ".htm";
        if (n.Contains("csv")) return ".csv";
        if (n.Contains("text") || n.Contains("txt") ||
            n.Contains("tab")) return ".txt";
        if (n.Contains("vts") || n.Contains("formulaone") ||
            n.Contains("formula_one") || n.Contains("native") ||
            n.Contains("workbook")) return ".vts";
        return null;
    }

    private static IReadOnlyList<VendorArg> TypeChoices(
        AxParameter p, AxTypeLibrary? library)
    {
        VendorArg Arg(long v, string? name = null) =>
            VendorArg.Int(v, (int)p.Type.Kind, p.Type.ByRef)
                with
            {
                TextValue = name is null
                    ? null
                    : ExtensionForFormatName(name),
            };
        if (library is not null)
        {
            var named = new List<(string Name, long Value)>();
            if (library.FindEnum(p.Type.EnumName) is { } enumDef)
                named.AddRange(enumDef.MemberList.Select(m =>
                    (m.Name, (long)m.Value)));
            else
                named.AddRange(library.AllConstants
                    .Where(c => c.Value is int or long or short
                        or byte &&
                        (c.Name.Contains("FileType",
                             StringComparison.OrdinalIgnoreCase) ||
                         c.Name.Contains("FileFormat",
                             StringComparison.OrdinalIgnoreCase) ||
                         (c.OwnerName?.Contains("FileType",
                              StringComparison.OrdinalIgnoreCase)
                          ?? false) ||
                         (c.OwnerName?.Contains("FileFormat",
                              StringComparison.OrdinalIgnoreCase)
                          ?? false) ||
                         // F1Book-style F1File* constants.
                         c.Name.Contains("File",
                             StringComparison.OrdinalIgnoreCase) &&
                         ExtensionForFormatName(c.Name) is
                             ".vts" or ".xls" or ".xlsx"))
                    .Select(c => (c.Name,
                        Convert.ToInt64(c.Value))));
            // ONLY the best type-library-named WORKBOOK
            // constant, with the extension its name implies.
            // No numeric guessing and no probing sequence:
            // guessed F1Book Write types 1-3 produced no
            // file and the next guess, Write(<file.xls>, 4),
            // killed the IDE (2026-12-16). One named attempt;
            // if it writes nothing, capture falls back to
            // the property bag instead of probing further
            // values in-process. Text/HTML/CSV named values
            // are one-way exports, never state.
            var workbook = named
                .Where(n => ExtensionForFormatName(n.Name) is
                    ".vts" or ".xls" or ".xlsx")
                .GroupBy(n => n.Value)
                .Select(g => g.First())
                .OrderBy(n => FormatNameScore(n.Name))
                .Select(n => Arg(n.Value, n.Name))
                .Take(1)
                .ToList();
            if (workbook.Count > 0) return workbook;
        }
        return Array.Empty<VendorArg>();
    }

    /// <summary>Workbook formats before text/HTML ones when
    /// ordering named format values.</summary>
    private static int FormatNameScore(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("vts") || n.Contains("formulaone") ||
            n.Contains("formula_one") || n.Contains("native") ||
            n.Contains("workbook")) return 0;
        if (n.Contains("excel") || n.Contains("xls")) return 1;
        if (n.Contains("text") || n.Contains("txt") ||
            n.Contains("tab")) return 3;
        if (n.Contains("html") || n.Contains("htm")) return 4;
        return 2;
    }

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
}
