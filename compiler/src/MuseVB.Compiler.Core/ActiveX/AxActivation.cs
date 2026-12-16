using System.Runtime.InteropServices;

namespace MuseVB.Compiler.ActiveX;

// ---------------------------------------------------------------------
// OCX activation-failure diagnosis (2026-12-13 user test: fpSpread
// in the x86 IDE failed with "it is registered, but this process is
// 32-bit and an in-process OCX must match the host bitness" — the
// message guessed bitness without ever stating the OCX's own, and
// the real HRESULT was thrown away).
//
// Rules enforced here, headless-tested:
//   * The server's real bitness comes from the PE header of the
//     InprocServer32 file registered for the CLSID, probed in the
//     registry view matching this process FIRST (the other view is
//     diagnostic only — a CLSID registered in both views must not
//     resolve to the wrong-bitness server).
//   * Every failure message states BOTH bitnesses, the server path
//     + registry view, and the HRESULT (hex + symbolic name) when
//     one exists.
//   * Guidance follows the evidence: bitness advice only on a real
//     mismatch, license advice on CLASS_E_NOTLICENSED, stale-
//     registration advice when the file is gone, dependency advice
//     on ERROR_MOD_NOT_FOUND. Never guess bitness when the HRESULT
//     says otherwise.
// This file is also linked into MuseVB.WinForms (internal there) so the
// runtime host and the designer compose identical messages.
// ---------------------------------------------------------------------

/// <summary>Which registry view a CLSID registration was found in.
/// Registry32 = the WOW6432Node view (32-bit registrations),
/// Registry64 = the native 64-bit view.</summary>
#if MuseVB_LINKED_INTERNAL
internal
#else
public
#endif
enum AxRegistryView
{
    Registry32,
    Registry64,
}

/// <summary>What the registry + file system say about one CLSID's
/// in-process server. ServerBitness is the PE machine type of the
/// registered file (Unknown when missing/not a PE).</summary>
#if MuseVB_LINKED_INTERNAL
internal
#else
public
#endif
sealed record AxRegisteredServer(
    string Path,
    AxRegistryView View,
    string? ThreadingModel,
    bool FileExists,
    AxBitness ServerBitness);

#if MuseVB_LINKED_INTERNAL
internal
#else
public
#endif
static class AxActivation
{
    /// <summary>Registry views to probe for a CLSID, process-
    /// matching view first: COM activation in this process can only
    /// use the matching view, so a same-CLSID registration in the
    /// other view must never shadow it.</summary>
    public static AxRegistryView[] ViewsToProbe(
        AxBitness processBitness) =>
        processBitness == AxBitness.X86
            ? new[] { AxRegistryView.Registry32,
                      AxRegistryView.Registry64 }
            : new[] { AxRegistryView.Registry64,
                      AxRegistryView.Registry32 };

    public static string Describe(this AxRegistryView view) =>
        view == AxRegistryView.Registry32
            ? "32-bit registry view (WOW6432Node)"
            : "64-bit registry view";

    /// <summary>Normalize an InprocServer32 value into a usable
    /// file path: strip surrounding quotes and expand environment
    /// variables ("%SystemRoot%\SysWOW64\SPR32X80.OCX" is a real
    /// registration shape; the raw value fails File.Exists and the
    /// PE bitness check).</summary>
    public static string NormalizeServerPath(string raw)
    {
        var path = raw.Trim();
        if (path.Length >= 2 && path[0] == '"' &&
            path[^1] == '"')
            path = path[1..^1].Trim();
        return Environment.ExpandEnvironmentVariables(path);
    }

    /// <summary>Deepest COM HRESULT in an exception chain, or null
    /// when no COMException is present. AxHost wraps creation
    /// failures, so the chain must be walked, not just the top.</summary>
    public static int? ExtractHResult(Exception? error)
    {
        for (var current = error; current is not null;
             current = current.InnerException)
            if (current is COMException com)
                return com.HResult;
        return null;
    }

    /// <summary>Symbolic name + plain guidance for the HRESULTs
    /// OCX activation actually produces. Unknown codes keep their
    /// hex value and get no invented explanation.</summary>
    public static (string Name, string Guidance) DescribeHResult(
        int hresult) => unchecked((uint)hresult) switch
    {
        0x80040154 => ("REGDB_E_CLASSNOTREG",
            "COM could not find the class registration usable by " +
            "this process; re-register the OCX with the regsvr32 " +
            "matching its bitness (32-bit OCX: " +
            @"C:\Windows\SysWOW64\regsvr32.exe)"),
        0x80040112 => ("CLASS_E_NOTLICENSED",
            "the control is licensed and no design-time license " +
            "was accepted; install the product's developer " +
            "license on this PC (the license key registered " +
            @"under HKCR\Licenses\<CLSID> is used automatically " +
            "when present)"),
        0x80040111 => ("CLASS_E_CLASSNOTAVAILABLE",
            "the class factory refused to create the control " +
            "(the server does not support this class or its " +
            "creation mode)"),
        0x80004002 => ("E_NOINTERFACE",
            "the control does not expose an interface the host " +
            "requires (IOleObject/IDispatch); it may not be a " +
            "visual ActiveX control at all"),
        0x8007007E => ("ERROR_MOD_NOT_FOUND",
            "a dependency DLL of the OCX could not be loaded; " +
            "install the product/runtime the OCX ships with " +
            "(missing dependency is the usual cause)"),
        0x80070002 => ("ERROR_FILE_NOT_FOUND",
            "the registered server file (or a dependency) does " +
            "not exist at the registered path; the registration " +
            "is stale — reinstall or re-register the OCX"),
        0x80070005 => ("E_ACCESSDENIED",
            "access was denied creating the control (file or " +
            "registry permissions, or a security policy)"),
        0x800401F0 => ("CO_E_NOTINITIALIZED",
            "COM was not initialized on this thread; the host " +
            "must run on an STA thread with COM initialized"),
        0x8001010E => ("RPC_E_WRONG_THREAD",
            "the control was created on the wrong thread; " +
            "ActiveX controls must be created on the STA UI " +
            "thread"),
        0x80040155 => ("REGDB_E_IIDNOTREG",
            "an interface the control needs is not registered; " +
            "re-register the OCX and its type library"),
        0x80004005 => ("E_FAIL",
            "the control's class factory failed without a " +
            "specific reason (often a missing dependency or a " +
            "license check inside the control)"),
        _ => ("", ""),
    };

    /// <summary>Compose the creation-failure message from evidence:
    /// both bitnesses, server path/view, HRESULT + guidance. The
    /// bitness-mismatch advice appears only when the PE headers
    /// actually disagree.</summary>
    public static string ComposeCreationFailure(
        string displayName, string clsid,
        AxBitness processBitness,
        AxRegisteredServer? server,
        int? hresult, string? innerMessage = null,
        string kind = "ActiveX control")
    {
        var parts = new List<string>
        {
            $"Cannot create {kind} {displayName} " +
            $"(CLSID {clsid})",
        };
        if (hresult is { } hr)
        {
            var (name, _) = DescribeHResult(hr);
            parts.Add($"activation failed with HRESULT " +
                      $"0x{hr:X8}" +
                      (name.Length > 0 ? $" ({name})" : ""));
        }
        else if (!string.IsNullOrWhiteSpace(innerMessage))
        {
            parts.Add("activation failed: " +
                      innerMessage.Trim().TrimEnd('.'));
        }

        if (server is null)
        {
            parts.Add("no InprocServer32 registration was found " +
                      "in either registry view; register the OCX " +
                      "with the regsvr32 matching its bitness " +
                      @"(32-bit OCX: C:\Windows\SysWOW64\" +
                      "regsvr32.exe) or install the product that " +
                      "ships it");
        }
        else
        {
            parts.Add($"registered server is {server.Path} " +
                      $"({server.View.Describe()}" +
                      (server.ThreadingModel is { } threading
                          ? $", ThreadingModel={threading}" : "") +
                      $"), server is " +
                      $"{server.ServerBitness.Describe()}, this " +
                      $"process is {processBitness.Describe()}");
            if (!server.FileExists)
                parts.Add("the registered server file does not " +
                          "exist — the registration is stale; " +
                          "reinstall or re-register the OCX");
            else if (server.ServerBitness != AxBitness.Unknown &&
                     server.ServerBitness != processBitness)
                parts.Add("the bitnesses differ and an " +
                          "in-process OCX must match the host: " +
                          "run/publish the " +
                          (server.ServerBitness == AxBitness.X86
                              ? "IDE/program as win-x86"
                              : "IDE/program as win-x64"));
            else if (server.ServerBitness ==
                     AxBitness.Unknown)
                parts.Add("the server file's bitness could not " +
                          "be read from its PE header");
        }

        if (hresult is { } code)
        {
            var (_, guidance) = DescribeHResult(code);
            // Bitness mismatch already explained above; the
            // HRESULT guidance is the specific next step.
            if (guidance.Length > 0)
                parts.Add(guidance);
        }
        return string.Join("; ", parts) + ".";
    }

    /// <summary>regsvr32.exe matching an OCX's bitness. The
    /// 32-bit registrar lives in SysWOW64 on 64-bit Windows;
    /// using the System32 one for a 32-bit OCX is the classic
    /// failed-registration trap, so the path is always named.</summary>
    public static string Regsvr32Path(AxBitness ocxBitness) =>
        ocxBitness == AxBitness.X86
            ? @"C:\Windows\SysWOW64\regsvr32.exe"
            : @"C:\Windows\System32\regsvr32.exe";

    private static string KoreanBitness(AxBitness bitness) =>
        bitness switch
        {
            AxBitness.X86 => "32비트 (x86)",
            AxBitness.X64 => "64비트 (x64)",
            AxBitness.Arm64 => "64비트 (ARM64)",
            _ => "알 수 없음",
        };

    /// <summary>End-user Korean message for a made program whose
    /// OCX cannot be activated (2026-12-14: unregistered F1Book
    /// OCX killed the exe with the raw JIT COMException dialog).
    /// Names the control instance + type, CLSID, OCX file,
    /// both bitnesses and the concrete fix (install, or register
    /// with the bitness-matching regsvr32), and states the
    /// degrade contract: placeholder shown, program keeps
    /// running, this control's features unavailable. The
    /// English ComposeCreationFailure stays the log detail.</summary>
    public static string ComposeRuntimeFailureKorean(
        string controlName, string typeName, string clsid,
        string? expectedOcxFile, AxBitness expectedBitness,
        AxBitness processBitness, AxRegisteredServer? server,
        int? hresult, string? innerMessage = null)
    {
        var ocxBitness = server is { ServerBitness: not
                               AxBitness.Unknown }
            ? server.ServerBitness
            : expectedBitness;
        var ocxFile = server?.Path ??
                      (string.IsNullOrWhiteSpace(expectedOcxFile)
                          ? null : expectedOcxFile.Trim());
        var lines = new List<string>
        {
            "ActiveX 컨트롤을 불러올 수 없습니다.",
            "",
            $"컨트롤: {(controlName.Length > 0 ? controlName : typeName)}" +
            (typeName.Length > 0 && typeName != controlName
                ? $" ({typeName})" : ""),
            $"CLSID: {clsid}",
            "OCX 파일: " + (ocxFile ?? "(알 수 없음 — " +
                "컨트롤을 제공하는 제품을 설치하세요)"),
        };
        if (server is not null &&
            !string.IsNullOrWhiteSpace(expectedOcxFile) &&
            !string.Equals(server.Path, expectedOcxFile.Trim(),
                StringComparison.OrdinalIgnoreCase))
            lines.Add($"등록된 파일: {server.Path} " +
                      $"({(server.View == AxRegistryView.Registry32 ? "32비트" : "64비트")} 레지스트리)");
        lines.Add($"비트수: 프로그램 {KoreanBitness(processBitness)}, " +
                  $"OCX {KoreanBitness(ocxBitness)}");
        if (hresult is { } hr)
        {
            var (name, _) = DescribeHResult(hr);
            lines.Add($"오류: 0x{hr:X8}" +
                      (name.Length > 0 ? $" ({name})" : "") +
                      (unchecked((uint)hr) == 0x80040154
                          ? " — 클래스가 등록되지 않았습니다."
                          : ""));
        }
        else if (!string.IsNullOrWhiteSpace(innerMessage))
            lines.Add("오류: " + innerMessage.Trim());
        lines.Add("");
        lines.Add("해결 방법:");
        if (ocxBitness != AxBitness.Unknown &&
            processBitness != AxBitness.Unknown &&
            ocxBitness != processBitness)
            lines.Add($"- OCX와 프로그램의 비트수가 다릅니다. " +
                      $"{KoreanBitness(ocxBitness)}용으로 만든 " +
                      "프로그램을 실행하세요.");
        if (server is { FileExists: false })
            lines.Add("- 등록된 OCX 파일이 없습니다. 제품을 " +
                      "다시 설치하거나 OCX를 다시 등록하세요.");
        lines.Add("- OCX를 제공하는 제품을 이 PC에 설치하세요.");
        if (ocxFile is not null)
            lines.Add("- 또는 관리자 권한 명령 프롬프트에서 " +
                      "다음을 실행해 등록하세요:\n  " +
                      $"{Regsvr32Path(ocxBitness)} \"{ocxFile}\"");
        else
            lines.Add("- OCX 파일이 있으면 관리자 권한 명령 " +
                      "프롬프트에서 비트수에 맞는 regsvr32로 " +
                      $"등록하세요 (32비트: {Regsvr32Path(AxBitness.X86)}, " +
                      $"64비트: {Regsvr32Path(AxBitness.X64)}).");
        lines.Add("");
        lines.Add("이 컨트롤은 자리표시자로 표시되며 프로그램은 " +
                  "계속 실행됩니다. 해당 컨트롤의 기능은 사용할 " +
                  "수 없습니다.");
        return string.Join("\n", lines);
    }

    /// <summary>Short Korean label painted inside the runtime
    /// placeholder rectangle (the full message is the dialog +
    /// log; the rectangle only needs identity + reason).</summary>
    public static string ComposePlaceholderLabel(
        string controlName, string typeName, int? hresult) =>
        (controlName.Length > 0 ? controlName + "\n" : "") +
        (typeName.Length > 0 ? typeName + "\n" : "") +
        "ActiveX 컨트롤을 불러올 수 없습니다\n" +
        "(OCX 미설치/미등록 — 자리표시자)" +
        (hresult is { } hr ? $"\n0x{hr:X8}" : "");
}
