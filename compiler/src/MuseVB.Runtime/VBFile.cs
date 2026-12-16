using System.Globalization;
using System.Text;

namespace MuseVB;

/// <summary>
/// VB6 sequential file I/O (Open / Print # / Write # / Input # /
/// Line Input # / Close / EOF / FreeFile), one file table per process
/// like VB6. Same deliberate limits as the interpreter:
///  - For Input / Output / Append (text) and Binary / Random
///    (Put/Get/Seek/Loc/LOF, VBFileBinary.cs). Lock/Unlock/Width
///    are accepted no-ops.
///  - Print # zones are 14 columns; Tab(n) is a 1-based column;
///    Spc(n) writes n spaces.
///  - Files are UTF-8 text; VB6 ANSI encoding is not reproduced.
/// </summary>
public static partial class VBFile
{
    private enum Mode { Input, Output, Append, Binary, Random }

    private sealed class OpenFile
    {
        public required Mode FileMode { get; init; }
        public StreamReader? Reader { get; init; }
        public StreamWriter? Writer { get; init; }
        public FileStream? Raw { get; init; }
        public int RecordLength { get; init; } = 128;
        public int Column { get; set; }
        // Input # token buffer: VB6 reads comma-separated fields that may
        // span lines; we tokenize the remaining stream lazily.
        public string? PendingText { get; set; }
        public int PendingPos { get; set; }
    }

    private static readonly Dictionary<int, OpenFile> Files = new();

    public static int FreeFile(object? range = null)
    {
        var (lo, hi) = range is not null && VB.CLng(range) == 1
            ? (256, 511) : (1, 255);
        for (var i = lo; i <= hi; i++)
            if (!Files.ContainsKey(i))
                return i;
        throw new VBRuntimeException(67);
    }

    public static void Open(object? path, string mode, object? fileNumber, object? recordLength = null)
    {
        var n = VB.CLng(fileNumber);
        if (n < 1 || n > 255) throw new VBRuntimeException(52);
        if (Files.ContainsKey(n)) throw new VBRuntimeException(55);
        var pathString = VB.CStr(path);
        try
        {
            switch (mode.ToLowerInvariant())
            {
                case "input":
                {
                    var stream = new FileStream(pathString, FileMode.Open, FileAccess.Read, FileShare.Read);
                    Files[n] = new OpenFile
                    {
                        FileMode = Mode.Input,
                        Reader = new StreamReader(stream, Encoding.UTF8),
                    };
                    return;
                }
                case "output":
                case "append":
                {
                    var append = mode.Equals("append", StringComparison.OrdinalIgnoreCase);
                    var stream = new FileStream(pathString,
                        append ? FileMode.Append : FileMode.Create,
                        FileAccess.Write, FileShare.None);
                    Files[n] = new OpenFile
                    {
                        FileMode = append ? Mode.Append : Mode.Output,
                        Writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true },
                    };
                    return;
                }
                case "binary":
                case "random":
                {
                    var random = mode.Equals("random", StringComparison.OrdinalIgnoreCase);
                    var stream = new FileStream(pathString, FileMode.OpenOrCreate,
                        FileAccess.ReadWrite, FileShare.ReadWrite);
                    Files[n] = new OpenFile
                    {
                        FileMode = random ? Mode.Random : Mode.Binary,
                        Raw = stream,
                        RecordLength = recordLength is null
                            ? (random ? 128 : 1) : VB.CLng(recordLength),
                    };
                    return;
                }
                default:
                    throw new VBRuntimeException(54);
            }
        }
        catch (VBRuntimeException) { throw; }
        catch (Exception ex) { throw VB.MapError(ex); }
    }

    private static OpenFile Get(int n, bool forInput)
    {
        if (!Files.TryGetValue(n, out var f)) throw new VBRuntimeException(52);
        if (f.FileMode is Mode.Binary or Mode.Random) return f;
        if (forInput && f.FileMode != Mode.Input) throw new VBRuntimeException(54);
        if (!forInput && f.FileMode == Mode.Input) throw new VBRuntimeException(54);
        return f;
    }

    public static void Close(params object?[] fileNumbers)
    {
        if (fileNumbers.Length == 0)
        {
            CloseAll();
            return;
        }
        foreach (var v in fileNumbers)
        {
            var n = VB.CLng(v);
            if (!Files.TryGetValue(n, out var f)) throw new VBRuntimeException(52);
            f.Reader?.Dispose();
            f.Writer?.Dispose();
            f.Raw?.Dispose();
            Files.Remove(n);
        }
    }

    public static void CloseAll()
    {
        foreach (var f in Files.Values)
        {
            f.Reader?.Dispose();
            f.Writer?.Dispose();
            f.Raw?.Dispose();
        }
        Files.Clear();
    }

    public static bool Eof(object? fileNumber)
    {
        var f = Get(VB.CLng(fileNumber), forInput: true);
        if (f.Raw is not null) return f.Raw.Position >= f.Raw.Length;
        if (f.PendingText is not null && f.PendingPos < f.PendingText.Length)
            return false;
        return f.Reader!.EndOfStream;
    }

    // Marker values produced by Tab()/Spc() in a Print # output list.
    public sealed record TabMarker(int Column);
    public sealed record SpcMarker(int Count);
    public static TabMarker Tab(object? n) => new(VB.CLng(n));
    public static SpcMarker Spc(object? n) => new(VB.CLng(n));

    /// <summary>
    /// Print #n, item sep item sep ... — separators[i] is the separator
    /// after item i: ';' (no space), ',' (next 14-column zone), or
    /// ' ' (end of list: newline). A trailing ';'/',' suppresses the
    /// newline, as in VB6.
    /// </summary>
    public static void Print(object? fileNumber, object?[] items, string separators)
    {
        var f = Get(VB.CLng(fileNumber), forInput: false);
        var w = f.Writer!;
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            string text;
            switch (item)
            {
                case TabMarker tab:
                {
                    var target = Math.Max(1, tab.Column);
                    if (f.Column >= target)
                    {
                        w.Write("\r\n");
                        f.Column = 0;
                    }
                    text = new string(' ', target - 1 - f.Column);
                    break;
                }
                case SpcMarker spc:
                    text = new string(' ', Math.Max(0, spc.Count));
                    break;
                case bool b:
                    text = b ? "True" : "False";
                    break;
                case string s:
                    text = s;
                    break;
                case DateTime dt:
                    text = VB.CStr(dt);
                    break;
                case null:
                    text = "";
                    break;
                default:
                    // VB6 Print # writes numbers with a leading space for
                    // the sign and a trailing space.
                    var num = VB.Str(item);
                    text = num + " ";
                    break;
            }
            w.Write(text);
            f.Column += text.Length;

            var sep = i < separators.Length ? separators[i] : ' ';
            if (sep == ',')
            {
                var nextZone = (f.Column / 14 + 1) * 14;
                w.Write(new string(' ', nextZone - f.Column));
                f.Column = nextZone;
            }
            else if (sep == ' ')
            {
                w.Write("\r\n");
                f.Column = 0;
            }
        }
        if (items.Length == 0)
        {
            w.Write("\r\n");
            f.Column = 0;
        }
    }

    /// <summary>Write #n, items — comma-separated, strings quoted.</summary>
    public static void Write(object? fileNumber, object?[] items)
    {
        var f = Get(VB.CLng(fileNumber), forInput: false);
        var w = f.Writer!;
        var parts = items.Select(item => item switch
        {
            string s => "\"" + s.Replace("\"", "\"\"") + "\"",
            bool b => b ? "#TRUE#" : "#FALSE#",
            DateTime dt => "#" + dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "#",
            null => "#NULL#",
            _ => VB.FormatNumber(VB.ToDouble(item)),
        });
        w.Write(string.Join(",", parts));
        w.Write("\r\n");
        f.Column = 0;
    }

    public static string LineInput(object? fileNumber)
    {
        var f = Get(VB.CLng(fileNumber), forInput: true);
        string? line;
        if (f.PendingText is not null)
        {
            var rest = f.PendingText[f.PendingPos..];
            f.PendingText = null;
            f.PendingPos = 0;
            var nl = rest.IndexOf('\n');
            if (nl >= 0)
            {
                line = rest[..nl].TrimEnd('\r');
                var tail = rest[(nl + 1)..];
                if (tail.Length > 0) { f.PendingText = tail; }
            }
            else
            {
                var more = f.Reader!.ReadLine();
                line = more is null ? rest : rest + more;
            }
        }
        else
        {
            line = f.Reader!.ReadLine();
        }
        if (line is null) throw new VBRuntimeException(62);
        return line;
    }

    /// <summary>
    /// Input #n, var... — reads count comma-separated fields. Quoted
    /// strings may contain commas; unquoted numbers/booleans/dates are
    /// parsed invariantly. Values keep the type read from the file;
    /// generated code converts to each variable's declared type.
    /// </summary>
    public static object?[] Input(object? fileNumber, int count)
    {
        var f = Get(VB.CLng(fileNumber), forInput: true);
        var values = new object?[count];
        for (var i = 0; i < count; i++)
            values[i] = ReadField(f);
        return values;
    }

    private static string EnsureText(OpenFile f)
    {
        if (f.PendingText is null)
        {
            f.PendingText = f.Reader!.ReadToEnd();
            f.PendingPos = 0;
        }
        return f.PendingText;
    }

    private static object? ReadField(OpenFile f)
    {
        var text = EnsureText(f);
        var i = f.PendingPos;
        // Skip leading whitespace/newlines between fields.
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\r' || text[i] == '\n'))
            i++;
        if (i >= text.Length)
        {
            f.PendingPos = i;
            throw new VBRuntimeException(62);
        }

        object? value;
        if (text[i] == '"')
        {
            var sb = new StringBuilder();
            i++;
            while (i < text.Length)
            {
                if (text[i] == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i += 2; }
                    else { i++; break; }
                }
                else sb.Append(text[i++]);
            }
            value = sb.ToString();
            // Skip to the delimiter.
            while (i < text.Length && text[i] != ',' && text[i] != '\n') i++;
        }
        else
        {
            var start = i;
            while (i < text.Length && text[i] != ',' && text[i] != '\n') i++;
            var raw = text[start..i].Trim();
            value = ParseField(raw);
        }
        // Consume one delimiter (comma or newline; CRLF counts as one).
        if (i < text.Length && text[i] == ',') i++;
        else if (i < text.Length && text[i] == '\r') { i++; if (i < text.Length && text[i] == '\n') i++; }
        else if (i < text.Length && text[i] == '\n') i++;
        f.PendingPos = i;
        return value;
    }

    private static object? ParseField(string raw)
    {
        if (raw.Length == 0) return "";
        if (raw.Equals("#TRUE#", StringComparison.OrdinalIgnoreCase)) return true;
        if (raw.Equals("#FALSE#", StringComparison.OrdinalIgnoreCase)) return false;
        if (raw.Equals("#NULL#", StringComparison.OrdinalIgnoreCase)) return null;
        if (raw.StartsWith('#') && raw.EndsWith('#') &&
            DateTime.TryParse(raw[1..^1], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt;
        if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var d))
            return d;
        return raw;
    }
}
