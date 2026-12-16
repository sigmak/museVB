namespace MuseVB.Designer;

// MuseVB form designer (roadmap phase 3B).
// usage: MuseVB.Designer [Form1.frm]
// Theme/palette/canvas/inspector live in MuseVB.Designer.UI (phase 4).
// Modern designer UX (component palette + Object Inspector, after
// Delphi; snap guides / multi-select / searchable properties after
// modern IDEs) over the VB6 .frm format — not a VB6 IDE replica.
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        // Exception guard: show + log to Output + recover instead
        // of stopping (same guard as the integrated IDE).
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
                        "MuseVB Designer", MessageBoxButtons.OK,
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
                        "MuseVB Designer", MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
            }
            catch (Exception) { /* last-resort guard */ }
        };
        var session = args.Length > 0 && File.Exists(args[0])
            ? DesignerSession.Open(args[0])
            : DesignerSession.NewForm();
        Application.Run(new MainForm(session));
    }
}

