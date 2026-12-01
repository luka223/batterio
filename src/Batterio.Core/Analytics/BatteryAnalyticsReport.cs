namespace Batterio.Core.Analytics;

/// <summary>
/// The first and the last reading recorded on one local day. Both are null when nothing was recorded that day, for example
/// because the PC was off.
/// </summary>
/// <param name="Discharged">Points lost between the day's readings, summed over every discharge of the day.</param>
/// <param name="Charged">Points gained between the day's readings, summed over every charge of the day.</param>
public sealed record DailyUsage(
    DateOnly Date,
    int? FirstPercent,
    int? LastPercent,
    bool WasCharged,
    int Discharged = 0,
    int Charged = 0)
{
    public bool HasData => FirstPercent is not null && LastPercent is not null;
}

/// <summary>The latest charge of a device. <see cref="EndedAt"/> is the last moment it was seen charging (or the reading right after it, within two hours), or when an unseen charge was noticed.</summary>
public sealed record ChargeInfo(DateTimeOffset EndedAt, int ChargedTo, bool IsChargingNow);

/// <param name="Days">Exactly <see cref="BatteryAnalyticsCalculator.ChartDays"/> local days, oldest first, ending with today.</param>
/// <param name="LastCharge">The latest charge, or null when none was recorded.</param>
/// <param name="AverageDaysPerFullBattery">How many days a full battery lasts, or null when there is not enough data.</param>
/// <param name="MeasuredDays">How many days of discharge the average is based on, gaps between readings included.</param>
/// <param name="SampleCount">How many samples the report was calculated from.</param>
public sealed record BatteryAnalyticsReport(
    IReadOnlyList<DailyUsage> Days,
    ChargeInfo? LastCharge,
    double? AverageDaysPerFullBattery,
    double MeasuredDays,
    int SampleCount = 0)
{
    public bool HasSamples => SampleCount > 0;

    /// <summary>A report with no data, with the last <see cref="BatteryAnalyticsCalculator.ChartDays"/> days of the zone empty.</summary>
    public static BatteryAnalyticsReport Empty(DateTimeOffset now, TimeZoneInfo zone) =>
        BatteryAnalyticsCalculator.Calculate([], now, zone);
}
