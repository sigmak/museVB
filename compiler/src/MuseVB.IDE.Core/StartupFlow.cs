namespace MuseVB.Ide;

// ---------------------------------------------------------------------
// Startup flow (first Windows user test, 2026-12-13): cancelling the
// New Project dialog at startup used to exit the IDE. The decision
// lives here, headless, so it is testable: cancel = open the IDE
// empty (no project), from where File > New/Open/Recent all work.
// The dialog itself is in the WinForms shell (MuseVB.IDE.Dialogs) and
// reports one of these actions.
// ---------------------------------------------------------------------

/// <summary>What the user chose in the startup / New Project dialog.</summary>
public enum StartupAction
{
    /// <summary>Create a new Standard EXE project.</summary>
    CreateNew,

    /// <summary>Open an existing .vbp chosen in the dialog.</summary>
    OpenExisting,

    /// <summary>Cancelled: start with no project open.</summary>
    StartEmpty,
}

/// <summary>Result of a startup choice. Session is null exactly when
/// the IDE starts empty (cancelled dialog).</summary>
public sealed record StartupOutcome(ProjectSession? Session)
{
    public bool IsEmpty => Session is null;
}

public static class StartupFlow
{
    /// <summary>Dialog cancelled/closed: the IDE opens empty instead
    /// of exiting. Closing that empty IDE exits normally.</summary>
    public static StartupOutcome Cancelled() => new(null);

    /// <summary>Open an existing project chosen at startup. Throws a
    /// clear FileNotFoundException when the .vbp or files it
    /// references are missing (see ProjectSession.Open).</summary>
    public static StartupOutcome Open(string vbpPath) =>
        new(ProjectSession.Open(vbpPath));

    /// <summary>Create a new project. When a project of the same name
    /// already exists in the folder, overwrite must be true — the
    /// shell asks the user first; nothing is clobbered silently.</summary>
    public static StartupOutcome Create(
        string directory, string projectName, bool overwrite = false) =>
        new(ProjectSession.CreateNew(directory, projectName, overwrite));

    /// <summary>Where the Open Project picker starts: the open
    /// project's folder, else the most recent project's folder,
    /// else Documents\MuseVBProjects (the New Project default),
    /// else Documents. Without this the picker starts in the
    /// IDE's own bin folder, which is never where projects live
    /// (proactive audit, 2026-12-14). Only existing folders are
    /// returned; null means let Windows decide.</summary>
    public static string? OpenProjectInitialDirectory(
        string? currentProjectPath,
        IEnumerable<string>? recentProjectPaths,
        string? documentsDirectory,
        Func<string, bool>? directoryExists = null)
    {
        directoryExists ??= Directory.Exists;
        foreach (var projectPath in new[] { currentProjectPath }
                     .Concat(recentProjectPaths ??
                             Array.Empty<string>()))
        {
            if (string.IsNullOrWhiteSpace(projectPath)) continue;
            // String-based parent (accepts both separators):
            // recent paths are Windows paths even when this logic
            // is headless-tested on Linux.
            var trimmed = projectPath.TrimEnd('\\', '/');
            var cut = trimmed.LastIndexOfAny(new[] { '\\', '/' });
            if (cut < 0) continue;
            var directory = trimmed[..cut];
            if (directory.EndsWith(':'))
                directory += trimmed[cut];
            if (directory.Length > 0 && directoryExists(directory))
                return directory;
        }
        if (!string.IsNullOrWhiteSpace(documentsDirectory))
        {
            var separator = documentsDirectory.Contains('\\')
                ? "\\" : "/";
            var musevbProjects = documentsDirectory.TrimEnd('\\', '/') +
                              separator + "MuseVBProjects";
            if (directoryExists(musevbProjects)) return musevbProjects;
            if (directoryExists(documentsDirectory))
                return documentsDirectory;
        }
        return null;
    }

    /// <summary>The .vbp a drag-drop onto the IDE should open:
    /// the first dropped .vbp file, or null when the drop holds
    /// none (the shell then refuses the drop instead of opening
    /// something unexpected).</summary>
    public static string? DroppedProjectPath(
        IEnumerable<string>? droppedPaths) =>
        droppedPaths?.FirstOrDefault(path =>
            path.EndsWith(".vbp",
                StringComparison.OrdinalIgnoreCase));
}
