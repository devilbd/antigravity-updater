#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
PUBLISHED_BIN="$SCRIPT_DIR/AntigravityUpdater.Desktop"
CSPROJ="$SCRIPT_DIR/src/AntigravityUpdater.Desktop/AntigravityUpdater.Desktop.csproj"
RELEASE_BIN="$SCRIPT_DIR/src/AntigravityUpdater.Desktop/bin/Release/net11.0/AntigravityUpdater.Desktop"

if [[ -x "$PUBLISHED_BIN" ]]; then
  exec "$PUBLISHED_BIN" "$@"
fi

if [[ ! -f "$CSPROJ" ]]; then
  echo "Error: Could not find AntigravityUpdater.Desktop binary or project at '$SCRIPT_DIR'." >&2
  exit 1
fi

if ! command -v dotnet >/dev/null 2>&1; then
  echo "Error: .NET SDK/runtime ('dotnet') was not found in PATH." >&2
  exit 1
fi

dotnet build "$CSPROJ" -c Release --nologo -v q

if [[ -x "$RELEASE_BIN" ]]; then
  exec "$RELEASE_BIN" "$@"
fi

exec dotnet run --no-build -c Release --project "$CSPROJ" -- "$@"
