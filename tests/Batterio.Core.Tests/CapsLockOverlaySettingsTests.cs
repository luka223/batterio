using Batterio.Core;
using Batterio.Core.Abstractions;

namespace Batterio.Core.Tests;

public sealed class CapsLockOverlaySettingsTests
{
    [Fact]
    public async Task DefaultsAreDisabledAndTopRightAndRoundTripAllCorners()
    {
        using var fixture = new TempDirectory();
        var store = new JsonUserSettingsStore(Path.Combine(fixture.Path, "settings.json"));

        var defaults = await store.LoadAsync();
        Assert.False(defaults.CapsLockOverlayEnabled);
        Assert.Equal(CapsLockOverlayCorner.TopRight, defaults.CapsLockOverlayCorner);

        foreach (var corner in Enum.GetValues<CapsLockOverlayCorner>())
        {
            var updated = defaults
                .WithCapsLockOverlayEnabled(true)
                .WithCapsLockOverlayCorner(corner);
            await store.SaveAsync(updated);

            var reloaded = await store.LoadAsync();
            Assert.True(reloaded.CapsLockOverlayEnabled);
            Assert.Equal(corner, reloaded.CapsLockOverlayCorner);
        }
    }

    [Fact]
    public async Task OlderSettingsFilesWithoutCapsLockFieldsLoadDefaults()
    {
        using var fixture = new TempDirectory();
        var path = Path.Combine(fixture.Path, "settings.json");
        await File.WriteAllTextAsync(path, "{\"version\":1,\"deviceSelections\":{\"mouse\":true}}");
        var store = new JsonUserSettingsStore(path);

        var loaded = await store.LoadAsync();
        Assert.False(loaded.CapsLockOverlayEnabled);
        Assert.Equal(CapsLockOverlayCorner.TopRight, loaded.CapsLockOverlayCorner);
    }

    [Fact]
    public void OtherWithMutationsPreserveCapsLockOverlaySettings()
    {
        var settings = UserSettings.Defaults()
            .WithCapsLockOverlayEnabled(true)
            .WithCapsLockOverlayCorner(CapsLockOverlayCorner.BottomLeft)
            .WithDeviceSelection("mouse", false)
            .WithTaskbarSelection("mouse", true)
            .WithKnownDevices(["mouse"])
            .WithAnalyticsEnabled(true)
            .Normalize();

        Assert.True(settings.CapsLockOverlayEnabled);
        Assert.Equal(CapsLockOverlayCorner.BottomLeft, settings.CapsLockOverlayCorner);
    }

    [Fact]
    public async Task CoordinatorPersistsAndPublishesCapsLockOverlaySettings()
    {
        using var fixture = new TempDirectory();
        var path = Path.Combine(fixture.Path, "settings.json");
        var registry = new AdapterRegistry([]);
        await using var polling = new PollingCoordinator(registry);
        await using var discovery = new DeviceDiscoveryService([], registry, new EmptyHidProvider());
        await using var store = new JsonUserSettingsStore(path);
        await using var selection = new DeviceSelectionCoordinator([], store, discovery, polling);

        await selection.StartAsync();
        Assert.False(selection.CurrentSnapshot.CapsLockOverlayEnabled);
        Assert.Equal(CapsLockOverlayCorner.TopRight, selection.CurrentSnapshot.CapsLockOverlayCorner);

        await selection.SetCapsLockOverlayEnabledAsync(true);
        Assert.True(selection.CurrentSnapshot.CapsLockOverlayEnabled);

        await selection.SetCapsLockOverlayCornerAsync(CapsLockOverlayCorner.BottomRight);
        Assert.Equal(CapsLockOverlayCorner.BottomRight, selection.CurrentSnapshot.CapsLockOverlayCorner);

        var persisted = await store.LoadAsync();
        Assert.True(persisted.CapsLockOverlayEnabled);
        Assert.Equal(CapsLockOverlayCorner.BottomRight, persisted.CapsLockOverlayCorner);
    }

    private sealed class EmptyHidProvider : IHidCollectionProvider
    {
        public IReadOnlyList<HidCollectionInfo> Enumerate(HidCollectionQuery query) => [];

        public ValueTask<IHidReportTransport> OpenAsync(HidCollectionInfo collection, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "Batterio.Core.Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
