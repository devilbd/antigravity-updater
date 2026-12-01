using System.Net.Http.Headers;
using AntigravityUpdater.Core.Models;
using AntigravityUpdater.Core.Services;
using AntigravityUpdater.Desktop.ViewModels;
using AntigravityUpdater.Desktop.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AntigravityUpdater.Desktop;

public sealed partial class App : Application
{
    private HttpClient? _httpClient;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(30)
            };
            _httpClient.DefaultRequestHeaders.UserAgent.Add(
                new ProductInfoHeaderValue("AntigravityUpdater", "1.0"));

            var platform = new RuntimePlatformInfo();
            var settingsService = new JsonSettingsService();
            var localDetector = new LocalVersionDetector(platform);
            var releaseSources = new OfficialReleaseSourceService(_httpClient, platform);
            var downloader = new HttpFileDownloader(_httpClient);
            var extractor = new ArchiveExtractor(platform);
            var winInstaller = new WindowsInstallerRunner();
            var processDetector = new ProcessDetectionService(platform);

            var coordinator = new AppUpdateCoordinator(
                platform,
                localDetector,
                releaseSources,
                downloader,
                extractor,
                winInstaller,
                processDetector);

            var mainWindow = new MainWindow();
            var viewModel = new MainWindowViewModel(
                platform,
                settingsService,
                localDetector,
                coordinator,
                confirmRunningProcesses: (running, targetProduct) =>
                    ShowRunningProcessDialogAsync(mainWindow, running, targetProduct));

            mainWindow.DataContext = viewModel;
            desktop.MainWindow = mainWindow;
            desktop.Exit += (_, _) =>
            {
                Task.Run(() => viewModel.FlushSettingsAsync()).GetAwaiter().GetResult();
                _httpClient?.Dispose();
            };

            _ = viewModel.InitializeAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task<RunningProcessDecision> ShowRunningProcessDialogAsync(
        MainWindow owner,
        IReadOnlyList<RunningProcessInfo> running,
        AntigravityProduct targetProduct)
    {
        var dialog = new RunningProcessDialog(running, targetProduct);
        var result = await dialog.ShowDialog<RunningProcessDecision?>(owner);
        return result ?? new RunningProcessDecision(RunningProcessChoice.Cancel, []);
    }
}
