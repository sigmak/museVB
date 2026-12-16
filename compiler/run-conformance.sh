#!/usr/bin/env bash
# Roadmap acceptance check: build the compiler, run the conformance
# harness (VB6 snippets compiled + executed + compared), the
# 10-sample project harness (headless stubs), and the phase-3A
# WinForms check (.frm round-trip + sample WinForms compiles), and
# the phase-3B designer-core check (.frm round-trip through the
# designer session, edit operations, handler stubs, compile command),
# and the phase-4A IDE-core check (.vbp round-trip, project editing,
# template compile, tokenizer/procedures/find-replace, build output
# parsing, recent projects, build command, deployment
# mode plumbing).
set -euo pipefail
cd "$(dirname "$0")"
export PATH="$HOME/.dotnet:$PATH"
export DOTNET_SYSTEM_NET_DISABLEIPV6=true

# Guard: every project on disk must be in MuseVB.slnx, so the build
# below really covers the whole tree. A project left out of the
# solution (e.g. the standalone MuseVB.Designer lagging Designer.UI
# changes) would silently go unbuilt here and break on Windows
# with stale-reference errors like CS1061 (2026-12-14).
disk_projects="$(find src tests -name '*.csproj' | sort)"
slnx_projects="$(sed -n 's/.*Path="\([^"]*\.csproj\)".*/\1/p' MuseVB.slnx | sort)"
if [ "$disk_projects" != "$slnx_projects" ]; then
    echo "ERROR: MuseVB.slnx does not match projects on disk:" >&2
    diff <(echo "$disk_projects") <(echo "$slnx_projects") >&2 || true
    echo "(< on disk only, > in MuseVB.slnx only)" >&2
    exit 1
fi
echo "Solution guard: $(echo "$disk_projects" | wc -l) projects, all in MuseVB.slnx"

# --no-incremental: rebuild every project from source so stale
# obj/bin references cannot mask a broken cross-project reference.
dotnet build MuseVB.slnx -c Release --no-incremental
dotnet tests/MuseVB.Conformance/bin/Release/net10.0/MuseVB.Conformance.dll
dotnet tests/MuseVB.Samples/bin/Release/net10.0/MuseVB.Samples.dll
dotnet tests/MuseVB.WinFormsCheck/bin/Release/net10.0/MuseVB.WinFormsCheck.dll
dotnet tests/MuseVB.DesignerCheck/bin/Release/net10.0/MuseVB.DesignerCheck.dll
dotnet tests/MuseVB.IdeCheck/bin/Release/net10.0/MuseVB.IdeCheck.dll
