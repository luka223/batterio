namespace Batterio.Core.Analytics;

/// <summary>
/// Turns the samples of one device into the numbers the analytics window shows. It is pure: the time and the time zone are
/// passed in.
/// </summary>
/// <remarks>
/// <para><b>Local days.</b> A sample belongs to the local day of <c>TimeZoneInfo.ConvertTime(recordedAt, zone)</c>.</para>
/// <para>
/// <b>Daily loss.</b> Samples are walked in time order. A <i>discharge segment</i> starts at the first non-charging sample
/// after a charging sample, or after an <i>unobserved charge</i>: a rise of <see cref="UnobservedChargeJump"/> points or more
/// between two consecutive non-charging samples (charged on another PC or while asleep, or the SteelSeries Omni battery swap).
/// Within a segment a running floor holds the lowest level seen. A sample below the floor adds the difference to its own local
/// day and lowers the floor. Smaller rises are ignored: voltage-derived levels bounce by a point or two, so summing every drop
/// would count 50, 51, 50 as one point used where the floor counts none. A drop seen after a gap, such as an overnight
/// shutdown, belongs to the day it was seen.
/// </para>
/// <para>
/// <b>Chart.</b> The last <see cref="ChartDays"/> local days including today. A day without samples has no value; a day with
/// samples but no drop has 0. A day is marked as charged when it had a charging sample or an unobserved charge.
/// </para>
/// <para>
/// <b>Charges.</b> An observed charge is a run of consecutive charging samples. It ended at the first non-charging sample after
/// the run (or at the last charging sample when there is none). It charged to the highest level in the run, including the
/// sample that follows within two hours, which catches Keychron's <c>Charging 99</c> then <c>NotCharging 100</c>. An unobserved
/// charge ended at, and charged to the level of, the sample after the jump. The latest charge is the last charge. A charge is
/// "now" when the newest sample is charging and less than <see cref="ChargingNowWindow"/> old.
/// </para>
/// <para>
/// <b>Average battery life.</b> Days per 100%: <c>100 / (total loss / counted days)</c> over the last
/// <see cref="AverageWindowDays"/> complete local days (today excluded). A day counts when it has data, has at least one
/// non-charging sample, and is not the device's first recorded day (a partial day). Days with no data are not zero-use days,
/// and days spent entirely on a charger (a mouse on its cable, a docked headset) are not either. With fewer than
/// <see cref="MinimumCountedDays"/> counted days or less than <see cref="MinimumTotalLoss"/> points lost in total, the result
/// is null: integer percentages are too coarse for a meaningful figure.
/// </para>
/// </remarks>
public static class BatteryAnalyticsCalculator
{
    public const int ChartDays = 10;
    public const int AverageWindowDays = 30;
    public const int MinimumCountedDays = 3;
    public const int MinimumTotalLoss = 5;
    public const int UnobservedChargeJump = 10;

    public static readonly TimeSpan ChargingNowWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan FollowingSampleWindow = TimeSpan.FromHours(2);

    public static BatteryAnalyticsReport Calculate(IReadOnlyList<BatterySample> samples, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(zone);

        var ordered = samples.Count < 2 || IsOrdered(samples)
            ? samples
            : samples.OrderBy(sample => sample.RecordedAt).ToArray();

        var days = new Dictionary<DateOnly, DayAccumulator>();
        var charges = new List<ChargeInfo>();
        BatterySample? previous = null;
        int? floor = null;
        var index = 0;
        while (index < ordered.Count)
        {
            var sample = ordered[index];
            var day = GetDay(days, sample.RecordedAt, zone);
            day.HasSamples = true;

            if (sample.IsCharging)
            {
                // The run of charging samples that starts here.
                var last = index;
                var highest = sample.Percentage;
                while (last + 1 < ordered.Count && ordered[last + 1].IsCharging)
                {
                    last++;
                    var inRun = ordered[last];
                    highest = Math.Max(highest, inRun.Percentage);
                    GetDay(days, inRun.RecordedAt, zone).HasSamples = true;
                    GetDay(days, inRun.RecordedAt, zone).WasCharged = true;
                }

                day.WasCharged = true;
                var lastCharging = ordered[last];
                var following = last + 1 < ordered.Count ? ordered[last + 1] : null;
                var endedAt = following?.RecordedAt ?? lastCharging.RecordedAt;
                if (following is not null && following.RecordedAt - lastCharging.RecordedAt <= FollowingSampleWindow)
                {
                    highest = Math.Max(highest, following.Percentage);
                }

                var isLatestRun = following is null;
                charges.Add(new ChargeInfo(
                    endedAt,
                    highest,
                    isLatestRun && now - lastCharging.RecordedAt < ChargingNowWindow));
                floor = null;
                previous = lastCharging;
                index = last + 1;
                continue;
            }

            day.HasNonCharging = true;
            if (previous is { IsCharging: false } && sample.Percentage - previous.Percentage >= UnobservedChargeJump)
            {
                day.WasCharged = true;
                charges.Add(new ChargeInfo(sample.RecordedAt, sample.Percentage, IsChargingNow: false));
                floor = null;
            }

            if (floor is null)
            {
                floor = sample.Percentage;
            }
            else if (sample.Percentage < floor)
            {
                day.Loss += floor.Value - sample.Percentage;
                floor = sample.Percentage;
            }

            previous = sample;
            index++;
        }

        var today = DayOf(now, zone);
        var chart = new List<DailyUsage>(ChartDays);
        for (var offset = ChartDays - 1; offset >= 0; offset--)
        {
            var date = today.AddDays(-offset);
            chart.Add(days.TryGetValue(date, out var day) && day.HasSamples
                ? new DailyUsage(date, day.Loss, day.WasCharged)
                : new DailyUsage(date, null, WasCharged: false));
        }

        var lastCharge = charges.Count == 0 ? null : charges.MaxBy(charge => charge.EndedAt);
        var (average, counted) = CalculateAverage(days, ordered.Count == 0 ? null : DayOf(ordered[0].RecordedAt, zone), today);
        return new BatteryAnalyticsReport(chart, lastCharge, average, counted, ordered.Count);
    }

    private static (double? Average, int CountedDays) CalculateAverage(
        Dictionary<DateOnly, DayAccumulator> days,
        DateOnly? firstDay,
        DateOnly today)
    {
        var counted = 0;
        var totalLoss = 0;
        for (var offset = 1; offset <= AverageWindowDays; offset++)
        {
            var date = today.AddDays(-offset);
            if (date == firstDay ||
                !days.TryGetValue(date, out var day) ||
                !day.HasSamples ||
                !day.HasNonCharging)
            {
                continue;
            }

            counted++;
            totalLoss += day.Loss;
        }

        if (counted < MinimumCountedDays || totalLoss < MinimumTotalLoss)
        {
            return (null, counted);
        }

        return (100d / ((double)totalLoss / counted), counted);
    }

    private static bool IsOrdered(IReadOnlyList<BatterySample> samples)
    {
        for (var i = 1; i < samples.Count; i++)
        {
            if (samples[i].RecordedAt < samples[i - 1].RecordedAt)
            {
                return false;
            }
        }

        return true;
    }

    private static DayAccumulator GetDay(Dictionary<DateOnly, DayAccumulator> days, DateTimeOffset at, TimeZoneInfo zone)
    {
        var date = DayOf(at, zone);
        if (!days.TryGetValue(date, out var day))
        {
            days[date] = day = new DayAccumulator();
        }

        return day;
    }

    private static DateOnly DayOf(DateTimeOffset at, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    private sealed class DayAccumulator
    {
        public bool HasSamples;
        public bool HasNonCharging;
        public bool WasCharged;
        public int Loss;
    }
}
