using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DisplayManager.Models;

namespace DisplayManager.Persistence;

internal sealed class SettingsStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    private readonly string directory;
    private readonly string settingsPath;
    private readonly string backupPath;

    internal SettingsStore() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MonitorWindowAudioManager"))
    {
    }

    internal SettingsStore(string directory)
    {
        this.directory = Path.GetFullPath(directory);
        settingsPath = Path.Combine(this.directory, "settings.json");
        backupPath = Path.Combine(this.directory, "settings.json.bak");
    }

    internal async Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    internal async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SettingsValidation.Validate(settings);
            var existing = await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(directory);
            var tempPath = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken)
                        .ConfigureAwait(false);
                }

                await ReadAsync(tempPath, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                if (existing.Source == SettingsSource.Primary)
                    File.Replace(tempPath, settingsPath, backupPath);
                else
                    File.Move(tempPath, settingsPath, overwrite: existing.Source == SettingsSource.Backup);
            }
            finally
            {
                File.Delete(tempPath);
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<SettingsLoadResult> LoadCoreAsync(CancellationToken cancellationToken)
    {
        var primary = await TryReadAsync(settingsPath, cancellationToken).ConfigureAwait(false);
        if (primary.Settings is { } current)
            return new(current, SettingsSource.Primary);

        var backup = await TryReadAsync(backupPath, cancellationToken).ConfigureAwait(false);
        if (backup.Settings is { } previous)
            return new(previous, SettingsSource.Backup);

        if (primary.Failure is not null || backup.Failure is not null)
            throw new InvalidDataException("Settings could not be recovered.", primary.Failure ?? backup.Failure);

        return new(new(AppSettings.CurrentSchemaVersion, false, []), SettingsSource.Defaults);
    }

    private static async Task<(AppSettings? Settings, Exception? Failure)> TryReadAsync(
        string path, CancellationToken cancellationToken)
    {
        try
        {
            return (await ReadAsync(path, cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, null);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException)
        {
            return (null, exception);
        }
    }

    private static async Task<AppSettings> ReadAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var json = await JsonDocument.ParseAsync(stream,
            new JsonDocumentOptions { AllowDuplicateProperties = false }, cancellationToken)
            .ConfigureAwait(false);

        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("schemaVersion", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int schemaVersion))
            throw new InvalidDataException("Missing or invalid settings schema version.");

        if (schemaVersion != AppSettings.CurrentSchemaVersion)
            throw new UnsupportedSettingsSchemaException();

        var settings = json.RootElement.Deserialize<AppSettings>(JsonOptions)
            ?? throw new InvalidDataException("Missing settings.");
        SettingsValidation.Validate(settings);
        return settings;
    }
}

internal sealed class UnsupportedSettingsSchemaException()
    : IOException("This settings schema version is unsupported.");

internal sealed record SettingsLoadResult(AppSettings Settings, SettingsSource Source);

internal enum SettingsSource
{
    Defaults,
    Primary,
    Backup
}
