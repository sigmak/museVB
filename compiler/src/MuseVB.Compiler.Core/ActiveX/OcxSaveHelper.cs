using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MuseVB.Compiler.ActiveX;

// ---------------------------------------------------------------------
// Isolated OCX Save (2026-12-16): every in-process form of F1Book's
// IPersistStream Save faults with uncatchable
// ExecutionEngineException in the designer (stream, raw
// OleSaveToStream, AxHost OcxState getter — 2026-12-15), while VB6 /
// Delphi (native containers) call the same Save fine. The live
// control cannot move to another process (a marshaled in-proc server
// still executes in the IDE), so the state moves instead: the
// designer hands MuseVB.OcxSaveHelper — a separate process at the
// OCX's own bitness, hosting a FRESH instance through the same
// VbAxHost/AxHost container — the stored .frx blob, the vendor
// save-to-file blob captured from the live control, the property-bag
// blob and the .frm scalar properties. The helper applies them in
// VB6 order and calls SaveOcxBlob there. If Save faults, the helper
// dies and the IDE survives with the vendor/bag capture it already
// had; if it succeeds, the .frx gets the canonical stream blob VB6
// would have written, and reopen no longer depends on the vendor
// Read path.
//
// Honest limit: the helper reconstructs state from what the
// designer could capture (vendor file / bag / scalars / stored
// blob). Internal-edit state that none of those carry (cell edits
// when vendor discovery found no pair and the bag dropped them)
// cannot reach the helper, so the designer only adopts the helper
// blob when its input was complete (vendor blob, or a complete
// property bag). The helper is never a reason to lose state the
// live host still holds.
// ---------------------------------------------------------------------

/// <summary>One scalar property to apply in the helper, in .frm
/// order. Kind: "string" | "number" | "bool".</summary>
public sealed record OcxSaveScalar(
    string Name, int DispId, string Kind,
    string? Text = null, double Number = 0, bool Bool = false);

/// <summary>Everything the helper needs to reconstruct one control
/// and Save it. Blobs are the exact .frx payloads (stored stream /
/// vendor-tagged / MuseVB bag); any may be null.</summary>
public sealed record OcxSaveRequest(
    string Clsid,
    string TypeName,
    string ControlName,
    string OcxFilePath,
    int BitnessBits,
    byte[]? StoredBlob,
    byte[]? VendorBlob,
    byte[]? BagBlob,
    IReadOnlyList<OcxSaveScalar> Scalars);

/// <summary>Request/response JSON shared by the IDE client and
/// MuseVB.OcxSaveHelper. Pure, headless-tested.</summary>
public static class OcxSaveHelperProtocol
{
    public static string SerializeRequest(OcxSaveRequest request)
    {
        var scalars = new JsonArray();
        foreach (var scalar in request.Scalars)
            scalars.Add(new JsonObject
            {
                ["name"] = scalar.Name,
                ["dispId"] = scalar.DispId,
                ["kind"] = scalar.Kind,
                ["text"] = scalar.Text,
                ["number"] = scalar.Number,
                ["bool"] = scalar.Bool,
            });
        return new JsonObject
        {
            ["clsid"] = request.Clsid,
            ["typeName"] = request.TypeName,
            ["controlName"] = request.ControlName,
            ["ocxFilePath"] = request.OcxFilePath,
            ["bitnessBits"] = request.BitnessBits,
            ["storedBlob"] = Base64(request.StoredBlob),
            ["vendorBlob"] = Base64(request.VendorBlob),
            ["bagBlob"] = Base64(request.BagBlob),
            ["scalars"] = scalars,
        }.ToJsonString();
    }

    public static bool TryParseRequest(string json,
        out OcxSaveRequest? request, out string? error)
    {
        request = null;
        error = null;
        try
        {
            var root = JsonNode.Parse(json) as JsonObject
                ?? throw new FormatException("request is not an object");
            var scalars = new List<OcxSaveScalar>();
            if (root["scalars"] is JsonArray array)
                foreach (var node in array)
                    if (node is JsonObject scalar)
                        scalars.Add(new OcxSaveScalar(
                            scalar["name"]?.GetValue<string>() ?? "",
                            scalar["dispId"]?.GetValue<int>() ?? 0,
                            scalar["kind"]?.GetValue<string>() ?? "string",
                            scalar["text"]?.GetValue<string>(),
                            scalar["number"]?.GetValue<double>() ?? 0,
                            scalar["bool"]?.GetValue<bool>() ?? false));
            request = new OcxSaveRequest(
                root["clsid"]?.GetValue<string>() ?? "",
                root["typeName"]?.GetValue<string>() ?? "",
                root["controlName"]?.GetValue<string>() ?? "",
                root["ocxFilePath"]?.GetValue<string>() ?? "",
                root["bitnessBits"]?.GetValue<int>() ?? 0,
                FromBase64(root["storedBlob"]?.GetValue<string>()),
                FromBase64(root["vendorBlob"]?.GetValue<string>()),
                FromBase64(root["bagBlob"]?.GetValue<string>()),
                scalars);
            if (!Guid.TryParse(request.Clsid, out _))
            {
                error = "request CLSID is not a GUID: " + request.Clsid;
                request = null;
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or
                                       FormatException or
                                       InvalidOperationException)
        {
            error = "bad save-helper request: " + ex.Message;
            return false;
        }
    }

    public static string SerializeResult(bool ok, string? error,
        int bytes) => new JsonObject
        {
            ["ok"] = ok,
            ["error"] = error,
            ["bytes"] = bytes,
        }.ToJsonString();

    /// <summary>Parse the helper's stdout: the LAST JSON line wins
    /// (diagnostics may precede it). False when no result line is
    /// present — the crash signature.</summary>
    public static bool TryParseResult(string stdout,
        out bool ok, out string? error, out int bytes)
    {
        ok = false;
        error = null;
        bytes = 0;
        foreach (var line in stdout.Split('\n').Reverse())
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith('{')) continue;
            try
            {
                if (JsonNode.Parse(trimmed) is not JsonObject root ||
                    root["ok"] is null)
                    continue;
                ok = root["ok"]!.GetValue<bool>();
                error = root["error"]?.GetValue<string>();
                bytes = root["bytes"]?.GetValue<int>() ?? 0;
                return true;
            }
            catch (Exception ex) when (ex is JsonException or
                                           FormatException or
                                           InvalidOperationException)
            {
                continue;
            }
        }
        return false;
    }

    private static string? Base64(byte[]? bytes) =>
        bytes is { Length: > 0 }
            ? Convert.ToBase64String(bytes) : null;

    private static byte[]? FromBase64(string? text) =>
        string.IsNullOrEmpty(text)
            ? null : Convert.FromBase64String(text);
}

/// <summary>CLSID blocklist for helper crashes/hangs: a control
/// whose Save killed or hung the helper once is not retried on
/// every internal-edit exit (each retry would cost the timeout and
/// teach nothing new). Clean refusals (HRESULT) are NOT blocked —
/// they are fast and state-dependent. Pure format/parse here;
/// file IO in the client.</summary>
public static class OcxSaveHelperBlocklist
{
    public static string FormatLine(string clsid, string reason) =>
        Normalize(clsid) + "|" +
        reason.Replace('\r', ' ').Replace('\n', ' ').Replace('|', '/');

    public static bool Contains(IEnumerable<string> lines,
        string clsid)
    {
        var key = Normalize(clsid);
        return lines.Any(line =>
            line.Split('|')[0].Trim()
                .Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    public static string? ReasonFor(IEnumerable<string> lines,
        string clsid)
    {
        var key = Normalize(clsid);
        foreach (var line in lines)
        {
            var parts = line.Split('|', 2);
            if (parts[0].Trim().Equals(key,
                    StringComparison.OrdinalIgnoreCase))
                return parts.Length > 1 ? parts[1].Trim() : "";
        }
        return null;
    }

    private static string Normalize(string clsid) =>
        Guid.TryParse(clsid, out var guid)
            ? guid.ToString("B") : clsid.Trim();
}

/// <summary>Launches MuseVB.OcxSaveHelper at the OCX's bitness and
/// returns the stream blob it Saved. Every failure — missing
/// helper, missing runtime, helper crash, timeout, Save refusal —
/// is a readable error, never an exception into the IDE, and never
/// an in-process Save fallback.</summary>
public static class OcxSaveHelperClient
{
    internal const string HelperDllName = "MuseVB.OcxSaveHelper.dll";
    internal static readonly TimeSpan DefaultTimeout =
        TimeSpan.FromSeconds(30);

    // Dlls the helper needs beside it in a cross-bitness cache:
    // itself + the host/runtime/compiler assemblies it references.
    // In the same-bitness case they already sit beside the IDE.
    private static readonly string[] HelperDependencyDlls =
    {
        HelperDllName,
        "MuseVB.WinForms.dll",
        "MuseVB.Runtime.dll",
        "MuseVB.Compiler.Core.dll",
        "Antlr4.Runtime.Standard.dll",
    };

    public static bool TrySave(OcxSaveRequest request,
        out byte[]? blob, out string? error) =>
        TrySave(request, DefaultTimeout, out blob, out error);

    internal static bool TrySave(OcxSaveRequest request,
        TimeSpan timeout, out byte[]? blob, out string? error)
    {
        blob = null;
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "OCX Save helper runs on Windows only";
            return false;
        }
        var blocked = BlocklistReason(request.Clsid);
        if (blocked is not null)
        {
            error = "save helper blocked for this control after " +
                    "an earlier crash/hang (" + blocked + "); " +
                    "vendor/property-bag capture only";
            return false;
        }
        var helperDll = LocateHelperDll();
        if (helperDll is null)
        {
            error = HelperDllName + " not found next to the IDE; " +
                    "rebuild MuseVB (Save is never called " +
                    "in-process: a faulting control must not be " +
                    "able to kill the IDE)";
            return false;
        }
        var route = AxTypeLibRoute.Decide(
            request.BitnessBits == 64 ? AxBitness.X64
            : AxBitness.X86)!;
        var launch = ResolveLaunch(route, helperDll, out error);
        if (launch is null) return false;
        var (fileName, prefixArgs) = launch.Value;

        var workDir = Path.Combine(Path.GetTempPath(), "MuseVB",
            "ocx-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        var requestPath = Path.Combine(workDir, "request.json");
        var outPath = Path.Combine(workDir, "blob.bin");
        try
        {
            File.WriteAllText(requestPath,
                OcxSaveHelperProtocol.SerializeRequest(request));
            var start = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var arg in prefixArgs)
                start.ArgumentList.Add(arg);
            start.ArgumentList.Add("--request");
            start.ArgumentList.Add(requestPath);
            start.ArgumentList.Add("--out");
            start.ArgumentList.Add(outPath);

            // Breadcrumb begin/done: if the IDE itself dies while
            // the helper runs, the log still names the attempt.
            OcxBreadcrumb.Mark(
                $"ocx-save-helper-begin control={request.Clsid} " +
                $"type={request.TypeName}");
            string stdout, stderr;
            int exitCode;
            try
            {
                using var process = Process.Start(start)
                    ?? throw new InvalidOperationException(
                        "save helper did not start");
                var stdoutTask =
                    process.StandardOutput.ReadToEndAsync();
                var stderrTask =
                    process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(
                        (int)timeout.TotalMilliseconds))
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch { /* already gone */ }
                    OcxBreadcrumb.Mark(
                        "ocx-save-helper-timeout control=" +
                        request.Clsid);
                    AddToBlocklist(request.Clsid,
                        $"helper timed out after " +
                        $"{timeout.TotalSeconds:0}s in Save");
                    error = $"save helper ({route.RuntimeId}) " +
                            $"timed out after " +
                            $"{timeout.TotalSeconds:0}s; killed, " +
                            "IDE unaffected, control blocked " +
                            "from further helper attempts";
                    return false;
                }
                stdout = stdoutTask.GetAwaiter().GetResult();
                stderr = stderrTask.GetAwaiter().GetResult();
                exitCode = process.ExitCode;
            }
            catch (Exception ex) when (
                ex is InvalidOperationException or
                      System.ComponentModel.Win32Exception or
                      IOException)
            {
                error = $"cannot start save helper " +
                        $"({route.RuntimeId}): {ex.Message}";
                return false;
            }
            OcxBreadcrumb.Mark(
                $"ocx-save-helper-done control={request.Clsid} " +
                $"exit={exitCode}");

            if (!OcxSaveHelperProtocol.TryParseResult(stdout,
                    out var ok, out var helperError, out _))
            {
                // No result line: the control's Save took the
                // helper down. That is the isolation working —
                // report it, block retries, keep the IDE.
                AddToBlocklist(request.Clsid,
                    $"helper crashed in Save (exit {exitCode})");
                error = $"save helper ({route.RuntimeId}) crashed " +
                        $"in the control's Save (exit code " +
                        $"{exitCode})" +
                        (string.IsNullOrWhiteSpace(stderr)
                            ? "" : ": " + stderr.Trim()) +
                        "; IDE unaffected, control blocked from " +
                        "further helper attempts";
                return false;
            }
            if (!ok)
            {
                error = "save helper: " +
                        (helperError ?? "Save refused");
                return false;
            }
            if (!File.Exists(outPath))
            {
                error = "save helper reported success but wrote " +
                        "no blob";
                return false;
            }
            blob = File.ReadAllBytes(outPath);
            if (blob.Length == 0)
            {
                blob = null;
                error = "save helper produced an empty blob";
                return false;
            }
            return true;
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                // Temp cleanup must never mask the result.
            }
        }
    }

    internal static string? LocateHelperDll()
    {
        var env = Environment.GetEnvironmentVariable(
            "MuseVB_OCX_SAVE_HELPER");
        if (!string.IsNullOrEmpty(env) && File.Exists(env))
            return env;
        var baseDir = AppContext.BaseDirectory;
        foreach (var candidate in new[]
                 {
                     Path.Combine(baseDir, HelperDllName),
                     Path.Combine(baseDir, "ocx-save-helper",
                         HelperDllName),
                 })
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    private static (string FileName, string[] PrefixArgs)?
        ResolveLaunch(AxTypeLibRoute route, string helperDll,
            out string? error)
    {
        error = null;
        if (route.HelperBitness == PeBitness.CurrentProcess)
            return (AxTypeLibHelperClient.ChooseSameBitnessDotnet(
                        Environment.ProcessPath,
                        AxTypeLibHelperClient.MatchingDotnetExe(
                            PeBitness.CurrentProcess)),
                    new[] { helperDll });

        // Cross-bitness (designer placeholder case — capture is
        // not expected here, but the client stays correct):
        // apphost cache with the helper's dependencies, else an
        // installed matching-bitness dotnet host.
        try
        {
            var exe = EnsureHelperAppHost(route, helperDll);
            if (exe is not null)
                return (exe, Array.Empty<string>());
        }
        catch (Exception ex) when (ex is CompileException or
                                       IOException or
                                       UnauthorizedAccessException)
        {
            error = ex.Message;
        }
        var dotnet = AxTypeLibHelperClient.MatchingDotnetExe(
            route.HelperBitness);
        if (dotnet is not null)
            return (dotnet, new[] { helperDll });
        error ??= $"no {route.RuntimeId} apphost template and no " +
                  $"{route.HelperBitness.Describe()} dotnet.exe " +
                  "found for the save helper";
        return null;
    }

    private static string? EnsureHelperAppHost(
        AxTypeLibRoute route, string helperDll)
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), "MuseVB",
            "OcxSaveHelper", route.RuntimeId);
        var exe = Path.Combine(cacheDir, "MuseVB.OcxSaveHelper.exe");
        var cachedDll = Path.Combine(cacheDir, HelperDllName);
        var helperStamp = new FileInfo(helperDll);
        if (File.Exists(exe) && File.Exists(cachedDll) &&
            new FileInfo(cachedDll).Length == helperStamp.Length &&
            new FileInfo(cachedDll).LastWriteTimeUtc >=
                helperStamp.LastWriteTimeUtc)
            return exe;

        Directory.CreateDirectory(cacheDir);
        var sourceDir = Path.GetDirectoryName(helperDll)!;
        foreach (var name in HelperDependencyDlls)
        {
            var source = Path.Combine(sourceDir, name);
            if (File.Exists(source))
                File.Copy(source, Path.Combine(cacheDir, name),
                    overwrite: true);
        }
        File.WriteAllText(
            Path.Combine(cacheDir,
                "MuseVB.OcxSaveHelper.runtimeconfig.json"),
            VbCompiler.RuntimeConfigJson(winForms: true));
        var apphost = VbCompiler.CreateAppHost(HelperDllName,
            runtimeId: route.RuntimeId, guiSubsystem: false);
        File.WriteAllBytes(exe, apphost);
        return exe;
    }

    // ---- crash/hang blocklist file --------------------------------

    internal static string BlocklistPath()
    {
        var env = Environment.GetEnvironmentVariable(
            "MuseVB_OCX_SAVE_BLOCKLIST");
        if (!string.IsNullOrEmpty(env)) return env;
        var local = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "MuseVB",
            "ocx-save-helper-blocklist.txt");
    }

    private static string? BlocklistReason(string clsid)
    {
        try
        {
            var path = BlocklistPath();
            if (!File.Exists(path)) return null;
            return OcxSaveHelperBlocklist.ReasonFor(
                File.ReadAllLines(path), clsid);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            return null; // unreadable blocklist never blocks capture
        }
    }

    private static void AddToBlocklist(string clsid, string reason)
    {
        try
        {
            var path = BlocklistPath();
            Directory.CreateDirectory(
                Path.GetDirectoryName(path)!);
            File.AppendAllText(path,
                OcxSaveHelperBlocklist.FormatLine(clsid, reason) +
                Environment.NewLine);
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Best effort: failing to record must not fail capture.
        }
    }
}
