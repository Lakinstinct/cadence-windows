#!/bin/bash
# Compiles the WinUI projects on a machine that is not Windows.
#
# The Windows App SDK's own build step cannot run here (its resource-index task is a Windows binary), but the compiler
# can: the reference assemblies for WinUI and for the Windows SDK are ordinary .NET assemblies, so calling the C#
# compiler directly type-checks every line of Cadence.UI and the capture harness against the real SDK surface. That is
# the check that catches a wrong namespace, a member that does not exist, or a name that means two things - the errors
# that otherwise cost a full CI run each to find.
#
# Usage: tools/winui-check/compile.sh
# Exit 0 means both projects type-check. Any error is printed with its file and line.
set -uo pipefail

root=$(cd "$(dirname "$0")/../.." && pwd)
cd "$root"

dotnet=${DOTNET:-dotnet}
command -v "$dotnet" >/dev/null || { echo "no dotnet on PATH; set DOTNET to the SDK's dotnet"; exit 2; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

echo "== checking the project-level invariants"
python3 "$root/tools/winui-check/project-checks.py" "$root" || { echo "project checks failed"; exit 1; }

echo "== pulling the reference assemblies"
"$dotnet" restore tools/winui-check/winui-check.csproj >"$work/restore.log" 2>&1 || {
    cat "$work/restore.log"; echo "restore failed"; exit 1;
}

# The implicit usings the SDK would add for a C# project, written out because this calls the compiler directly.
cat >"$work/GlobalUsings.cs" <<'USINGS'
global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Net.Http;
global using System.Threading;
global using System.Threading.Tasks;
USINGS

dotnetroot=$(dirname "$(readlink -f "$(command -v "$dotnet")")")
refpack=$(ls -d "$dotnetroot"/packs/*/*/ref/net10.0 2>/dev/null | tail -1)
[ -n "$refpack" ] || refpack=$(ls -d "$HOME"/dotnet/packs/*/*/ref/net10.0 2>/dev/null | tail -1)
[ -n "$refpack" ] || { echo "no .NET reference pack found"; exit 1; }

# The reference set is found, not listed. Windows App SDK 2.7.2 split its assemblies across sub-packages, so the WinUI reference
# is no longer at the path this script used to assume, and a hand-kept list of projections stops covering the app the moment a
# feature moves to another package. That is the same failure as the hand-kept project list that hid Cadence.Collectors: a list
# that is right until it is silently wrong.
# The WinUI assembly from the version the tree pins, not from whichever copy happens to sort last: the machine carries 1.7 and
# 2.7.2 side by side, and taking 1.7 imports every type twice (CS1704, CS0433 for AppNotification, which exists in both).
pinned=$(grep -o '"Microsoft.WindowsAppSDK" Version="[^"]*"' "$root/Cadence.UI/Cadence.UI.csproj" 2>/dev/null | sed 's/.*Version="//; s/"//')
[ -n "$pinned" ] || pinned="2.7.2"
winui=$(find "$HOME"/.nuget/packages/microsoft.windowsappsdk.winui/"$pinned" -name Microsoft.WinUI.dll -path '*lib*' 2>/dev/null | sort | tail -1)
[ -n "$winui" ] || winui=$(find "$HOME"/.nuget/packages/microsoft.windowsappsdk* -name Microsoft.WinUI.dll -path '*lib*' 2>/dev/null | sort -r | head -1)
sdknet=$(ls "$HOME"/.nuget/packages/microsoft.windows.sdk.net.ref/*/lib/net8.0/Microsoft.Windows.SDK.NET.dll 2>/dev/null | tail -1)
winrt=$(ls "$HOME"/.nuget/packages/microsoft.windows.sdk.net.ref/*/lib/net8.0/WinRT.Runtime.dll 2>/dev/null | tail -1)
for f in "$winui" "$sdknet" "$winrt"; do
    [ -n "$f" ] || { echo "a reference assembly is missing; restore did not bring it"; exit 1; }
done

# Every projection assembly the SDK ships, from wherever it ships it.
# One projection per simple name, from the newest package version that carries it. The machine has 1.7 and 2.7.2 restored side by
# side, and importing both copies of a projection is CS1704 followed by CS0433 on every type they share.
projections=()
declare -A seen_projection=()
while IFS= read -r f; do
    simple=$(basename "$f")
    [ -n "${seen_projection[$simple]:-}" ] && continue
    seen_projection[$simple]=1
    projections+=("$f")
done < <(find "$HOME"/.nuget/packages/microsoft.windowsappsdk* -name '*.Projection.dll' -path '*lib*' 2>/dev/null | sort -r)
[ "${#projections[@]}" -gt 0 ] || { echo "no projection assemblies found; restore did not bring them"; exit 1; }

echo "== building the projects that build anywhere"
for project in Cadence.Contracts Cadence.DesignSystem Cadence.Capture Cadence.Preview Cadence.Contracts.Tests Cadence.DesignSystem.Tests; do
    "$dotnet" build "$project/$project.csproj" -c Release -v q --nologo >"$work/$project.log" 2>&1 || {
        echo "build failed: $project"; grep -E 'error' "$work/$project.log" | head -20; exit 1;
    }
done

refs=()
for d in "$refpack"/*.dll; do refs+=("-r:$d"); done
refs+=("-r:$winui" "-r:$sdknet" "-r:$winrt")
for f in "${projections[@]}"; do refs+=("-r:$f"); done

# Every Cadence assembly the tree has built, by glob: a new project is referenced the moment it is built rather than the moment
# somebody remembers to add a line here.
# One assembly per name: the tree can hold the same assembly from more than one target framework or an old copy, and passing two
# of them to the compiler lets the wrong one win. The newest build of each name is the one kept.
built=0
while IFS= read -r f; do
    refs+=("-r:$f")
    built=$((built + 1))
done < <(find "$root" -path '*/bin/Release/*' -name 'Cadence.*.dll' -printf '%T@ %p\n' 2>/dev/null \
    | sort -rn | awk '{print $2}' | awk -F/ '{name=$NF; if (!seen[name]++) print}')
[ "$built" -gt 0 ] || { echo "no built Cadence assemblies found; build the projects first"; exit 1; }
echo "references: ${#projections[@]} projections, $built Cadence assemblies"

csc=$(ls "$dotnetroot"/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | tail -1)
[ -n "$csc" ] || csc=$(ls "$HOME"/dotnet/sdk/*/Roslyn/bincore/csc.dll | tail -1)

status=0
compile() {
    local name=$1 target=$2 out=$3
    shift 3

    # A project whose App is a XAML partial cannot be type-checked from its sources alone: InitializeComponent is written by the
    # XAML compiler, which does not run here. Those projects get a stub for that one method and are compiled as a library, so
    # every line of their own code is still type-checked. They used to be skipped, and the skip cost a twenty-eight minute run:
    # the harness had no local compile at all, so a CS0136 in a check nobody could build went to CI and came back as a run with
    # no verdict. A stub is the difference between "this tool cannot see it" and "nobody looked".
    local stub=""
    if [ -f "$root/$name/App.xaml" ]; then
        stub="$work/$name.InitializeComponent.cs"
        {
            # The file-scoped namespace is copied from the project's own App.xaml.cs so the stub lands in the same one. A block
            # is not allowed at namespace scope, so the stub class sits straight after the declaration.
            echo "namespace $(sed -n 's/^namespace \([A-Za-z0-9_.]*\);/\1/p' "$root/$name/App.xaml.cs" | head -1);"
            echo "public sealed partial class HarnessApp { private void InitializeComponent() { } }"
            echo "public partial class App { private void InitializeComponent() { } }"
        } >"$stub"
        echo "note: $name has a XAML App, so its InitializeComponent is stubbed and it is compiled as a library"
        target=library
    fi
    local files=()
    while IFS= read -r f; do files+=("$f"); done < <(find "$root/$name" -name '*.cs' -not -path '*/obj/*' -not -path '*/bin/*')
    # Any extra source handed to this call - a stub for what the XAML compiler would have written - is compiled with the project's own.
    local extra=()
    shift 3
    for f in "$@"; do extra+=("$f"); done
    echo "== compiling $name (${#files[@]} files)"
    local log="$work/$name.csc.log"

    # Every built assembly is a reference, except the one being compiled: a project that references its own output sees two of
    # every type, and the compiler then reports a conflict for each of them instead of type-checking the sources in front of it.
    local own
    own=$(basename "$out")
    local ownrefs=()
    for r in "${refs[@]}"; do
        [ "$(basename "${r#-r:}")" = "$own" ] || ownrefs+=("$r")
    done

    "$dotnet" exec "$csc" -nologo -target:"$target" -nullable:enable -langversion:latest \
        -out:"$out" "${ownrefs[@]}" "${files[@]}" "${extra[@]}" "$work/GlobalUsings.cs" ${stub:+"$stub"} >"$log" 2>&1
    # CS1701/CS1702 are the compiler noting that the SDK's own assemblies were built against an older .NET; not ours.
    grep -P 'error|warning CS(?!1701|1702)' "$log" | head -40
    if grep -qE 'error CS[0-9]+' "$log"; then
        echo "FAILED: $name"
        status=1
    else
        echo "ok: $name type-checks against the real SDK"
        # What this project just built becomes the reference later projects compile against, and the copy of that name already in
        # the list is dropped: two assemblies with one name is CS1704, and the one built from these sources is the right one.
        local kept=()
        for r in "${refs[@]}"; do
            [ "$(basename "${r#-r:}")" = "$own" ] || kept+=("$r")
        done
        refs=("${kept[@]}" "-r:$out")
    fi
}

compile Cadence.UI library "$work/Cadence.UI.dll"
# The app itself, which the native shell job builds and this check never did: a mistake in Cadence.App (an AppWindow.Size read for a
# position, on 25 December) cost a run while every local check stayed green. It has a XAML App, so its InitializeComponent is stubbed.
# Its logging package is referenced from the restored cache rather than from the SDK, because the app's own project is not restored here.
logging=$(ls "$HOME"/.nuget/packages/microsoft.extensions.logging.abstractions/*/lib/net10.0/Microsoft.Extensions.Logging.Abstractions.dll 2>/dev/null | tail -1)
[ -n "$logging" ] && refs+=("-r:$logging")
# The app has XAML windows as well as a XAML App, and their named elements are written by the XAML compiler. The same stub rule applies:
# the window's InitializeComponent and the fields the markup names are declared here, with the types the markup gives them, so every line
# of the app's own C# is type-checked even though no XAML pass runs.
appstub="$work/Cadence.App.Windows.cs"
{
    echo "namespace Cadence.App;"
    echo "public sealed partial class MainWindow {"
    echo "    private void InitializeComponent() { }"
    echo "    private Microsoft.UI.Xaml.Controls.TextBlock SubtitleText = new();"
    echo "    private Microsoft.UI.Xaml.Controls.TextBlock StatusText = new();"
    echo "    private Microsoft.UI.Xaml.Controls.TextBlock FooterText = new();"
    echo "    private Microsoft.UI.Xaml.Controls.Button OpenFolderButton = new();"
    echo "    private Microsoft.UI.Xaml.Controls.Button CopyDiagnosticsButton = new();"
    echo "    private Microsoft.UI.Xaml.Controls.Button RefreshButton = new();"
    echo "}"
} >"$appstub"
compile Cadence.App library "$work/Cadence.App.dll" "$appstub"
# The harness is built against the UI assembly this run just produced, not an older copy.
refs+=("-r:$work/Cadence.UI.dll")
compile Cadence.UI.CaptureHarness exe "$work/Cadence.UI.CaptureHarness.dll"

exit "$status"
