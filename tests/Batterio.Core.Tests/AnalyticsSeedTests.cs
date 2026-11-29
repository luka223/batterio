using Batterio.Core.Analytics;

namespace Batterio.Core.Tests;

/// <summary>
/// Writes 30 days of synthetic samples into the real <c>%LocalAppData%\Batterio\analytics.db</c>, so the analytics window can be
/// checked by eye in a real run. Skipped unless <c>BATTERIO_ANALYTICS_SEED</c> is set: <c>1</c> seeds only when no database exists,
/// <c>replace</c> deletes an existing one first. Turn analytics on in Settings afterwards, or the next start removes the file.
/// </summary>
public sealed class AnalyticsSeedTests
{
    private const string DefaultDeviceId = "logitech-mx-master-3s";

    [SeedFact]
    public async Task SeedsThirtyDaysOfSyntheticHistoryThatTheCalculatorReadsBackAsExpected()
    {
        // BATTERIO_ANALYTICS_SEED_DEVICE picks another device; BATTERIO_ANALYTICS_SEED_LEVEL makes today's level match a real one.
        var DeviceId = Environment.GetEnvironmentVariable("BATTERIO_ANALYTICS_SEED_DEVICE") is { Length: > 0 } device
            ? device
            : DefaultDeviceId;
        var todayLevel = int.TryParse(Environment.GetEnvironmentVariable("BATTERIO_ANALYTICS_SEED_LEVEL"), out var level)
            ? Math.Clamp(level, 5, 100)
            : (int?)null;
        // Shift the 12-day cycle so that today falls on the step closest to the requested level.
        var shift = todayLevel is int wanted
            ? (Math.Clamp((int)Math.Round((100 - wanted) / 8d), 0, 11) - 30 % 12 + 12) % 12
            : 0;

        // BATTERIO_ANALYTICS_SEED_GAPS="6,5" leaves out the readings of those days ago, as if the PC was off then.
        var gapsDaysAgo = (Environment.GetEnvironmentVariable("BATTERIO_ANALYTICS_SEED_GAPS") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(int.Parse)
            .ToHashSet();

        var path = new ConfigurationPathProvider().AnalyticsDatabasePath;
        var mode = Environment.GetEnvironmentVariable("BATTERIO_ANALYTICS_SEED");
        await using var store = new SqliteBatteryHistoryStore(path);
        if (mode == "replace")
        {
            await store.DeleteAllAsync();
        }
        else
        {
            Assert.False(File.Exists(path), "An analytics database exists. Use BATTERIO_ANALYTICS_SEED=replace to replace it.");
        }

        // A 12-day cycle that uses 8 points a day, so a full battery lasts 12.5 days: on the last day of a cycle the level
        // reaches 4%, the device is charged to 100% and unplugged at 23:10.
        var zone = TimeZoneInfo.Local;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        DateTimeOffset At(DateOnly day, int hour, int minute)
        {
            var local = day.ToDateTime(new TimeOnly(hour, minute));
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }

        DateOnly? lastChargeDay = null;
        for (var index = 0; index <= 30; index++)
        {
            var day = today.AddDays(index - 30);
            var step = (index + shift) % 12;
            var morning = 100 - 8 * step;
            if (index == 30)
            {
                // Today only has what has already happened.
                await store.AppendAsync(new BatterySample(DeviceId, At(day, 0, 1), todayLevel ?? morning, false));
                continue;
            }

            if (gapsDaysAgo.Contains(30 - index))
            {
                continue;
            }

            await store.AppendAsync(new BatterySample(DeviceId, At(day, 8, 0), morning, false));
            await store.AppendAsync(new BatterySample(DeviceId, At(day, 14, 0), morning - 4, false));
            await store.AppendAsync(new BatterySample(DeviceId, At(day, 20, 0), morning - 8, false));
            if (step == 11)
            {
                await store.AppendAsync(new BatterySample(DeviceId, At(day, 21, 0), 4, true));
                await store.AppendAsync(new BatterySample(DeviceId, At(day, 22, 0), 60, true));
                await store.AppendAsync(new BatterySample(DeviceId, At(day, 23, 0), 100, true));
                await store.AppendAsync(new BatterySample(DeviceId, At(day, 23, 10), 100, false));
                lastChargeDay = day;
            }
        }

        var now = DateTimeOffset.UtcNow;
        var samples = await store.GetSamplesAsync(DeviceId, now.AddDays(-365));
        var report = BatteryAnalyticsCalculator.Calculate(samples, now, zone);

        // About 8 points a day, so a full battery lasts roughly 12 days. The 30-day window can start in the middle of a cycle,
        // which pushes the measured rate up a little.
        Assert.InRange(report.AverageDaysPerFullBattery!.Value, 9, 13);
        Assert.NotNull(lastChargeDay);
        Assert.Equal(At(lastChargeDay!.Value, 23, 10), report.LastCharge!.EndedAt);
        Assert.Equal(100, report.LastCharge.ChargedTo);
        Assert.False(report.LastCharge.IsChargingNow);

        // Nine complete days: those left out have no values, the others have readings, and a day without a charge goes down by 8 points.
        foreach (var day in report.Days.Take(9))
        {
            var isGap = gapsDaysAgo.Contains(today.DayNumber - day.Date.DayNumber);
            Assert.Equal(!isGap, day.HasData);
            if (!isGap && !day.WasCharged)
            {
                Assert.Equal(8, day.FirstPercent - day.LastPercent);
            }
        }

        Assert.True(report.Days[^1].HasData);
    }

    private sealed class SeedFactAttribute : FactAttribute
    {
        public SeedFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BATTERIO_ANALYTICS_SEED")))
                Skip = "Writes synthetic history into the real analytics.db; opt in with BATTERIO_ANALYTICS_SEED=1 (or replace).";
        }
    }
}
