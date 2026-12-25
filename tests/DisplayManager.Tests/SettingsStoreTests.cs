using DisplayManager.Models;
using DisplayManager.Persistence;

namespace DisplayManager.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"display-manager-{Guid.NewGuid():N}");
    private string Primary => Path.Combine(directory, "settings.json");
    private string Backup => Primary + ".bak";
    private SettingsStore Store => new(directory);

    [Fact]
    public async Task MissingSettingsReturnDefaultsWithoutWritingAnything()
    {
        var loaded = await Store.LoadAsync(default);

        Assert.Equal(SettingsSource.Defaults, loaded.Source);
        Assert.False(loaded.Settings.LaunchAtStartup);
        Assert.Empty(loaded.Settings.MonitorConfigurations);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task SettingsRoundTripAndNextSaveBacksUpPreviousSettings()
    {
        var settings = CreateSettings();
        await Store.SaveAsync(settings, default);
        var firstJson = await File.ReadAllTextAsync(Primary);

        await Store.SaveAsync(settings with { LaunchAtStartup = true }, default);
        var loaded = await Store.LoadAsync(default);

        Assert.Equal(SettingsSource.Primary, loaded.Source);
        Assert.True(loaded.Settings.LaunchAtStartup);
        var configuration = Assert.Single(loaded.Settings.MonitorConfigurations);
        Assert.Equal(settings.MonitorConfigurations[0].DefaultLayoutId, configuration.DefaultLayoutId);
        Assert.Equal(settings.MonitorConfigurations[0].AudioSettings, configuration.AudioSettings);
        Assert.Equal(-1920, Assert.Single(configuration.Monitors).X);
        Assert.Equal(2, configuration.WindowLayouts.Length);
        Assert.Equal(WindowState.Maximized, Assert.Single(configuration.WindowLayouts[0].Windows).State);
        Assert.Equal(firstJson, await File.ReadAllTextAsync(Backup));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecoveryReadsBackupWithoutWritingAndPreservesItOnNextSave(bool missingPrimary)
    {
        var settings = CreateSettings();
        await Store.SaveAsync(settings, default);
        await Store.SaveAsync(settings with { LaunchAtStartup = true }, default);
        var goodBackup = await File.ReadAllTextAsync(Backup);
        if (missingPrimary)
            File.Delete(Primary);
        else
            await File.WriteAllTextAsync(Primary, "{broken}");

        var recovered = await Store.LoadAsync(default);

        Assert.Equal(SettingsSource.Backup, recovered.Source);
        Assert.False(recovered.Settings.LaunchAtStartup);
        if (missingPrimary)
            Assert.False(File.Exists(Primary));
        else
            Assert.Equal("{broken}", await File.ReadAllTextAsync(Primary));

        await Store.SaveAsync(recovered.Settings with { LaunchAtStartup = true }, default);

        Assert.Equal(goodBackup, await File.ReadAllTextAsync(Backup));
        Assert.True((await Store.LoadAsync(default)).Settings.LaunchAtStartup);
    }

    [Fact]
    public async Task UnknownPrimarySchemaBlocksLoadAndSaveEvenWithValidBackup()
    {
        var settings = CreateSettings();
        await Store.SaveAsync(settings, default);
        await Store.SaveAsync(settings, default);
        var backup = await File.ReadAllTextAsync(Backup);
        const string futureJson = """{"schemaVersion":99,"futureField":true}""";
        await File.WriteAllTextAsync(Primary, futureJson);

        await Assert.ThrowsAsync<UnsupportedSettingsSchemaException>(() => Store.LoadAsync(default));
        await Assert.ThrowsAsync<UnsupportedSettingsSchemaException>(() => Store.SaveAsync(settings, default));

        Assert.Equal(futureJson, await File.ReadAllTextAsync(Primary));
        Assert.Equal(backup, await File.ReadAllTextAsync(Backup));
    }

    [Fact]
    public async Task CorruptPrimaryAndBackupRejectLoadAndSave()
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Primary, "{}");
        await File.WriteAllTextAsync(Backup, "{broken}");

        await Assert.ThrowsAsync<InvalidDataException>(() => Store.LoadAsync(default));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.SaveAsync(CreateSettings(), default));

        Assert.Equal("{}", await File.ReadAllTextAsync(Primary));
        Assert.Equal("{broken}", await File.ReadAllTextAsync(Backup));
    }

    [Theory]
    [InlineData("default")]
    [InlineData("duplicate")]
    [InlineData("bounds")]
    [InlineData("reference")]
    public async Task InvalidSettingsCannotReplaceSavedData(string invalidField)
    {
        var settings = CreateSettings();
        await Store.SaveAsync(settings, default);
        var savedJson = await File.ReadAllTextAsync(Primary);
        var configuration = Assert.Single(settings.MonitorConfigurations);
        var layout = configuration.WindowLayouts[0];
        configuration = invalidField switch
        {
            "default" => configuration with { DefaultLayoutId = Guid.NewGuid() },
            "duplicate" => configuration with { WindowLayouts = [layout, layout] },
            "bounds" => configuration with { Monitors = [configuration.Monitors[0] with { Width = 0 }] },
            "reference" => configuration with
            {
                WindowLayouts = [layout with { MonitorWorkAreas = [] }]
            },
            _ => throw new ArgumentOutOfRangeException(nameof(invalidField))
        };

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Store.SaveAsync(settings with { MonitorConfigurations = [configuration] }, default));

        Assert.Equal(savedJson, await File.ReadAllTextAsync(Primary));
        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public async Task AudioOnlyConfigurationRoundTripsWithoutDefaultLayout()
    {
        var settings = CreateSettings();
        var configuration = Assert.Single(settings.MonitorConfigurations) with
        {
            DefaultLayoutId = null,
            WindowLayouts = []
        };

        await Store.SaveAsync(settings with { MonitorConfigurations = [configuration] }, default);
        var loaded = Assert.Single((await Store.LoadAsync(default)).Settings.MonitorConfigurations);

        Assert.Null(loaded.DefaultLayoutId);
        Assert.Empty(loaded.WindowLayouts);
        Assert.Equal(configuration.AudioSettings, loaded.AudioSettings);
    }

    [Fact]
    public async Task FailedReplaceLeavesPrimaryAndBackupIntact()
    {
        var settings = CreateSettings();
        await Store.SaveAsync(settings, default);
        await Store.SaveAsync(settings with { LaunchAtStartup = true }, default);
        var current = await File.ReadAllTextAsync(Primary);
        var previous = await File.ReadAllTextAsync(Backup);

        using (File.Open(Primary, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => Store.SaveAsync(settings, default));
        }

        Assert.Equal(current, await File.ReadAllTextAsync(Primary));
        Assert.Equal(previous, await File.ReadAllTextAsync(Backup));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task CanceledSaveLeavesSettingsUntouched()
    {
        var settings = CreateSettings();
        await Store.SaveAsync(settings, default);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Store.SaveAsync(settings with { LaunchAtStartup = true }, cancellation.Token));

        Assert.False((await Store.LoadAsync(default)).Settings.LaunchAtStartup);
        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public async Task ConcurrentStoresSerializeWritesAndKeepTwoCompleteFiles()
    {
        var first = CreateSettings();
        var second = CreateSettings();

        await Task.WhenAll(Store.SaveAsync(first, default), Store.SaveAsync(second, default));

        var current = Assert.Single((await Store.LoadAsync(default)).Settings.MonitorConfigurations);
        File.Delete(Primary);
        var recovered = await Store.LoadAsync(default);
        var previous = Assert.Single(recovered.Settings.MonitorConfigurations);
        Assert.Equal(SettingsSource.Backup, recovered.Source);
        Assert.Contains(current.Id, new[] { first.MonitorConfigurations[0].Id, second.MonitorConfigurations[0].Id });
        Assert.Contains(previous.Id, new[] { first.MonitorConfigurations[0].Id, second.MonitorConfigurations[0].Id });
        Assert.NotEqual(current.Id, previous.Id);
        Assert.Equal([Backup], Directory.GetFiles(directory));
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private static AppSettings CreateSettings()
    {
        const string monitorId = "test-display";
        var layout = new WindowLayout(Guid.NewGuid(), "Layout",
            [new(monitorId, -1920, 0, 1920, 1040, 96)],
            [new("test-app", "test-class", "", monitorId, -10, 30, 960, 700, WindowState.Maximized)]);
        var configuration = new MonitorConfiguration(Guid.NewGuid(), "Configuration",
            [new(monitorId, "Display", -1920, 0, 1920, 1080, MonitorRotation.Identity, true, 96)],
            new("test-audio", "Audio"), layout.Id, [layout, layout with { Id = Guid.NewGuid(), Name = "Alternate" }]);
        return new(AppSettings.CurrentSchemaVersion, false, [configuration]);
    }
}
