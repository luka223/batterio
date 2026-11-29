namespace Batterio.Core.Analytics;

/// <summary>Battery use of one local day. <see cref="PercentUsed"/> is null when nothing was recorded on that day.</summary>
public sealed record DailyUsage(DateOnly Date, int? PercentUsed, bool WasCharged);

/// <summary>The latest charge of a device. <see cref="EndedAt"/> is the last moment it was seen charging, or when an unseen charge was noticed.</summary>
public sealed record ChargeInfo(DateTimeOffset EndedAt, int ChargedTo, bool IsChargingNow);

/// <param name="Days">Exactly <see cref="BatteryAnalyticsCalculator.ChartDays"/> local days, oldest first, ending with today.</param>
/// <param name="LastCharge">The latest charge, or null when none was recorded.</param>
/// <param name="AverageDaysPerFullBattery">How many days a full battery lasts, or null when there is not enough data.</param>
/// <param name="CountedDays">How many days the average is based on.</param>
/// <param name="SampleCount">How many samples the report was calculated from.</param>
public sealed record BatteryAnalyticsReport(
    IReadOnlyList<DailyUsage> Days,
    ChargeInfo? LastCharge,
    double? AverageDaysPerFullBattery,
    int CountedDays,
    int SampleCount = 0)
{
    public bool HasSamples => SampleCount > 0;

    /// <summary>A report with no data, with the last <see cref="BatteryAnalyticsCalculator.ChartDays"/> days of the zone empty.</summary>
    public static BatteryAnalyticsReport Empty(DateTimeOffset now, TimeZoneInfo zone) =>
        BatteryAnalyticsCalculator.Calculate([], now, zone);
}
