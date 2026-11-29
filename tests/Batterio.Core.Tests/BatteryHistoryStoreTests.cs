using Batterio.Core.Abstractions;
using Batterio.Core.Analytics;
using Microsoft.Data.Sqlite;

namespace Batterio.Core.Tests;

public sealed class BatteryHistoryStoreTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task NoFileExistsBeforeTheFirstWrite()
    {
        using var fixture = new TempDirectory();
        var path = Path.Combine(fixture.Path, "analytics.db");
        await using var store = new SqliteBatteryHistoryStore(path);

        Assert.Null(await store.GetLatestAsync("mouse"));
        Assert.Empty(await store.GetSamplesAsync("mouse", Start));
        await store.PruneAsync(Start);
        Assert.False(File.Exists(path));

        await store.AppendAsync(new BatterySample("mouse", Start, 80, false));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task CreatesTheSchemaAtVersionOne()
    {
        using var fixture = new TempDirectory();
        var path = Path.Combine(fixture.Path, "analytics.db");
        await using var store = new SqliteBatteryHistoryStore(path);
        await store.AppendAsync(new BatterySample("mouse", Start, 80, false));

        Assert.Equal(1L, Scalar(path, "PRAGMA user_version"));
        Assert.Equal(1L, Scalar(path, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'battery_samples'"));
        Assert.Equal(1L, Scalar(path, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'ix_battery_samples_device_time'"));
        Assert.Equal("wal", Scalar(path, "PRAGMA journal_mode"));
    }

    [Fact]
    public async Task AppendedSamplesReadBackInTimeOrder()
    {
        using var fixture = new TempDirectory();
        await using var store = new SqliteBatteryHistoryStore(Path.Combine(fixture.Path, "analytics.db"));
        await store.AppendAsync(new BatterySample("mouse", Start.AddHours(2), 70, true));
        await store.AppendAsync(new BatterySample("mouse", Start, 80, false));
        await store.AppendAsync(new BatterySample("mouse", Start.AddHours(1), 75, false));
        await store.AppendAsync(new BatterySample("keyboard", Start, 10, false));

        var samples = await store.GetSamplesAsync("mouse", Start);

        Assert.Equal(new[] { 80, 75, 70 }, samples.Select(sample => sample.Percentage));
        Assert.Equal(new[] { false, false, true }, samples.Select(sample => sample.IsCharging));
        Assert.Equal(Start, samples[0].RecordedAt);
        Assert.Equal(70, (await store.GetLatestAsync("mouse"))!.Percentage);
        Assert.Single(await store.GetSamplesAsync("mouse", Start.AddHours(2)));
    }

    [Fact]
    public async Task DeviceIdsMatchCaseInsensitively()
    {
        using var fixture = new TempDirectory();
        await using var store = new SqliteBatteryHistoryStore(Path.Combine(fixture.Path, "analytics.db"));
        await store.AppendAsync(new BatterySample("Logitech-MX", Start, 80, false));
        await store.AppendAsync(new BatterySample("logitech-mx", Start.AddMinutes(1), 79, false));

        Assert.Equal(2, (await store.GetSamplesAsync("LOGITECH-mx", Start)).Count);
        Assert.Equal(79, (await store.GetLatestAsync("LOGITECH-MX"))!.Percentage);
    }

    [Fact]
    public async Task PruningRemovesOnlyOldSamples()
    {
        using var fixture = new TempDirectory();
        await using var store = new SqliteBatteryHistoryStore(Path.Combine(fixture.Path, "analytics.db"));
        await store.AppendAsync(new BatterySample("mouse", Start, 80, false));
        await store.AppendAsync(new BatterySample("mouse", Start.AddDays(2), 60, false));
        await store.AppendAsync(new BatterySample("mouse", Start.AddDays(4), 40, false));

        await store.PruneAsync(Start.AddDays(2));

        Assert.Equal(new[] { 60, 40 }, (await store.GetSamplesAsync("mouse", Start)).Select(sample => sample.Percentage));
    }

    [Fact]
    public async Task DeleteAllRemovesEveryFileAndALaterAppendStartsOver()
    {
        using var fixture = new TempDirectory();
        var path = Path.Combine(fixture.Path, "analytics.db");
        await using var store = new SqliteBatteryHistoryStore(path);
        await store.AppendAsync(new BatterySample("mouse", Start, 80, false));
        Assert.True(File.Exists(path));

        await store.DeleteAllAsync();

        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + "-wal"));
        Assert.False(File.Exists(path + "-shm"));
        Assert.Null(await store.GetLatestAsync("mouse"));
        Assert.False(File.Exists(path));

        await store.AppendAsync(new BatterySample("mouse", Start, 50, false));
        var only = Assert.Single(await store.GetSamplesAsync("mouse", Start.AddDays(-1)));
        Assert.Equal(50, only.Percentage);
    }

    [Fact]
    public async Task DeleteAllWithNothingStoredIsHarmless()
    {
        using var fixture = new TempDirectory();
        await using var store = new SqliteBatteryHistoryStore(Path.Combine(fixture.Path, "analytics.db"));

        await store.DeleteAllAsync();
        await store.DeleteAllAsync();
    }

    [Fact]
    public async Task ADamagedFileIsReplacedAndAWarningIsLogged()
    {
        using var fixture = new TempDirectory();
        var path = Path.Combine(fixture.Path, "analytics.db");
        var garbage = new byte[8192];
        new Random(7).NextBytes(garbage);
        await File.WriteAllBytesAsync(path, garbage);
        var log = new RecordingLog();
        await using var store = new SqliteBatteryHistoryStore(path, log);

        await store.AppendAsync(new BatterySample("mouse", Start, 80, false));

        Assert.Single(await store.GetSamplesAsync("mouse", Start.AddDays(-1)));
        Assert.Contains(log.Entries, entry => entry.Level == BatterioLogLevel.Warning);
    }

    [Fact]
    public async Task ADatabaseFromANewerBuildIsUsedAsItIs()
    {
        using var fixture = new TempDirectory();
        var path = Path.Combine(fixture.Path, "analytics.db");
        await using (var first = new SqliteBatteryHistoryStore(path))
        {
            await first.AppendAsync(new BatterySample("mouse", Start, 80, false));
        }

        Execute(path, "PRAGMA user_version = 7; ALTER TABLE battery_samples ADD COLUMN note TEXT NOT NULL DEFAULT '';");

        await using var store = new SqliteBatteryHistoryStore(path);
        await store.AppendAsync(new BatterySample("mouse", Start.AddMinutes(5), 79, false));

        Assert.Equal(2, (await store.GetSamplesAsync("mouse", Start)).Count);
        Assert.Equal(7L, Scalar(path, "PRAGMA user_version"));
    }

    [Fact]
    public async Task AnUnusableLocationMakesTheStoreUnavailableWithoutThrowing()
    {
        using var fixture = new TempDirectory();
        // A directory where the file should be.
        var path = Path.Combine(fixture.Path, "analytics.db");
        Directory.CreateDirectory(path);
        var log = new RecordingLog();
        await using var store = new SqliteBatteryHistoryStore(path, log);

        await store.AppendAsync(new BatterySample("mouse", Start, 80, false));

        Assert.Empty(await store.GetSamplesAsync("mouse", Start.AddDays(-1)));
        Assert.Contains(log.Entries, entry => entry.Level == BatterioLogLevel.Warning);
    }

    private static object? Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class RecordingLog : IBatterioLog
    {
        public List<(BatterioLogLevel Level, string Message)> Entries { get; } = new();

        public void Log(BatterioLogLevel level, string message, Exception? exception = null) => Entries.Add((level, message));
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
