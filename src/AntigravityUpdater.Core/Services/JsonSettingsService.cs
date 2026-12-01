using System.Text.Json;
using AntigravityUpdater.Core.Models;

namespace AntigravityUpdater.Core.Services;

public interface ISettingsService
{
    Task<UpdaterSettings> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(UpdaterSettings settings, CancellationToken cancellationToken = default);
    string SettingsFilePath { get; }
}

/// <summary>
/// Persists updater configuration as JSON under the platform-standard application config directory.
/// </summary>
public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    public string SettingsFilePath { get; }

    public JsonSettingsService(string? customSettingsPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customSettingsPath))
        {
            SettingsFilePath = customSettingsPath;
            return;
        }

        var configRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(configRoot))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            configRoot = Path.Combine(home, ".config");
        }

        SettingsFilePath = Path.Combine(configRoot, "AntigravityUpdater", "settings.json");
    }

    public async Task<UpdaterSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
                return new UpdaterSettings();

            await using var stream = File.OpenRead(SettingsFilePath);
            var loaded = await JsonSerializer.DeserializeAsync<UpdaterSettings>(stream, SerializerOptions, cancellationToken);
            if (loaded is null || string.IsNullOrWhiteSpace(loaded.InstallRootPath))
                return new UpdaterSettings();

            return loaded;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new UpdaterSettings();
        }
    }

    public async Task SaveAsync(UpdaterSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = SettingsFilePath + ".tmp";
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, settings, SerializerOptions, cancellationToken);
        }

        File.Move(tempPath, SettingsFilePath, overwrite: true);
    }
}
