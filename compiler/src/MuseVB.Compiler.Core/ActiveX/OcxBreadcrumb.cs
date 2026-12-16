namespace MuseVB.Compiler.ActiveX;

// ---------------------------------------------------------------------
// Crash breadcrumb log for OCX COM calls (2026-12-14: internal-edit
// entry still terminated the IDE after the shifted-IID fix, and a
// native crash leaves no managed exception, no Output log line, and
// no stack — the last thing the process did is unknowable after the
// fact). Every risky COM call on the internal-edit entry / snapshot
// / persist path writes one line here BEFORE the call and flushes it
// to disk (fsync), so if the process dies inside the call, the last
// line of the file names the exact call, control, and arguments.
//
// Location: %LOCALAPPDATA%\MuseVB\ocx-breadcrumb.log (override with the
// MuseVB_OCX_BREADCRUMB environment variable, used by the checks).
// Marking must never throw and never mask the real failure: any I/O
// problem is swallowed. The file is truncated when it grows past
// ~4 MB so it cannot fill a disk across sessions.
//
// This file is linked into MuseVB.WinForms (internal there) like
// ComBuffers, so the runtime host and the designer share the exact
// same log file without made programs dragging in the compiler.
//
// Vendor save crash blacklist (2026-12-16): a vendor save-to-file
// attempt (F1Book Write(<file.htm>, 5)) killed the IDE natively on
// internal-edit exit. Removing that one attempt fixes F1Book, but
// the next OCX can do the same with its own save method/args, and
// per-OCX removal is whack-a-mole. So every vendor save attempt
// writes a distinct begin marker before the call and a matching
// done marker after it returns or throws a managed exception. A
// native crash inside the call leaves begin-without-done in the
// log; the next capture scan finds it and skips that exact
// control+method+args attempt from then on. The first crash is
// still possible — this only guarantees it never repeats.
// Only the new marker format counts: old "vendor Write(...)"
// Crumb lines have no done counterpart even for attempts that
// succeeded for months, so they must never blacklist anything.
// ---------------------------------------------------------------------

#if MuseVB_LINKED_INTERNAL
internal
#else
public
#endif
static class OcxBreadcrumb
{
    private const long MaxBytes = 4 * 1024 * 1024;
    private static readonly object Gate = new();

    // Bulk dispatch loops (sheet-cell capture/restore,
    // 2026-12-16) invoke IDispatch thousands of times; an
    // fsync'd breadcrumb per call would take longer than
    // the capture and flood the log. The caller marks one
    // begin line naming the operation/range, suppresses
    // per-call marks inside, and marks done after — a
    // native fault inside still leaves the begin line as
    // the last word. Thread-static: suppression must not
    // hide another thread's risky call.
    [ThreadStatic] private static int _suppressDepth;

    /// <summary>Suppress per-call Mark lines on this thread
    /// until the returned scope is disposed. Vendor-save
    /// begin/done markers are never suppressed (they are
    /// the crash blacklist).</summary>
    public static IDisposable SuppressMarks()
    {
        _suppressDepth++;
        return new SuppressScope();
    }

    private sealed class SuppressScope : IDisposable
    {
        public void Dispose()
        {
            if (_suppressDepth > 0) _suppressDepth--;
        }
    }

    /// <summary>The breadcrumb file path (env override first).</summary>
    public static string FilePath
    {
        get
        {
            var overridePath =
                Environment.GetEnvironmentVariable(
                    "MuseVB_OCX_BREADCRUMB");
            if (!string.IsNullOrWhiteSpace(overridePath))
                return overridePath;
            var local = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local))
                local = Path.GetTempPath();
            return Path.Combine(local, "MuseVB",
                "ocx-breadcrumb.log");
        }
    }

    /// <summary>Append one flushed line naming the COM call that
    /// is about to happen. Call BEFORE the risky call; a matching
    /// "done" line after it is optional. Never throws.</summary>
    public static void Mark(string step)
    {
        if (_suppressDepth > 0 &&
            !step.StartsWith(VendorSaveBeginMarker,
                StringComparison.Ordinal) &&
            !step.StartsWith(VendorSaveDoneMarker,
                StringComparison.Ordinal))
            return;
        try
        {
            var path = FilePath;
            var line =
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} " +
                $"pid={Environment.ProcessId} " +
                $"tid={Environment.CurrentManagedThreadId} " +
                step + Environment.NewLine;
            lock (Gate)
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                var truncate = File.Exists(path) &&
                    new FileInfo(path).Length > MaxBytes;
                // Truncation must not erase the vendor-save
                // blacklist: unmatched begin lines (a save
                // attempt that killed a previous process) are
                // carried into the fresh file, or that attempt
                // would be retried — and could crash — once
                // per rotation. Best-effort: if the old file
                // cannot be read, truncate anyway.
                var preserved = truncate
                    ? UnmatchedVendorSaveBeginLines(path)
                    : null;
                using var stream = new FileStream(path,
                    truncate ? FileMode.Create : FileMode.Append,
                    FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream);
                if (truncate)
                {
                    writer.WriteLine(
                        "(breadcrumb log truncated at 4 MB)");
                    if (preserved is not null)
                        foreach (var kept in preserved)
                            writer.WriteLine(kept);
                }
                writer.Write(line);
                writer.Flush();
                // fsync: the line must survive the process dying
                // inside the very next COM call.
                stream.Flush(flushToDisk: true);
            }
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Breadcrumbs are diagnostics; losing one must never
            // change the behavior of the call it was marking.
        }
    }

    // ---- vendor save crash blacklist ---------------------------

    private const string VendorSaveBeginMarker =
        "vendor-save-begin v1 ";
    private const string VendorSaveDoneMarker =
        "vendor-save-done v1 ";

    /// <summary>Canonical identity of one vendor save attempt:
    /// control + method + described args, each field escaped so
    /// spaces/'=' in the description cannot blur field borders.
    /// A CLSID identity is normalized through Guid parsing, so
    /// "{ABC...}", "abc..." and other spellings of the same
    /// control share one key; a non-GUID identity (display-name
    /// fallback) is used trimmed as-is.</summary>
    public static string VendorSaveKey(string control,
        string method, string describedArgs)
    {
        var identity = (control ?? "").Trim();
        if (Guid.TryParse(identity, out var clsid))
            identity = clsid.ToString("B");
        return "control=" + Uri.EscapeDataString(identity) +
               " method=" + Uri.EscapeDataString(method ?? "") +
               " args=" +
               Uri.EscapeDataString(describedArgs ?? "");
    }

    /// <summary>Begin marker for a vendor save attempt. Write
    /// immediately before the dispatch call; if the process dies
    /// inside it, this line is the evidence that blacklists the
    /// attempt on the next launch.</summary>
    public static void MarkVendorSaveBegin(string control,
        string method, string describedArgs) =>
        Mark(VendorSaveBeginMarker +
             VendorSaveKey(control, method, describedArgs));

    /// <summary>Done marker matching MarkVendorSaveBegin. Write
    /// after the call returns AND after it throws a managed
    /// exception — either way the attempt did not kill the
    /// process and must not be blacklisted.</summary>
    public static void MarkVendorSaveDone(string control,
        string method, string describedArgs) =>
        Mark(VendorSaveDoneMarker +
             VendorSaveKey(control, method, describedArgs));

    /// <summary>Keys of vendor save attempts that began but
    /// never finished, from raw log lines. Counting, not mere
    /// presence: begin+done+begin (crashed on the second run)
    /// and begin+begin+done (one of two runs died) both leave
    /// one unmatched begin. A done with no begin (its begin was
    /// truncated away) matches nothing and is ignored, as is
    /// every old-format line. Pure; never throws.</summary>
    public static HashSet<string> UnmatchedVendorSaveBegins(
        IEnumerable<string> lines)
    {
        var open = new Dictionary<string, int>(
            StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (line is null) continue;
            var begin = line.IndexOf(VendorSaveBeginMarker,
                StringComparison.Ordinal);
            if (begin >= 0)
            {
                var key = line[(begin +
                    VendorSaveBeginMarker.Length)..].Trim();
                if (key.Length > 0)
                    open[key] = open.GetValueOrDefault(key) + 1;
                continue;
            }
            var done = line.IndexOf(VendorSaveDoneMarker,
                StringComparison.Ordinal);
            if (done >= 0)
            {
                var key = line[(done +
                    VendorSaveDoneMarker.Length)..].Trim();
                if (open.TryGetValue(key, out var count))
                {
                    if (count <= 1) open.Remove(key);
                    else open[key] = count - 1;
                }
            }
        }
        return new HashSet<string>(open.Keys,
            StringComparer.Ordinal);
    }

    /// <summary>Vendor save attempts a previous (or concurrent)
    /// process died inside, per the current breadcrumb log.
    /// Scanning must never throw into capture: any I/O problem
    /// returns an empty set and capture proceeds as before.
    /// Note a second IDE instance mid-capture also shows as
    /// begin-without-done here, so this instance skips that one
    /// attempt once; once its done lands, later captures are
    /// unaffected. Skipping is the safe side.</summary>
    public static HashSet<string> CrashedVendorSaveAttempts()
    {
        try
        {
            lock (Gate)
            {
                var path = FilePath;
                if (!File.Exists(path))
                    return new HashSet<string>(
                        StringComparer.Ordinal);
                using var stream = new FileStream(path,
                    FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                var lines = new List<string>();
                while (reader.ReadLine() is { } line)
                    lines.Add(line);
                return UnmatchedVendorSaveBegins(lines);
            }
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>The verbatim unmatched-begin lines of the log
    /// at <paramref name="path"/>, for truncation carry-over.
    /// Caller holds Gate. Best-effort: null on any failure.</summary>
    private static List<string>? UnmatchedVendorSaveBeginLines(
        string path)
    {
        try
        {
            var lines = new List<string>();
            using (var stream = new FileStream(path,
                       FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
                while (reader.ReadLine() is { } line)
                    lines.Add(line);
            var unmatched = UnmatchedVendorSaveBegins(lines);
            if (unmatched.Count == 0) return null;
            // Keep one begin line per unmatched key (the last
            // one); extra begins already balanced by dones.
            var kept = new List<string>();
            var seen = new HashSet<string>(
                StringComparer.Ordinal);
            for (var i = lines.Count - 1; i >= 0; i--)
            {
                var begin = lines[i].IndexOf(
                    VendorSaveBeginMarker,
                    StringComparison.Ordinal);
                if (begin < 0) continue;
                var key = lines[i][(begin +
                    VendorSaveBeginMarker.Length)..].Trim();
                if (unmatched.Contains(key) && seen.Add(key))
                    kept.Add(lines[i]);
            }
            kept.Reverse();
            return kept;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }
}
