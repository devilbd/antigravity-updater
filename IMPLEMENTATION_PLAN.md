# Antigravity Updater — Implementation Plan

## Goal Description

Build a cross-platform desktop application in **C# / .NET 11 (`net11.0`) / Avalonia `12.2.0`** (`AntigravityUpdater`) that automatically checks for updates and installs, updates, or reinstalls Google's two official Antigravity desktop applications independently:

1. **Antigravity App** (target sibling folder: `Antigravity-x64` on x64, `Antigravity-arm64` on ARM64)
2. **Antigravity IDE** (target sibling folder: `Antigravity IDE`)

The application prioritizes **Fedora Linux with Wayland** (native Wayland backend via `Avalonia.Wayland` when `WAYLAND_DISPLAY` is present, with `--x11` CLI fallback to XWayland and native XDG Desktop Portal folder picking), while maintaining full cross-platform support for **Windows**.

Both applications live as siblings inside a user-configurable root directory (defaulting to `/home/devilbd/Desktop/Antigravity Environment` on this Linux workstation, or `<Desktop>/Antigravity Environment` on any Linux/Windows machine), with automatic subfolder hoisting so `Antigravity-x64` (or `Antigravity-arm64`) and `Antigravity IDE` always sit on the exact same directory level.

---

## Verified Endpoints & Local Version Detection

Live inspection of `/home/devilbd/Desktop/Antigravity Environment` and Google's distribution endpoints confirmed the following sources:

| Item | Antigravity App (`Antigravity-x64` / `Antigravity-arm64`) | Antigravity IDE (`Antigravity IDE`) |
| --- | --- | --- |
| **Local version source** | `resources/app.asar` → embedded `package.json` → `"version"` *(e.g. `2.37.0`; note: root `version` file `44.9.1` is Electron's version, not the app version)* | `resources/app/product.json` → `ideVersion` *(e.g. `2.9.0`)*, `commit`, `version` *(e.g. `1.107.0`)* |
| **Official Update API** | `https://antigravity-hub-auto-updater-974169037036.us-central1.run.app/manifest/latest-{x64\|arm64}-{linux\|win}.yml` *(provides `version`, `url`, `sha512`, `size`)* | `https://antigravity-ide-auto-updater-974169037036.us-central1.run.app/api/update/{linux-x64\|linux-arm64\|win32-x64-user\|win32-arm64-user}/stable/0000000000000000000000000000000000000000` *(provides `url`, `sha256hash`, `version` commit SHA, `productVersion`)* |
| **Official Download Page** | `https://antigravity.google/download` → `a[data-hub-platform="linux-x64"\|"linux-arm"\|"windows-x64"\|"windows-arm64"]` | `https://antigravity.google/download` → `a[data-ide-platform="linux-x64"\|"linux-arm"\|"windows-x64"\|"windows-arm64"]` |
| **Linux Package Format** | `.tar.gz` (`Antigravity.tar.gz`) containing `Antigravity-x64/...` | `.tar.gz` (`Antigravity IDE.tar.gz`) containing `Antigravity IDE/...` |
| **Windows Package Format** | `.exe` NSIS installer (`Antigravity-x64.exe` — no `.zip` on CDN) | `.exe` Inno Setup installer (`Antigravity IDE.exe` — no `.zip` on CDN) |

> [!IMPORTANT]
> **Dual-Source Release Resolution**: Because Google's download page and auto-updater APIs sometimes publish new builds out of sync, `OfficialReleaseSourceService` queries **both** official sources concurrently for each product and selects the highest semantic version (tie-breaking in favor of the auto-updater manifest so SHA-256 / SHA-512 checksums and commit hashes are preserved).
> - For **Antigravity IDE**, the JSON response field `ideVersion` contains the literal label `"Antigravity IDE"`, so the true IDE SemVer is parsed from the returned `url` segment `/stable/(\d+\.\d+\.\d+)(?:-(\d+))?/`, and spaces in `Antigravity IDE.tar.gz` are URL-encoded cleanly.
> - For **Antigravity App**, if the YAML manifest reports a newer version than the download page on Linux, the service derives the sibling `Antigravity.tar.gz` URL in the same GCS release directory and verifies its availability via an HTTP `HEAD` request.

---

## Finalized User Decisions

1. **Single-App Update Scope:** Clicking **`Update it`** (or **`Reinstall`**) updates **only the chosen application** (`Antigravity App` *or* `Antigravity IDE`), never touching the sibling app folder.
2. **Running Process Warning:** Before updating or reinstalling, the app checks whether `antigravity` or `antigravity-ide` is currently running (checking both process name and executable path under `/proc/<pid>/exe` on Linux or `MainModule` on Windows). If running, a warning dialog identifies which app(s) are running and lets the user choose **Close Running App & Continue** or **Cancel**.
3. **Explicit Reinstall Button:** Each app card exposes a dedicated **`Reinstall`** button (enabled when the app is installed and idle) that forces a clean wipe → download → extract → cleanup cycle for that chosen app even when already up to date.
4. **Target Framework:** **`net11.0`** (.NET 11 SDK `11.0.100`).

---

## Per-App Update & Reinstall Flow

```mermaid
flowchart TD
    A["User clicks 'Update it' or 'Reinstall'<br/>on a single App Card"] --> B["1. Running-Process Check<br/>(antigravity / antigravity-ide)"]
    B -->|Running| C["Show RunningProcessDialog<br/>('Close Running App & Continue' or 'Cancel')"]
    C -->|Cancel| Z["Abort cleanly (no files modified)"]
    C -->|Close & Continue| D["Terminate running process gracefully"]
    B -->|Not running| E["2. Resolve latest release<br/>(reuse cached check or query official sources)"]
    D --> E
    E --> F["3. Download archive/installer to<br/>.updater-staging/&lt;app&gt;-&lt;guid&gt;/<br/>(Determinate 0-100% + MB/s + Cancel)"]
    F --> G["4. Verify integrity<br/>(SHA-256 / SHA-512 or Content-Length)"]
    G --> H["5. Clean wipe of ONLY the chosen app's folder<br/>(atomic backup in staging for rollback safety)"]
    H --> I{"Platform & Format?"}
    I -->|"Linux (.tar.gz) or .zip"| J["6a. Extract (0-100%) + Preserve UnixFileMode & Symlinks<br/>+ Guard Zip-Slip + Hoist payload to &lt;InstallRoot&gt;/Sibling"]
    I -->|"Windows (.exe installer)"| K["6b. Silent Inno Setup / NSIS install<br/>targeting &lt;InstallRoot&gt;\\Sibling"]
    J --> L["7. Final Cleanup (also in finally)<br/>Delete downloaded archive &amp; .updater-staging/&lt;app&gt;-&lt;guid&gt;/"]
    K --> L
    L --> M["8. Refresh local version &amp; update UI"]
```

### Subfolder Hoisting & Atomic Swap Details

```text
<InstallRoot>/                                (Default: /home/devilbd/Desktop/Antigravity Environment)
├── .updater-staging/
│   └── <app>-<guid>/                         (Deleted on completion, cancellation, or failure)
│       ├── downloaded-archive.tar.gz         (Deleted in Step 7)
│       ├── extracted/                        (Scanned for canonical payload markers)
│       └── <Sibling>.bak/                    (Temporary backup deleted once swap succeeds)
├── Antigravity IDE/                          <-- Always sibling at <InstallRoot>
└── Antigravity-x64/                          <-- Always sibling at <InstallRoot> (or Antigravity-arm64)
```

- **Payload Root Normalization:** `ArchiveExtractor` scans the extracted directory tree for canonical payload markers:
  - **Antigravity App:** executable (`antigravity` or `Antigravity.exe`) alongside `resources/app.asar`
  - **Antigravity IDE:** executable (`antigravity-ide` or `Antigravity IDE.exe`) alongside `resources/app/product.json`
- Whatever directory holds those markers is hoisted directly to `<InstallRoot>/Antigravity-x64` (or `Antigravity-arm64`) or `<InstallRoot>/Antigravity IDE`, stripping any extra outer wrapper folder so both apps always remain at the exact same folder level.
- **Clean Wipe with Rollback Protection:** Once the new archive is downloaded and verified, the chosen app's existing folder is moved to `<staging>/<Sibling>.bak`, the freshly extracted & hoisted directory is moved into `<InstallRoot>/<Sibling>`, and `<Sibling>.bak` is permanently deleted (leaving zero leftover old files). If any extraction or move step throws an exception, the `.bak` folder is restored automatically before cleanup.

---

## Proposed Solution Structure & Changes

### Solution & Shared Build Configuration

#### [NEW] `AntigravityUpdater.sln`
Solution linking `src/AntigravityUpdater.Core`, `src/AntigravityUpdater.Desktop`, and `tests/AntigravityUpdater.Core.Tests`.

#### [NEW] `Directory.Build.props`
Shared MSBuild properties for all projects:
```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AnalysisLevel>latest</AnalysisLevel>
  </PropertyGroup>
</Project>
```

---

### Core Library (`src/AntigravityUpdater.Core`)

Platform-agnostic business logic with clean service abstractions and zero UI dependencies.

#### [NEW] `src/AntigravityUpdater.Core/AntigravityUpdater.Core.csproj`
Class library targeting `net11.0` using built-in .NET APIs (`System.Net.Http`, `System.Text.Json`, `System.Security.Cryptography`, `System.Formats.Tar`, `System.IO.Compression`) with no external NuGet bloat.

#### [NEW] `src/AntigravityUpdater.Core/Models/`
- `AntigravityProduct.cs`: `enum AntigravityProduct { AntigravityApp, AntigravityIde }`
- `InstalledVersionInfo.cs`: `IsInstalled`, `Version` (`string?`), `Commit` (`string?`), `InstallDirectory`, `ExecutablePath`
- `ReleaseInfo.cs`: `Product`, `Version`, `BuildId`, `Commit`, `DownloadUrl`, `Sha256`, `Sha512`, `ExpectedSizeBytes`, `PackageFormat` (`TarGz`, `Zip`, `WindowsExe`), `SourceName`
- `UpdateCheckResult.cs`: Combines `InstalledVersionInfo`, `ReleaseInfo`, `IsUpdateAvailable`, `StatusSummary`
- `UpdateProgress.cs`: `UpdateStage` (`Idle`, `Checking`, `CheckingProcesses`, `Downloading`, `Verifying`, `WipingExisting`, `Extracting`, `Installing`, `CleaningUp`, `Completed`, `Cancelled`, `Failed`), `double? Percentage` (`null` = indeterminate), `long BytesProcessed`, `long? TotalBytes`, `double? BytesPerSecond`, `string Message`
- `UpdaterSettings.cs`: `InstallRootPath` (defaults to `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Antigravity Environment")`)
- `RunningProcessInfo.cs`: `Pid`, `ProcessName`, `ExecutablePath`, `Product`

#### [NEW] `src/AntigravityUpdater.Core/Services/`
- `JsonSettingsService.cs`: Loads/saves `UpdaterSettings` in `~/.config/AntigravityUpdater/settings.json` (Linux) or `%APPDATA%\AntigravityUpdater\settings.json` (Windows).
- `RuntimePlatformInfo.cs`: Detects current OS (`Linux` / `Windows`), CPU architecture (`x64` / `arm64`), and resolves canonical sibling folder names (`Antigravity-x64` / `Antigravity-arm64` and `Antigravity IDE`) and expected executable paths.
- `ProcessDetectionService.cs` (`IProcessDetectionService`): Detects running instances of `Antigravity App` or `Antigravity IDE` (inspecting `/proc/<pid>/exe` on Linux and `Process.MainModule` on Windows, matching either process name or executable path inside `<InstallRoot>`) and provides graceful termination + wait with timeout before force kill if requested by the user.
- `AsarPackageReader.cs`: Pure-C# reader for Electron `.asar` archives (Chromium Pickle 16-byte header + JSON index + slice read) to extract `package.json` → `"version"` from `<InstallRoot>/Antigravity-x64/resources/app.asar`.
- `LocalVersionDetector.cs`:
  - **Antigravity IDE:** Reads `<InstallRoot>/Antigravity IDE/resources/app/product.json` (`ideVersion`, `commit`, `version`).
  - **Antigravity App:** Reads `<InstallRoot>/Antigravity-x64/resources/app.asar` (or `Antigravity-arm64`) via `AsarPackageReader`.
- `OfficialReleaseSourceService.cs`: Concurrently queries both the official auto-updater APIs and `https://antigravity.google/download`, parses JSON/YAML/HTML cleanly, resolves highest SemVer, and produces `ReleaseInfo`.
- `HttpFileDownloader.cs`: Streams downloads with `CancellationToken` support, throttled progress reporting (~10 Hz) with bytes + MB/s speed, and SHA-256 / SHA-512 (or Content-Length) verification.
- `ArchiveExtractor.cs`:
  - Extracts `.tar.gz` / `.tgz` (`GZipStream` + `System.Formats.Tar.TarReader`) and `.zip` (`ZipArchive`) wrapped in a byte-counting `ProgressStream` for smooth `0% → 100%` progress.
  - Rejects path traversal (`..` or rooted paths escaping staging).
  - Preserves Unix permissions (`UnixFileMode`) and symlinks on Linux (ensuring `antigravity`, `antigravity-ide`, `bin/antigravity-ide`, `chrome-sandbox`, `chrome_crashpad_handler`, `resources/bin/*`, and `*.so*` remain executable).
  - Hoists the payload root directory containing canonical app markers so no extra wrapper subfolder remains.
- `WindowsInstallerRunner.cs`: Executes Windows `.exe` installers silently targeting the exact sibling folder:
  - **Antigravity IDE (Inno Setup):** `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /DIR="<InstallRoot>\Antigravity IDE"`
  - **Antigravity App (NSIS):** `/S /D=<InstallRoot>\Antigravity-x64` (or `Antigravity-arm64`)
- `AppUpdateCoordinator.cs`: Orchestrates `CheckForUpdatesAsync`, `InstallOrUpdateAsync(product, installRoot, forceReinstall, releaseOverride, progress, ct)` with single-app clean wipe, atomic swap + rollback, and guaranteed deletion of downloaded archives and staging folders in `finally`.

---

### Avalonia Desktop Application (`src/AntigravityUpdater.Desktop`)

#### [NEW] `src/AntigravityUpdater.Desktop/AntigravityUpdater.Desktop.csproj`
Package references:
- `Avalonia` `12.2.0`
- `Avalonia.Desktop` `12.2.0`
- `Avalonia.Wayland` `12.2.0`
- `Avalonia.Themes.Fluent` `12.2.0`
- `Avalonia.Fonts.Inter` `12.2.0`
- `CommunityToolkit.Mvvm` `8.4.2`

#### [NEW] `src/AntigravityUpdater.Desktop/Program.cs`
Configures Avalonia with `.UsePlatformDetect().WithInterFont().LogToTrace()`, enabling `.UseWayland()` automatically on Linux when `WAYLAND_DISPLAY` is present (unless `--x11` is passed on the command line).

#### [NEW] `src/AntigravityUpdater.Desktop/App.axaml` & `App.axaml.cs`
Applies `FluentTheme` (`Default` / system variant), registers services and ViewModels, and initializes `MainWindow`.

#### [NEW] `src/AntigravityUpdater.Desktop/ViewModels/`
- `AppCardViewModel.cs`:
  - Per-app state: `DisplayName`, `FolderName`, `TargetPath`, `InstalledVersionText`, `LatestVersionText`, `StatusBadgeText`, `StatusKind`, `IsBusy`, `ProgressValue` (`0–100`), `IsProgressIndeterminate`, `ProgressMessage`, `DetailMessage`, `CanCheck`, `CanUpdate`, `CanReinstall`, `CanCancel`.
  - Commands: `CheckForUpdatesCommand`, `UpdateCommand`, `ReinstallCommand`, `CancelCommand`.
  - Independent `CancellationTokenSource` per card so **Antigravity App** and **Antigravity IDE** operate independently.
  - Invokes an injected `Func<IReadOnlyList<RunningProcessInfo>, Task<bool>>` confirmation callback when running processes are detected before `Update` or `Reinstall`.
- `MainWindowViewModel.cs`:
  - Holds `InstallRootPath` (auto-persisted on change and triggers immediate local version re-scan), `AppCard`, `IdeCard`, `CheckAllCommand`, and `ActivityLog`.

#### [NEW] `src/AntigravityUpdater.Desktop/Views/`
- `MainWindow.axaml` / `.cs`:
  - Header with title, OS/architecture/session pill (`Linux x64 • Wayland` / `Windows x64`), and **Check All** button.
  - Configurable **Install Path** bar (`TextBox` + **Browse…** using `StorageProvider.OpenFolderPickerAsync` native XDG portal / Windows dialog + **Open Folder** button).
  - Two side-by-side `AppCardView` cards (`Antigravity App` and `Antigravity IDE`).
  - Collapsible **Activity Log** showing timestamped progress, resolved URLs, checksum verification, clean wipe, extraction hoisting, and archive cleanup.
- `AppCardView.axaml` / `.cs`:
  - Displays Installed vs. Latest version, status pill, target sibling directory, dedicated **`ProgressBar`** (active during Check, Download, Verify, Wipe, Extract, Swap, and Cleanup), and buttons: **`Check for updates`**, **`Update it`**, **`Reinstall`**, and **`Cancel`**.
- `RunningProcessDialog.axaml` / `.cs`:
  - Modal dialog listing running `Antigravity App` / `Antigravity IDE` process PIDs and paths with **Close Running App & Continue** and **Cancel** buttons.

---

### Automated Tests (`tests/AntigravityUpdater.Core.Tests`)

#### [NEW] `tests/AntigravityUpdater.Core.Tests/AntigravityUpdater.Core.Tests.csproj`
xUnit test project referencing `AntigravityUpdater.Core` (`Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio`).

Test suites:
1. `AsarPackageReaderTests`: Builds synthetic `.asar` archives and verifies `package.json` version extraction and corrupt/missing file error handling.
2. `LocalVersionDetectorTests`: Verifies reading IDE `product.json` and App `app.asar`, plus `NotInstalled` state.
3. `OfficialReleaseSourceParserTests`: Verifies parsing of captured JSON (`antigravity-ide-auto-updater`), YAML (`latest-x64-linux.yml`, `latest-x64-win.yml`), and HTML (`antigravity.google/download`), plus highest-SemVer selection and URL space encoding.
4. `ArchiveExtractorTests`: Creates real `.tar.gz` and `.zip` test archives verifying:
   - Standard single-root layout (`Antigravity-x64/...`)
   - Nested wrapper-subfolder layout (`wrapper/nested/Antigravity-x64/...`) hoisted cleanly to `<InstallRoot>/Antigravity-x64`
   - Sibling alignment check (`Antigravity IDE` and `Antigravity-x64` at the exact same directory level)
   - Preservation of symlinks and Unix executable bits (`0755`)
   - Path traversal rejection (`../evil.txt`)
   - Monotonic `0% → 100%` extraction progress callbacks
5. `AppUpdateCoordinatorTests`: Verifies single-app clean wipe (confirming the sibling app folder is untouched), SHA-256 verification (pass & mismatch rejection), atomic backup/rollback on simulated extraction failure, running-process warning/termination hook, and complete removal of downloaded archives & `.updater-staging` after success, cancellation, and failure.

---

## Verification Plan

### Automated Tests
Run from `/run/media/devilbd/d/Development/AntiGravity Updater`:
```bash
dotnet build AntigravityUpdater.sln
dotnet test AntigravityUpdater.sln --verbosity normal
```
Cross-compile check for Windows RID:
```bash
dotnet build src/AntigravityUpdater.Desktop/AntigravityUpdater.Desktop.csproj -r win-x64 --no-self-contained
```

### Manual Verification (Fedora Linux + Wayland)
1. Launch the app on Fedora GNOME Wayland:
   ```bash
   dotnet run --project src/AntigravityUpdater.Desktop/AntigravityUpdater.Desktop.csproj
   ```
2. Verify native Wayland rendering, window decorations, and default path `/home/devilbd/Desktop/Antigravity Environment` with auto-detected versions (`Antigravity App: 2.37.0`, `Antigravity IDE: 2.9.0`).
3. Click **`Check for updates`** on each app card and verify indeterminate progress animation and live version comparison.
4. Set a temporary test directory (e.g., `/tmp/ag-updater-smoke-test`) via **Browse…**, click **`Update it`** or **`Reinstall`** on one app:
   - Confirm running-process warning appears if `antigravity` or `antigravity-ide` is open.
   - Verify determinate `0% → 100%` progress bars for download (with MB/s) and extraction.
   - Verify only the chosen app's folder was wiped/replaced (sibling folder untouched if present), no extra parent subfolder exists, executable permissions are preserved, and the downloaded `.tar.gz` + `.updater-staging` directory are deleted at completion.
5. Test **`Cancel`** mid-download and verify clean staging/archive cleanup.
