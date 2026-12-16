using MuseVB.Compiler;
using MuseVB.Compiler.ActiveX;

namespace MuseVB.Ide;

// ---------------------------------------------------------------------
// Dual-bitness IDE launcher (2026-12-14 user requirement): building
// MuseVB.IDE in Visual Studio 2026 produces BOTH IDEs side by side
// (bin\<config>\ide\win-x86 and ...\win-x64, plus MuseVB.Launcher.exe
// at bin\<config>\ide\). Opening a project through the launcher
// inspects the .vbp references: a 32-bit OCX project starts the
// win-x86 IDE, a 64-bit-only OCX project the win-x64 IDE, and a
// plain project the win-x64 IDE. With NO project argument the
// win-x86 IDE opens first (2026-12-14 user: most VB6 examples use
// 32-bit OCXs, so starting x64 only to relaunch on open is the
// wrong default); if that IDE or its 32-bit runtime is missing,
// the win-x64 IDE opens instead of an error. No publish-on-demand
// at open time; the other-bitness IDE is already built.
// Decision logic here is pure/headless-tested; MuseVB.Launcher is a
// thin shell that shows the error or starts the process.
// ---------------------------------------------------------------------

public sealed record IdeLaunchPlan(
    string RuntimeId,
    AxBitness Bitness,
    /// <summary>MuseVB.IDE.exe, or MuseVB.IDE.dll when
    /// <see cref="LaunchViaDotnetHost"/>.</summary>
    string? IdePath,
    bool LaunchViaDotnetHost,
    string? DotnetHostPath,
    /// <summary>Why the launch cannot proceed, or null.</summary>
    string? Error,
    /// <summary>Set when the preferred IDE was unavailable and a
    /// fallback IDE is launched instead (no-project x86 default
    /// falling back to x64). The IDE title bar shows the bitness,
    /// so this is diagnostic, not a dialog.</summary>
    string? Note = null);

public static class IdeLauncher
{
    /// <summary>IDE bitness to start. A specified project decides
    /// by its OCX references: any 32-bit OCX -&gt; win-x86,
    /// 64-bit-only -&gt; win-x64, plain/unknown -&gt; win-x64.
    /// No project specified -&gt; win-x86 first, because most
    /// legacy OCX examples are 32-bit and the project the user is
    /// about to open most likely needs the x86 designer.</summary>
    public static AxBitness DecideBitness(
        IEnumerable<AxBitness> ocxBitnesses,
        bool projectSpecified = true)
    {
        if (!projectSpecified) return AxBitness.X86;
        return OcxIdeRelaunch.NeededIdeBitness(ocxBitnesses)
            == AxBitness.X86
            ? AxBitness.X86
            : AxBitness.X64;
    }

    /// <summary>PE bitness of every OCX/COM reference in a .vbp
    /// (header bytes only — the OCX is never loaded). References
    /// whose file cannot be located contribute Unknown, which does
    /// not force win-x86 on its own... except that a bare VB6 file
    /// name resolves through the Windows system folders / registry
    /// first (ProjectReference.ResolveExistingPath), so a real
    /// 32-bit OCX project is recognized even though Object= lines
    /// carry no path.</summary>
    public static IReadOnlyList<AxBitness> ProjectOcxBitnesses(
        string vbpPath)
    {
        var fullPath = Path.GetFullPath(vbpPath);
        var (text, _) = SourceText.ReadFile(fullPath);
        var project = VbpProject.Parse(text);
        var directory = Path.GetDirectoryName(fullPath)!;
        return project.References
            .Where(r => (r.Kind is ReferenceKind.OcxControl or
                                   ReferenceKind.ComTypeLibrary) &&
                        !r.IsCommonDialogShim)
            .Select(r => r.ResolveExistingPath(directory) is { } path
                ? PeBitness.ReadFile(path)
                : AxBitness.Unknown)
            .ToList();
    }

    /// <summary>Plan the launch from the launcher's folder: the
    /// matching IDE is &lt;rid&gt;\MuseVB.IDE.exe (release package) or
    /// &lt;rid&gt;\MuseVB.IDE.dll (VS build output, launched through
    /// the same-bitness dotnet host). Also accepts being run from
    /// inside one of the rid folders (parent is searched). With
    /// no project specified the win-x86 IDE is preferred, falling
    /// back to a usable win-x64 IDE rather than erroring.</summary>
    public static IdeLaunchPlan Plan(
        string launcherDirectory,
        IEnumerable<AxBitness> ocxBitnesses,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? getEnvironmentVariable = null,
        bool projectSpecified = true)
    {
        fileExists ??= File.Exists;
        var bitness = DecideBitness(ocxBitnesses, projectSpecified);
        var plan = PlanFor(launcherDirectory, bitness,
            fileExists, getEnvironmentVariable, projectSpecified);
        if (plan.Error is null || projectSpecified)
            return plan;
        // No project: x86 is a preference, not a requirement.
        // A PC without the 32-bit runtime (or without the x86
        // build) still gets an IDE, not an error dialog; opening
        // a 32-bit OCX project there offers the relaunch path
        // with the runtime guidance.
        var fallback = PlanFor(launcherDirectory, AxBitness.X64,
            fileExists, getEnvironmentVariable, projectSpecified);
        return fallback.Error is null
            ? fallback with
            {
                Note = "기본 32비트 IDE를 열 수 없어 64비트 IDE로 " +
                       "대신 열었습니다.",
            }
            : plan;
    }

    private static IdeLaunchPlan PlanFor(
        string launcherDirectory,
        AxBitness bitness,
        Func<string, bool> fileExists,
        Func<string, string?>? getEnvironmentVariable,
        bool projectSpecified)
    {
        var rid = bitness == AxBitness.X86 ? "win-x86" : "win-x64";
        foreach (var root in CandidateRoots(launcherDirectory))
        {
            var exe = Path.Combine(root, rid, "MuseVB.IDE.exe");
            if (fileExists(exe))
                return new IdeLaunchPlan(
                    rid, bitness, exe, false, null, null);
            var dll = Path.Combine(root, rid, "MuseVB.IDE.dll");
            if (fileExists(dll))
            {
                var host = OcxIdeRelaunch.FindDotnetHost(
                    rid, fileExists, getEnvironmentVariable);
                return host is null
                    ? new IdeLaunchPlan(rid, bitness, dll, true, null,
                        OcxIdeRelaunch.RuntimeMissingMessage(rid,
                            bitness == AxBitness.X86
                                ? "32-bit OCX" : "64-bit OCX",
                            projectSpecified))
                    : new IdeLaunchPlan(
                        rid, bitness, dll, true, host, null);
            }
        }
        return new IdeLaunchPlan(rid, bitness, null, false, null,
            $"{rid} IDE를 찾을 수 없습니다: " +
            $"{Path.Combine(launcherDirectory, rid, "MuseVB.IDE.dll")}\n\n" +
            "Visual Studio 2026에서 compiler\\MuseVB.slnx를 열고 " +
            "MuseVB.IDE 프로젝트를 빌드하세요. 빌드하면 win-x86과 " +
            "win-x64 IDE가 bin 폴더 아래 ide\\win-x86, ide\\win-x64에 " +
            "함께 만들어지고, MuseVB.Launcher.exe가 프로젝트에 맞는 " +
            "IDE를 골라 실행합니다(프로젝트를 지정하지 않으면 " +
            "32비트 IDE가 먼저 열립니다).");
    }

    private static IEnumerable<string> CandidateRoots(string directory)
    {
        yield return directory;
        var parent = Path.GetDirectoryName(directory.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar));
        if (parent is not null) yield return parent;
    }
}
