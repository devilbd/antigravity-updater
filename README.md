# Antigravity Updater

A cross-platform desktop application built with **C# / .NET 11 (`net11.0`)** and **Avalonia 12** that checks for updates and installs, updates, or reinstalls Google's two Antigravity desktop applications independently:

- **Antigravity App** (`Antigravity-x64` or `Antigravity-arm64`)
- **Antigravity IDE** (`Antigravity IDE`)

![Antigravity Updater Demo](demo.gif)

## Features

- **Independent Per-App Management:** Check, install, update, or reinstall **Antigravity App** and **Antigravity IDE** separately without affecting the sibling folder.
- **Dual-Source Release Resolution:** Concurrently queries Google's official auto-updater endpoints and `https://antigravity.google/download`, selecting the highest semantic version while preserving SHA-256 / SHA-512 checksums.
- **Running Process Detection:** Checks for running `antigravity` or `antigravity-ide` processes before updating or reinstalling and lets you close them cleanly or cancel.
- **Safe Atomic Swaps:** Downloads into `.updater-staging/`, verifies integrity, preserves a temporary backup during replacement for rollback on failure, and removes staging/archive files on completion or cancellation.
- **Configurable Sibling Root:** Keeps both apps side by side under a user-configurable directory (persisted in `~/.config/AntigravityUpdater/settings.json` on Linux or `%APPDATA%\AntigravityUpdater\settings.json` on Windows):
  - **Linux / macOS default:** `~/Desktop/Antigravity Environment`
  - **Windows default:** `%ProgramFiles%\Antigravity Environment`
- **Wayland-First on Linux:** Automatically uses `Avalonia.Wayland` when `WAYLAND_DISPLAY` is set, with `--x11` CLI fallback to XWayland.
- **Cross-Platform Packaging Support:** Extracts `.tar.gz` (preserving Unix file permissions and symlinks) and `.zip` archives on Linux, and invokes silent NSIS / Inno Setup installers on Windows.

## Requirements

- [.NET 11 SDK](https://dotnet.microsoft.com/) (`net11.0`) to build, test, or run from source
- `zip` CLI tool (Linux) when packaging releases with `build-release.sh`

## Project Structure

```text
AntigravityUpdater.sln
Directory.Build.props
build-release.sh
launch-linux.sh
launch-windows.bat
src/
├── AntigravityUpdater.Core/      # Version detection, release resolution, download, extraction, update orchestration
└── AntigravityUpdater.Desktop/   # Avalonia 12 desktop UI and ViewModels
tests/
└── AntigravityUpdater.Core.Tests/ # xUnit unit tests
```

## Running the App

### Linux

```bash
./launch-linux.sh
```

`launch-linux.sh` runs the published `AntigravityUpdater.Desktop` binary if present in the same directory; otherwise it builds the `Release` configuration and launches it. Pass `--x11` if you want to force X11/XWayland instead of native Wayland:

```bash
./launch-linux.sh --x11
```

Or run directly with the .NET CLI:

```bash
dotnet run --project src/AntigravityUpdater.Desktop/AntigravityUpdater.Desktop.csproj -c Release
```

### Windows

Run `launch-windows.bat`, or run directly with the .NET CLI:

```cmd
launch-windows.bat
```

## Running Tests

```bash
dotnet test -c Release
```

## Building a Release Zip

Use `build-release.sh` to run the Release test suite, publish `AntigravityUpdater.Desktop`, and package the output into a `.zip` archive in the `Downloads/` folder:

```bash
chmod +x build-release.sh
./build-release.sh
```

By default this builds a self-contained Release package for your host Linux architecture (`linux-x64` or `linux-arm64`) and outputs `Downloads/AntigravityUpdater-<rid>.zip`.

### Script Options

```text
--rid <rid>              Target Runtime Identifier (e.g., linux-x64, linux-arm64, win-x64, win-arm64)
--framework-dependent    Publish framework-dependent instead of self-contained
--single-file            Publish as a single-file executable
--skip-tests             Skip running 'dotnet test -c Release'
-o, --output <path>      Custom output .zip path
-h, --help               Show usage help
```

Examples:

```bash
# Build self-contained Linux x64 release zip
./build-release.sh

# Build self-contained Windows x64 release zip
./build-release.sh --rid win-x64

# Build smaller framework-dependent zip
./build-release.sh --framework-dependent
```
