#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
for tool in dotnet mono; do
    command -v "$tool" >/dev/null || { echo "$tool is required" >&2; exit 1; }
done
sdk="$(dotnet --list-sdks | tail -n 1)"
[[ -n "$sdk" ]] || { echo 'No dotnet SDK found' >&2; exit 1; }
version="${sdk%% *}"
root="${sdk#*[}"
root="${root%]}"
csc="$root/$version/Roslyn/bincore/csc.dll"
mono_refs="${MONO_REFERENCE_DIR:-/usr/lib/mono/4.5}"
mkdir -p tests/bin
dotnet "$csc" /nologo /nostdlib /out:tests/bin/TempoTests.exe "/r:$mono_refs/mscorlib.dll" src/Tempo.cs tests/TempoTests.cs
mono tests/bin/TempoTests.exe
dotnet "$csc" /nologo /nostdlib /out:tests/bin/ControllerTests.exe "/r:$mono_refs/mscorlib.dll" "/r:$mono_refs/System.dll" "/r:$mono_refs/System.Core.dll" src/Tempo.cs src/Plugin.cs tests/UnityStubs.cs tests/ControllerTests.cs
mono tests/bin/ControllerTests.exe
for mode in HARMONY_1 HARMONY_2 MISSING; do
    defines=()
    if [[ "$mode" != MISSING ]]; then defines+=("/define:$mode"); fi
    dotnet "$csc" /nologo /nostdlib "/out:tests/bin/HarmonyTests-$mode.exe" "${defines[@]}" "/r:$mono_refs/mscorlib.dll" "/r:$mono_refs/System.Core.dll" src/Tempo.cs src/Plugin.cs tests/UnityStubs.cs tests/HarmonyTests.cs
    mono "tests/bin/HarmonyTests-$mode.exe"
done
