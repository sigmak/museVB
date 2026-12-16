
namespace MuseVB.Ide;

// MuseVB integrated IDE (roadmap phase 4).
// usage: MuseVB.IDE [Project1.vbp]
//
// Startup (fixed after the first Windows user test, 2026-12-13):
// with a .vbp path argument that project opens directly. With no
// argument the startup dialog shows first — recent projects
// (click opens, missing files pruned), Create, Open Existing…,
// or Cancel. Cancelling opens the IDE empty (no
// project) instead of exiting; File > New/Open/Recent work from
// there, and closing the empty IDE exits normally. A bad path
// argument shows the error and falls back to the dialog.
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        // Exception guard: a designer/IDE exception (e.g. the
        // TabControl adornment crash, 2026-12-13) shows a message,
        // logs to the Output panel, and the IDE recovers instead
        // of stopping. Nothing is swallowed silently.
        Application.SetUnhandledExceptionMode(
            UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            // The guard itself must never throw: a handler
            // failure would terminate the process it protects.
            try
            {
                var form = Application.OpenForms
                    .OfType<MainForm>().FirstOrDefault();
                if (form is not null)
                    form.ReportUnhandledException(e.Exception);
                else
                    MessageBox.Show(
                        $"{e.Exception.GetType().Name}: " +
                        e.Exception.Message,
                        "MuseVB IDE", MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
            }
            catch (Exception) { /* last-resort guard */ }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                if (e.ExceptionObject is Exception ex)
                    MessageBox.Show(
                        $"{ex.GetType().Name}: {ex.Message}",
                        "MuseVB IDE", MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
            }
            catch (Exception) { /* last-resort guard */ }
        };

        ProjectSession? session = null;
        if (args.Length > 0)
        {
            try
            {
                session = StartupFlow.Open(args[0]).Session;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"프로젝트를 열 수 없습니다:\n{args[0]}\n{ex.Message}",
                    "MuseVB IDE", MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
        if (session is null &&
            (args.Length == 0 || !File.Exists(args[0])))
        {
            // No (usable) argument: offer Create / Open Existing.
            // Cancel is not an exit — it starts empty.
            using var dialog = new NewProjectDialog();
            dialog.StartPosition = FormStartPosition.CenterScreen;
            if (dialog.ShowDialog() == DialogResult.OK)
            {
                try
                {
                    session = dialog.Choice switch
                    {
                        StartupAction.OpenExisting => StartupFlow.Open(
                            dialog.SelectedProjectPath!).Session,
                        StartupAction.CreateNew => StartupFlow.Create(
                            dialog.ProjectDirectory, dialog.ProjectName,
                            dialog.Overwrite).Session,
                        _ => null,
                    };
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "MuseVB IDE",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    session = null; // fall through to the empty IDE
                }
            }
        }
        // Warm the installed COM/OCX cache in the background so
        // the References dialog list is immediate (2026-12-14).
        RegisteredComCache.Shared.WarmUp(
            new WindowsRegisteredComSource());
        Application.Run(new MainForm(session));
    }
}
