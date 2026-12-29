#!/bin/bash
# Runs the tests in WSL (Linux), on a copy of the source in ~/sf-content-explorer-test (bin/obj must not collide with Windows builds).
# Run from Windows PowerShell:  wsl -d Debian -- bash /mnt/c/<path to the repo>/tools/wsl_test.sh
# Needs a .NET 10 SDK in ~/.dotnet. global.json is not copied: it pins the Windows PC's SDK, so the copy
# builds with the newest SDK in ~/.dotnet. The invariant mode is for a Linux without ICU.
# The last line is "RESULT: PASS ..." or "RESULT: FAIL ...", and the exit code is the tests' own.
set -uo pipefail

fail() { echo "RESULT: FAIL - $1"; exit "${2:-1}"; }

src="$(cd "$(dirname "$0")/.." && pwd)" || fail "couldn't find the repo folder above $0"
dest="$HOME/sf-content-explorer-test"
dotnet="$HOME/.dotnet/dotnet"
[ -x "$dotnet" ] || fail "no dotnet at $dotnet: install a .NET 10 SDK in ~/.dotnet"

{ rm -rf "$dest" && mkdir -p "$dest"; } || fail "couldn't empty $dest"
cd "$src" || fail "couldn't open $src"
# A test hashes every file in vendor and another reads every file the repo ships, so the whole repo is copied.
tar --exclude=bin --exclude=obj --exclude=.git --exclude=./dist --exclude=__pycache__ --exclude=./global.json -cf - . \
  | tar -xf - -C "$dest" || fail "couldn't copy the source from $src to $dest"
cd "$dest" || fail "couldn't open $dest"

export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
log="$dest/test.log"
"$dotnet" test ContentExplorer.slnx 2>&1 | tee "$log"
code=${PIPESTATUS[0]}

summary="$(grep -E '^(Passed|Failed)! ' "$log")"
[ "$code" -eq 0 ] || fail "dotnet test exit code $code. ${summary:-No test summary: see the errors above.}" "$code"
# An exit code of 0 with no summary line means no test ran.
[ -n "$summary" ] || fail "dotnet test ran no tests in $dest"
echo "RESULT: PASS - $summary"
