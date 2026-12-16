using System.Diagnostics;
using System.Text.RegularExpressions;
using MuseVB.Compiler;
using MuseVB.Designer;

namespace MuseVB.Ide;

// ---------------------------------------------------------------------
// Make/build support (roadmap phase 4): construct and run the musevbc
// command for a project, and turn musevbc's output into a structured
// error list the shell can show (double-click jumps to File/Line).
//
// musevbc names its output after the .vbp Name= (Name.exe), always.
// When the project sets a different ExeName32, the IDE Make step
// renames Name.exe to ExeName after a successful build (move, so
// the output folder never holds a duplicate intermediate exe);
// CompileCommand.ExpectedExePath is therefore Name.exe (what musevbc
// actually produced), while ProjectSession.ExpectedExePath is the
// final Make destination.
// ---------------------------------------------------------------------

/// <summary>One parsed build diagnostic. File is a full path when it
/// could be resolved through the project, else the module name as
/// musevbc printed it (or the generated .cs file for Roslyn errors).</summary>
public sealed record BuildError(
    string? File, int? Line, int? Column, string Message, string Raw);

public static class BuildOutputParser
{
    // Form1: line 3:5 <msg>   (VB6 parse errors, module-prefixed)
    private static readonly Regex ModuleParseError = new(
        @"^([A-Za-z_][A-Za-z0-9_]*): line (\d+):(\d+) (.*)$",
        RegexOptions.Compiled);

    // line 3:5 <msg>  /  line 3: <msg>   (bare, e.g. .frm model errors)
    private static readonly Regex BareLineError = new(
        @"^line (\d+)(?::(\d+))?[: ]\s*(.*)$",
        RegexOptions.Compiled);

    // Calculator.cs(12,5): error CS1002: ; expected
    private static readonly Regex GeneratedCsError = new(
        @"^(.+\.cs)\((\d+),(\d+)\): (?:error|warning) (CS\d+): (.*)$",
        RegexOptions.Compiled);

    /// <summary>
    /// Parse musevbc output into errors. Handles the "VB6 parse errors:"
    /// block (module-prefixed lines), bare "line L:C" lines, the
    /// "Generated C# failed to compile:" block (Roslyn diagnostics;
    /// the generated-source dump after it is ignored), and single
    /// "musevbc: &lt;msg&gt;" errors. Success chatter (generated:/compiled:/
    /// runtime:/run:) and other unrecognized lines are ignored.
    /// When a project is given, module names resolve to document
    /// full paths via ProjectSession.FindDocument.
    /// </summary>
    public static IReadOnlyList<BuildError> Parse(
        string output, ProjectSession? project = null)
    {
        var errors = new List<BuildError>();
        var inGeneratedSource = false;
        foreach (var rawLine in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (line.Length == 0) continue;
            if (inGeneratedSource) continue;
            if (line == "--- generated C# ---")
            {
                inGeneratedSource = true;
                continue;
            }

            var body = line.StartsWith("musevbc: ", StringComparison.Ordinal)
                ? line[9..]
                : line;
            if (body is "VB6 parse errors:" or
                        "Generated C# failed to compile:")
                continue; // block header; the lines after it are errors

            var match = ModuleParseError.Match(body);
            if (match.Success)
            {
                var module = match.Groups[1].Value;
                errors.Add(new BuildError(
                    project?.FindDocument(module)?.FullPath ?? module,
                    int.Parse(match.Groups[2].Value),
                    int.Parse(match.Groups[3].Value),
                    match.Groups[4].Value, line));
                continue;
            }
            match = GeneratedCsError.Match(body);
            if (match.Success)
            {
                errors.Add(new BuildError(
                    match.Groups[1].Value,
                    int.Parse(match.Groups[2].Value),
                    int.Parse(match.Groups[3].Value),
                    match.Groups[4].Value + ": " + match.Groups[5].Value,
                    line));
                continue;
            }
            match = BareLineError.Match(body);
            if (match.Success)
            {
                errors.Add(new BuildError(null,
                    int.Parse(match.Groups[1].Value),
                    match.Groups[2].Success
                        ? int.Parse(match.Groups[2].Value)
                        : null,
                    match.Groups[3].Value, line));
                continue;
            }
            if (line.StartsWith("musevbc: ", StringComparison.Ordinal))
            {
                // Single top-level error: musevbc: Project file not found: X
                errors.Add(new BuildError(null, null, null, body, line));
            }
            // Anything else is success/progress chatter: ignore.
        }
        return errors;
    }
}

public sealed class BuildService
{
    /// <summary>Locate musevbc ($MuseVBC, next to the IDE, sibling build
    /// output) — delegated to DesignerSession.ResolveMuseVbc.</summary>
    public static string? ResolveMuseVbc() => DesignerSession.ResolveMuseVbc();

    /// <summary>
    /// Construct (but do not run) the musevbc command that builds this
    /// project into outputDirectory (default: project bin/).
    /// ExpectedExePath is Name.exe in the output directory — what
    /// musevbc produces even when ExeName32 differs (Make renames).
    /// </summary>
    public CompileCommand BuildCommand(ProjectSession project,
        string musevbcPath, string? outputDirectory = null,
        string? setupDirectory = null)
    {
        var outDir = outputDirectory ?? project.DefaultOutputDirectory;
        var expectedExe = Path.Combine(
            outDir, project.Project.Name + ".exe");
        // Deployment form (phase 5): the framework-dependent
        // default passes no flag, keeping the plain Make command.
        var deployArgs = project.Project.Deployment ==
            DeploymentMode.FrameworkDependent
            ? Array.Empty<string>()
            : new[] { "--deploy", project.Project.Deployment.CliName() };
        // Generated C# goes to obj/ by default so the output folder
        // holds only runnable files; the project option keeps it
        // visible in the output folder instead.
        var keepArgs = project.Project.KeepGenerated
            ? new[] { "--keep-generated" }
            : Array.Empty<string>();
        // Setup package (2026-12-14): --setup-dir makes musevbc also
        // generate the installer folder (install.ps1 + payload +
        // OCX registration) after a successful build.
        var setupArgs = setupDirectory is null
            ? Array.Empty<string>()
            : new[] { "--setup-dir", setupDirectory };
        var extraArgs = deployArgs.Concat(keepArgs)
            .Concat(setupArgs).ToArray();
        if (musevbcPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return new CompileCommand("dotnet",
                new[] { musevbcPath, project.ProjectPath, outDir }
                    .Concat(extraArgs).ToArray(),
                project.ProjectPath, outDir, expectedExe);
        return new CompileCommand(musevbcPath,
            new[] { project.ProjectPath, outDir }
                .Concat(extraArgs).ToArray(),
            project.ProjectPath, outDir, expectedExe);
    }

    /// <summary>Run a build command, capturing stdout+stderr.
    /// Cancellation kills the musevbc process tree.</summary>
    public async Task<(int ExitCode, string Output)> RunAsync(
        CompileCommand command, CancellationToken ct = default)
    {
        Directory.CreateDirectory(command.OutputDirectory);
        var start = new ProcessStartInfo(command.FileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in command.Arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException(
                $"Could not start {command.FileName}");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* already exited */ }
            throw;
        }
        return (process.ExitCode, (await stdout) + (await stderr));
    }
}
