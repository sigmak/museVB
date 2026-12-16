using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MuseVB.Compiler.ActiveX;

namespace MuseVB.Compiler;

// ---------------------------------------------------------------------
// Setup package generation (user request 2026-12-14).
//
// A made program that hosts OCX controls cannot just be copied to
// another PC: the OCX must be present AND registered, or activation
// fails with REGDB_E_CLASSNOTREG. VB6 solved this with the Package &
// Deployment Wizard. MuseVB generates the same thing without any
// external tool on either PC (no Inno Setup / WiX needed):
//
//   <setup folder>/
//     install.bat / install.ps1     run this on the target PC
//     uninstall.bat / uninstall.ps1
//     manifest.json                 what is being installed
//     payload/                      exe + dlls + OCX/DLL files
//     README-설치.txt
//
// install.ps1 self-elevates (Program Files + regsvr32 + HKLM
// uninstall entry all need admin), checks for the .NET 10 Desktop
// Runtime of the right bitness (guidance + download address when
// missing; framework/single-file payloads only), copies payload to
// Program Files (Program Files (x86) for a win-x86 app), registers
// each OCX/COM dll with the regsvr32 matching ITS bitness
// (SysWOW64 for 32-bit — the classic trap), creates all-users
// (common) Desktop + Start Menu shortcuts — per-user folders
// would be the elevated account's profile, the wrong desktop
// when UAC used different admin credentials — and an
// Add/Remove Programs entry whose uninstall unregisters the
// OCX files and removes only the files it installed (the
// install folder may be an existing/shared folder; anything
// else in it is the user's and stays).
//
// The scripts are generic: everything project-specific lives in
// manifest.json, which the scripts read. That keeps the generated
// script text identical for every project (and headlessly testable).
// Scripts are written UTF-8 with BOM so Windows PowerShell 5.1
// reads the Korean messages correctly.
// ---------------------------------------------------------------------

/// <summary>One OCX/COM file shipped in the setup payload and
/// registered on the target PC.</summary>
public sealed record SetupComponent(
    string SourcePath,
    string FileName,
    AxBitness Bitness,
    // True: registration failure fails the install (OCX controls).
    // False: warn and continue (a COM type-library dll may have no
    // DllRegisterServer entry point).
    bool RegistrationRequired);

/// <summary>What the setup package installs.</summary>
public sealed record SetupAppInfo(
    string Name,
    string ExeFileName,
    string Version,
    string? Company,
    string RuntimeId,
    DeploymentMode Deployment)
{
    public bool IsX86 => RuntimeId == "win-x86";

    /// <summary>Framework/single-file payloads need the .NET 10
    /// Desktop Runtime on the target; self-contained forms do not.</summary>
    public bool RequiresDesktopRuntime => Deployment is
        DeploymentMode.FrameworkDependent or DeploymentMode.SingleFile;
}

public sealed record SetupPackageResult(
    string SetupDirectory,
    int PayloadFileCount,
    long PayloadBytes,
    IReadOnlyList<string> Warnings,
    string? SetupExePath = null);

public static class SetupPackage
{
    public const string ManifestFileName = "manifest.json";
    public const string PayloadFolderName = "payload";

    /// <summary>regsvr32 path for a component bitness, as written
    /// into the manifest (the script also derives it, so a hand-
    /// edited manifest cannot pick the wrong registrar).</summary>
    public static string Regsvr32Path(AxBitness bitness) =>
        AxActivation.Regsvr32Path(bitness);

    public static string BitnessName(AxBitness bitness) => bitness switch
    {
        AxBitness.X86 => "x86",
        AxBitness.X64 => "x64",
        AxBitness.Arm64 => "arm64",
        _ => "unknown",
    };

    /// <summary>
    /// Build the setup folder: copy the made program's output files
    /// and the OCX/COM component files into payload/, then write
    /// manifest + install/uninstall scripts. The payload exe is
    /// stored under its final name (ExeName32), matching what the
    /// IDE's Make rename produces.
    /// </summary>
    public static SetupPackageResult Generate(
        string setupDirectory,
        string payloadSourceDirectory,
        SetupAppInfo app,
        IReadOnlyList<SetupComponent> components)
    {
        var setupDir = Path.GetFullPath(setupDirectory);
        var payloadSource = Path.GetFullPath(payloadSourceDirectory);
        if (!Directory.Exists(payloadSource))
            throw new CompileException(
                $"Setup: build output folder not found: {payloadSource}");
        // The setup folder must not live inside the payload source,
        // or copying the payload would recurse into itself.
        var setupWithSep = setupDir.TrimEnd(
            Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var sourceWithSep = payloadSource.TrimEnd(
            Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (setupWithSep.StartsWith(sourceWithSep,
                StringComparison.OrdinalIgnoreCase))
            throw new CompileException(
                "Setup: the setup folder must not be inside the " +
                $"build output folder ({payloadSource}). " +
                "Choose a sibling folder, e.g. setup next to bin.");

        var warnings = new List<string>();
        var payloadDir = Path.Combine(setupDir, PayloadFolderName);
        Directory.CreateDirectory(payloadDir);

        // Payload: every file of the build output, relative paths
        // kept. The produced exe (AssemblyName.exe) is renamed to
        // the final ExeName when they differ.
        var payloadFiles = new List<string>();
        long payloadBytes = 0;
        foreach (var file in Directory.GetFiles(payloadSource, "*",
                     SearchOption.AllDirectories)
                 .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var relative = Path.GetRelativePath(payloadSource, file);
            var destinationRelative = relative;
            // Only the top-level produced exe gets the final name.
            if (!relative.Contains(Path.DirectorySeparatorChar) &&
                relative.EndsWith(".exe",
                    StringComparison.OrdinalIgnoreCase) &&
                !relative.Equals(app.ExeFileName,
                    StringComparison.OrdinalIgnoreCase))
                destinationRelative = app.ExeFileName;
            var destination = Path.Combine(payloadDir, destinationRelative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
            payloadFiles.Add(destinationRelative.Replace(
                Path.DirectorySeparatorChar, '/'));
            payloadBytes += new FileInfo(destination).Length;
        }
        if (!payloadFiles.Any(f => f.Equals(app.ExeFileName,
                StringComparison.OrdinalIgnoreCase)))
            throw new CompileException(
                $"Setup: {app.ExeFileName} not found in the build " +
                $"output ({payloadSource}); build the project first.");

        // Components (OCX / COM dll): copied beside the exe and
        // registered from the install folder. A missing file is a
        // hard error — a setup that cannot register its OCX is
        // exactly the broken package this feature exists to avoid.
        foreach (var component in components)
        {
            if (!File.Exists(component.SourcePath))
                throw new CompileException(
                    $"Setup: OCX/COM file not found: " +
                    $"{component.SourcePath} ({component.FileName}). " +
                    "Restore the file or remove the reference, " +
                    "then make the setup package again.");
            var destination = Path.Combine(payloadDir, component.FileName);
            if (!Path.GetFullPath(component.SourcePath).Equals(
                    Path.GetFullPath(destination),
                    StringComparison.OrdinalIgnoreCase))
                File.Copy(component.SourcePath, destination,
                    overwrite: true);
            if (!payloadFiles.Contains(component.FileName,
                    StringComparer.OrdinalIgnoreCase))
            {
                payloadFiles.Add(component.FileName);
                payloadBytes += new FileInfo(destination).Length;
            }
            if (component.Bitness == AxBitness.Unknown)
                warnings.Add(
                    $"{component.FileName}: bitness could not be " +
                    "read from the file; the install script will " +
                    $"register it as {(app.IsX86 ? "32-bit" : "64-bit")} " +
                    "(matching the program).");
        }

        WriteText(Path.Combine(setupDir, ManifestFileName),
            ManifestJson(app, payloadFiles, components), bom: false);
        WriteText(Path.Combine(setupDir, "install.ps1"),
            InstallScript, bom: true);
        WriteText(Path.Combine(setupDir, "uninstall.ps1"),
            UninstallScript, bom: true);
        WriteText(Path.Combine(setupDir, "install.bat"),
            BatWrapper("install.ps1"), bom: false);
        WriteText(Path.Combine(setupDir, "uninstall.bat"),
            BatWrapper("uninstall.ps1"), bom: false);
        WriteText(Path.Combine(setupDir, "README-설치.txt"),
            ReadmeText(app, components), bom: true);

        // Single-file setup.exe (user request 2026-12-16: a
        // folder of scripts is not what "setup" means; IExpress
        // was tried first and rejected — SED errors on the
        // user's PC and a 1990s tool; a console bootstrap was
        // rejected next, 2026-12-16). Modern form: a WinForms
        // wizard (welcome -> install path -> progress -> finish,
        // no console window) with the whole package zip embedded
        // as a manifest resource, published self-contained +
        // single-file + compressed (WinForms trimming is
        // SDK-blocked, NETSDK1175: bootstrap alone measures
        // ~44MB win-x86 / ~48MB win-x64, plus payload),
        // so the target PC needs no .NET at all to run the
        // installer. It unpacks to temp and runs the same
        // install.ps1 hidden, streaming its output into the
        // progress page (OCX registration identical to the
        // folder form). Building it needs the .NET SDK
        // (already required for non-default deployments; first
        // publish may download the runtime pack from NuGet).
        // If publish is unavailable/fails, the folder package
        // remains complete and a warning says why.
        var setupExe = TryBuildSetupExe(setupDir, app, warnings);

        return new SetupPackageResult(setupDir, payloadFiles.Count,
            payloadBytes, warnings, setupExe);
    }

    /// <summary>Bootstrap program compiled into setup.exe.
    /// Pure text (headless-testable): a WinForms wizard
    /// (welcome, install path, progress with log, finish; no
    /// console) that extracts the embedded package zip to temp
    /// and runs install.ps1 hidden. -InstallDir/-NoShortcut/
    /// -SkipRuntimeCheck prefill the wizard; /quiet installs
    /// with no UI at all.</summary>
    public const string BootstrapSource = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics;
        using System.Drawing;
        using System.IO;
        using System.IO.Compression;
        using System.Reflection;
        using System.Security.Principal;
        using System.Text;
        using System.Text.Json;
        using System.Threading.Tasks;
        using System.Windows.Forms;

        internal sealed class SetupOptions
        {
            public string? InstallDir;
            public bool NoShortcut;
            public bool SkipRuntimeCheck;
            public bool Quiet;

            public static SetupOptions Parse(string[] args)
            {
                var options = new SetupOptions();
                for (var i = 0; i < args.Length; i++)
                {
                    var arg = args[i];
                    string? InlineValue(string prefix) =>
                        arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            ? arg.Substring(prefix.Length).Trim('"')
                            : null;
                    var value = InlineValue("-InstallDir=") ??
                                InlineValue("--install-dir=") ??
                                InlineValue("/D=");
                    if (value != null) { options.InstallDir = value; continue; }
                    switch (arg.ToLowerInvariant())
                    {
                        case "-installdir":
                        case "--install-dir":
                            if (i + 1 < args.Length)
                                options.InstallDir = args[++i];
                            break;
                        case "-noshortcut":
                        case "--no-shortcut":
                            options.NoShortcut = true;
                            break;
                        case "-skipruntimecheck":
                        case "--skip-runtime-check":
                            options.SkipRuntimeCheck = true;
                            break;
                        case "/quiet":
                        case "/silent":
                        case "/s":
                        case "--quiet":
                            options.Quiet = true;
                            break;
                    }
                }
                return options;
            }
        }

        internal sealed class SetupManifest
        {
            public string Name = "Program";
            public string Exe = "";
            public string Version = "";
            public string RuntimeId = "";
            public bool RequiresDesktopRuntime;

            public string DefaultInstallDir
            {
                get
                {
                    var root = RuntimeId == "win-x86"
                        ? Environment.GetFolderPath(
                              Environment.SpecialFolder.ProgramFilesX86)
                        : Environment.GetFolderPath(
                              Environment.SpecialFolder.ProgramFiles);
                    if (string.IsNullOrEmpty(root))
                        root = Environment.GetFolderPath(
                            Environment.SpecialFolder.ProgramFiles);
                    return Path.Combine(root, Name);
                }
            }

            public static SetupManifest Read()
            {
                var manifest = new SetupManifest();
                using var stream = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("MuseVB.SetupPayload.zip");
                if (stream == null) return manifest;
                using var archive = new ZipArchive(stream);
                var entry = archive.GetEntry("manifest.json");
                if (entry == null) return manifest;
                using var reader = new StreamReader(entry.Open(),
                    Encoding.UTF8);
                using var document = JsonDocument.Parse(reader.ReadToEnd());
                var root = document.RootElement;
                string Text(string name) =>
                    root.TryGetProperty(name, out var v) &&
                    v.ValueKind == JsonValueKind.String
                        ? v.GetString() ?? "" : "";
                manifest.Name = Text("name") is { Length: > 0 } n
                    ? n : manifest.Name;
                manifest.Exe = Text("exe");
                manifest.Version = Text("version");
                manifest.RuntimeId = Text("runtimeId");
                manifest.RequiresDesktopRuntime =
                    root.TryGetProperty("requiresDesktopRuntime", out var r) &&
                    r.ValueKind == JsonValueKind.True;
                return manifest;
            }
        }

        internal static class Installer
        {
            public static bool IsAdministrator()
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity)
                    .IsInRole(WindowsBuiltInRole.Administrator);
            }

            // The app manifest already requests administrator rights;
            // this is only a backstop if that request was stripped.
            public static int RelaunchElevated(string[] args)
            {
                var self = Environment.ProcessPath;
                if (self == null) return 1;
                var start = new ProcessStartInfo(self)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                };
                foreach (var arg in args) start.ArgumentList.Add(arg);
                try
                {
                    using var elevated = Process.Start(start);
                    if (elevated == null) return 1;
                    elevated.WaitForExit();
                    return elevated.ExitCode;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    return 1;
                }
            }

            /// <summary>Extract the embedded package and run install.ps1
            /// with no console window; its output lines go to
            /// <paramref name="log"/> (the wizard's progress page, or
            /// nowhere in quiet mode).</summary>
            public static async Task<int> RunAsync(
                SetupOptions options, string installDir,
                Action<string> log, Action<Process?> trackProcess)
            {
                var target = Path.Combine(Path.GetTempPath(),
                    "musevb-setup-" + Guid.NewGuid().ToString("N"));
                try
                {
                    log("설치 파일을 준비하고 있습니다…");
                    Directory.CreateDirectory(target);
                    using (var stream = Assembly.GetExecutingAssembly()
                               .GetManifestResourceStream(
                                   "MuseVB.SetupPayload.zip"))
                    {
                        if (stream == null)
                        {
                            log("오류: 설치 데이터가 손상되었습니다.");
                            return 1;
                        }
                        using var archive = new ZipArchive(stream);
                        archive.ExtractToDirectory(target);
                    }

                    var start = new ProcessStartInfo("powershell.exe")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8,
                    };
                    start.ArgumentList.Add("-NoProfile");
                    start.ArgumentList.Add("-ExecutionPolicy");
                    start.ArgumentList.Add("Bypass");
                    start.ArgumentList.Add("-WindowStyle");
                    start.ArgumentList.Add("Hidden");
                    start.ArgumentList.Add("-File");
                    start.ArgumentList.Add(
                        Path.Combine(target, "install.ps1"));
                    start.ArgumentList.Add("-InstallDir");
                    start.ArgumentList.Add(installDir);
                    if (options.NoShortcut)
                        start.ArgumentList.Add("-NoShortcut");
                    if (options.SkipRuntimeCheck)
                        start.ArgumentList.Add("-SkipRuntimeCheck");

                    using var process = Process.Start(start);
                    if (process == null)
                    {
                        log("오류: 설치를 시작할 수 없습니다.");
                        return 1;
                    }
                    trackProcess(process);
                    process.OutputDataReceived += (_, e) =>
                    {
                        if (!string.IsNullOrWhiteSpace(e.Data))
                            log(e.Data.Trim());
                    };
                    process.ErrorDataReceived += (_, e) =>
                    {
                        if (!string.IsNullOrWhiteSpace(e.Data))
                            log(e.Data.Trim());
                    };
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    await process.WaitForExitAsync();
                    trackProcess(null);
                    return process.ExitCode;
                }
                catch (Exception ex)
                {
                    log("오류: " + ex.Message);
                    return 1;
                }
                finally
                {
                    trackProcess(null);
                    try { Directory.Delete(target, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        internal sealed class WizardForm : Form
        {
            private static readonly Color Accent =
                Color.FromArgb(0, 95, 184);
            private readonly SetupManifest _manifest;
            private readonly SetupOptions _options;
            private readonly Panel[] _pages = new Panel[4];
            private readonly Label _stepLabel = new();
            private readonly Button _back = new();
            private readonly Button _next = new();
            private readonly Button _cancel = new();
            private readonly TextBox _pathBox = new();
            private readonly CheckBox _shortcutCheck = new();
            private readonly Label _progressStatus = new();
            private readonly ProgressBar _progressBar = new();
            private readonly TextBox _logBox = new();
            private readonly Label _finishTitle = new();
            private readonly Label _finishDetail = new();
            private readonly CheckBox _launchCheck = new();
            private int _page;
            private bool _installing;
            private bool _installed;
            private Process? _installProcess;

            public int ExitCode { get; private set; } = 2;

            public WizardForm(SetupManifest manifest, SetupOptions options)
            {
                _manifest = manifest;
                _options = options;
                Text = manifest.Name + " 설치";
                ClientSize = new Size(640, 480);
                MinimumSize = new Size(560, 420);
                StartPosition = FormStartPosition.CenterScreen;
                Font = new Font("Malgun Gothic", 9.5f);
                BackColor = Color.White;
                MaximizeBox = false;

                var header = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = 76,
                    BackColor = Accent,
                    Padding = new Padding(24, 14, 24, 10),
                };
                var title = new Label
                {
                    Text = manifest.Name + " 설치",
                    Font = new Font("Malgun Gothic", 16f, FontStyle.Bold),
                    ForeColor = Color.White,
                    AutoSize = true,
                    Location = new Point(24, 12),
                };
                _stepLabel.ForeColor = Color.FromArgb(210, 232, 255);
                _stepLabel.AutoSize = true;
                _stepLabel.Location = new Point(26, 46);
                header.Controls.Add(title);
                header.Controls.Add(_stepLabel);

                var footer = new Panel
                {
                    Dock = DockStyle.Bottom,
                    Height = 58,
                    BackColor = Color.FromArgb(243, 245, 248),
                    Padding = new Padding(16, 12, 16, 12),
                };
                foreach (var (button, text) in new[]
                         {
                             (_back, "이전"), (_next, "다음"),
                             (_cancel, "취소"),
                         })
                {
                    button.Text = text;
                    button.Size = new Size(96, 34);
                    button.FlatStyle = FlatStyle.Flat;
                    button.FlatAppearance.BorderColor =
                        Color.FromArgb(190, 198, 208);
                    button.BackColor = Color.White;
                }
                _next.BackColor = Accent;
                _next.ForeColor = Color.White;
                _next.FlatAppearance.BorderColor = Accent;
                _back.Click += (_, _) => ShowPage(_page - 1);
                _next.Click += OnNext;
                _cancel.Click += OnCancel;
                footer.Resize += (_, _) => LayoutFooter(footer);
                footer.Controls.Add(_back);
                footer.Controls.Add(_next);
                footer.Controls.Add(_cancel);
                LayoutFooter(footer);

                var content = new Panel
                {
                    Dock = DockStyle.Fill,
                    Padding = new Padding(28, 22, 28, 16),
                };
                _pages[0] = WelcomePage();
                _pages[1] = PathPage();
                _pages[2] = ProgressPage();
                _pages[3] = FinishPage();
                foreach (var page in _pages) content.Controls.Add(page);

                Controls.Add(content);
                Controls.Add(footer);
                Controls.Add(header);
                FormClosing += OnFormClosing;
                ShowPage(0);
            }

            private void LayoutFooter(Panel footer)
            {
                var y = (footer.Height - _next.Height) / 2;
                _cancel.Location = new Point(
                    footer.Width - 16 - _cancel.Width, y);
                _next.Location = new Point(
                    _cancel.Left - 10 - _next.Width, y);
                _back.Location = new Point(
                    _next.Left - 10 - _back.Width, y);
            }

            private static Label Body(string text, int top,
                bool bold = false, float size = 10f) => new()
            {
                Text = text,
                AutoSize = false,
                Location = new Point(0, top),
                Size = new Size(560, bold ? 30 : 52),
                Anchor = AnchorStyles.Top | AnchorStyles.Left |
                         AnchorStyles.Right,
                Font = new Font("Malgun Gothic", size,
                    bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = Color.FromArgb(32, 38, 46),
            };

            private Panel WelcomePage()
            {
                var page = new Panel { Dock = DockStyle.Fill };
                var version = _manifest.Version.Length > 0
                    ? "버전 " + _manifest.Version + "\n" : "";
                var runtime = _manifest.RequiresDesktopRuntime
                    ? "\n이 프로그램은 .NET 10 Desktop Runtime이 필요합니다. " +
                      "없으면 설치 중에 안내합니다."
                    : "";
                page.Controls.Add(Body(
                    _manifest.Name + " 설치를 시작합니다.", 8,
                    bold: true, size: 13f));
                page.Controls.Add(Body(
                    version +
                    "설치 위치를 확인한 뒤 설치가 진행됩니다. " +
                    "함께 제공되는 OCX/COM 구성 요소도 자동으로 등록됩니다.\n" +
                    "관리자 권한이 필요하며, 제거는 Windows 설정 > 앱에서 " +
                    "할 수 있습니다." + runtime, 52));
                return page;
            }

            private Panel PathPage()
            {
                var page = new Panel { Dock = DockStyle.Fill };
                page.Controls.Add(Body("설치 위치", 8, bold: true, size: 13f));
                page.Controls.Add(Body(
                    "프로그램을 설치할 폴더를 선택하세요.", 44));
                _pathBox.Location = new Point(0, 104);
                _pathBox.Size = new Size(452, 30);
                _pathBox.Anchor = AnchorStyles.Top | AnchorStyles.Left |
                                  AnchorStyles.Right;
                _pathBox.Text = _options.InstallDir ??
                                _manifest.DefaultInstallDir;
                var browse = new Button
                {
                    Text = "찾아보기…",
                    Size = new Size(96, 30),
                    Location = new Point(462, 104),
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.White,
                };
                browse.FlatAppearance.BorderColor =
                    Color.FromArgb(190, 198, 208);
                browse.Click += (_, _) =>
                {
                    using var dialog = new FolderBrowserDialog
                    {
                        Description = "설치 폴더를 선택하세요.",
                        SelectedPath = _pathBox.Text,
                        ShowNewFolderButton = true,
                    };
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        _pathBox.Text = Path.Combine(dialog.SelectedPath,
                            _manifest.Name);
                };
                _shortcutCheck.Text = "바탕화면과 시작 메뉴에 바로가기 만들기";
                _shortcutCheck.AutoSize = true;
                _shortcutCheck.Location = new Point(2, 152);
                _shortcutCheck.Checked = !_options.NoShortcut;
                page.Controls.Add(_pathBox);
                page.Controls.Add(browse);
                page.Controls.Add(_shortcutCheck);
                return page;
            }

            private Panel ProgressPage()
            {
                var page = new Panel { Dock = DockStyle.Fill };
                page.Controls.Add(Body("설치 중", 8, bold: true, size: 13f));
                _progressStatus.Text = "준비하고 있습니다…";
                _progressStatus.AutoSize = false;
                _progressStatus.Location = new Point(0, 48);
                _progressStatus.Size = new Size(560, 26);
                _progressStatus.Anchor = AnchorStyles.Top |
                    AnchorStyles.Left | AnchorStyles.Right;
                _progressBar.Location = new Point(0, 80);
                _progressBar.Size = new Size(560, 18);
                _progressBar.Anchor = AnchorStyles.Top | AnchorStyles.Left |
                                      AnchorStyles.Right;
                _progressBar.Style = ProgressBarStyle.Marquee;
                _progressBar.MarqueeAnimationSpeed = 30;
                _logBox.Location = new Point(0, 112);
                _logBox.Size = new Size(560, 190);
                _logBox.Anchor = AnchorStyles.Top | AnchorStyles.Bottom |
                                 AnchorStyles.Left | AnchorStyles.Right;
                _logBox.Multiline = true;
                _logBox.ReadOnly = true;
                _logBox.ScrollBars = ScrollBars.Vertical;
                _logBox.Font = new Font("Malgun Gothic", 8.5f);
                _logBox.BackColor = Color.FromArgb(248, 249, 251);
                page.Controls.Add(_progressStatus);
                page.Controls.Add(_progressBar);
                page.Controls.Add(_logBox);
                return page;
            }

            private Panel FinishPage()
            {
                var page = new Panel { Dock = DockStyle.Fill };
                _finishTitle.Location = new Point(0, 8);
                _finishTitle.Size = new Size(560, 34);
                _finishTitle.Anchor = AnchorStyles.Top | AnchorStyles.Left |
                                      AnchorStyles.Right;
                _finishTitle.Font = new Font("Malgun Gothic", 14f,
                    FontStyle.Bold);
                _finishDetail.Location = new Point(0, 52);
                _finishDetail.Size = new Size(560, 90);
                _finishDetail.Anchor = AnchorStyles.Top | AnchorStyles.Left |
                                       AnchorStyles.Right;
                _launchCheck.AutoSize = true;
                _launchCheck.Location = new Point(2, 150);
                _launchCheck.Checked = true;
                page.Controls.Add(_finishTitle);
                page.Controls.Add(_finishDetail);
                page.Controls.Add(_launchCheck);
                return page;
            }

            private void ShowPage(int page)
            {
                _page = Math.Max(0, Math.Min(3, page));
                for (var i = 0; i < _pages.Length; i++)
                    _pages[i].Visible = i == _page;
                _stepLabel.Text = _page switch
                {
                    0 => "1단계 · 시작",
                    1 => "2단계 · 설치 위치",
                    2 => "3단계 · 설치 중",
                    _ => "4단계 · 완료",
                };
                _back.Visible = _page == 1 && !_installing;
                _next.Visible = _page != 2;
                _next.Text = _page switch
                {
                    1 => "설치",
                    3 => "마침",
                    _ => "다음",
                };
                _cancel.Visible = _page != 3;
                _cancel.Text = _page == 2 ? "설치 취소" : "취소";
                AcceptButton = _next.Visible ? _next : null;
                CancelButton = _cancel.Visible ? _cancel : null;
                if (_page == 1) _pathBox.Focus();
            }

            private async void OnNext(object? sender, EventArgs e)
            {
                if (_page == 0) { ShowPage(1); return; }
                if (_page == 3)
                {
                    if (_installed && _launchCheck.Checked)
                        LaunchInstalled();
                    Close();
                    return;
                }
                if (_page != 1) return;

                var installDir = _pathBox.Text.Trim();
                if (installDir.Length == 0 ||
                    !Path.IsPathRooted(installDir) ||
                    installDir.IndexOfAny(
                        Path.GetInvalidPathChars()) >= 0)
                {
                    MessageBox.Show(this,
                        "올바른 설치 폴더 경로를 입력하세요.",
                        Text, MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    _pathBox.Focus();
                    return;
                }
                _options.NoShortcut = !_shortcutCheck.Checked;
                await InstallAsync(installDir);
            }

            private async Task InstallAsync(string installDir)
            {
                _installing = true;
                _logBox.Clear();
                _progressBar.Style = ProgressBarStyle.Marquee;
                ShowPage(2);
                var code = await Installer.RunAsync(_options, installDir,
                    line =>
                    {
                        if (IsDisposed) return;
                        BeginInvoke(() =>
                        {
                            _progressStatus.Text = line;
                            _logBox.AppendText(line + Environment.NewLine);
                        });
                    },
                    process => _installProcess = process);
                _installing = false;
                _installed = code == 0;
                ExitCode = _installed ? 0 : 1;
                _progressBar.Style = ProgressBarStyle.Continuous;
                _progressBar.Value = _installed ? 100 : 0;
                _finishTitle.Text = _installed
                    ? "설치가 완료되었습니다."
                    : "설치를 완료하지 못했습니다.";
                _finishTitle.ForeColor = _installed
                    ? Color.FromArgb(16, 110, 60)
                    : Color.FromArgb(180, 30, 30);
                _finishDetail.Text = _installed
                    ? _manifest.Name + "이(가) 아래 위치에 설치되었습니다.\n" +
                      installDir
                    : "설치 중 오류가 발생했습니다. 이전 단계의 설치 기록을 " +
                      "확인하세요.\n.NET 런타임 안내가 표시된 경우 런타임을 " +
                      "먼저 설치한 뒤 다시 실행하세요.";
                // The wizard runs elevated, so the launched app
                // inherits administrator rights. De-elevating
                // reliably needs shell-token tricks that cannot
                // be verified headlessly, so say so on the
                // checkbox instead of pretending otherwise.
                _launchCheck.Text = _manifest.Name +
                    " 지금 실행 (관리자 권한으로 실행됩니다)";
                _launchCheck.Visible = _installed &&
                                       _manifest.Exe.Length > 0;
                if (!_installed)
                {
                    // Keep the log visible: back to the progress page
                    // with retry/close instead of a bare failure page.
                    ShowPage(2);
                    _progressStatus.Text = "설치를 완료하지 못했습니다.";
                    _next.Visible = true;
                    _next.Text = "다시 시도";
                    _next.Click -= OnNext;
                    _next.Click += Retry;
                    _cancel.Text = "닫기";
                    return;
                }
                ShowPage(3);
            }

            private void Retry(object? sender, EventArgs e)
            {
                _next.Click -= Retry;
                _next.Click += OnNext;
                ShowPage(1);
            }

            private void LaunchInstalled()
            {
                try
                {
                    var exe = Path.Combine(_pathBox.Text.Trim(),
                        _manifest.Exe);
                    if (File.Exists(exe))
                        Process.Start(new ProcessStartInfo(exe)
                        {
                            UseShellExecute = true,
                            WorkingDirectory = _pathBox.Text.Trim(),
                        });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }

            private void OnCancel(object? sender, EventArgs e)
            {
                if (_installing)
                {
                    if (MessageBox.Show(this,
                            "설치를 취소하시겠습니까? 이미 복사된 파일이 " +
                            "남을 수 있습니다.",
                            Text, MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                    try { _installProcess?.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                    return;
                }
                Close();
            }

            private void OnFormClosing(object? sender,
                FormClosingEventArgs e)
            {
                if (!_installing) return;
                if (MessageBox.Show(this,
                        "설치가 진행 중입니다. 취소하고 닫으시겠습니까?",
                        Text, MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                try { _installProcess?.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                // The install task observes the kill and finishes the
                // form; do not close under it.
                e.Cancel = true;
            }
        }

        internal static class Program
        {
            [STAThread]
            private static int Main(string[] args)
            {
                var options = SetupOptions.Parse(args);
                if (!Installer.IsAdministrator())
                {
                    var code = Installer.RelaunchElevated(args);
                    if (code == 1 && !options.Quiet)
                    {
                        ApplicationConfiguration.Initialize();
                        MessageBox.Show(
                            "설치하려면 관리자 권한이 필요합니다.",
                            "설치", MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                    }
                    return code;
                }
                var manifest = SetupManifest.Read();
                if (options.Quiet)
                {
                    return Installer.RunAsync(options,
                        options.InstallDir ?? manifest.DefaultInstallDir,
                        _ => { }, _ => { }).GetAwaiter().GetResult();
                }
                ApplicationConfiguration.Initialize();
                using var form = new WizardForm(manifest, options);
                Application.Run(form);
                return form.ExitCode;
            }
        }
        """;

    /// <summary>Temporary SDK project for the bootstrap:
    /// WinForms (WinExe, so no console window ever appears),
    /// self-contained single file, compressed, payload zip
    /// embedded. Pure text (headless-testable).</summary>
    public static string BootstrapProjectXml(SetupAppInfo app)
    {
        string Escape(string value) => value
            .Replace("&", "&amp;").Replace("<", "&lt;")
            .Replace(">", "&gt;");
        var version = Version.TryParse(app.Version, out var parsed)
            ? parsed.ToString() : "1.0.0.0";
        return $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>WinExe</OutputType>
            <TargetFramework>net10.0-windows</TargetFramework>
            <UseWindowsForms>true</UseWindowsForms>
            <EnableWindowsTargeting>true</EnableWindowsTargeting>
            <AssemblyName>MuseVBSetup</AssemblyName>
            <RootNamespace>MuseVB.Setup</RootNamespace>
            <ImplicitUsings>disable</ImplicitUsings>
            <Nullable>enable</Nullable>
            <PublishSingleFile>true</PublishSingleFile>
            <SelfContained>true</SelfContained>
            <EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>
            <SatelliteResourceLanguages>ko;en</SatelliteResourceLanguages>
            <DebugType>none</DebugType>
            <ApplicationIcon>app.ico</ApplicationIcon>
            <ApplicationManifest>app.manifest</ApplicationManifest>
            <Company>{Escape(app.Company ?? "")}</Company>
            <Product>{Escape(app.Name)} Setup</Product>
            <AssemblyTitle>{Escape(app.Name)} Setup</AssemblyTitle>
            <FileVersion>{version}</FileVersion>
            <AssemblyVersion>{version}</AssemblyVersion>
            <WarningLevel>0</WarningLevel>
            <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
            <WarningsAsErrors></WarningsAsErrors>
          </PropertyGroup>
          <ItemGroup>
            <EmbeddedResource Include="payload.zip"
              LogicalName="MuseVB.SetupPayload.zip" />
          </ItemGroup>
        </Project>
        """;
    }

    /// <summary>setup.exe app manifest: administrator rights up
    /// front (Program Files + regsvr32 + HKLM entry) so the
    /// wizard never relaunches mid-flow, PerMonitorV2 DPI so it
    /// stays sharp on scaled displays. Pure text.</summary>
    public const string BootstrapManifest = """
        <?xml version="1.0" encoding="utf-8"?>
        <assembly manifestVersion="1.0"
            xmlns="urn:schemas-microsoft-com:asm.v1">
          <trustInfo xmlns="urn:schemas-microsoft-com:asm.v2">
            <security>
              <requestedPrivileges
                  xmlns="urn:schemas-microsoft-com:asm.v3">
                <requestedExecutionLevel level="requireAdministrator"
                    uiAccess="false" />
              </requestedPrivileges>
            </security>
          </trustInfo>
          <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1">
            <application>
              <supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}" />
            </application>
          </compatibility>
          <application xmlns="urn:schemas-microsoft-com:asm.v3">
            <windowsSettings>
              <dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness>
              <longPathAware xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">true</longPathAware>
            </windowsSettings>
          </application>
        </assembly>
        """;

    private static string? FindDotnet()
    {
        var exeName = OperatingSystem.IsWindows()
            ? "dotnet.exe" : "dotnet";
        var roots = new[]
        {
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.UserProfile), ".dotnet"),
            Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.ProgramFiles), "dotnet"),
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root)) continue;
            var candidate = Path.Combine(root, exeName);
            if (File.Exists(candidate)) return candidate;
        }
        foreach (var dir in (Environment.GetEnvironmentVariable(
                     "PATH") ?? "").Split(Path.PathSeparator))
        {
            if (dir.Length == 0) continue;
            var candidate = Path.Combine(dir, exeName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? TryBuildSetupExe(string setupDir,
        SetupAppInfo app, List<string> warnings)
    {
        string? tempDir = null;
        try
        {
            // Remove artifacts of the retired IExpress form so a
            // regenerated package never mixes the two.
            foreach (var stale in new[] { "setup-payload.zip",
                         "bootstrap.ps1", "setup.sed" })
            {
                var stalePath = Path.Combine(setupDir, stale);
                if (File.Exists(stalePath)) File.Delete(stalePath);
            }
            var exeName = string.Join("_", app.Name.Split(
                Path.GetInvalidFileNameChars())) + "-Setup.exe";
            var exePath = Path.Combine(setupDir, exeName);

            var dotnet = FindDotnet();
            if (dotnet is null)
            {
                warnings.Add(
                    "setup.exe not built: .NET SDK (dotnet) not " +
                    "found on this PC; the folder package " +
                    "(install.bat) is complete.");
                return null;
            }

            tempDir = Path.Combine(Path.GetTempPath(),
                "musevb-setup-build-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var zipPath = Path.Combine(tempDir, "payload.zip");
            using (var zip = ZipFile.Open(zipPath,
                       ZipArchiveMode.Create))
            {
                foreach (var file in Directory.GetFiles(setupDir,
                             "*", SearchOption.AllDirectories)
                         .OrderBy(f => f,
                             StringComparer.OrdinalIgnoreCase))
                {
                    var relative = Path.GetRelativePath(setupDir,
                            file)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    if (relative.EndsWith("-Setup.exe",
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    zip.CreateEntryFromFile(file, relative,
                        CompressionLevel.Optimal);
                }
            }
            File.WriteAllText(Path.Combine(tempDir, "Program.cs"),
                BootstrapSource, new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tempDir, "MuseVBSetup.csproj"),
                BootstrapProjectXml(app), new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(tempDir, "app.ico"),
                DefaultIcon.Bytes);
            File.WriteAllText(Path.Combine(tempDir, "app.manifest"),
                BootstrapManifest, new UTF8Encoding(false));
            var publishDir = Path.Combine(tempDir, "publish");
            var start = new ProcessStartInfo(dotnet)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in new[]
                     {
                         "publish",
                         Path.Combine(tempDir, "MuseVBSetup.csproj"),
                         "-c", "Release", "-r", app.RuntimeId,
                         "-o", publishDir, "--nologo",
                     })
                start.ArgumentList.Add(arg);
            start.Environment["DOTNET_NOLOGO"] = "1";
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(600_000))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                warnings.Add(
                    "setup.exe not built: dotnet publish timed " +
                    "out; use install.bat in the setup folder.");
                return null;
            }
            var produced = Path.Combine(publishDir, "MuseVBSetup.exe");
            if (process.ExitCode != 0 || !File.Exists(produced))
            {
                var tail = (stdout.Result + "\n" + stderr.Result)
                    .Split('\n')
                    .Select(line => line.Trim())
                    .Where(line => line.Length > 0)
                    .TakeLast(3);
                warnings.Add(
                    "setup.exe not built: dotnet publish failed (" +
                    string.Join(" / ", tail) +
                    "); use install.bat in the setup folder. " +
                    "First publish may need NuGet access for the " +
                    app.RuntimeId + " runtime pack.");
                return null;
            }
            File.Copy(produced, exePath, overwrite: true);
            return exePath;
        }
        catch (Exception ex) when (ex is IOException or
            UnauthorizedAccessException or
            System.ComponentModel.Win32Exception)
        {
            warnings.Add("setup.exe not built: " +
                ex.Message.Split('\n')[0] +
                "; use install.bat in the setup folder.");
            return null;
        }
        finally
        {
            if (tempDir is not null)
            {
                try { Directory.Delete(tempDir, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>manifest.json text (also read back by the scripts).</summary>
    public static string ManifestJson(SetupAppInfo app,
        IReadOnlyList<string> payloadFiles,
        IReadOnlyList<SetupComponent> components)
    {
        var manifest = new
        {
            name = app.Name,
            exe = app.ExeFileName,
            version = app.Version,
            company = app.Company ?? "",
            runtimeId = app.RuntimeId,
            deployment = app.Deployment.CliName(),
            requiresDesktopRuntime = app.RequiresDesktopRuntime,
            desktopRuntimeVersion = "10",
            files = payloadFiles,
            components = components.Select(c => new
            {
                file = c.FileName,
                bitness = BitnessName(c.Bitness),
                regsvr32 = Regsvr32Path(c.Bitness),
                registrationRequired = c.RegistrationRequired,
            }).ToArray(),
        };
        return JsonSerializer.Serialize(manifest,
            new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static void WriteText(string path, string text, bool bom)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: bom);
        File.WriteAllText(path,
            text.Replace("\r\n", "\n").Replace("\n", "\r\n"), encoding);
    }

    private static string BatWrapper(string script) =>
        "@echo off\r\n" +
        "rem MuseVB setup package launcher (see manifest.json)\r\n" +
        "powershell.exe -NoProfile -ExecutionPolicy Bypass " +
        $"-File \"%~dp0{script}\" %*\r\n" +
        "if errorlevel 1 pause\r\n";

    private static string ReadmeText(SetupAppInfo app,
        IReadOnlyList<SetupComponent> components)
    {
        var componentLines = components.Count == 0
            ? "  (등록할 OCX 없음)\n"
            : string.Join("\n", components.Select(c =>
                $"  {c.FileName} ({BitnessName(c.Bitness)}, " +
                $"{Regsvr32Path(c.Bitness)} 로 등록)")) + "\n";
        var runtimeLine = app.RequiresDesktopRuntime
            ? $"이 프로그램은 .NET 10 Desktop Runtime " +
              $"({(app.IsX86 ? "32비트" : "64비트")})이 필요합니다. " +
              "없으면 설치 스크립트가 안내합니다.\n" +
              "다운로드: https://dotnet.microsoft.com/download/dotnet/10.0\n"
            : "이 프로그램은 .NET 런타임이 포함되어 있어 별도 설치가 " +
              "필요 없습니다.\n";
        return
            $"{app.Name} {app.Version} 설치 패키지 (MuseVB 생성)\n" +
            "================================================\n\n" +
            "설치: <이름>-Setup.exe 를 실행하세요 (설치 마법사).\n" +
            "관리자 권한이 필요합니다. 폴더형으로는 install.bat 도\n" +
            "사용할 수 있습니다.\n\n" +
            $"설치 위치 기본값: " +
            $"{(app.IsX86 ? @"C:\Program Files (x86)" : @"C:\Program Files")}" +
            $"\\{app.Name}\n" +
            "다른 폴더에 설치하려면: install.bat -InstallDir \"D:\\경로\"\n\n" +
            runtimeLine + "\n" +
            "함께 설치/등록되는 OCX·COM 파일:\n" + componentLines + "\n" +
            "제거: Windows 설정 > 앱 에서 제거하거나, 설치 폴더의\n" +
            "uninstall.bat 를 실행하세요. OCX 등록 해제도 함께 됩니다.\n";
    }

    // The install/uninstall scripts are generic and read
    // manifest.json next to themselves. Keep them free of
    // project-specific text so one reviewed script serves all.
    internal const string InstallScript = """
        # MuseVB setup package installer. Reads manifest.json next to this script.
        param(
            [string]$InstallDir = "",
            [switch]$NoShortcut,
            [switch]$SkipRuntimeCheck
        )
        $ErrorActionPreference = 'Stop'
        try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
        $here = Split-Path -Parent $MyInvocation.MyCommand.Path
        $manifest = Get-Content -Raw -Encoding UTF8 (Join-Path $here 'manifest.json') | ConvertFrom-Json
        $isX86 = $manifest.runtimeId -eq 'win-x86'

        # Self-elevate: Program Files, regsvr32 and the HKLM uninstall
        # entry all need administrator rights.
        $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
        if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$($MyInvocation.MyCommand.Path)`"")
            if ($InstallDir) { $argList += @('-InstallDir', "`"$InstallDir`"") }
            if ($NoShortcut) { $argList += '-NoShortcut' }
            if ($SkipRuntimeCheck) { $argList += '-SkipRuntimeCheck' }
            Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
            exit 0
        }

        if (-not $InstallDir) {
            $programFiles = if ($isX86 -and ${env:ProgramFiles(x86)}) { ${env:ProgramFiles(x86)} } else { $env:ProgramFiles }
            $InstallDir = Join-Path $programFiles $manifest.name
        }
        if (-not [IO.Path]::IsPathRooted($InstallDir)) {
            $InstallDir = Join-Path (Get-Location).Path $InstallDir
        }
        $InstallDir = [IO.Path]::GetFullPath($InstallDir)

        # .NET Desktop Runtime check (framework / single-file payloads).
        if ($manifest.requiresDesktopRuntime -and -not $SkipRuntimeCheck) {
            $dotnetRoot = if ($isX86) { Join-Path ${env:ProgramFiles(x86)} 'dotnet' } else { Join-Path $env:ProgramFiles 'dotnet' }
            $desktopApp = Join-Path $dotnetRoot 'shared\Microsoft.WindowsDesktop.App'
            $found = $false
            if (Test-Path $desktopApp) {
                $found = [bool](Get-ChildItem $desktopApp -Directory |
                    Where-Object { $_.Name -like "$($manifest.desktopRuntimeVersion).*" })
            }
            if (-not $found) {
                $bitness = if ($isX86) { '32비트 (x86)' } else { '64비트 (x64)' }
                Write-Host ""
                Write-Host "이 프로그램은 .NET $($manifest.desktopRuntimeVersion) Desktop Runtime $bitness 이(가) 필요합니다."
                Write-Host "먼저 아래에서 설치한 뒤 다시 실행하세요:"
                Write-Host "  https://dotnet.microsoft.com/download/dotnet/10.0"
                Write-Host "  (Download .NET Desktop Runtime, $bitness)"
                exit 1
            }
        }

        # Reinstall/upgrade over a running copy would fail mid-copy
        # with a raw "file in use" error; say so up front instead.
        $exeTarget = Join-Path $InstallDir $manifest.exe
        if (Test-Path -LiteralPath $exeTarget) {
            $exeName = [IO.Path]::GetFileNameWithoutExtension($manifest.exe)
            $running = @(Get-Process -Name $exeName -ErrorAction SilentlyContinue |
                Where-Object { try { $_.Path -eq $exeTarget } catch { $false } })
            if ($running.Count -gt 0) {
                Write-Host "오류: $($manifest.name)이(가) 실행 중입니다. 프로그램을 종료한 뒤 다시 설치하세요."
                exit 1
            }
        }

        Write-Host "$($manifest.name) $($manifest.version) 설치 중 -> $InstallDir"
        New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
        $payload = Join-Path $here 'payload'
        foreach ($file in $manifest.files) {
            $source = Join-Path $payload ($file -replace '/', '\')
            $target = Join-Path $InstallDir ($file -replace '/', '\')
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
            try {
                Copy-Item -LiteralPath $source -Destination $target -Force
            } catch {
                Write-Host "오류: $file 파일을 복사할 수 없습니다. $($manifest.name)이나 해당 파일을 사용하는 프로그램이 실행 중이면 종료한 뒤 다시 설치하세요."
                Write-Host "  $($_.Exception.Message)"
                exit 1
            }
        }
        # Keep the uninstaller + manifest in the install folder so
        # Add/Remove Programs can run it later.
        Copy-Item -LiteralPath (Join-Path $here 'uninstall.ps1') -Destination $InstallDir -Force
        Copy-Item -LiteralPath (Join-Path $here 'uninstall.bat') -Destination $InstallDir -Force
        Copy-Item -LiteralPath (Join-Path $here 'manifest.json') -Destination $InstallDir -Force

        # Register OCX/COM files with the regsvr32 matching each
        # file's bitness: 32-bit -> SysWOW64, 64-bit -> System32.
        foreach ($component in $manifest.components) {
            $regsvr32 = if ($component.bitness -eq 'x86') {
                Join-Path $env:WINDIR 'SysWOW64\regsvr32.exe'
            } elseif ($component.bitness -eq 'x64' -or $component.bitness -eq 'arm64') {
                Join-Path $env:WINDIR 'System32\regsvr32.exe'
            } elseif ($isX86) {
                Join-Path $env:WINDIR 'SysWOW64\regsvr32.exe'
            } else {
                Join-Path $env:WINDIR 'System32\regsvr32.exe'
            }
            $target = Join-Path $InstallDir $component.file
            Write-Host "등록 중: $($component.file) ($regsvr32)"
            $process = Start-Process $regsvr32 -ArgumentList @('/s', "`"$target`"") -Wait -PassThru
            if ($process.ExitCode -ne 0) {
                if ($component.registrationRequired) {
                    Write-Host "오류: $($component.file) 등록에 실패했습니다 (종료 코드 $($process.ExitCode))."
                    Write-Host "관리자 권한으로 실행했는지, 파일이 손상되지 않았는지 확인하세요."
                    exit 1
                }
                Write-Host "경고: $($component.file) 등록 실패 (종료 코드 $($process.ExitCode)) - 계속 진행합니다."
            }
        }

        if (-not $NoShortcut) {
            # All-users install (Program Files + HKLM): shortcuts go
            # to the common desktop / start menu. The per-user
            # folders would be the elevated account's profile, the
            # wrong desktop when UAC used different admin
            # credentials. Remove a per-user shortcut left by older
            # installs so the same account does not see two icons.
            $legacyFolders = @()
            $userDesktop = [Environment]::GetFolderPath('Desktop')
            if ($userDesktop) { $legacyFolders += $userDesktop }
            $userStartMenu = [Environment]::GetFolderPath('StartMenu')
            if ($userStartMenu) { $legacyFolders += (Join-Path $userStartMenu 'Programs') }
            foreach ($folder in $legacyFolders) {
                $legacy = Join-Path $folder "$($manifest.name).lnk"
                if (Test-Path -LiteralPath $legacy) {
                    Remove-Item -LiteralPath $legacy -Force -ErrorAction SilentlyContinue
                }
            }
            $shell = New-Object -ComObject WScript.Shell
            $exePath = Join-Path $InstallDir $manifest.exe
            foreach ($folder in @([Environment]::GetFolderPath('CommonDesktopDirectory'),
                                  [Environment]::GetFolderPath('CommonPrograms'))) {
                if ($folder -and (Test-Path $folder)) {
                    $shortcut = $shell.CreateShortcut((Join-Path $folder "$($manifest.name).lnk"))
                    $shortcut.TargetPath = $exePath
                    $shortcut.WorkingDirectory = $InstallDir
                    $shortcut.Save()
                }
            }
        }

        # Add/Remove Programs entry.
        $uninstallKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\$($manifest.name)"
        New-Item -Path $uninstallKey -Force | Out-Null
        Set-ItemProperty -Path $uninstallKey -Name DisplayName -Value $manifest.name
        Set-ItemProperty -Path $uninstallKey -Name DisplayVersion -Value $manifest.version
        if ($manifest.company) { Set-ItemProperty -Path $uninstallKey -Name Publisher -Value $manifest.company }
        Set-ItemProperty -Path $uninstallKey -Name InstallLocation -Value $InstallDir
        $uninstallCommand = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$InstallDir\uninstall.ps1`" -InstallDir `"$InstallDir`""
        Set-ItemProperty -Path $uninstallKey -Name UninstallString -Value $uninstallCommand
        Set-ItemProperty -Path $uninstallKey -Name QuietUninstallString -Value ($uninstallCommand + ' -Quiet')
        Set-ItemProperty -Path $uninstallKey -Name DisplayIcon -Value (Join-Path $InstallDir $manifest.exe)
        $payloadBytes = 0
        foreach ($file in $manifest.files) {
            $installed = Join-Path $InstallDir ($file -replace '/', '\')
            if (Test-Path -LiteralPath $installed) {
                $payloadBytes += (Get-Item -LiteralPath $installed).Length
            }
        }
        $estimatedSizeKb = [int][Math]::Min([int]::MaxValue,
            [Math]::Max(1, [Math]::Ceiling($payloadBytes / 1024)))
        Set-ItemProperty -Path $uninstallKey -Name EstimatedSize -Value $estimatedSizeKb -Type DWord
        Set-ItemProperty -Path $uninstallKey -Name InstallDate -Value (Get-Date -Format 'yyyyMMdd')
        Set-ItemProperty -Path $uninstallKey -Name NoModify -Value 1 -Type DWord
        Set-ItemProperty -Path $uninstallKey -Name NoRepair -Value 1 -Type DWord

        Write-Host "설치 완료: $InstallDir\$($manifest.exe)"
        """;

    internal const string UninstallScript = """
        # MuseVB setup package uninstaller. Reads manifest.json next to
        # this script (or in the install folder).
        param(
            [string]$InstallDir = "",
            # Accepted for QuietUninstallString; this script never
            # prompts, so quiet and normal runs behave the same.
            [switch]$Quiet
        )
        $ErrorActionPreference = 'Stop'
        try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
        $here = Split-Path -Parent $MyInvocation.MyCommand.Path
        $manifestPath = Join-Path $here 'manifest.json'
        if (-not (Test-Path $manifestPath) -and $InstallDir) {
            $manifestPath = Join-Path $InstallDir 'manifest.json'
        }
        $manifest = Get-Content -Raw -Encoding UTF8 $manifestPath | ConvertFrom-Json
        $isX86 = $manifest.runtimeId -eq 'win-x86'
        if (-not $InstallDir) {
            $programFiles = if ($isX86 -and ${env:ProgramFiles(x86)}) { ${env:ProgramFiles(x86)} } else { $env:ProgramFiles }
            $InstallDir = Join-Path $programFiles $manifest.name
        }
        if (-not [IO.Path]::IsPathRooted($InstallDir)) {
            $InstallDir = Join-Path (Get-Location).Path $InstallDir
        }
        $InstallDir = [IO.Path]::GetFullPath($InstallDir)

        $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
        if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
                "`"$($MyInvocation.MyCommand.Path)`"", '-InstallDir', "`"$InstallDir`"")
            if ($Quiet) { $argList += '-Quiet' }
            Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
            exit 0
        }

        # Removing files under a running copy half-uninstalls (OCX
        # unregistered, exe locked); refuse up front instead.
        $exeTarget = Join-Path $InstallDir $manifest.exe
        if (Test-Path -LiteralPath $exeTarget) {
            $exeName = [IO.Path]::GetFileNameWithoutExtension($manifest.exe)
            $running = @(Get-Process -Name $exeName -ErrorAction SilentlyContinue |
                Where-Object { try { $_.Path -eq $exeTarget } catch { $false } })
            if ($running.Count -gt 0) {
                Write-Host "오류: $($manifest.name)이(가) 실행 중입니다. 프로그램을 종료한 뒤 다시 제거하세요."
                exit 1
            }
        }

        Write-Host "$($manifest.name) 제거 중 <- $InstallDir"

        # Unregister OCX/COM files first, with the matching regsvr32.
        foreach ($component in $manifest.components) {
            $regsvr32 = if ($component.bitness -eq 'x86') {
                Join-Path $env:WINDIR 'SysWOW64\regsvr32.exe'
            } elseif ($component.bitness -eq 'x64' -or $component.bitness -eq 'arm64') {
                Join-Path $env:WINDIR 'System32\regsvr32.exe'
            } elseif ($isX86) {
                Join-Path $env:WINDIR 'SysWOW64\regsvr32.exe'
            } else {
                Join-Path $env:WINDIR 'System32\regsvr32.exe'
            }
            $target = Join-Path $InstallDir $component.file
            if (Test-Path $target) {
                Write-Host "등록 해제 중: $($component.file) ($regsvr32 /u)"
                $process = Start-Process $regsvr32 -ArgumentList @('/u', '/s', "`"$target`"") -Wait -PassThru
                if ($process.ExitCode -ne 0) {
                    Write-Host "경고: $($component.file) 등록 해제 실패 (종료 코드 $($process.ExitCode)) - 계속 진행합니다."
                }
            }
        }

        # Shortcuts live in the common (all-users) folders; also
        # clean the per-user folders older installs used.
        $shortcutFolders = @([Environment]::GetFolderPath('CommonDesktopDirectory'),
                             [Environment]::GetFolderPath('CommonPrograms'))
        $userDesktop = [Environment]::GetFolderPath('Desktop')
        if ($userDesktop) { $shortcutFolders += $userDesktop }
        $userStartMenu = [Environment]::GetFolderPath('StartMenu')
        if ($userStartMenu) { $shortcutFolders += (Join-Path $userStartMenu 'Programs') }
        foreach ($folder in $shortcutFolders) {
            if (-not $folder) { continue }
            $link = Join-Path $folder "$($manifest.name).lnk"
            if (Test-Path -LiteralPath $link) {
                Remove-Item -LiteralPath $link -Force -ErrorAction SilentlyContinue
            }
        }

        $uninstallKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\$($manifest.name)"
        if (Test-Path $uninstallKey) { Remove-Item -Path $uninstallKey -Recurse -Force }

        if (Test-Path -LiteralPath $InstallDir) {
            # Delete only what the installer put there (manifest
            # files + uninstaller + manifest). The user may have
            # chosen an existing/shared folder as InstallDir;
            # anything else in it is theirs and stays. Folders are
            # removed only when they end up empty.
            $installRoot = $InstallDir.TrimEnd('\') + '\'
            $selfPath = [IO.Path]::GetFullPath($MyInvocation.MyCommand.Path)
            $selfInInstall = $selfPath.StartsWith($installRoot,
                [StringComparison]::OrdinalIgnoreCase)
            $relativeFiles = @($manifest.files) +
                @('uninstall.ps1', 'uninstall.bat', 'manifest.json') +
                @($manifest.components | ForEach-Object { $_.file })
            $deferred = @()
            $installedDirs = @()
            foreach ($file in ($relativeFiles | Select-Object -Unique)) {
                if (-not $file) { continue }
                $target = [IO.Path]::GetFullPath(
                    (Join-Path $InstallDir ($file -replace '/', '\')))
                if (-not $target.StartsWith($installRoot,
                        [StringComparison]::OrdinalIgnoreCase)) {
                    Write-Host "경고: 설치 폴더 밖의 항목은 건너뜁니다: $file"
                    continue
                }
                $parent = Split-Path -Parent $target
                while ($parent -and $parent.Length -ge $InstallDir.Length) {
                    $installedDirs += $parent
                    if ($parent -eq $InstallDir) { break }
                    $parent = Split-Path -Parent $parent
                }
                # This script (and the .bat that may have launched
                # it) cannot reliably delete themselves while
                # running; the delayed cleanup below removes them
                # after exit. Files still locked after the first
                # attempt are deferred the same way.
                if ($selfInInstall -and ($target -eq $selfPath -or
                        $target -eq (Join-Path $InstallDir 'uninstall.bat'))) {
                    $deferred += $target
                    continue
                }
                if (Test-Path -LiteralPath $target) {
                    Remove-Item -LiteralPath $target -Force -ErrorAction SilentlyContinue
                    if (Test-Path -LiteralPath $target) { $deferred += $target }
                }
            }
            $installedDirs = @($installedDirs | Select-Object -Unique |
                Sort-Object { $_.Length } -Descending)
            foreach ($folder in $installedDirs) {
                if ((Test-Path -LiteralPath $folder) -and
                    -not (Get-ChildItem -LiteralPath $folder -Force -ErrorAction SilentlyContinue)) {
                    Remove-Item -LiteralPath $folder -Force -ErrorAction SilentlyContinue
                }
            }
            if ($deferred.Count -gt 0) {
                # Delayed cleanup: delete the deferred files, then
                # the folders that held installed files, only if
                # empty. EncodedCommand keeps paths with spaces or
                # quotes intact (no cmd %VAR% expansion either).
                $cleanupLines = @('Start-Sleep -Seconds 2')
                foreach ($target in $deferred) {
                    $cleanupLines += "Remove-Item -LiteralPath '" +
                        ($target -replace "'", "''") +
                        "' -Force -ErrorAction SilentlyContinue"
                }
                foreach ($folder in $installedDirs) {
                    $quoted = "'" + ($folder -replace "'", "''") + "'"
                    $cleanupLines += "if ((Test-Path -LiteralPath $quoted) -and " +
                        "-not (Get-ChildItem -LiteralPath $quoted -Force " +
                        "-ErrorAction SilentlyContinue)) { " +
                        "Remove-Item -LiteralPath $quoted -Force " +
                        "-ErrorAction SilentlyContinue }"
                }
                $encoded = [Convert]::ToBase64String(
                    [Text.Encoding]::Unicode.GetBytes($cleanupLines -join "`n"))
                Start-Process powershell.exe -WindowStyle Hidden -ArgumentList @(
                    '-NoProfile', '-ExecutionPolicy', 'Bypass',
                    '-EncodedCommand', $encoded)
                Write-Host "일부 파일은 종료 후 정리를 시도합니다. 프로그램이 실행 중이었다면 종료해 주세요."
            }
        }
        Write-Host "제거 완료: $($manifest.name)"
        """;
}
