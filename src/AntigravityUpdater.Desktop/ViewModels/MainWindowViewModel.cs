using System.Collections.ObjectModel;
using AntigravityUpdater.Core.Models;
using AntigravityUpdater.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AntigravityUpdater.Desktop.ViewModels;

/// <summary>
/// Root ViewModel managing configurable installation path, both Antigravity app cards, and activity logs.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IRuntimePlatformInfo _platform;
    private readonly ISettingsService _settingsService;
    private bool _isInitializing;

    public string SessionDisplay => _platform.SessionDisplay;
    public string DefaultInstallRootPath => UpdaterSettings.GetDefaultInstallRoot();

    [ObservableProperty]
    private string installRootPath = UpdaterSettings.GetDefaultInstallRoot();

    [ObservableProperty]
    private bool isLogExpanded = true;

    public AppCardViewModel AppCard { get; }
    public AppCardViewModel IdeCard { get; }
    public ObservableCollection<string> ActivityLog { get; } = [];

    public MainWindowViewModel(
        IRuntimePlatformInfo platform,
        ISettingsService settingsService,
        ILocalVersionDetector localDetector,
        IAppUpdateCoordinator coordinator,
        Func<IReadOnlyList<RunningProcessInfo>, AntigravityProduct, Task<RunningProcessDecision>> confirmRunningProcesses)
    {
        _platform = platform;
        _settingsService = settingsService;

        AppCard = new AppCardViewModel(
            AntigravityProduct.AntigravityApp,
            "Antigravity App",
            "Agentic Desktop Hub",
            platform,
            localDetector,
            coordinator,
            () => InstallRootPath,
            confirmRunningProcesses,
            AppendLog);

        IdeCard = new AppCardViewModel(
            AntigravityProduct.AntigravityIde,
            "Antigravity IDE",
            "Agentic Code Editor",
            platform,
            localDetector,
            coordinator,
            () => InstallRootPath,
            confirmRunningProcesses,
            AppendLog);
    }

    public async Task InitializeAsync()
    {
        _isInitializing = true;
        try
        {
            var settings = await _settingsService.LoadAsync();
            InstallRootPath = string.IsNullOrWhiteSpace(settings.InstallRootPath)
                ? UpdaterSettings.GetDefaultInstallRoot()
                : settings.InstallRootPath;
        }
        finally
        {
            _isInitializing = false;
        }

        AppendLog($"Environment path: {InstallRootPath}");
        await RefreshAllLocalAsync();
    }

    partial void OnInstallRootPathChanged(string value)
    {
        if (_isInitializing)
            return;

        _ = PersistAndRefreshAsync(value);
    }

    private async Task PersistAndRefreshAsync(string newPath)
    {
        if (string.IsNullOrWhiteSpace(newPath))
            return;

        try
        {
            await _settingsService.SaveAsync(new UpdaterSettings { InstallRootPath = newPath.Trim() });
            await RefreshAllLocalAsync();
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to save settings: {ex.Message}");
        }
    }

    public async Task RefreshAllLocalAsync()
    {
        await Task.WhenAll(AppCard.RefreshLocalStateAsync(), IdeCard.RefreshLocalStateAsync());
    }

    [RelayCommand]
    private async Task CheckAllAsync()
    {
        await Task.WhenAll(AppCard.CheckForUpdatesAsync(), IdeCard.CheckForUpdatesAsync());
    }

    [RelayCommand]
    private void ResetDefaultPath()
    {
        InstallRootPath = UpdaterSettings.GetDefaultInstallRoot();
        AppendLog($"Reset path to default: {InstallRootPath}");
    }

    [RelayCommand]
    private void ClearLog()
    {
        ActivityLog.Clear();
    }

    public void AppendLog(string message)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss");
        ActivityLog.Insert(0, $"[{timestamp}] {message}");
        while (ActivityLog.Count > 200)
            ActivityLog.RemoveAt(ActivityLog.Count - 1);
    }
}
