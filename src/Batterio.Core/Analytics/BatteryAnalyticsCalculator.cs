namespace Batterio.Core.Analytics;

/// <summary>
/// Turns the samples of one device into the numbers the analytics window shows. It is pure: the time and the time zone are
/// passed in.
/// </summary>
/// <remarks>
/// <para><b>Local days.</b> A sample belongs to the local day of <c>TimeZoneInfo.ConvertTime(recordedAt, zone)</c>.</para>
/// <para>
/// <b>Chart.</b> The last <see cref="ChartDays"/> local days including today. Each day shows its first and its last reading
/// (charging readings included). A day without readings, such as one the PC was off, has no values. A day is marked as charged
/// when it had a charging reading or an unseen charge. Each day also sums what it discharged and charged between its own readings,
/// over every plug-in of the day: 30 charged to 100, down to 95, charged to 100, down to 97 is 8 discharged and 75 charged. A
/// rise counts as charged when either reading is charging or it is an unseen charge; any other rise is a bounce and is ignored,
/// and a drop counts only below the lowest level since the day began or since its latest charge. The change between the last
/// reading of one day and the first of the next belongs to neither day.
/// </para>
/// <para>
/// <b>Charges.</b> An observed charge is a run of consecutive charging readings. It charged to the highest level in the run,
/// including the reading that follows within <see cref="FollowingSampleWindow"/>, which catches Keychron's <c>Charging 99</c> then
/// <c>NotCharging 100</c>. It ended at that following reading, or at the last charging reading when the next reading comes later
/// or not at all: charging at shutdown and 100% two days later says nothing about when the charge ended. An <i>unseen
/// charge</i> is a rise between two consecutive non-charging readings of <see cref="UnobservedChargeJump"/> points or more, or of
/// <see cref="UnobservedChargeJumpAfterGap"/> points or more when the readings are <see cref="LongGap"/> or more apart (a battery does
/// not climb while discharging, and over a long gap a small rise is a top-up elsewhere, not noise). It ended at, and charged to the
/// level of, the reading after the rise. The latest charge is the last charge. A charge is "now" when the newest reading is charging
/// and less than <see cref="ChargingNowWindow"/> old.
/// </para>
/// <para>
/// <b>Average battery life.</b> Batterio only sees a device while it runs, but the battery drains whether or not it does (the device
/// may be used on another PC). So the average is a rate over elapsed time, not over days with data. Within the last
/// <see cref="AverageWindowDays"/> days, readings are grouped into <i>discharge segments</i>: a segment ends at a charging reading or
/// an unseen charge, and starts again at the next non-charging reading. A segment lost <c>start level - lowest level</c> points over
/// the time from its first to its last reading, however many days without readings lie between them. Monday 100% then Saturday 70%
/// is 30 points over five days. The lowest level is a running floor, so a bounce of a point or two (voltage-based levels do that) is
/// not counted as use: 50, 51, 50 is no loss. When the first charging reading is below the floor (the device was plugged in after
/// draining while the PC was off), the segment runs down to that reading: Monday 80% then Friday charging at 30% is 50 points over
/// four days. Otherwise time before a charge that was not seen, and time while charging, is left out of both the loss and the
/// time, since what happened there is not known. The result is <c>100 / (total loss / total days)</c>. It is null
/// ("not enough data") with less than <see cref="MinimumMeasuredDays"/> days measured or <see cref="MinimumTotalLoss"/> points lost,
/// because integer percentages are too coarse for a meaningful figure.
/// </para>
/// </remarks>
public static class BatteryAnalyticsCalculator
{
    public const int ChartDays = 10;
    public const int AverageWindowDays = 30;
    public const int MinimumMeasuredDays = 3;
    public const int MinimumTotalLoss = 5;
    public const int UnobservedChargeJump = 10;
    public const int UnobservedChargeJumpAfterGap = 3;

    public static readonly TimeSpan LongGap = TimeSpan.FromHours(6);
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
        for (var index = 0; index < ordered.Count; index++)
        {
            var sample = ordered[index];
            var day = GetDay(days, sample.RecordedAt, zone);
            var previous = index > 0 ? ordered[index - 1] : null;
            var unseenCharge = !sample.IsCharging && previous is { IsCharging: false } && IsUnobservedCharge(previous, sample);

            if (day.First is null)
            {
                day.First = sample.Percentage;
                day.Floor = sample.Percentage;
            }
            else
            {
                // Readings are in time order, so a day that already has a reading also has the previous one.
                day.Add(previous!, sample, unseenCharge);
            }

            day.Last = sample.Percentage;

            if (sample.IsCharging)
            {
                day.WasCharged = true;
                if (previous is not { IsCharging: true })
                {
                    charges.Add(ObservedCharge(ordered, index, now));
                }
            }
            else if (unseenCharge)
            {
                day.WasCharged = true;
                charges.Add(new ChargeInfo(sample.RecordedAt, sample.Percentage, IsChargingNow: false));
            }
        }

        var today = DayOf(now, zone);
        var chart = new List<DailyUsage>(ChartDays);
        for (var offset = ChartDays - 1; offset >= 0; offset--)
        {
            var date = today.AddDays(-offset);
            chart.Add(days.TryGetValue(date, out var day)
                ? new DailyUsage(date, day.First, day.Last, day.WasCharged, day.Discharged, day.Charged)
                : new DailyUsage(date, null, null, WasCharged: false));
        }

        var lastCharge = charges.Count == 0 ? null : charges.MaxBy(charge => charge.EndedAt);
        var (average, measuredDays) = CalculateAverage(ordered, now);
        return new BatteryAnalyticsReport(chart, lastCharge, average, measuredDays, ordered.Count);
    }

    /// <summary>The charge made of the run of charging readings that starts at <paramref name="start"/>.</summary>
    private static ChargeInfo ObservedCharge(IReadOnlyList<BatterySample> ordered, int start, DateTimeOffset now)
    {
        var last = start;
        var highest = ordered[start].Percentage;
        while (last + 1 < ordered.Count && ordered[last + 1].IsCharging)
        {
            last++;
            highest = Math.Max(highest, ordered[last].Percentage);
        }

        var lastCharging = ordered[last];
        var following = last + 1 < ordered.Count ? ordered[last + 1] : null;
        var endedAt = lastCharging.RecordedAt;
        if (following is not null && following.RecordedAt - lastCharging.RecordedAt <= FollowingSampleWindow)
        {
            // Close enough to belong to the charge. A later reading (say, after the PC was off for days) does not tell when
            // the charge ended, so the charge then ends when it was last seen charging.
            highest = Math.Max(highest, following.Percentage);
            endedAt = following.RecordedAt;
        }

        var isLatestRun = following is null;
        return new ChargeInfo(endedAt, highest, isLatestRun && now - lastCharging.RecordedAt < ChargingNowWindow);
    }

    /// <summary>A battery does not climb while it discharges: a rise between two non-charging readings means it was charged unseen.</summary>
    private static bool IsUnobservedCharge(BatterySample previous, BatterySample current)
    {
        var rise = current.Percentage - previous.Percentage;
        return rise >= UnobservedChargeJump ||
               (rise >= UnobservedChargeJumpAfterGap && current.RecordedAt - previous.RecordedAt >= LongGap);
    }

    private static (double? Average, double MeasuredDays) CalculateAverage(IReadOnlyList<BatterySample> ordered, DateTimeOffset now)
    {
        var windowStart = now - TimeSpan.FromDays(AverageWindowDays);
        var totalLoss = 0;
        var totalTime = TimeSpan.Zero;
        BatterySample? segmentStart = null;
        var floor = 0;
        var segmentEnd = default(DateTimeOffset);
        BatterySample? previous = null;

        void CloseSegment()
        {
            if (segmentStart is not null)
            {
                totalLoss += segmentStart.Percentage - floor;
                totalTime += segmentEnd - segmentStart.RecordedAt;
                segmentStart = null;
            }
        }

        foreach (var sample in ordered)
        {
            if (sample.RecordedAt < windowStart)
            {
                continue;
            }

            if (sample.IsCharging)
            {
                // The first charging reading after a gap can be below the floor: the battery drained while the PC was off and
                // was then plugged in. It was at or below that level when charging started, so the drop down to it is use. The
                // time up to it includes some charging, which only makes the estimate longer, never shorter.
                if (segmentStart is not null && sample.Percentage < floor)
                {
                    floor = sample.Percentage;
                    segmentEnd = sample.RecordedAt;
                }

                CloseSegment();
            }
            else
            {
                if (previous is { IsCharging: false } && IsUnobservedCharge(previous, sample))
                {
                    CloseSegment();
                }

                if (segmentStart is null)
                {
                    segmentStart = sample;
                    floor = sample.Percentage;
                }
                else
                {
                    floor = Math.Min(floor, sample.Percentage);
                }

                segmentEnd = sample.RecordedAt;
            }

            previous = sample;
        }

        CloseSegment();

        var measuredDays = totalTime.TotalDays;
        if (measuredDays < MinimumMeasuredDays || totalLoss < MinimumTotalLoss)
        {
            return (null, measuredDays);
        }

        return (100d * measuredDays / totalLoss, measuredDays);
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
        public int? First;
        public int? Last;
        public bool WasCharged;
        public int Discharged;
        public int Charged;

        /// <summary>The lowest level since the day's first reading or its latest charge.</summary>
        public int Floor;

        /// <summary>Adds the change from one reading of the day to the next.</summary>
        public void Add(BatterySample previous, BatterySample current, bool unseenCharge)
        {
            var change = current.Percentage - previous.Percentage;
            if (change > 0 && (current.IsCharging || previous.IsCharging || unseenCharge))
            {
                Charged += change;
                Floor = current.Percentage;
            }
            else if (current.Percentage < Floor)
            {
                Discharged += Floor - current.Percentage;
                Floor = current.Percentage;
            }
        }
    }
}
