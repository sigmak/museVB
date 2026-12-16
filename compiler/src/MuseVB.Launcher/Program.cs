using System.Diagnostics;
using MuseVB.Compiler.ActiveX;
using MuseVB.Ide;

namespace MuseVB.Launcher;

// MuseVB.Launcher [Project1.vbp]
// Picks the IDE bitness from the project's OCX references
// (32-bit OCX -> win-x86 IDE, 64-bit-only/plain -> win-x64) and
// starts the side-by-side IDE build next to this launcher
// (win-x86\MuseVB.IDE.dll / win-x64\MuseVB.IDE.dll, or .exe in the
// release package). With no argument the win-x86 IDE opens
// first (most VB6 OCX examples are 32-bit), falling back to
// win-x64 when the x86 IDE/runtime is unavailable.
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var projectPath = args.Length > 0
            ? Path.GetFullPath(args[0]) : null;
        IReadOnlyList<AxBitness> bitnesses = Array.Empty<AxBitness>();
        if (projectPath is not null)
        {
            try
            {
                bitnesses = IdeLauncher.ProjectOcxBitnesses(
                    projectPath);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"프로젝트를 읽을 수 없습니다:\n{projectPath}\n" +
                    ex.Message,
                    "MuseVB Launcher", MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }
        }
        var plan = IdeLauncher.Plan(
            AppContext.BaseDirectory, bitnesses,
            projectSpecified: projectPath is not null);
        if (plan.Error is not null || plan.IdePath is null)
        {
            MessageBox.Show(plan.Error ?? "IDE를 찾을 수 없습니다.",
                "MuseVB Launcher", MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }
        var start = new ProcessStartInfo
        {
            FileName = plan.LaunchViaDotnetHost
                ? plan.DotnetHostPath!
                : plan.IdePath,
            UseShellExecute = !plan.LaunchViaDotnetHost,
            WorkingDirectory =
                Path.GetDirectoryName(plan.IdePath) ??
                AppContext.BaseDirectory,
        };
        if (plan.LaunchViaDotnetHost)
            start.ArgumentList.Add(plan.IdePath);
        if (projectPath is not null)
            start.ArgumentList.Add(projectPath);
        try
        {
            Process.Start(start);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"{plan.RuntimeId} IDE를 시작하지 못했습니다:\n" +
                $"{start.FileName}\n{ex.Message}",
                "MuseVB Launcher", MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}
