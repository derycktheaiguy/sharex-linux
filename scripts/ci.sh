#!/usr/bin/env bash
# Local equivalent of the CI job. The full quality gate lives in the agent quality tooling.
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$PATH"
dotnet restore src/ShareX.Linux/ShareX.Linux.csproj
dotnet build src/ShareX.Linux/ShareX.Linux.csproj -c Release --nologo -warnaserror
dotnet format src/ShareX.Linux.Core/ShareX.Linux.Core.csproj --verify-no-changes --severity warn
dotnet test tests/ShareX.Linux.Core.Tests/ShareX.Linux.Core.Tests.csproj -c Release --nologo
dotnet list src/ShareX.Linux/ShareX.Linux.csproj package --vulnerable --include-transitive
bun install --frozen-lockfile
