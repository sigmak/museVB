using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace MuseVB;

/// <summary>Marks a generated UDT field as String * n so Put/Get and
/// Len(UDT) know the fixed width (reflection alone cannot).</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class VBFixedStringAttribute(int length) : Attribute
{
    public int Length { get; } = length;
}

/// <summary>Exit Sub/Function inside a GoSub subroutine (lowered to a
/// local function): unwinds to the procedure exit.</summary>
public sealed class VBExitProcException : Exception { }

public static partial class VB
{
    /// <summary>VB6 Missing: an omitted Optional Variant argument.
    /// Distinct from Empty: IsMissing is True only for this.</summary>
    public sealed class VBMissing
    {
        internal VBMissing() { }
        public override string ToString() => "";
    }
    public static readonly object Missing = new VBMissing();
    public static bool IsMissing(object? v) => v is VBMissing;

    /// <summary>Error$(n) / Error(n) function: message text.</summary>
    public static string ErrorText(object? number = null) =>
        number is null ? Err.Description
        : VBErrorDescriptions.Lookup(CLng(number));

    /// <summary>Fixed-length string assignment: truncate / pad with
    /// spaces to exactly n characters (VB6 String * n).</summary>
    public static string FixedString(object? v, int length)
    {
        var s = CStr(NonNull(v));
        return s.Length >= length ? s[..length] : s.PadRight(length);
    }

    /// <summary>Mid statement: Mid(s, start[, length]) = repl replaces
    /// characters in place; the string never grows.</summary>
    public static string MidAssign(object? current, object? start,
        object? length, object? replacement)
    {
        var s = CStr(current);
        var from = CLng(start) - 1;
        if (from < 0) throw new VBRuntimeException(5);
        var repl = CStr(replacement);
        var count = length is null ? repl.Length
            : Math.Min(CLng(length), repl.Length);
        if (count < 0) throw new VBRuntimeException(5);
        if (from >= s.Length) return s;
        count = Math.Min(count, s.Length - from);
        return s[..from] + repl[..count] + s[(from + count)..];
    }

    /// <summary>LSet string: left-align value in the current width,
    /// truncating overflow, padding with trailing spaces.</summary>
    public static string LSetString(object? current, object? value)
    {
        var width = CStr(current).Length;
        var v = CStr(value);
        return v.Length >= width ? v[..width] : v.PadRight(width);
    }

    /// <summary>RSet string: right-align in the current width.</summary>
    public static string RSetString(object? current, object? value)
    {
        var width = CStr(current).Length;
        var v = CStr(value);
        return v.Length >= width ? v[^width..] : v.PadLeft(width);
    }

    /// <summary>LenB: byte length (VB6 Unicode: 2 bytes per char for
    /// strings, storage size otherwise).</summary>
    public static int? LenB(object? v) => v switch
    {
        null => null,
        string s => s.Length * 2,
        _ => RecordLength(v),
    };

    /// <summary>Len(UDT): sum of field storage sizes; a variable-length
    /// String field counts its current length (VB6 Len semantics for
    /// UDTs with strings), fixed strings their width.</summary>
    public static int RecordLength(object? v)
    {
        if (v is null) return 0;
        var type = v.GetType();
        if (!type.IsValueType || type.IsPrimitive || v is DateTime or decimal)
            return Len(v) ?? 0;
        var total = 0;
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            var fixedLen = field.GetCustomAttribute<VBFixedStringAttribute>()?.Length;
            if (fixedLen is not null) { total += fixedLen.Value; continue; }
            var value = field.GetValue(v);
            total += value is string s ? s.Length
                : value is null ? 0 : RecordLength(value);
        }
        return total;
    }

    /// <summary>LSet between different UDTs: byte copy through the
    /// Put/Get serialization, zero-padded / truncated.</summary>
    public static object LSetRecord(object target, object source)
    {
        var bytes = VBFile.SerializeValue(source);
        return VBFile.DeserializeValue(bytes, target.GetType());
    }

    /// <summary>Partition(number, start, stop, interval).</summary>
    public static string? Partition(object? number, object? start,
        object? stop, object? interval)
    {
        if (number is null || start is null || stop is null || interval is null)
            return null;
        var n = ToDouble(number); var lo = CLng(start);
        var hi = CLng(stop); var step = CLng(interval);
        if (step <= 0) throw new VBRuntimeException(5);
        var width = Math.Max((lo - 1).ToString().Length, (hi + 1).ToString().Length);
        string Fmt(long v) => v.ToString().PadLeft(width);
        if (n < lo) return Fmt(lo - 1) + ":" + Fmt(lo - 1);
        if (n > hi) return Fmt(hi + 1) + ":" + Fmt(hi + 1);
        var bucketLo = lo + (long)Math.Floor((n - lo) / step) * step;
        var bucketHi = Math.Min(bucketLo + step - 1, hi);
        return Fmt(bucketLo) + ":" + Fmt(bucketHi);
    }

    /// <summary>Filter(source, match[, include[, compare]]).</summary>
    public static VBArray<string> Filter(object? source, object? match,
        object? include = null, object? compare = null)
    {
        var items = new List<string>();
        if (source is IEnumerable enumerable and not string)
            foreach (var item in enumerable) items.Add(CStr(item));
        var needle = CStr(match);
        var keep = include is null || CBool(include);
        var textMode = compare is not null && CLng(compare) == 1;
        var result = items.Where(s =>
            s.Contains(needle, textMode
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal) == keep).ToList();
        return VBArray<string>.FromList(result, 0);
    }

    public static string WeekdayName(object? weekday, object? abbreviate = null,
        object? firstDayOfWeek = null)
    {
        var names = CultureInfo.InvariantCulture.DateTimeFormat.DayNames;
        var abbr = CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames;
        var first = firstDayOfWeek is null ? 1 : CLng(firstDayOfWeek);
        var index = ((CLng(weekday) - 1 + (first - 1)) % 7 + 7) % 7;
        // VB6 weekday 1 = Sunday with the default first day.
        return abbreviate is not null && CBool(abbreviate) ? abbr[index] : names[index];
    }

    public static string MonthName(object? month, object? abbreviate = null)
    {
        var m = CLng(month);
        if (m < 1 || m > 12) throw new VBRuntimeException(5);
        var fmt = CultureInfo.InvariantCulture.DateTimeFormat;
        return abbreviate is not null && CBool(abbreviate)
            ? fmt.AbbreviatedMonthNames[m - 1] : fmt.MonthNames[m - 1];
    }

    public static string Environ(object? name)
    {
        if (name is string s)
            return Environment.GetEnvironmentVariable(s) ?? "";
        var index = CLng(name);
        var all = Environment.GetEnvironmentVariables();
        var keys = all.Keys.Cast<string>().OrderBy(k => k).ToList();
        return index >= 1 && index <= keys.Count
            ? keys[index - 1] + "=" + all[keys[index - 1]] : "";
    }

    /// <summary>Timer: seconds since midnight.</summary>
    public static double Timer() => DateTime.Now.TimeOfDay.TotalSeconds;

    /// <summary>DoEvents: no message pump headless; the WinForms
    /// build pumps through the form loop. Returns open-form count
    /// approximation 0 (documented).</summary>
    public static int DoEvents() => 0;

    public static decimal CCur(object? v) => (decimal)ToDouble(NonNull(v));

    public sealed class VBErrorValue(int number)
    {
        public int Number { get; } = number;
        public override string ToString() => "Error " + Number;
    }
    public static object CVErr(object? number) => new VBErrorValue(CLng(number));
    public static bool IsError(object? v) => v is VBErrorValue;

    public static DateTime DateValue(object? v) => CDate(v).Date;
    public static DateTime TimeValue(object? v) =>
        ZeroDate.Add(CDate(v).TimeOfDay);

    // ---- Dir / file-system functions ---------------------------------
    private static List<string>? _dirMatches;
    private static int _dirIndex;

    /// <summary>Dir[(pathname[, attributes])]: first call with a
    /// pattern starts enumeration, later Dir() calls continue it,
    /// "" when exhausted (VB6).</summary>
    public static string Dir(object? pattern = null, object? attributes = null)
    {
        if (pattern is not null)
        {
            var path = CStr(pattern);
            var dir = Path.GetDirectoryName(path);
            var name = Path.GetFileName(path);
            if (name.Length == 0) name = "*.*";
            var searchDir = string.IsNullOrEmpty(dir) ? "." : dir;
            var wantDir = attributes is not null && (CLng(attributes) & 16) != 0;
            try
            {
                _dirMatches = Directory.EnumerateFileSystemEntries(searchDir, name)
                    .Where(e => wantDir || !Directory.Exists(e))
                    .Select(Path.GetFileName)
                    .Where(n => n is not null).Cast<string>()
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (DirectoryNotFoundException) { throw new VBRuntimeException(76); }
            _dirIndex = 0;
        }
        if (_dirMatches is null || _dirIndex >= _dirMatches.Count) return "";
        return _dirMatches[_dirIndex++];
    }

    public static string CurDir(object? drive = null) => Directory.GetCurrentDirectory();

    public static int FileLen(object? path)
    {
        var info = new FileInfo(CStr(path));
        if (!info.Exists) throw new VBRuntimeException(53);
        return checked((int)info.Length);
    }

    public static DateTime FileDateTime(object? path)
    {
        var info = new FileInfo(CStr(path));
        if (!info.Exists) throw new VBRuntimeException(53);
        return info.LastWriteTime;
    }

    public static int GetAttr(object? path)
    {
        var p = CStr(path);
        if (!File.Exists(p) && !Directory.Exists(p))
            throw new VBRuntimeException(53);
        var attrs = File.GetAttributes(p);
        var result = 0;
        if ((attrs & FileAttributes.ReadOnly) != 0) result |= 1;
        if ((attrs & FileAttributes.Hidden) != 0) result |= 2;
        if ((attrs & FileAttributes.System) != 0) result |= 4;
        if ((attrs & FileAttributes.Directory) != 0) result |= 16;
        if ((attrs & FileAttributes.Archive) != 0) result |= 32;
        return result;
    }

    /// <summary>Shell(command[, windowstyle]): start a process,
    /// return its task id (pid). Style is ignored headless.</summary>
    public static int Shell(object? command, object? windowStyle = null)
    {
        var cmd = CStr(command);
        var isWindows = OperatingSystem.IsWindows();
        var psi = new ProcessStartInfo(isWindows ? "cmd.exe" : "/bin/sh",
            isWindows ? "/c " + cmd : "-c \"" + cmd.Replace("\"", "\\\"") + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var process = Process.Start(psi)
            ?? throw new VBRuntimeException(53);
        return process.Id;
    }

    /// <summary>CreateObject(progId): COM late binding on Windows;
    /// error 429 elsewhere / unknown ProgID (VB6).</summary>
    public static object CreateObject(object? progId, object? serverName = null)
    {
        var id = CStr(progId);
        if (!OperatingSystem.IsWindows()) throw new VBRuntimeException(429);
        var type = Type.GetTypeFromProgID(id);
        if (type is null) throw new VBRuntimeException(429);
        return Activator.CreateInstance(type)
            ?? throw new VBRuntimeException(429);
    }

    /// <summary>Declare As Any argument -> pointer: strings as ANSI
    /// buffers (intentionally not freed; VB6 passes a temporary too),
    /// numbers as the value itself (SendMessage lParam idiom).</summary>
    public static IntPtr AnyToPtr(object? v) => v switch
    {
        null or VBEmpty or VBMissing => IntPtr.Zero,
        string s => System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi(s),
        bool b => new IntPtr(b ? -1 : 0),
        _ => new IntPtr(CLng(v)),
    };

    /// <summary>Statement dispatch for Kill/MkDir/... (FileCommandStmt).
    /// Width/Lock/Unlock/Beep/Stop/Load/Date/Time are accepted no-ops
    /// headless (documented); the file operations are real.</summary>
    public static void FileCommand(string kind, object?[] args)
    {
        try
        {
            switch (kind)
            {
                case "Kill":
                    foreach (var file in ExpandWildcard(CStr(args[0])))
                        File.Delete(file);
                    break;
                case "MkDir": Directory.CreateDirectory(CStr(args[0])); break;
                case "RmDir": Directory.Delete(CStr(args[0])); break;
                case "ChDir": Directory.SetCurrentDirectory(CStr(args[0])); break;
                case "ChDrive": break; // single-drive model
                case "FileCopy": File.Copy(CStr(args[0]), CStr(args[1]), true); break;
                case "Name": File.Move(CStr(args[0]), CStr(args[1])); break;
                case "SetAttr":
                {
                    var p = CStr(args[0]);
                    var want = CLng(args[1]);
                    var attrs = File.GetAttributes(p);
                    attrs = (want & 1) != 0
                        ? attrs | FileAttributes.ReadOnly
                        : attrs & ~FileAttributes.ReadOnly;
                    File.SetAttributes(p, attrs);
                    break;
                }
                case "SaveSetting":
                case "DeleteSetting":
                    RegistrySettings(kind, args);
                    break;
                default:
                    // Width/Lock/Unlock/Beep/Stop/Load/Date/Time/
                    // AppActivate/SendKeys: no-op (see WINDOWS-CHECKLIST
                    // for the GUI ones).
                    break;
            }
        }
        catch (VBRuntimeException) { throw; }
        catch (Exception ex) { throw MapError(ex); }
    }

    private static IEnumerable<string> ExpandWildcard(string pattern)
    {
        if (!pattern.Contains('*') && !pattern.Contains('?'))
        {
            if (!File.Exists(pattern)) throw new VBRuntimeException(53);
            yield return pattern;
            yield break;
        }
        var dir = Path.GetDirectoryName(pattern);
        var name = Path.GetFileName(pattern);
        var files = Directory.GetFiles(
            string.IsNullOrEmpty(dir) ? "." : dir, name);
        if (files.Length == 0) throw new VBRuntimeException(53);
        foreach (var f in files) yield return f;
    }

    // SaveSetting/GetSetting/DeleteSetting: VB6 stores under
    // HKCU\Software\VB and VBA Program Settings. Headless fallback is
    // an in-process table so a Save/Get round-trip in one run works;
    // persistence across runs is a Windows-checklist item.
    private static readonly Dictionary<string, string> _settings = new();

    private static void RegistrySettings(string kind, object?[] args)
    {
        var key = string.Join("\n", args.Take(3).Select(CStr));
        if (kind == "SaveSetting") _settings[key] = CStr(args[3]);
        else _settings.Remove(key);
    }

    public static string GetSetting(object? app, object? section,
        object? key, object? @default = null)
    {
        var k = CStr(app) + "\n" + CStr(section) + "\n" + CStr(key);
        return _settings.TryGetValue(k, out var v) ? v : CStr(@default);
    }

    public static object? GetAllSettings(object? app, object? section)
    {
        var prefix = CStr(app) + "\n" + CStr(section) + "\n";
        var rows = _settings.Where(kv => kv.Key.StartsWith(prefix)).ToList();
        if (rows.Count == 0) return Empty;
        var arr = new VBArray2<string>(0, rows.Count - 1, 0, 1);
        for (var i = 0; i < rows.Count; i++)
        {
            arr[i, 0] = rows[i].Key[prefix.Length..];
            arr[i, 1] = rows[i].Value;
        }
        return arr;
    }
}

/// <summary>VB6 Collection: keyed, 1-based, default member Item.</summary>
public sealed class VBCollection : IEnumerable
{
    private readonly List<(string? Key, object? Item)> _items = new();

    public int Count => _items.Count;

    public void Add(object? Item, object? Key = null,
        object? Before = null, object? After = null)
    {
        var key = Key is null ? null : VB.CStr(Key);
        if (key is not null && _items.Any(i =>
                string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase)))
            throw new VBRuntimeException(457); // key already associated
        var index = _items.Count;
        if (Before is not null) index = IndexOf(Before);
        else if (After is not null) index = IndexOf(After) + 1;
        _items.Insert(index, (key, Item));
    }

    private int IndexOf(object indexOrKey)
    {
        if (indexOrKey is string key)
        {
            var i = _items.FindIndex(x =>
                string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
            if (i < 0) throw new VBRuntimeException(5);
            return i;
        }
        var n = VB.CLng(indexOrKey) - 1;
        if (n < 0 || n >= _items.Count) throw new VBRuntimeException(9);
        return n;
    }

    public object? Item(object? indexOrKey) =>
        _items[IndexOf(indexOrKey!)].Item;

    [System.Runtime.CompilerServices.IndexerName("Indexer")]
    public object? this[object indexOrKey]
    {
        get => Item(indexOrKey);
        set
        {
            var i = IndexOf(indexOrKey);
            _items[i] = (_items[i].Key, value);
        }
    }

    public void Remove(object? indexOrKey) =>
        _items.RemoveAt(IndexOf(indexOrKey!));

    public IEnumerator GetEnumerator() =>
        _items.Select(i => i.Item).GetEnumerator();
}

/// <summary>
/// The VB6 App object (global, like VB6): information about the
/// running application. Path/EXEName come from the process/entry
/// assembly; the version strings come from the assembly attributes
/// the compiler stamps from the .vbp Version* keys (see
/// VersionInfo.ToAssemblyAttributes), so App.Major/ProductName/
/// CompanyName/... match the exe's version resource.
/// </summary>
public sealed class VBApp
{
    public static readonly VBApp Instance = new();

    private string? _title;
    private string? _logPath;
    private int _logMode;

    private static Assembly? Entry => Assembly.GetEntryAssembly();

    private static string? Attr<T>(Func<T, string?> pick) where T : Attribute
    {
        var attr = Entry?.GetCustomAttribute<T>();
        return attr is null ? null : pick(attr);
    }

    /// <summary>Folder the exe runs from, VB6 style: no trailing
    /// separator except for a root folder ("C:\"). So the classic
    /// App.Path &amp; "\test.xls" keeps working.</summary>
    public string Path
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            if (string.IsNullOrEmpty(dir))
                dir = System.IO.Path.GetDirectoryName(
                    Process.GetCurrentProcess().MainModule?.FileName) ?? "";
            var root = System.IO.Path.GetPathRoot(dir) ?? "";
            return dir.Length > root.Length
                ? dir.TrimEnd(System.IO.Path.DirectorySeparatorChar,
                              System.IO.Path.AltDirectorySeparatorChar)
                : dir;
        }
    }

    /// <summary>Exe file name without extension (VB6 App.EXEName).</summary>
    public string EXEName
    {
        get
        {
            var module = Process.GetCurrentProcess().MainModule?.FileName;
            var name = string.IsNullOrEmpty(module)
                ? null
                : System.IO.Path.GetFileNameWithoutExtension(module);
            // Framework-dependent runs under the dotnet host in some
            // launch shapes; the entry assembly is the app then.
            if (string.IsNullOrEmpty(name) ||
                string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase))
                name = Entry?.GetName().Name ?? name ?? "";
            return name;
        }
    }

    /// <summary>Application title; defaults to the file description /
    /// exe name, settable like VB6.</summary>
    public string Title
    {
        get => _title ?? (FileDescription is { Length: > 0 } d ? d : EXEName);
        set => _title = string.IsNullOrEmpty(value) ? null : value;
    }

    private Version FileVersion
    {
        get
        {
            var text = Attr<AssemblyFileVersionAttribute>(a => a.Version);
            if (Version.TryParse(text, out var parsed)) return parsed;
            return Entry?.GetName().Version ?? new Version(1, 0, 0);
        }
    }

    public int Major => FileVersion.Major;
    public int Minor => FileVersion.Minor;
    /// <summary>VB6 Revision is the third version part.</summary>
    public int Revision => Math.Max(0, FileVersion.Build);

    public string ProductName =>
        Attr<AssemblyProductAttribute>(a => a.Product) is { Length: > 0 } p
            ? p : EXEName;

    public string CompanyName =>
        Attr<AssemblyCompanyAttribute>(a => a.Company) ?? "";

    public string FileDescription =>
        Attr<AssemblyTitleAttribute>(a => a.Title) ?? "";

    public string LegalCopyright =>
        Attr<AssemblyCopyrightAttribute>(a => a.Copyright) ?? "";

    public string LegalTrademarks =>
        Attr<AssemblyTrademarkAttribute>(a => a.Trademark) ?? "";

    public string Comments =>
        Attr<AssemblyDescriptionAttribute>(a => a.Description) ?? "";

    /// <summary>Instance handle of the exe (VB6 Long; truncated to
    /// 32 bits like VB6 on a 64-bit process).</summary>
    public int hInstance
    {
        get
        {
            try
            {
                var addr = Process.GetCurrentProcess().MainModule?.BaseAddress
                    ?? IntPtr.Zero;
                return unchecked((int)addr.ToInt64());
            }
            catch { return 0; }
        }
    }

    public int ThreadID => Environment.CurrentManagedThreadId;

    /// <summary>True when another instance of this exe is running.</summary>
    public bool PrevInstance
    {
        get
        {
            try
            {
                using var self = Process.GetCurrentProcess();
                return Process.GetProcessesByName(self.ProcessName)
                    .Any(p => p.Id != self.Id);
            }
            catch { return false; }
        }
    }

    /// <summary>Log file folder for StartLogging/LogEvent; defaults
    /// to App.Path, settable like VB6.</summary>
    public string LogPath
    {
        get => _logPath ?? Path;
        set => _logPath = string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>VB6 log mode (vbLogOff=0, vbLogToFile=1, vbLogToNT=2,
    /// vbLogOverwrite=16, vbLogThreadID=32).</summary>
    public int LogMode
    {
        get => _logMode;
        set => _logMode = value;
    }

    public string HelpFile { get; set; } = "";

    /// <summary>MuseVB programs are never unattended/retained ActiveX
    /// servers; these VB6 flags are simply False.</summary>
    public bool UnattendedApp => false;
    public bool RetainedProject => false;
    public bool NonModalAllowed => true;
    public bool TaskVisible { get; set; } = true;

    /// <summary>VB6 App.StartLogging logTarget, logMode. Only file
    /// logging is supported; the NT event log mode is accepted and
    /// treated as file logging (documented limit).</summary>
    public void StartLogging(object? logTarget = null, object? logMode = null)
    {
        if (logTarget is not null && VB.CStr(logTarget).Length > 0)
            _logPath = VB.CStr(logTarget);
        if (logMode is not null) _logMode = VB.CLng(logMode);
        if (_logMode == 0) _logMode = 1; // vbLogToFile
    }

    /// <summary>VB6 App.LogEvent logText, eventType. Appends to
    /// &lt;EXEName&gt;.log under LogPath when logging is on.</summary>
    public void LogEvent(object? logText, object? eventType = null)
    {
        if (_logMode == 0) return;
        try
        {
            var file = System.IO.Path.Combine(LogPath, EXEName + ".log");
            var mode = (_logMode & 16) != 0 // vbLogOverwrite
                ? FileMode.Create : FileMode.Append;
            using var stream = new FileStream(file, mode, FileAccess.Write,
                FileShare.ReadWrite);
            using var writer = new StreamWriter(stream);
            var prefix = (_logMode & 32) != 0 ? $"[{ThreadID}] " : "";
            writer.WriteLine(prefix + VB.CStr(logText));
        }
        catch { /* VB6 logging never crashes the app */ }
    }
}

/// <summary>VB6 Clipboard (headless in-process store; the WinForms
/// build should bridge to the real clipboard — checklist item).</summary>
public sealed class VBClipboard
{
    public static readonly VBClipboard Instance = new();
    private string _text = "";
    public string GetText(object? format = null) => _text;
    public void SetText(object? text, object? format = null) =>
        _text = VB.CStr(text);
    public void Clear() => _text = "";
    public bool GetFormat(object? format) => _text.Length > 0;
}
