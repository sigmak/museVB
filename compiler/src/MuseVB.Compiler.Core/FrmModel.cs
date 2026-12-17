using System.Globalization;
using System.Text;

namespace MuseVB.Compiler;

// ---------------------------------------------------------------------
// .frm designer-section model + parser + serializer (roadmap phase 3A).
//
// This is the shared model between the compiler (WinForms codegen) and
// the form designer (phase 3B): the designer edits a FrmDocument tree
// and saves it back with FrmSerializer; the compiler consumes the same
// tree. Keep it UI-free and order-preserving:
//
//   FrmDocument            VERSION line, Object= refs, root control,
//                          and the code section verbatim.
//   FrmControl             one Begin <Type> <Name> ... End block:
//                          name, VB6 type, ordered properties,
//                          ordered children (nested containers, menus).
//   FrmProperty            Name = Value, or a BeginProperty block with
//                          sub-properties (Font etc.).
//   FrmValue               String / Number / FrxReference / Raw.
//
// Property order and the raw text of numbers are preserved, so a
// parse -> serialize round-trip reproduces VB6's own formatting
// (3-space indent per level, property names padded to column 16).
// ---------------------------------------------------------------------

/// <summary>One .frm file: designer tree plus the code section.</summary>
public sealed class FrmDocument
{
    /// <summary>The VERSION line value, e.g. "5.00".</summary>
    public string Version { get; set; } = "5.00";

    /// <summary>
    /// Raw `Object = "{guid}#1.0#0"; "file.ocx"` lines that appear
    /// before the root Begin block (OCX references). Preserved verbatim;
    /// the compiler does not resolve them.
    /// </summary>
    public List<string> ObjectReferences { get; } = new();

    /// <summary>The root control (normally VB.Form).</summary>
    public required FrmControl Root { get; set; }

    /// <summary>
    /// Everything after the root block's End, verbatim: Attribute
    /// lines, Option Explicit, and the code. The designer must not
    /// rewrite this; it round-trips byte-for-byte.
    /// </summary>
    public string Code { get; set; } = "";

    /// <summary>Form name (root control name).</summary>
    public string Name => Root.Name;

    /// <summary>All controls below the root, depth-first, in file order.</summary>
    public IEnumerable<FrmControl> AllControls() => Root.Descendants();

    /// <summary>Find a control by name anywhere in the tree (first match).</summary>
    public FrmControl? FindControl(string name) =>
        Root.Descendants().FirstOrDefault(c =>
            string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One Begin/End block: a form, control, container, or menu.</summary>
public sealed class FrmControl
{
    public FrmControl(string typeName, string name)
    {
        TypeName = typeName;
        Name = name;
    }

    /// <summary>VB6 type as written, e.g. "VB.TextBox", "VB.Menu",
    /// "MSDataGridLib.DataGrid".</summary>
    public string TypeName { get; set; }

    public string Name { get; set; }

    /// <summary>Ordered properties, exactly as in the file.</summary>
    public List<FrmProperty> Properties { get; } = new();

    /// <summary>Ordered child controls (containers and menus nest).</summary>
    public List<FrmControl> Children { get; } = new();

    /// <summary>Parent in the tree; null for the root. Maintained by
    /// the parser and by <see cref="AddChild"/>/<see cref="RemoveChild"/>.</summary>
    public FrmControl? Parent { get; internal set; }

    /// <summary>Short type name after the last dot, e.g. "TextBox".</summary>
    public string ShortType =>
        TypeName[(TypeName.LastIndexOf('.') + 1)..];

    public bool IsForm => ShortType.Equals("Form", StringComparison.OrdinalIgnoreCase);
    public bool IsMenu => ShortType.Equals("Menu", StringComparison.OrdinalIgnoreCase);

    /// <summary>Control-array index (Index property), or null when this
    /// control is not part of a control array.</summary>
    public int? Index => GetInt("Index");

    public FrmProperty? GetProperty(string name) => Properties.FirstOrDefault(p =>
        string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public bool HasProperty(string name) => GetProperty(name) is not null;

    /// <summary>
    /// Set a property, preserving its position when it already exists
    /// (designer edits should not reshuffle the file), appending at the
    /// end otherwise.
    /// </summary>
    public void SetProperty(string name, FrmValue value)
    {
        var existing = GetProperty(name);
        if (existing is not null)
        {
            existing.Value = value;
            existing.SubProperties = null;
        }
        else
        {
            Properties.Add(new FrmProperty(name, value));
        }
    }

    public bool RemoveProperty(string name)
    {
        var existing = GetProperty(name);
        return existing is not null && Properties.Remove(existing);
    }

    public string? GetString(string name) =>
        GetProperty(name)?.Value is FrmValue.String s ? s.Value : null;

    public double? GetNumber(string name) =>
        GetProperty(name)?.Value is FrmValue.Number n ? n.Value : null;

    public int? GetInt(string name) =>
        GetNumber(name) is { } v ? (int)Math.Round(v) : null;

    /// <summary>VB6 boolean property: -1 (any non-zero) is True.</summary>
    public bool? GetBool(string name) =>
        GetNumber(name) is { } v ? v != 0 : null;

    public void AddChild(FrmControl child)
    {
        child.Parent?.RemoveChild(child);
        child.Parent = this;
        Children.Add(child);
    }

    public bool RemoveChild(FrmControl child)
    {
        if (!Children.Remove(child)) return false;
        child.Parent = null;
        return true;
    }

    /// <summary>All descendants depth-first (not including this control).</summary>
    public IEnumerable<FrmControl> Descendants()
    {
        foreach (var child in Children)
        {
            yield return child;
            foreach (var d in child.Descendants())
                yield return d;
        }
    }
}

/// <summary>
/// One property line (`Caption = "OK"`) or a BeginProperty block
/// (Font and friends) with sub-properties.
/// </summary>
public sealed class FrmProperty
{
    public FrmProperty(string name, FrmValue? value = null)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; set; }

    /// <summary>Scalar value; null for BeginProperty blocks.</summary>
    public FrmValue? Value { get; set; }

    /// <summary>Sub-properties for BeginProperty blocks; null otherwise.</summary>
    public List<FrmProperty>? SubProperties { get; set; }

    /// <summary>Trailing comment without the apostrophe, e.g. "True"
    /// in `Enabled = -1  'True`. Preserved on round-trip.</summary>
    public string? Comment { get; set; }

    public bool IsBlock => SubProperties is not null;

    public FrmProperty? GetSub(string name) => SubProperties?.FirstOrDefault(p =>
        string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public string? GetSubString(string name) =>
        GetSub(name)?.Value is FrmValue.String s ? s.Value : null;

    public double? GetSubNumber(string name) =>
        GetSub(name)?.Value is FrmValue.Number n ? n.Value : null;
}

/// <summary>A designer property value.</summary>
public abstract record FrmValue
{
    private FrmValue() { }

    /// <summary>Quoted string; Value is decoded (doubled quotes undone).</summary>
    public sealed record String(string Value) : FrmValue;

    /// <summary>
    /// Numeric value. Raw is the exact source text ("3000", "-1",
    /// "&amp;H80000005&amp;", "8.25") so serialization is lossless;
    /// Value is the parsed number (hex/octal resolved, OLE colors keep
    /// their signed 32-bit value).
    /// </summary>
    public sealed record Number(double Value, string SourceText) : FrmValue
    {
        public static Number Of(double value) => new(value,
            value == Math.Truncate(value) && Math.Abs(value) < 1e15
                ? ((long)value).ToString(CultureInfo.InvariantCulture)
                : value.ToString("R", CultureInfo.InvariantCulture));

        public static Number OfBool(bool value) => new(value ? -1 : 0, value ? "-1" : "0");
    }

    /// <summary>Binary resource reference: `"Form1.frx":0000`
    /// (design-time Picture/Icon/List data lives in the .frx file).</summary>
    public sealed record FrxReference(string File, string Offset,
        bool IsString = false) : FrmValue;

    /// <summary>Anything else, kept verbatim (identifiers, dates).</summary>
    public sealed record Raw(string Text) : FrmValue;
}

/// <summary>
/// Line-based .frm designer parser. The designer section is a simple
/// block format; the code section after the root End is kept verbatim
/// in <see cref="FrmDocument.Code"/> for the ANTLR code parser.
/// </summary>
public static class FrmParser
{
    /// <summary>True when the source has a designer section
    /// (a `Begin VB.Form`-style block).</summary>
    public static bool HasDesignerSection(string source) =>
        source.Split('\n').Any(line =>
        {
            var t = line.Trim();
            return t.StartsWith("Begin ", StringComparison.OrdinalIgnoreCase) &&
                   t.Contains('.');
        });

    public static FrmDocument Parse(string source)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var doc = new FrmDocument { Root = null! };
        var i = 0;

        // Header: VERSION line and Object= references, in any order,
        // until the root Begin.
        for (; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("VERSION", StringComparison.OrdinalIgnoreCase))
            {
                doc.Version = line["VERSION".Length..].Trim();
                continue;
            }
            if (line.StartsWith("Object", StringComparison.OrdinalIgnoreCase) &&
                line.Contains('='))
            {
                doc.ObjectReferences.Add(line);
                continue;
            }
            break;
        }

        if (i >= lines.Length || !IsBegin(lines[i].Trim(), out _, out _))
            throw new CompileException(
                ".frm designer section not found (expected 'Begin VB.Form <Name>')");

        doc.Root = ParseControl(lines, ref i);

        // Code section: everything after the root End, verbatim.
        doc.Code = i < lines.Length
            ? string.Join("\n", lines.Skip(i))
            : "";
        return doc;
    }

    private static bool IsBegin(string trimmed, out string type, out string name)
    {
        type = name = "";
        if (!trimmed.StartsWith("Begin ", StringComparison.OrdinalIgnoreCase))
            return false;
        var rest = trimmed["Begin ".Length..].Trim();
        var space = rest.IndexOf(' ');
        if (space < 0) return false;
        type = rest[..space].Trim();
        name = rest[(space + 1)..].Trim();
        return type.Length > 0 && name.Length > 0;
    }

    private static FrmControl ParseControl(string[] lines, ref int i)
    {
        var startLine = i + 1;
        if (!IsBegin(lines[i].Trim(), out var type, out var name))
            throw new CompileException($"line {startLine}: expected 'Begin <Type> <Name>'");
        var control = new FrmControl(type, name);
        i++;
        for (; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (line.Equals("End", StringComparison.OrdinalIgnoreCase))
            {
                i++;
                return control;
            }
            if (IsBegin(line, out _, out _))
            {
                var child = ParseControl(lines, ref i);
                control.AddChild(child);
                i--; // ParseControl left i past End; loop increments
                continue;
            }
            if (line.StartsWith("BeginProperty", StringComparison.OrdinalIgnoreCase))
            {
                control.Properties.Add(ParsePropertyBlock(lines, ref i));
                i--;
                continue;
            }
            control.Properties.Add(ParsePropertyLine(line, i + 1));
        }
        throw new CompileException(
            $"line {startLine}: 'Begin {type} {name}' has no matching 'End'");
    }

    private static FrmProperty ParsePropertyBlock(string[] lines, ref int i)
    {
        var startLine = i + 1;
        var header = lines[i].Trim();
        var name = header["BeginProperty".Length..].Trim();
        // BeginProperty Font {0BE35203-...} — keep the GUID in Comment
        // so it round-trips.
        string? guid = null;
        var brace = name.IndexOf('{');
        if (brace >= 0)
        {
            guid = name[brace..].Trim();
            name = name[..brace].Trim();
        }
        var property = new FrmProperty(name)
        {
            SubProperties = new List<FrmProperty>(),
            Comment = guid,
        };
        i++;
        for (; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (line.Equals("EndProperty", StringComparison.OrdinalIgnoreCase))
            {
                i++;
                return property;
            }
            if (line.StartsWith("BeginProperty", StringComparison.OrdinalIgnoreCase))
            {
                property.SubProperties.Add(ParsePropertyBlock(lines, ref i));
                i--;
                continue;
            }
            property.SubProperties.Add(ParsePropertyLine(line, i + 1));
        }
        throw new CompileException(
            $"line {startLine}: 'BeginProperty {name}' has no matching 'EndProperty'");
    }

    private static FrmProperty ParsePropertyLine(string line, int lineNumber)
    {
        var eq = line.IndexOf('=');
        if (eq < 0)
            throw new CompileException($"line {lineNumber}: bad designer property '{line}'");
        var name = line[..eq].Trim();
        var rest = line[(eq + 1)..].Trim();

        // Split a trailing 'comment, respecting quoted strings.
        string? comment = null;
        var inString = false;
        for (var j = 0; j < rest.Length; j++)
        {
            if (rest[j] == '"')
            {
                if (inString && j + 1 < rest.Length && rest[j + 1] == '"') j++;
                else inString = !inString;
            }
            else if (rest[j] == '\'' && !inString)
            {
                comment = rest[(j + 1)..].Trim();
                rest = rest[..j].Trim();
                break;
            }
        }
        return new FrmProperty(name, ParseValue(rest, lineNumber)) { Comment = comment };
    }

    private static FrmValue ParseValue(string text, int lineNumber)
    {
        if (text.Length == 0)
            throw new CompileException($"line {lineNumber}: empty designer property value");

        // VB6: $"Form1.frx":0000 is a STRING property stored in
        // the .frx (F1Book _0.._35 workbook chunks); without $
        // it is a binary/blob property (SpreadDesigner).
        var isString = text.StartsWith('$');
        if (isString) text = text[1..];
        if (text.Length > 0 && text[0] == '"')
        {
            var sb = new StringBuilder();
            var j = 1;
            for (; j < text.Length; j++)
            {
                if (text[j] == '"')
                {
                    if (j + 1 < text.Length && text[j + 1] == '"')
                    {
                        sb.Append('"');
                        j++;
                        continue;
                    }
                    break;
                }
                sb.Append(text[j]);
            }
            if (j >= text.Length)
                throw new CompileException($"line {lineNumber}: unterminated string '{text}'");
            var tail = text[(j + 1)..].Trim();
            if (tail.StartsWith(':'))
                return new FrmValue.FrxReference(sb.ToString(), tail[1..].Trim(), isString);
            if (tail.Length > 0)
                return new FrmValue.Raw(text);
            return new FrmValue.String(sb.ToString());
        }

        // &H80000005& / &HFF / &O17 / -1 / 8.25 / 1.5E2
        var raw = text;
        var body = text.EndsWith('&') && text.Length > 2 ? text[..^1] : text;
        if (body.StartsWith("&H", StringComparison.OrdinalIgnoreCase) ||
            body.StartsWith("-&H", StringComparison.OrdinalIgnoreCase))
        {
            var negative = body[0] == '-';
            var hex = body[(negative ? 3 : 2)..];
            if (uint.TryParse(hex, NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var u))
            {
                // OLE colors &H80000005& are signed 32-bit in VB6.
                var signed = unchecked((int)u);
                return new FrmValue.Number(negative ? -signed : signed, raw);
            }
        }
        if (body.StartsWith("&O", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(body[2..], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var octalDigits))
        {
            var value = 0;
            foreach (var digit in body[2..])
            {
                if (digit is < '0' or > '7') { value = int.MinValue; break; }
                value = value * 8 + (digit - '0');
            }
            if (value != int.MinValue)
                return new FrmValue.Number(value, raw);
            _ = octalDigits;
        }
        if (double.TryParse(body, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var number))
            return new FrmValue.Number(number, raw);
        if (text.Equals("True", StringComparison.OrdinalIgnoreCase))
            return new FrmValue.Number(-1, raw);
        if (text.Equals("False", StringComparison.OrdinalIgnoreCase))
            return new FrmValue.Number(0, raw);
        return new FrmValue.Raw(text);
    }
}

/// <summary>
/// Serializes a <see cref="FrmDocument"/> back to .frm text in VB6's
/// own layout. This is what the form designer (phase 3B) saves.
/// </summary>
public static class FrmSerializer
{
    public static string Serialize(FrmDocument doc)
    {
        var sb = new StringBuilder();
        sb.Append("VERSION ").Append(doc.Version).Append('\n');
        foreach (var objectRef in doc.ObjectReferences)
            sb.Append(objectRef).Append('\n');
        SerializeControl(sb, doc.Root, depth: 0);
        if (doc.Code.Length > 0)
            sb.Append(doc.Code);
        return sb.ToString();
    }

    /// <summary>Designer section only (no VERSION/code), for tests and
    /// for designers that keep code in a separate buffer.</summary>
    public static string SerializeDesigner(FrmControl root)
    {
        var sb = new StringBuilder();
        SerializeControl(sb, root, depth: 0);
        return sb.ToString();
    }

    private static void SerializeControl(StringBuilder sb, FrmControl control, int depth)
    {
        var indent = new string(' ', depth * 3);
        sb.Append(indent).Append("Begin ").Append(control.TypeName)
          .Append(' ').Append(control.Name).Append('\n');
        foreach (var property in control.Properties)
            SerializeProperty(sb, property, depth + 1);
        foreach (var child in control.Children)
            SerializeControl(sb, child, depth + 1);
        sb.Append(indent).Append("End\n");
    }

    private static void SerializeProperty(StringBuilder sb, FrmProperty property, int depth)
    {
        var indent = new string(' ', depth * 3);
        if (property.IsBlock)
        {
            sb.Append(indent).Append("BeginProperty ").Append(property.Name);
            if (property.Comment is { Length: > 0 } guid)
                sb.Append(' ').Append(guid);
            sb.Append('\n');
            foreach (var sub in property.SubProperties!)
                SerializeProperty(sb, sub, depth + 1);
            sb.Append(indent).Append("EndProperty\n");
            return;
        }
        // VB6 layout: name padded to 16 columns, then "=   value".
        sb.Append(indent).Append(property.Name.PadRight(16)).Append("=   ")
          .Append(FormatValue(property.Value));
        if (property.Comment is { Length: > 0 } comment)
            sb.Append("  '").Append(comment);
        sb.Append('\n');
    }

    public static string FormatValue(FrmValue? value) => value switch
    {
        null => "",
        FrmValue.String s => "\"" + s.Value.Replace("\"", "\"\"") + "\"",
        FrmValue.Number n => n.SourceText,
        FrmValue.FrxReference f => (f.IsString ? "$" : "") + "\"" +
            f.File.Replace("\"", "\"\"") + "\":" + f.Offset,
        FrmValue.Raw r => r.Text,
        _ => "",
    };
}
