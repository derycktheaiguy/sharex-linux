#!/usr/bin/env bash
# Builds the application and runs every test that needs no display, sound server or portal. CI runs this same script.
# The remaining tests start their own isolated display:
#   tests/ShareX.Tools.Tests/run-gui-tests.sh
#   tests/ShareX.ScreenRecording.Tests/run-isolated.sh
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$PATH"
dotnet build vendor/ShareX/ShareX.csproj -c Release --nologo -clp:ErrorsOnly
for project in tests/*/*.csproj; do
    dotnet test "$project" -c Release --nologo -clp:ErrorsOnly
done
dotnet list vendor/ShareX/ShareX.csproj package --vulnerable --include-transitive
