namespace VB7.Compiler.ActiveX;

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
// Location: %LOCALAPPDATA%\VB7\ocx-breadcrumb.log (override with the
// VB7_OCX_BREADCRUMB environment variable, used by the checks).
// Marking must never throw and never mask the real failure: any I/O
// problem is swallowed. The file is truncated when it grows past
// ~4 MB so it cannot fill a disk across sessions.
//
// This file is linked into VB7.WinForms (internal there) like
// ComBuffers, so the runtime host and the designer share the exact
// same log file without made programs dragging in the compiler.
// ---------------------------------------------------------------------

#if VB7_LINKED_INTERNAL
internal
#else
public
#endif
static class OcxBreadcrumb
{
    private const long MaxBytes = 4 * 1024 * 1024;
    private static readonly object Gate = new();

    /// <summary>The breadcrumb file path (env override first).</summary>
    public static string FilePath
    {
        get
        {
            var overridePath =
                Environment.GetEnvironmentVariable(
                    "VB7_OCX_BREADCRUMB");
            if (!string.IsNullOrWhiteSpace(overridePath))
                return overridePath;
            var local = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local))
                local = Path.GetTempPath();
            return Path.Combine(local, "VB7",
                "ocx-breadcrumb.log");
        }
    }

    /// <summary>Append one flushed line naming the COM call that
    /// is about to happen. Call BEFORE the risky call; a matching
    /// "done" line after it is optional. Never throws.</summary>
    public static void Mark(string step)
    {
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
                using var stream = new FileStream(path,
                    truncate ? FileMode.Create : FileMode.Append,
                    FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream);
                if (truncate)
                    writer.WriteLine(
                        "(breadcrumb log truncated at 4 MB)");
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
}
