using VB7.Compiler;
using VB7.Compiler.ActiveX;

namespace VB7.Ide;

// ---------------------------------------------------------------------
// Dual-bitness IDE launcher (2026-12-14 user requirement): building
// VB7.IDE in Visual Studio 2026 produces BOTH IDEs side by side
// (bin\<config>\ide\win-x86 and ...\win-x64, plus VB7.Launcher.exe
// at bin\<config>\ide\). Opening a project through the launcher
// inspects the .vbp references: a 32-bit OCX project starts the
// win-x86 IDE, everything else the win-x64 IDE. No publish-on-
// demand at open time; the other-bitness IDE is already built.
// Decision logic here is pure/headless-tested; VB7.Launcher is a
// thin shell that shows the error or starts the process.
// ---------------------------------------------------------------------

public sealed record IdeLaunchPlan(
    string RuntimeId,
    AxBitness Bitness,
    /// <summary>VB7.IDE.exe, or VB7.IDE.dll when
    /// <see cref="LaunchViaDotnetHost"/>.</summary>
    string? IdePath,
    bool LaunchViaDotnetHost,
    string? DotnetHostPath,
    /// <summary>Why the launch cannot proceed, or null.</summary>
    string? Error);

public static class IdeLauncher
{
    /// <summary>IDE bitness for a project: win-x86 when any OCX/COM
    /// reference is 32-bit (designing with the real control needs
    /// the matching process), win-x64 otherwise.</summary>
    public static AxBitness DecideBitness(
        IEnumerable<AxBitness> ocxBitnesses) =>
        OcxIdeRelaunch.NeededIdeBitness(ocxBitnesses) == AxBitness.X86
            ? AxBitness.X86
            : AxBitness.X64;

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
    /// matching IDE is &lt;rid&gt;\VB7.IDE.exe (release package) or
    /// &lt;rid&gt;\VB7.IDE.dll (VS build output, launched through
    /// the same-bitness dotnet host). Also accepts being run from
    /// inside one of the rid folders (parent is searched).</summary>
    public static IdeLaunchPlan Plan(
        string launcherDirectory,
        IEnumerable<AxBitness> ocxBitnesses,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        fileExists ??= File.Exists;
        var bitness = DecideBitness(ocxBitnesses);
        var rid = bitness == AxBitness.X86 ? "win-x86" : "win-x64";
        foreach (var root in CandidateRoots(launcherDirectory))
        {
            var exe = Path.Combine(root, rid, "VB7.IDE.exe");
            if (fileExists(exe))
                return new IdeLaunchPlan(
                    rid, bitness, exe, false, null, null);
            var dll = Path.Combine(root, rid, "VB7.IDE.dll");
            if (fileExists(dll))
            {
                var host = OcxIdeRelaunch.FindDotnetHost(
                    rid, fileExists, getEnvironmentVariable);
                return host is null
                    ? new IdeLaunchPlan(rid, bitness, dll, true, null,
                        OcxIdeRelaunch.RuntimeMissingMessage(rid,
                            bitness == AxBitness.X86
                                ? "32-bit OCX" : "64-bit OCX"))
                    : new IdeLaunchPlan(
                        rid, bitness, dll, true, host, null);
            }
        }
        return new IdeLaunchPlan(rid, bitness, null, false, null,
            $"{rid} IDE를 찾을 수 없습니다: " +
            $"{Path.Combine(launcherDirectory, rid, "VB7.IDE.dll")}\n\n" +
            "Visual Studio 2026에서 compiler\\VB7.slnx를 열고 " +
            "VB7.IDE 프로젝트를 빌드하세요. 빌드하면 win-x86과 " +
            "win-x64 IDE가 bin 폴더 아래 ide\\win-x86, ide\\win-x64에 " +
            "함께 만들어지고, VB7.Launcher.exe가 프로젝트에 맞는 " +
            "IDE를 골라 실행합니다.");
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
