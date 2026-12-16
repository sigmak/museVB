[English](README.md) | [한국어](README.ko.md)

# museVB

An easy, lightweight, and fast development tool that brings .NET support
to VB6 syntax. It is not VB.NET; the goal is to let VB6 code use .NET.

Current version: **v0.2.0** (compiler-based; all 5 roadmap stages complete)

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
  src/MuseVB.Designer/       Form designer
  src/MuseVB.IDE/            Integrated IDE (project explorer, code editor, Make)
  MuseVB-ROADMAP.md          Roadmap (1 compiler → 2 completion → 3 designer → 4 IDE → 5 deployment)
  MuseVB-COMPILER-DESIGN.md  Compiler design document
  DEPLOYMENT.md           Deployment options and size table
  WINDOWS-CHECKLIST.md    Windows verification checklist
examples/                 10 sample projects
```

For detailed usage and current status, see `compiler/README.md`.

## What museVB is

- VB6 compatibility: supports the `.frm` / `.vbp` / `.bas` / `.cls` project
  formats and VB6 language semantics (`On Error`/`Resume`, `ByRef` by
  default, `Variant`, control properties, and so on) as they are.
- .NET support: use .NET directly from VB6 code. Calls such as
  `DotNet.Call("System.IO.File", ...)` are turned into direct C# calls at
  compile time (no reflection).
- Lightweight: VB6 → C# code generation → Roslyn compilation. A built
  program is about 264KB in framework-dependent form.
- Modern tooling: the form designer and IDE are not a VB6 replica, but a
  modern form with a Delphi-style component palette and Object Inspector.
- External controls: .NET custom controls and OCX (ActiveX) controls added
  via references work with their original features intact. 32-bit OCXs run
  in the win-x86 IDE/exe.

## Getting started (Windows)

You need the .NET 10 SDK and Visual Studio 2026 Community.

```
git clone https://github.com/sigmak/museVB.git
cd museVB\compiler
dotnet publish src/MuseVB.IDE -c Release -r win-x64 --self-contained false
```

Run `MuseVB.IDE.exe` from the publish folder to go from a new project
through design, code, Make, and running, all without the command line.
Running a built program requires the .NET 10 Desktop Runtime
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
[museVB7-legacy](https://github.com/sigmak/museVB-legacy) repository.
Rights to the Visual Basic name, icons, and so on belong to Microsoft.
