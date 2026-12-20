#!/usr/bin/env bash
set -euo pipefail

# Resolve the game directory before changing to the source directory.
if (( $# > 1 )); then
    echo 'Usage: bash build.sh [LobotomyCorp directory]' >&2
    exit 2
fi
game="${1:-${LOBOTOMY_GAME_DIR:-}}"
if [[ -z "$game" ]]; then
    echo 'Pass the LobotomyCorp directory or set LOBOTOMY_GAME_DIR.' >&2
    exit 2
fi
managed="$(cd -- "$game" && pwd -P)/LobotomyCorp_Data/Managed"
cd -- "$(dirname -- "$0")"

command -v dotnet >/dev/null || { echo 'The .NET SDK is required.' >&2; exit 1; }
sdk="$(dotnet --list-sdks | tail -n 1)"
[[ -n "$sdk" ]] || { echo 'No .NET SDK found.' >&2; exit 1; }
version="${sdk%% *}"
root="${sdk#*[}"
root="${root%]}"
csc="$root/$version/Roslyn/bincore/csc.dll"
[[ -f "$csc" ]] || { echo 'Roslyn compiler not found.' >&2; exit 1; }

refs=()
for name in mscorlib System System.Core UnityEngine UnityEngine.CoreModule UnityEngine.AudioModule Assembly-CSharp; do
    dll="$managed/$name.dll"
    [[ -f "$dll" ]] || { echo "Missing game reference: $name.dll" >&2; exit 1; }
    refs+=("/r:$dll")
done

mkdir -p dist
dotnet "$csc" /noconfig /nologo /nostdlib /target:library /optimize+ /deterministic+ \
    /out:dist/BgmTempo.dll "${refs[@]}" src/Tempo.cs src/Plugin.cs
echo 'Built dist/BgmTempo.dll'
