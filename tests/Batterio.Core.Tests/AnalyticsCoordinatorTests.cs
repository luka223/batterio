using System.Text.Json;
using Batterio.Core.Abstractions;
using Batterio.Core.Analytics;

namespace Batterio.Core.Tests;

public sealed class AnalyticsCoordinatorTests
{
    [Fact]
    public async Task RecordingRunsFromStartWhenAnalyticsIsOn()
    {
        using var fixture = new TempDirectory();
        await using var harness = new Harness(fixture.Path, analyticsEnabled: true);

        await harness.StartAsync();
        await harness.WaitForSampleAsync();

        Assert.True(harness.Analytics.IsEnabled);
        Assert.True(File.Exists(harness.DatabasePath));
        var report = await harness.Analytics.GetReportAsync(Harness.DeviceId);
        Assert.True(report.HasSamples);
    }

    [Fact]
    public async Task NothingIsRecordedAndNoFileExistsWhileAnalyticsIsOff()
    {
        using var fixture = new TempDirectory();
        await using var harness = new Harness(fixture.Path, analyticsEnabled: false);

        await harness.StartAsync();
        await harness.Polling.RefreshAllAsync();
        await harness.Recorder.DrainAsync();

        Assert.False(harness.Analytics.IsEnabled);
        Assert.False(File.Exists(harness.DatabasePath));
        Assert.False((await harness.Analytics.GetReportAsync(Harness.DeviceId)).HasSamples);
    }

    [Fact]
    public async Task DisablingStopsRecordingDeletesTheFilesAndSavesFalse()
    {
        using var fixture = new TempDirectory();
        await using var harness = new Harness(fixture.Path, analyticsEnabled: true);
        await harness.StartAsync();
        await harness.WaitForSampleAsync();
        var changes = 0;
        harness.Analytics.EnabledChanged += (_, _) => Interlocked.Increment(ref changes);

        var result = await harness.Analytics.DisableAndClearAsync();

        Assert.Equal(AnalyticsClearResult.Cleared, result);
        Assert.False(harness.Analytics.IsEnabled);
        Assert.False(harness.Settings.Saved.AnalyticsEnabled);
        Assert.False(File.Exists(harness.DatabasePath));
        Assert.False(File.Exists(harness.DatabasePath + "-wal"));
        Assert.False(File.Exists(harness.DatabasePath + "-shm"));
        Assert.True(changes >= 1);

        await harness.Polling.RefreshAllAsync();
        await harness.Recorder.DrainAsync();
        Assert.False(File.Exists(harness.DatabasePath));
        Assert.False((await harness.Analytics.GetReportAsync(Harness.DeviceId)).HasSamples);
    }

    [Fact]
    public async Task AFailedSaveKeepsAnalyticsOnAndTheDataIntact()
    {
        using var fixture = new TempDirectory();
        await using var harness = new Harness(fixture.Path, analyticsEnabled: true);
        await harness.StartAsync();
        await harness.WaitForSampleAsync();
        harness.Settings.FailSaves = true;

        await Assert.ThrowsAsync<IOException>(() => harness.Analytics.DisableAndClearAsync());

        Assert.True(harness.Analytics.IsEnabled);
        Assert.True(harness.Recorder.IsEnabled);
        Assert.True(harness.Settings.Saved.AnalyticsEnabled);
        Assert.True(File.Exists(harness.DatabasePath));
        Assert.True((await harness.Analytics.GetReportAsync(Harness.DeviceId)).HasSamples);
    }

    [Fact]
    public async Task ALeftoverFileIsDeletedAtStartWhenAnalyticsIsOff()
    {
        using var fixture = new TempDirectory();
        var databasePath = Path.Combine(fixture.Path, "analytics.db");
        await using (var leftover = new SqliteBatteryHistoryStore(databasePath))
        {
            await leftover.AppendAsync(new BatterySample("old", DateTimeOffset.UtcNow, 50, false));
        }

        Assert.True(File.Exists(databasePath));
        await using var harness = new Harness(fixture.Path, analyticsEnabled: false);

        await harness.StartAsync();

        Assert.False(File.Exists(databasePath));
    }

    [Fact]
    public async Task TheHistoryIsKeptWhenTheSettingsCouldNotBeLoaded()
    {
        using var fixture = new TempDirectory();
        var databasePath = Path.Combine(fixture.Path, "analytics.db");
        await using (var existing = new SqliteBatteryHistoryStore(databasePath))
        {
            await existing.AppendAsync(new BatterySample("old", DateTimeOffset.UtcNow, 50, false));
        }

        await using var harness = new Harness(fixture.Path, analyticsEnabled: false);
        harness.Settings.LastLoadError = "Unexpected character";

        await harness.StartAsync();

        Assert.False(harness.Analytics.IsEnabled);
        Assert.True(File.Exists(databasePath));
        Assert.True(harness.Analytics.HasStoredHistory);
    }

    [Fact]
    public async Task TheKeptHistoryCanBeDeletedByHandWhileAnalyticsIsOff()
    {
        using var fixture = new TempDirectory();
        var databasePath = Path.Combine(fixture.Path, "analytics.db");
        await using (var existing = new SqliteBatteryHistoryStore(databasePath))
        {
            await existing.AppendAsync(new BatterySample("old", DateTimeOffset.UtcNow, 50, false));
        }

        await using var harness = new Harness(fixture.Path, analyticsEnabled: false);
        harness.Settings.LastLoadError = "Unexpected character";
        await harness.StartAsync();

        await harness.Analytics.DeleteHistoryAsync();

        Assert.False(File.Exists(databasePath));
        Assert.False(harness.Analytics.HasStoredHistory);
        Assert.False(harness.Analytics.IsEnabled);
    }

    [Fact]
    public async Task HistoryCannotBeDeletedByHandWhileAnalyticsIsOn()
    {
        using var fixture = new TempDirectory();
        await using var harness = new Harness(fixture.Path, analyticsEnabled: true);
        await harness.StartAsync();
        await harness.WaitForSampleAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Analytics.DeleteHistoryAsync());

        Assert.True(File.Exists(harness.DatabasePath));
    }

    [Fact]
    public async Task EnablingStartsRecordingWithoutDeletingAnything()
    {
        using var fixture = new TempDirectory();
        await using var harness = new Harness(fixture.Path, analyticsEnabled: false);
        await harness.StartAsync();
        var changes = 0;
        harness.Analytics.EnabledChanged += (_, _) => Interlocked.Increment(ref changes);

        await harness.Analytics.EnableAsync();

        Assert.True(harness.Analytics.IsEnabled);
        Assert.True(harness.Settings.Saved.AnalyticsEnabled);
        Assert.Equal(1, changes);

        await harness.Polling.RefreshAllAsync();
        await harness.WaitForSampleAsync();
        Assert.True(File.Exists(harness.DatabasePath));
    }

    private sealed class Harness : IAsyncDisposable
    {
        public const string DeviceId = "first";

        private readonly BuiltInDeviceDefinition _definition;
        private readonly DeviceDiscoveryService _discovery;
        private readonly DeviceSelectionCoordinator _selection;

        public Harness(string directory, bool analyticsEnabled)
        {
            _definition = Definition(DeviceId, 0x1000);
            var provider = new FakeHidProvider { Collections = new[] { Collection(((UsbHidRouteDescriptor)_definition.Routes[0]).Query) } };
            var registry = new AdapterRegistry(new[] { new TestFactory(_definition.AdapterId) });
            DatabasePath = Path.Combine(directory, "analytics.db");
            Settings = new FakeSettingsStore(UserSettings.Defaults().WithAnalyticsEnabled(analyticsEnabled));
            Polling = new PollingCoordinator(registry);
            _discovery = new DeviceDiscoveryService(new[] { _definition }, registry, provider);
            _selection = new DeviceSelectionCoordinator(new[] { _definition }, Settings, _discovery, Polling);
            Store = new SqliteBatteryHistoryStore(DatabasePath);
            Recorder = new BatteryHistoryRecorder(Polling, Store);
            Analytics = new AnalyticsCoordinator(_selection, Recorder, Store);
        }

        public string DatabasePath { get; }

        public FakeSettingsStore Settings { get; }

        public PollingCoordinator Polling { get; }

        public SqliteBatteryHistoryStore Store { get; }

        public BatteryHistoryRecorder Recorder { get; }

        public AnalyticsCoordinator Analytics { get; }

        /// <summary>The same order as the app: analytics first, so the first reads are captured, then the settings.</summary>
        public async Task StartAsync()
        {
            Analytics.Start();
            await _selection.StartAsync();
            await Analytics.OnSettingsLoadedAsync();
        }

        public async Task WaitForSampleAsync()
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                await Recorder.DrainAsync();
                if (File.Exists(DatabasePath) &&
                    (await Store.GetLatestAsync(DeviceId)) is not null)
                {
                    return;
                }

                await Task.Delay(20);
            }

            Assert.Fail("No sample was recorded before the timeout.");
        }

        public async ValueTask DisposeAsync()
        {
            await Analytics.StopAsync();
            await _selection.DisposeAsync();
            await _discovery.DisposeAsync();
            await Polling.DisposeAsync();
        }
    }

    private static BuiltInDeviceDefinition Definition(string id, ushort productId) => new()
    {
        Id = id,
        Name = id,
        AdapterId = id,
        Kind = DeviceKind.Mouse,
        Routes = new DeviceRouteDescriptor[]
        {
            new UsbHidRouteDescriptor(DeviceRouteKind.UsbReceiver, new HidCollectionQuery
            {
                VendorId = 0x046D,
                ProductId = productId,
                InterfaceNumber = 1,
                UsagePage = 0xFF00,
                Usage = 1,
                MinimumReportLength = 20,
                RequiredReportId = 0x11
            })
        }
    };

    private static HidCollectionInfo Collection(HidCollectionQuery query) => new()
    {
        DevicePath = $"path-{query.VendorId:X4}",
        VendorId = query.VendorId,
        ProductId = query.ProductId,
        InterfaceNumber = query.InterfaceNumber,
        UsagePage = query.UsagePage,
        Usage = query.Usage,
        InputReportLength = query.MinimumReportLength,
        OutputReportLength = query.MinimumReportLength,
        SupportedReportIds = new HashSet<byte> { query.RequiredReportId!.Value }
    };

    private sealed class FakeHidProvider : IHidCollectionProvider
    {
        public IReadOnlyList<HidCollectionInfo> Collections { get; set; } = Array.Empty<HidCollectionInfo>();

        public IReadOnlyList<HidCollectionInfo> Enumerate(HidCollectionQuery query) => Collections;

        public ValueTask<IHidReportTransport> OpenAsync(HidCollectionInfo collection, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<IHidReportTransport>(new InvalidOperationException("Discovery must not open HID transports."));
    }

    private sealed class TestFactory(string adapterId) : IBatteryAdapterFactory
    {
        public string AdapterId { get; } = adapterId;

        public void ValidateSettings(JsonElement settings) { }

        public IBatteryAdapter CreateAdapter(DeviceConfiguration device) => new TestAdapter();
    }

    private sealed class TestAdapter : IBatteryAdapter
    {
        public Task<BatteryReading> GetBatteryStatus(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BatteryReading(50, BatteryChargeState.NotCharging));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeSettingsStore(UserSettings initial) : IUserSettingsStore
    {
        public UserSettings Saved { get; private set; } = initial;

        public bool FailSaves { get; set; }

        public string? LastLoadError { get; set; }

        public string FilePath => "settings.json";

        public Task<UserSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Saved);

        public Task SaveAsync(UserSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailSaves)
            {
                return Task.FromException(new IOException("disk full"));
            }

            Saved = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Batterio.Core.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path)) Directory.Delete(Path, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
