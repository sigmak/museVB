[English](README.md) | [한국어](README.ko.md)

# museVB

Work in progress: an easy, lightweight, and fast development tool that
brings .NET support to VB6 syntax. It is not VB.NET; the goal is to let
existing VB6 code keep working while using .NET when you want it.

Current version: **v0.2.0** (compiler-based; the five roadmap stages are
implemented, but Windows verification of some designer and OCX behavior
is still in progress — see "Current status" below)

## Project

The product is **`compiler/`** alone. In Visual Studio 2026, open
**`compiler/MuseVB.slnx`** and run `MuseVB.IDE` as the startup project.

```
compiler/                 MuseVB compiler + designer + integrated IDE (the product)
  MuseVB.slnx                Solution (Visual Studio 2026)
  src/MuseVB.Runtime/        Runtime library (built-in functions, Err, file I/O)
  src/MuseVB.WinForms/       WinForms wrappers (VB6 control names/properties)
  src/MuseVB.Compiler.Core/  Parser → AST → code generation → Roslyn
  src/musevbc/               Command-line compiler (.bas/.cls/.frm/.vbp)
  src/MuseVB.Designer.Core/  Designer core (headless)
  src/MuseVB.Designer.UI/    Designer UI (canvas, palette, Object Inspector)
  src/MuseVB.Designer/       Form designer shell
  src/MuseVB.IDE.Core/       IDE core (headless)
  src/MuseVB.IDE/            Integrated IDE (project explorer, code editor, Make)
  src/MuseVB.Launcher/       Chooses the 32-bit or 64-bit IDE per project
  src/MuseVB.TypeLibHelper/  Reads OCX type libraries (matching bitness)
  src/MuseVB.OcxSaveHelper/  Isolated OCX state capture helper
  MuseVB-ROADMAP.md          Roadmap (1 compiler → 2 completion → 3 designer → 4 IDE → 5 deployment)
  MuseVB-COMPILER-DESIGN.md  Compiler design document
  DEPLOYMENT.md           Deployment options and size table
  WINDOWS-CHECKLIST.md    Windows verification checklist
examples/                 10 sample projects
```

For detailed usage and current status, see `compiler/README.md`.

## What museVB is

- VB6 compatibility: aims to open `.frm` / `.vbp` / `.bas` / `.cls`
  projects and keep VB6 language semantics (`On Error`/`Resume`, `ByRef`
  by default, `Variant`, control properties, and so on) as they are.
  Compatibility is verified against a growing conformance test suite; it
  is not yet complete for every VB6 project.
- .NET support: use .NET directly from VB6 code. Calls such as
  `DotNet.Call("System.IO.File", ...)` are turned into direct C# calls at
  compile time (no reflection).
- Lightweight: VB6 → C# code generation → Roslyn compilation. A small
  built program is on the order of a few hundred KB in
  framework-dependent form.
- Modern tooling: the form designer and IDE are not a VB6 replica, but a
  modern form with a Delphi-style component palette and Object Inspector.
- External controls: referenced .NET custom controls and OCX (ActiveX)
  controls are exposed through generated wrappers, with the goal of
  keeping their original properties, methods, events, and property pages
  available. 32-bit OCXs run in the win-x86 IDE/exe. Design-time OCX
  state persistence is still being verified on Windows, so a given
  control or project may not yet restore exactly as saved.

## Current status

Implemented and covered by headless tests: the compiler, form designer,
integrated IDE, deployment options, and setup-package generation.
Still being verified on Windows: OCX design-time state persistence
(opening existing OCX projects exactly as saved, internal editing, and
save/reopen), the setup wizard's install/registration/uninstall flow,
and other GUI behavior that headless tests cannot prove. Treat museVB
as a work in progress, not yet a drop-in replacement for VB6.

## Getting started (Windows)

You need the .NET 10 SDK and Visual Studio 2026 Community.

```
git clone https://github.com/sigmak/museVB.git
```

Then open `compiler\MuseVB.slnx` in Visual Studio 2026 and build
`MuseVB.IDE`. The build produces both the win-x86 and win-x64 IDEs plus
a launcher that picks the right one for the project: projects using
32-bit OCXs need the win-x86 IDE and the 32-bit .NET 10 Desktop
Runtime, while other projects use win-x64. Publishing only one
bitness from the command line (for example
`dotnet publish src/MuseVB.IDE -c Release -r win-x64 --self-contained false`
inside `compiler\`) gives you only that bitness.

Running a built program requires the matching .NET 10 Desktop Runtime
(not needed for self-contained deployment).

## Background

museVB started from
[AvaloniaVisualBasic6](https://github.com/BAndysc/AvaloniaVisualBasic6),
expanding the VB6 language and .NET support (v0.1, interpreter-based,
522 tests). To solve the problem of heavy built executables, it was
redesigned as a compiler (v0.2.0), with the existing parser and tests
serving as the specification.
The v0.1 interpreter project was cleaned up on 2026-12-14, and the old
history remains in the
[museVB7-legacy](https://github.com/sigmak/museVB7-legacy) repository.
Rights to the Visual Basic name, icons, and so on belong to Microsoft.
