using AntigravityUpdater.Core.Models;
using AntigravityUpdater.Core.Services;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AntigravityUpdater.Desktop.ViewModels;

/// <summary>
/// ViewModel driving an individual Antigravity application card (App or IDE),
/// with independent Check, Update / New Install, Cancel, and progress tracking.
/// </summary>
public sealed partial class AppCardViewModel : ObservableObject
{
    private readonly IRuntimePlatformInfo _platform;
    private readonly ILocalVersionDetector _localDetector;
    private readonly IAppUpdateCoordinator _coordinator;
    private readonly Func<string> _getInstallRoot;
    private readonly Func<IReadOnlyList<RunningProcessInfo>, AntigravityProduct, Task<RunningProcessDecision>> _confirmRunningProcesses;
    private readonly Action<string> _log;

    private CancellationTokenSource? _cts;
    private ReleaseInfo? _cachedRelease;
    private InstalledVersionInfo? _installedInfo;
    private UpdateStage _lastLoggedStage = UpdateStage.Idle;

    public AntigravityProduct Product { get; }
    public string DisplayName { get; }
    public string Subtitle { get; }
    public string FolderName => _platform.GetSiblingFolderName(Product);

    [ObservableProperty]
    private string targetPath = string.Empty;

    [ObservableProperty]
    private string installedVersionText = "Checking...";

    [ObservableProperty]
    private string latestVersionText = "Not checked";

    [ObservableProperty]
    private string statusBadgeText = "Ready";

    [ObservableProperty]
    private IBrush statusBadgeBackground = Brush.Parse("#3A3A44");

    [ObservableProperty]
    private IBrush statusBadgeForeground = Brush.Parse("#EBEBF0");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck))]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private bool isBusy;

    [ObservableProperty]
    private bool isProgressVisible;

    [ObservableProperty]
    private double progressValue;

    [ObservableProperty]
    private bool isProgressIndeterminate;

    [ObservableProperty]
    private string progressMessage = "Ready";

    [ObservableProperty]
    private string detailMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotInstalled))]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    private bool isUpdateAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    private bool isConfirmedUpToDate;

    public bool IsNotInstalled => !IsInstalled;
    public bool CanCheck => !IsBusy;
    public bool CanInstall => !IsBusy && !IsInstalled;
    public bool CanUpdate => !IsBusy && IsInstalled && (!IsConfirmedUpToDate || IsUpdateAvailable);
    public bool CanCancel => IsBusy;

    public AppCardViewModel(
        AntigravityProduct product,
        string displayName,
        string subtitle,
        IRuntimePlatformInfo platform,
        ILocalVersionDetector localDetector,
        IAppUpdateCoordinator coordinator,
        Func<string> getInstallRoot,
        Func<IReadOnlyList<RunningProcessInfo>, AntigravityProduct, Task<RunningProcessDecision>> confirmRunningProcesses,
        Action<string> log)
    {
        Product = product;
        DisplayName = displayName;
        Subtitle = subtitle;
        _platform = platform;
        _localDetector = localDetector;
        _coordinator = coordinator;
        _getInstallRoot = getInstallRoot;
        _confirmRunningProcesses = confirmRunningProcesses;
        _log = log;
    }

    public async Task RefreshLocalStateAsync()
    {
        var root = _getInstallRoot();
        TargetPath = _platform.GetTargetDirectory(root, Product);

        try
        {
            _installedInfo = await _localDetector.DetectAsync(Product, root);
            ApplyInstalledInfo(_installedInfo);
        }
        catch (Exception ex)
        {
            InstalledVersionText = "Unknown";
            DetailMessage = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheck))]
    public async Task CheckForUpdatesAsync()
    {
        if (IsBusy)
            return;

        StartOperation("Checking for updates...");
        _log($"[{DisplayName}] Checking local installation and official sources...");

        try
        {
            var progress = CreateProgressReporter();
            var result = await _coordinator.CheckForUpdatesAsync(
                Product,
                _getInstallRoot(),
                progress,
                _cts!.Token);

            _installedInfo = result.Installed;
            _cachedRelease = result.Latest;

            ApplyInstalledInfo(result.Installed);
            LatestVersionText = result.Latest.Version;
            IsUpdateAvailable = result.IsUpdateAvailable;
            IsConfirmedUpToDate = !result.IsUpdateAvailable && result.Installed.IsInstalled;

            if (!result.Installed.IsInstalled)
            {
                SetBadge("Not Installed", "#5C4315", "#F8E45C");
            }
            else if (result.IsUpdateAvailable)
            {
                SetBadge("Update Available", "#1F4473", "#99C1F1");
            }
            else
            {
                SetBadge("Up to Date", "#1B4D36", "#8FF0A4");
            }

            ProgressValue = 100;
            IsProgressIndeterminate = false;
            ProgressMessage = result.StatusSummary;
            DetailMessage = $"Source: {result.Latest.SourceName}";
            _log($"[{DisplayName}] {result.StatusSummary} (Source: {result.Latest.SourceName})");
        }
        catch (OperationCanceledException)
        {
            HandleCancelled();
        }
        catch (Exception ex)
        {
            HandleError(ex);
        }
        finally
        {
            EndOperation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    public Task UpdateAsync() => RunInstallAsync(isFreshInstall: false);

    [RelayCommand(CanExecute = nameof(CanInstall))]
    public Task InstallAsync() => RunInstallAsync(isFreshInstall: true);

    [RelayCommand(CanExecute = nameof(CanCancel))]
    public void Cancel()
    {
        _cts?.Cancel();
        ProgressMessage = "Cancelling...";
    }

    private async Task RunInstallAsync(bool isFreshInstall)
    {
        if (IsBusy)
            return;

        var actionName = isFreshInstall ? "Installing" : "Updating";
        StartOperation($"{actionName} {DisplayName}...");
        _log($"[{DisplayName}] Starting {(isFreshInstall ? "new installation" : "clean update")} in '{TargetPath}'...");

        try
        {
            var progress = CreateProgressReporter();
            var updated = await _coordinator.UpdateOrReinstallAsync(
                Product,
                _getInstallRoot(),
                forceReinstall: false,
                _cachedRelease,
                _confirmRunningProcesses,
                progress,
                _cts!.Token);

            _installedInfo = updated;
            ApplyInstalledInfo(updated);

            if (!string.IsNullOrWhiteSpace(updated.Version))
            {
                LatestVersionText = updated.Version;
                IsUpdateAvailable = false;
                IsConfirmedUpToDate = true;
                SetBadge("Up to Date", "#1B4D36", "#8FF0A4");
            }

            ProgressValue = 100;
            IsProgressIndeterminate = false;
            ProgressMessage = $"{(isFreshInstall ? "Installed" : "Updated to")} {updated.Version ?? "latest"} successfully.";
            DetailMessage = "Downloaded archive deleted and folder verified.";
            _log($"[{DisplayName}] {ProgressMessage}");
        }
        catch (OperationCanceledException)
        {
            HandleCancelled();
        }
        catch (Exception ex)
        {
            HandleError(ex);
        }
        finally
        {
            EndOperation();
        }
    }

    private IProgress<UpdateProgress> CreateProgressReporter() =>
        new Progress<UpdateProgress>(p =>
        {
            IsProgressVisible = true;
            IsProgressIndeterminate = p.Percentage is null;
            if (p.Percentage is double pct)
                ProgressValue = pct;
            ProgressMessage = p.Message;

            if (p.Stage != _lastLoggedStage &&
                p.Stage is UpdateStage.Verifying or UpdateStage.WipingExisting or UpdateStage.Extracting or UpdateStage.Installing or UpdateStage.CleaningUp)
            {
                _lastLoggedStage = p.Stage;
                _log($"[{DisplayName}] {p.Message}");
            }
        });

    private void ApplyInstalledInfo(InstalledVersionInfo info)
    {
        TargetPath = info.InstallDirectory;
        IsInstalled = info.IsInstalled;

        if (!info.IsInstalled)
        {
            InstalledVersionText = "Not installed";
            IsConfirmedUpToDate = false;
            IsUpdateAvailable = false;
            SetBadge("Not Installed", "#5C4315", "#F8E45C");
            return;
        }

        InstalledVersionText = info.Version ?? "Installed (unknown version)";

        if (_cachedRelease is not null)
        {
            bool updateAvail = string.IsNullOrWhiteSpace(info.Version) ||
                               OfficialReleaseSourceService.CompareVersions(_cachedRelease.Version, info.Version) > 0;
            IsUpdateAvailable = updateAvail;
            IsConfirmedUpToDate = !updateAvail;
            SetBadge(
                updateAvail ? "Update Available" : "Up to Date",
                updateAvail ? "#1F4473" : "#1B4D36",
                updateAvail ? "#99C1F1" : "#8FF0A4");
        }
        else
        {
            IsConfirmedUpToDate = false;
            IsUpdateAvailable = false;
            SetBadge("Installed", "#3A3A44", "#EBEBF0");
        }
    }

    private void StartOperation(string initialMessage)
    {
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _lastLoggedStage = UpdateStage.Idle;

        IsBusy = true;
        IsProgressVisible = true;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressMessage = initialMessage;
        DetailMessage = string.Empty;
        SetBadge("Working...", "#2A3B6B", "#B5CEFA");
    }

    private void EndOperation()
    {
        IsBusy = false;
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
        UpdateCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private void HandleCancelled()
    {
        IsProgressIndeterminate = false;
        ProgressValue = 0;
        ProgressMessage = "Operation cancelled.";
        SetBadge("Cancelled", "#3E3E46", "#D4D4DC");
        _log($"[{DisplayName}] Operation cancelled; temporary files cleaned up.");
    }

    private void HandleError(Exception ex)
    {
        IsProgressIndeterminate = false;
        ProgressValue = 0;
        ProgressMessage = $"Error: {ex.Message}";
        DetailMessage = ex.GetType().Name;
        SetBadge("Failed", "#5E2326", "#F67D73");
        _log($"[{DisplayName}] Error: {ex.Message}");
    }

    private void SetBadge(string text, string backgroundHex, string foregroundHex)
    {
        StatusBadgeText = text;
        StatusBadgeBackground = Brush.Parse(backgroundHex);
        StatusBadgeForeground = Brush.Parse(foregroundHex);
    }
}
