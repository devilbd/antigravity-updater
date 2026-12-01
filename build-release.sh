#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
SLN="$SCRIPT_DIR/AntigravityUpdater.sln"
CSPROJ="$SCRIPT_DIR/src/AntigravityUpdater.Desktop/AntigravityUpdater.Desktop.csproj"

detect_default_rid() {
  local arch
  arch="$(uname -m)"
  case "$arch" in
    x86_64|amd64) echo "linux-x64" ;;
    aarch64|arm64) echo "linux-arm64" ;;
    *)
      echo "Error: Unsupported host architecture '$arch'. Specify --rid explicitly." >&2
      exit 1
      ;;
  esac
}

usage() {
  cat <<'EOF'
Usage: ./build-release.sh [OPTIONS]

Builds and tests Antigravity Updater in Release mode, publishes it, and creates
a .zip archive in the Downloads/ directory at the project root.

Options:
  --rid <rid>              Target Runtime Identifier (default: host linux-x64 or linux-arm64)
                           Examples: linux-x64, linux-arm64, win-x64, win-arm64
  --framework-dependent    Publish framework-dependent instead of self-contained
  --single-file            Publish as a single-file executable
  --skip-tests             Skip running 'dotnet test -c Release'
  -o, --output <path>      Output .zip path (default: <repo-root>/Downloads/AntigravityUpdater-<rid>.zip)
  -h, --help               Show this help message
EOF
}

RID="$(detect_default_rid)"
SELF_CONTAINED="true"
SINGLE_FILE="false"
SKIP_TESTS="false"
OUTPUT_ZIP=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --rid)
      [[ $# -ge 2 ]] || { echo "Error: --rid requires a value." >&2; exit 1; }
      RID="$2"
      shift 2
      ;;
    --framework-dependent)
      SELF_CONTAINED="false"
      shift
      ;;
    --single-file)
      SINGLE_FILE="true"
      shift
      ;;
    --skip-tests)
      SKIP_TESTS="true"
      shift
      ;;
    -o|--output)
      [[ $# -ge 2 ]] || { echo "Error: $1 requires a path." >&2; exit 1; }
      OUTPUT_ZIP="$2"
      shift 2
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "Error: Unknown option '$1'." >&2
      usage >&2
      exit 1
      ;;
  esac
done

if [[ -z "$OUTPUT_ZIP" ]]; then
  if [[ "$SELF_CONTAINED" == "true" ]]; then
    OUTPUT_ZIP="$SCRIPT_DIR/Downloads/AntigravityUpdater-${RID}.zip"
  else
    OUTPUT_ZIP="$SCRIPT_DIR/Downloads/AntigravityUpdater-${RID}-framework-dependent.zip"
  fi
elif [[ "$OUTPUT_ZIP" != /* ]]; then
  OUTPUT_ZIP="$SCRIPT_DIR/$OUTPUT_ZIP"
fi

if [[ ! -f "$CSPROJ" ]]; then
  echo "Error: Could not find project file at '$CSPROJ'." >&2
  exit 1
fi

for cmd in dotnet zip; do
  if ! command -v "$cmd" >/dev/null 2>&1; then
    echo "Error: Required command '$cmd' was not found in PATH." >&2
    exit 1
  fi
done

STAGE_DIR="$(mktemp -d)"
cleanup() {
  rm -rf "$STAGE_DIR"
}
trap cleanup EXIT

if [[ "$SKIP_TESTS" != "true" && -f "$SLN" ]]; then
  echo "==> Running unit tests (Release)..."
  dotnet test "$SLN" -c Release --nologo
fi

PUBLISH_ARGS=(
  "$CSPROJ"
  -c Release
  -r "$RID"
  --self-contained "$SELF_CONTAINED"
  -p:DebugType=None
  -p:DebugSymbols=false
  -o "$STAGE_DIR"
)

if [[ "$SINGLE_FILE" == "true" ]]; then
  PUBLISH_ARGS+=(-p:PublishSingleFile=true)
fi

echo "==> Publishing AntigravityUpdater.Desktop ($RID, self-contained=$SELF_CONTAINED)..."
dotnet publish "${PUBLISH_ARGS[@]}"

if [[ "$RID" == linux-* && -f "$SCRIPT_DIR/launch-linux.sh" ]]; then
  cp "$SCRIPT_DIR/launch-linux.sh" "$STAGE_DIR/launch-linux.sh"
  chmod +x "$STAGE_DIR/launch-linux.sh"
fi

if [[ "$RID" == win-* && -f "$SCRIPT_DIR/launch-windows.bat" ]]; then
  cp "$SCRIPT_DIR/launch-windows.bat" "$STAGE_DIR/launch-windows.bat"
fi

if [[ -f "$SCRIPT_DIR/README.md" ]]; then
  cp "$SCRIPT_DIR/README.md" "$STAGE_DIR/README.md"
fi

if [[ -f "$STAGE_DIR/AntigravityUpdater.Desktop" ]]; then
  chmod +x "$STAGE_DIR/AntigravityUpdater.Desktop"
fi

mkdir -p "$(dirname -- "$OUTPUT_ZIP")"
rm -f "$OUTPUT_ZIP"

echo "==> Creating release archive: $OUTPUT_ZIP"
(
  cd "$STAGE_DIR"
  zip -qry "$OUTPUT_ZIP" .
)

ZIP_SIZE="$(du -h "$OUTPUT_ZIP" | cut -f1)"
echo "Done: $OUTPUT_ZIP ($ZIP_SIZE)"
