using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using VB7.Compiler.ActiveX;

namespace VB7.Compiler;

// ---------------------------------------------------------------------
// Setup package generation (user request 2026-12-14).
//
// A made program that hosts OCX controls cannot just be copied to
// another PC: the OCX must be present AND registered, or activation
// fails with REGDB_E_CLASSNOTREG. VB6 solved this with the Package &
// Deployment Wizard. VB7 generates the same thing without any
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
// (SysWOW64 for 32-bit — the classic trap), creates Desktop +
// Start Menu shortcuts and an Add/Remove Programs entry whose
// uninstall unregisters the OCX files and removes everything.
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
        // user's PC and a 1990s tool). Modern form: a small C#
        // bootstrap with the whole package zip embedded as a
        // manifest resource, published self-contained +
        // single-file + trimmed + compressed (~11MB measured
        // win-x64, ~10MB win-x86, plus payload), so the target
        // PC needs no .NET at all to run the installer. It
        // elevates, unpacks to temp, and runs the same
        // install.ps1 (OCX registration identical to the folder
        // form). Building it needs the .NET SDK on the build PC
        // (already required for non-default deployments; first
        // publish may download the runtime pack from NuGet).
        // If publish is unavailable/fails, the folder package
        // remains complete and a warning says why.
        var setupExe = TryBuildSetupExe(setupDir, app, warnings);

        return new SetupPackageResult(setupDir, payloadFiles.Count,
            payloadBytes, warnings, setupExe);
    }

    /// <summary>Bootstrap program compiled into setup.exe.
    /// Pure text (headless-testable): elevate, extract the
    /// embedded package zip to temp, run install.ps1 with the
    /// caller's arguments, forward its exit code.</summary>
    public const string BootstrapSource = """
        using System;
        using System.Diagnostics;
        using System.IO;
        using System.IO.Compression;
        using System.Reflection;
        using System.Security.Principal;

        internal static class Program
        {
            private static int Main(string[] args)
            {
                try
                {
                    // Elevate first: Program Files, regsvr32 and
                    // the HKLM uninstall entry need admin.
                    // install.ps1 also self-elevates as a backstop.
                    using (var identity = WindowsIdentity.GetCurrent())
                    {
                        var principal = new WindowsPrincipal(identity);
                        if (!principal.IsInRole(
                                WindowsBuiltInRole.Administrator))
                        {
                            var self = Environment.ProcessPath;
                            if (self == null) return 1;
                            var psi = new ProcessStartInfo(self)
                            {
                                UseShellExecute = true,
                                Verb = "runas",
                            };
                            foreach (var arg in args)
                                psi.ArgumentList.Add(arg);
                            try
                            {
                                using var elevated =
                                    Process.Start(psi);
                                if (elevated == null) return 1;
                                elevated.WaitForExit();
                                return elevated.ExitCode;
                            }
                            catch (System.ComponentModel
                                       .Win32Exception)
                            {
                                Console.Error.WriteLine(
                                    "관리자 권한이 필요합니다.");
                                return 1;
                            }
                        }
                    }

                    var target = Path.Combine(Path.GetTempPath(),
                        "vb7-setup-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(target);
                    using (var zipStream = Assembly
                               .GetExecutingAssembly()
                               .GetManifestResourceStream(
                                   "VB7.SetupPayload.zip"))
                    {
                        if (zipStream == null)
                        {
                            Console.Error.WriteLine(
                                "설치 데이터가 손상되었습니다.");
                            return 1;
                        }
                        using var archive =
                            new ZipArchive(zipStream);
                        archive.ExtractToDirectory(target);
                    }

                    var install = new ProcessStartInfo(
                        "powershell.exe")
                    {
                        UseShellExecute = false,
                    };
                    install.ArgumentList.Add("-NoProfile");
                    install.ArgumentList.Add("-ExecutionPolicy");
                    install.ArgumentList.Add("Bypass");
                    install.ArgumentList.Add("-File");
                    install.ArgumentList.Add(
                        Path.Combine(target, "install.ps1"));
                    foreach (var arg in args)
                        install.ArgumentList.Add(arg);
                    using var process = Process.Start(install);
                    if (process == null) return 1;
                    process.WaitForExit();
                    return process.ExitCode;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
            }
        }
        """;

    /// <summary>Temporary SDK project for the bootstrap:
    /// self-contained single file, trimmed + compressed, payload
    /// zip embedded. Pure text (headless-testable).</summary>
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
            <OutputType>Exe</OutputType>
            <TargetFramework>net10.0</TargetFramework>
            <AssemblyName>VB7Setup</AssemblyName>
            <RootNamespace>VB7.Setup</RootNamespace>
            <ImplicitUsings>disable</ImplicitUsings>
            <Nullable>enable</Nullable>
            <PublishSingleFile>true</PublishSingleFile>
            <SelfContained>true</SelfContained>
            <EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>
            <PublishTrimmed>true</PublishTrimmed>
            <InvariantGlobalization>true</InvariantGlobalization>
            <SatelliteResourceLanguages>en</SatelliteResourceLanguages>
            <DebugType>none</DebugType>
            <ApplicationIcon>app.ico</ApplicationIcon>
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
              LogicalName="VB7.SetupPayload.zip" />
          </ItemGroup>
        </Project>
        """;
    }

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
                "vb7-setup-build-" + Guid.NewGuid().ToString("N"));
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
                Path.Combine(tempDir, "VB7Setup.csproj"),
                BootstrapProjectXml(app), new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(tempDir, "app.ico"),
                DefaultIcon.Bytes);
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
                         Path.Combine(tempDir, "VB7Setup.csproj"),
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
            var produced = Path.Combine(publishDir, "VB7Setup.exe");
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
        "rem VB7 setup package launcher (see manifest.json)\r\n" +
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
            $"{app.Name} {app.Version} 설치 패키지 (VB7 생성)\n" +
            "================================================\n\n" +
            "설치: install.bat 를 실행하세요. 관리자 권한이 필요하며,\n" +
            "설치 스크립트가 자동으로 권한 상승을 요청합니다.\n\n" +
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
        # VB7 setup package installer. Reads manifest.json next to this script.
        param(
            [string]$InstallDir = "",
            [switch]$NoShortcut,
            [switch]$SkipRuntimeCheck
        )
        $ErrorActionPreference = 'Stop'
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

        Write-Host "$($manifest.name) $($manifest.version) 설치 중 -> $InstallDir"
        New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
        $payload = Join-Path $here 'payload'
        foreach ($file in $manifest.files) {
            $source = Join-Path $payload ($file -replace '/', '\')
            $target = Join-Path $InstallDir ($file -replace '/', '\')
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
            Copy-Item -LiteralPath $source -Destination $target -Force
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
            $shell = New-Object -ComObject WScript.Shell
            $exePath = Join-Path $InstallDir $manifest.exe
            foreach ($folder in @([Environment]::GetFolderPath('Desktop'),
                                  (Join-Path ([Environment]::GetFolderPath('StartMenu')) 'Programs'))) {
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
        Set-ItemProperty -Path $uninstallKey -Name UninstallString -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\uninstall.ps1`" -InstallDir `"$InstallDir`""
        Set-ItemProperty -Path $uninstallKey -Name DisplayIcon -Value (Join-Path $InstallDir $manifest.exe)

        Write-Host "설치 완료: $InstallDir\$($manifest.exe)"
        """;

    internal const string UninstallScript = """
        # VB7 setup package uninstaller. Reads manifest.json next to
        # this script (or in the install folder).
        param(
            [string]$InstallDir = ""
        )
        $ErrorActionPreference = 'Stop'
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

        $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
        if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            Start-Process powershell.exe -Verb RunAs -ArgumentList @(
                '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
                "`"$($MyInvocation.MyCommand.Path)`"", '-InstallDir', "`"$InstallDir`"")
            exit 0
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

        foreach ($folder in @([Environment]::GetFolderPath('Desktop'),
                              (Join-Path ([Environment]::GetFolderPath('StartMenu')) 'Programs'))) {
            $link = Join-Path $folder "$($manifest.name).lnk"
            if (Test-Path $link) { Remove-Item -LiteralPath $link -Force }
        }

        $uninstallKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\$($manifest.name)"
        if (Test-Path $uninstallKey) { Remove-Item -Path $uninstallKey -Recurse -Force }

        if (Test-Path $InstallDir) {
            # This script may live inside the install folder; delete
            # everything else now and let a delayed cmd remove the
            # folder (and this script) after we exit.
            Get-ChildItem -LiteralPath $InstallDir -Force |
                Where-Object { $_.FullName -ne $MyInvocation.MyCommand.Path } |
                Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            Start-Process cmd.exe -ArgumentList @('/c', "timeout /t 2 /nobreak >nul & rmdir /s /q `"$InstallDir`"") -WindowStyle Hidden
        }
        Write-Host "제거 완료: $($manifest.name)"
        """;
}
