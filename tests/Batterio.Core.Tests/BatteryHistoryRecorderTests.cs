using System.Collections.Concurrent;
using System.Text.Json;
using Batterio.Core.Abstractions;
using Batterio.Core.Analytics;

namespace Batterio.Core.Tests;

public sealed class BatteryHistoryRecorderTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SuccessfulReadingsAreStoredWithTheCurrentTime()
    {
        await using var harness = await Harness.StartAsync(new BatteryReading(80, BatteryChargeState.NotCharging));

        var sample = Assert.Single(harness.Store.Samples);
        Assert.Equal(new BatterySample("one", Start, 80, false), sample);
    }

    [Fact]
    public async Task ChargingReadingsAreStoredAsCharging()
    {
        await using var harness = await Harness.StartAsync(new BatteryReading(40, BatteryChargeState.Charging));

        Assert.True(Assert.Single(harness.Store.Samples).IsCharging);
    }

    [Fact]
    public async Task OfflineAndPercentagelessReadingsAreSkipped()
    {
        await using var harness = await Harness.StartAsync(
            new BatteryReading(80, BatteryChargeState.NotCharging),
            BatteryReading.Offline,
            new BatteryReading(null, BatteryChargeState.NotCharging));

        await harness.ReadAsync();
        await harness.ReadAsync();

        Assert.Single(harness.Store.Samples);
    }

    [Fact]
    public async Task FailedReadingsAreSkipped()
    {
        await using var harness = await Harness.StartAsync(
            new BatteryReading(80, BatteryChargeState.NotCharging),
            new InvalidOperationException("read failed"));

        await harness.ReadAsync();

        Assert.Single(harness.Store.Samples);
    }

    [Fact]
    public async Task AnIdenticalReadingWithinThirtyMinutesIsNotStored()
    {
        await using var harness = await Harness.StartAsync(
            new BatteryReading(80, BatteryChargeState.NotCharging),
            new BatteryReading(80, BatteryChargeState.NotCharging),
            new BatteryReading(80, BatteryChargeState.NotCharging));

        harness.Time.Advance(TimeSpan.FromMinutes(10));
        await harness.ReadAsync();
        harness.Time.Advance(TimeSpan.FromMinutes(19));
        await harness.ReadAsync();

        Assert.Single(harness.Store.Samples);
    }

    [Fact]
    public async Task AnIdenticalReadingAfterThirtyMinutesIsStoredAsAHeartbeat()
    {
        await using var harness = await Harness.StartAsync(
            new BatteryReading(80, BatteryChargeState.NotCharging),
            new BatteryReading(80, BatteryChargeState.NotCharging));

        harness.Time.Advance(BatteryHistoryRecorder.HeartbeatInterval);
        await harness.ReadAsync();

        Assert.Equal(2, harness.Store.Samples.Count);
        Assert.Equal(Start + BatteryHistoryRecorder.HeartbeatInterval, harness.Store.Samples[1].RecordedAt);
    }

    [Fact]
    public async Task AChangeOfLevelOrChargingIsStoredImmediately()
    {
        await using var harness = await Harness.StartAsync(
            new BatteryReading(80, BatteryChargeState.NotCharging),
            new BatteryReading(79, BatteryChargeState.NotCharging),
            new BatteryReading(79, BatteryChargeState.Charging));

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        await harness.ReadAsync();
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        await harness.ReadAsync();

        Assert.Equal(new[] { 80, 79, 79 }, harness.Store.Samples.Select(sample => sample.Percentage));
        Assert.Equal(new[] { false, false, true }, harness.Store.Samples.Select(sample => sample.IsCharging));
    }

    [Fact]
    public async Task NothingIsStoredWhileDisabled()
    {
        await using var harness = await Harness.StartAsync(
            enabled: false,
            new BatteryReading(80, BatteryChargeState.NotCharging),
            new BatteryReading(70, BatteryChargeState.NotCharging));

        await harness.ReadAsync();

        Assert.Empty(harness.Store.Samples);

        harness.Recorder.SetEnabled(true);
        await harness.ReadAsync();
        Assert.Single(harness.Store.Samples);

        harness.Recorder.SetEnabled(false);
        await harness.ReadAsync();
        Assert.Single(harness.Store.Samples);
    }

    [Fact]
    public async Task TheReserveBatteryIsNeverStored()
    {
        var reading = new BatteryReading(80, BatteryChargeState.NotCharging)
        {
            Reserve = new BatteryReading(20, BatteryChargeState.Charging)
        };
        await using var harness = await Harness.StartAsync(reading);

        var sample = Assert.Single(harness.Store.Samples);
        Assert.Equal(80, sample.Percentage);
        Assert.False(sample.IsCharging);
    }

    [Fact]
    public async Task ARestartContinuesFromTheLastStoredSample()
    {
        var store = new FakeStore();
        store.Samples.Add(new BatterySample("one", Start.AddMinutes(-5), 80, false));
        await using var harness = await Harness.StartAsync(store, enabled: true, new BatteryReading(80, BatteryChargeState.NotCharging));

        Assert.Single(harness.Store.Samples);
    }

    [Fact]
    public async Task DrainWaitsForPendingWrites()
    {
        var store = new FakeStore { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using var harness = await Harness.CreateAsync(store, enabled: true, new BatteryReading(80, BatteryChargeState.NotCharging));
        await harness.StartPollingAsync(drain: false);
        await Eventually(() => store.AppendCalls == 1);

        var drain = harness.Recorder.DrainAsync();
        await Task.Delay(50);
        Assert.False(drain.IsCompleted);

        store.Gate.SetResult();
        await drain.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(store.Samples);
    }

    [Fact]
    public async Task AFailingStoreIsRetriedWithTheNextReadingAndLoggedOnce()
    {
        var store = new FakeStore { FailAppends = true };
        await using var harness = await Harness.CreateAsync(
            store,
            enabled: true,
            new BatteryReading(80, BatteryChargeState.NotCharging),
            new BatteryReading(80, BatteryChargeState.NotCharging),
            new BatteryReading(80, BatteryChargeState.NotCharging));
        await harness.StartPollingAsync();

        await harness.ReadAsync();
        Assert.Empty(store.Samples);
        Assert.Equal(1, harness.Log.Warnings);

        store.FailAppends = false;
        await harness.ReadAsync();
        Assert.Single(store.Samples);
    }

    [Fact]
    public async Task OldHistoryIsPrunedOncePerDay()
    {
        await using var harness = await Harness.StartAsync(
            new BatteryReading(80, BatteryChargeState.NotCharging),
            new BatteryReading(79, BatteryChargeState.NotCharging),
            new BatteryReading(78, BatteryChargeState.NotCharging));

        harness.Time.Advance(TimeSpan.FromMinutes(5));
        await harness.ReadAsync();
        Assert.Single(harness.Store.Prunes);
        Assert.Equal(Start - BatteryHistoryRecorder.Retention, harness.Store.Prunes[0]);

        harness.Time.Advance(TimeSpan.FromDays(2));
        await harness.ReadAsync();
        Assert.Equal(2, harness.Store.Prunes.Count);
    }

    [Fact]
    public async Task SampleStoredIsRaisedWithTheDevice()
    {
        var store = new FakeStore();
        await using var harness = await Harness.CreateAsync(store, enabled: true, new BatteryReading(80, BatteryChargeState.NotCharging));
        var ids = new ConcurrentQueue<string>();
        harness.Recorder.SampleStored += (_, e) => ids.Enqueue(e.DeviceId);

        await harness.StartPollingAsync();

        Assert.Equal("one", Assert.Single(ids));
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (condition()) return;
            await Task.Delay(20);
        }

        Assert.True(condition(), "Condition was not reached before the timeout.");
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly PollingCoordinator _polling;

        private Harness(PollingCoordinator polling, FakeStore store, ManualTimeProvider time, BatteryHistoryRecorder recorder, CountingLog log)
        {
            _polling = polling;
            Store = store;
            Time = time;
            Recorder = recorder;
            Log = log;
        }

        public FakeStore Store { get; }

        public ManualTimeProvider Time { get; }

        public BatteryHistoryRecorder Recorder { get; }

        public CountingLog Log { get; }

        public static Task<Harness> StartAsync(params object[] script) => StartAsync(new FakeStore(), enabled: true, script);

        public static Task<Harness> StartAsync(bool enabled, params object[] script) => StartAsync(new FakeStore(), enabled, script);

        public static async Task<Harness> StartAsync(FakeStore store, bool enabled, params object[] script)
        {
            var harness = await CreateAsync(store, enabled, script);
            await harness.StartPollingAsync();
            return harness;
        }

        public static async Task<Harness> CreateAsync(FakeStore store, bool enabled, params object[] script)
        {
            var polling = new PollingCoordinator(new AdapterRegistry(new[] { new ScriptFactory(script) }));
            var time = new ManualTimeProvider(Start);
            var log = new CountingLog();
            var recorder = new BatteryHistoryRecorder(polling, store, time, log);
            recorder.SetEnabled(enabled);
            recorder.Start();
            await Task.CompletedTask;
            return new Harness(polling, store, time, recorder, log);
        }

        /// <summary>Starts polling the device and waits for its first reading to be recorded or skipped.</summary>
        public async Task StartPollingAsync(bool drain = true)
        {
            await _polling.ApplyConfigurationAsync(new ConfigurationSnapshot("devices.json", "", [Device("one")]));
            await Eventually(() => _polling.States.Count == 1 && (_polling.States[0].Percentage is not null || _polling.States[0].Error is not null));
            if (drain)
            {
                await Recorder.DrainAsync();
            }
        }

        /// <summary>One more read of every device, and everything it caused to be stored.</summary>
        public async Task ReadAsync()
        {
            await _polling.RefreshAllAsync();
            await Recorder.DrainAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Recorder.DisposeAsync();
            await _polling.DisposeAsync();
        }

        private static DeviceConfiguration Device(string id) => new()
        {
            Id = id,
            Name = id,
            AdapterId = "test",
            AdapterSettings = JsonDocument.Parse("{}").RootElement,
            PollIntervalSeconds = 3600,
            TimeoutSeconds = 1
        };
    }

    private sealed class ScriptFactory(object[] script) : IBatteryAdapterFactory
    {
        private readonly ConcurrentQueue<object> _script = new(script);

        public string AdapterId => "test";

        public void ValidateSettings(JsonElement settings) { }

        public IBatteryAdapter CreateAdapter(DeviceConfiguration device) => new ScriptAdapter(_script);
    }

    private sealed class ScriptAdapter(ConcurrentQueue<object> script) : IBatteryAdapter
    {
        public Task<BatteryReading> GetBatteryStatus(CancellationToken cancellationToken = default)
        {
            if (!script.TryDequeue(out var next))
            {
                return Task.FromResult(new BatteryReading(50, BatteryChargeState.NotCharging));
            }

            return next is Exception exception
                ? Task.FromException<BatteryReading>(exception)
                : Task.FromResult((BatteryReading)next);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeStore : IBatteryHistoryStore
    {
        public List<BatterySample> Samples { get; } = new();

        public List<DateTimeOffset> Prunes { get; } = new();

        public int AppendCalls;

        public bool HasStoredData => Samples.Count > 0;

        public bool FailAppends { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        public async Task AppendAsync(BatterySample sample, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref AppendCalls);
            if (Gate is not null)
            {
                await Gate.Task;
            }

            if (FailAppends)
            {
                throw new IOException("disk full");
            }

            lock (Samples)
            {
                Samples.Add(sample);
            }
        }

        public Task<BatterySample?> GetLatestAsync(string deviceId, CancellationToken cancellationToken = default)
        {
            lock (Samples)
            {
                return Task.FromResult(Samples
                    .Where(sample => string.Equals(sample.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(sample => sample.RecordedAt)
                    .LastOrDefault());
            }
        }

        public Task<IReadOnlyList<BatterySample>> GetSamplesAsync(string deviceId, DateTimeOffset since, CancellationToken cancellationToken = default)
        {
            lock (Samples)
            {
                return Task.FromResult<IReadOnlyList<BatterySample>>(Samples
                    .Where(sample => string.Equals(sample.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) && sample.RecordedAt >= since)
                    .OrderBy(sample => sample.RecordedAt)
                    .ToArray());
            }
        }

        public Task PruneAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default)
        {
            Prunes.Add(olderThan);
            return Task.CompletedTask;
        }

        public Task DeleteAllAsync(CancellationToken cancellationToken = default)
        {
            lock (Samples)
            {
                Samples.Clear();
            }

            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CountingLog : IBatterioLog
    {
        private int _warnings;

        public int Warnings => Volatile.Read(ref _warnings);

        public void Log(BatterioLogLevel level, string message, Exception? exception = null)
        {
            if (level == BatterioLogLevel.Warning)
            {
                Interlocked.Increment(ref _warnings);
            }
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan elapsed) => _now += elapsed;
    }
}
