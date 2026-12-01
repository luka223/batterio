using Batterio.Core.Analytics;

namespace Batterio.Core.Tests;

public sealed class BatteryAnalyticsCalculatorTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Central Europe Standard Time");

    // Midday on 20 November 2026, local time.
    private static readonly DateTimeOffset Now = Local(2026, 11, 20, 12, 0);

    // --- chart: the first and the last reading of each day ---

    [Fact]
    public void ThereAreAlwaysTenDaysEndingToday()
    {
        var report = BatteryAnalyticsCalculator.Calculate([], Now, Zone);

        Assert.Equal(10, report.Days.Count);
        Assert.Equal(new DateOnly(2026, 11, 11), report.Days[0].Date);
        Assert.Equal(new DateOnly(2026, 11, 20), report.Days[^1].Date);
        Assert.All(report.Days, day =>
        {
            Assert.False(day.HasData);
            Assert.Null(day.FirstPercent);
            Assert.Null(day.LastPercent);
            Assert.False(day.WasCharged);
        });
        Assert.Null(report.LastCharge);
        Assert.Null(report.AverageDaysPerFullBattery);
        Assert.False(report.HasSamples);
    }

    [Fact]
    public void ADayShowsItsFirstAndItsLastReading()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(19, 8, 0, 100), S(19, 12, 0, 97), S(19, 18, 0, 95)], Now, Zone);

        var day = DayOf(report, 19);
        Assert.Equal(100, day.FirstPercent);
        Assert.Equal(95, day.LastPercent);
        Assert.False(day.WasCharged);
    }

    [Fact]
    public void ChargingReadingsCountAsReadings()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(19, 8, 0, 40), S(19, 10, 0, 60, charging: true), S(19, 12, 0, 90, charging: true)], Now, Zone);

        var day = DayOf(report, 19);
        Assert.Equal(40, day.FirstPercent);
        Assert.Equal(90, day.LastPercent);
        Assert.True(day.WasCharged);
    }

    [Fact]
    public void ADayAddsUpWhatItDischargedAndWhatItCharged()
    {
        // 30, charged to 100, down to 94.
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(19, 8, 0, 30),
            S(19, 9, 0, 60, charging: true),
            S(19, 10, 0, 100, charging: true),
            S(19, 11, 0, 100),
            S(19, 18, 0, 94)
        ], Now, Zone);

        var day = DayOf(report, 19);
        Assert.Equal(30, day.FirstPercent);
        Assert.Equal(94, day.LastPercent);
        Assert.Equal(6, day.Discharged);
        Assert.Equal(70, day.Charged);
    }

    [Fact]
    public void ADayCanDischargeMoreThanItEndedBelowItsCharge()
    {
        // 30, charged to 100, down to 50.
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(19, 8, 0, 30), S(19, 10, 0, 100, charging: true), S(19, 11, 0, 100), S(19, 20, 0, 50)], Now, Zone);

        var day = DayOf(report, 19);
        Assert.Equal(50, day.Discharged);
        Assert.Equal(70, day.Charged);
    }

    [Fact]
    public void EveryPlugInOfADayIsAddedUp()
    {
        // 30 to 100, down to 95, up to 100, down to 97.
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(19, 8, 0, 30),
            S(19, 10, 0, 100, charging: true),
            S(19, 11, 0, 100),
            S(19, 13, 0, 95),
            S(19, 13, 30, 100, charging: true),
            S(19, 14, 0, 100),
            S(19, 20, 0, 97)
        ], Now, Zone);

        var day = DayOf(report, 19);
        Assert.Equal(8, day.Discharged);
        Assert.Equal(75, day.Charged);
    }

    [Fact]
    public void ABounceIsNeitherDischargedNorCharged()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(19, 8, 0, 50), S(19, 9, 0, 51), S(19, 10, 0, 50), S(19, 11, 0, 48)], Now, Zone);

        var day = DayOf(report, 19);
        Assert.Equal(2, day.Discharged);
        Assert.Equal(0, day.Charged);
    }

    [Fact]
    public void AnUnseenChargeWithinADayCountsAsCharged()
    {
        var report = BatteryAnalyticsCalculator.Calculate([S(19, 8, 0, 40), S(19, 9, 0, 80), S(19, 18, 0, 75)], Now, Zone);

        var day = DayOf(report, 19);
        Assert.Equal(5, day.Discharged);
        Assert.Equal(40, day.Charged);
    }

    [Fact]
    public void TheChangeBetweenTwoDaysBelongsToNeither()
    {
        // 80 at the end of the 17th, the PC off on the 18th, then charging from 20 on the 19th.
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(17, 8, 0, 90), S(17, 20, 0, 80), S(19, 8, 0, 20, charging: true), S(19, 10, 0, 60, charging: true)], Now, Zone);

        Assert.Equal(10, DayOf(report, 17).Discharged);
        Assert.Equal(0, DayOf(report, 19).Discharged);
        Assert.Equal(40, DayOf(report, 19).Charged);
    }

    [Fact]
    public void DaysTheComputerWasOffHaveNoValues()
    {
        // Monday 100%, the PC off Tuesday to Friday, Saturday 70%.
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(14, 8, 0, 100), S(14, 20, 0, 95), S(19, 8, 0, 76), S(19, 20, 0, 70)], Now, Zone);

        Assert.Equal((100, 95), (DayOf(report, 14).FirstPercent, DayOf(report, 14).LastPercent));
        foreach (var offDay in new[] { 15, 16, 17, 18 })
        {
            Assert.False(DayOf(report, offDay).HasData);
        }

        Assert.Equal((76, 70), (DayOf(report, 19).FirstPercent, DayOf(report, 19).LastPercent));
        Assert.Equal(4, report.SampleCount);
    }

    [Fact]
    public void ADayWithTheDaylightSavingChangeIsOneLocalDay()
    {
        // Clocks went back on 25 October 2026: that local day lasted 25 hours.
        var now = Local(2026, 10, 27, 12, 0);
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            new BatterySample("d", Local(2026, 10, 25, 0, 30), 80, false),
            new BatterySample("d", Local(2026, 10, 25, 23, 30), 70, false),
            new BatterySample("d", Local(2026, 10, 26, 8, 0), 69, false)
        ], now, Zone);

        var changeDay = report.Days.Single(day => day.Date == new DateOnly(2026, 10, 25));
        Assert.Equal((80, 70), (changeDay.FirstPercent, changeDay.LastPercent));
        var next = report.Days.Single(day => day.Date == new DateOnly(2026, 10, 26));
        Assert.Equal((69, 69), (next.FirstPercent, next.LastPercent));
        Assert.False(report.Days.Single(day => day.Date == new DateOnly(2026, 10, 27)).HasData);
    }

    [Fact]
    public void UnsortedSamplesAreHandledInTimeOrder()
    {
        var report = BatteryAnalyticsCalculator.Calculate([S(19, 12, 0, 40), S(19, 8, 0, 50), S(19, 10, 0, 45)], Now, Zone);

        Assert.Equal((50, 40), (DayOf(report, 19).FirstPercent, DayOf(report, 19).LastPercent));
    }

    // --- average battery life: a rate over elapsed time, gaps included ---

    [Fact]
    public void SteadyDrainGivesTheAverageBatteryLife()
    {
        // One reading a day at 08:00, 3 points less each day, 1 to 19 November.
        var samples = Enumerable.Range(1, 19).Select(day => S(day, 8, 0, 100 - 3 * (day - 1))).ToList();

        var report = BatteryAnalyticsCalculator.Calculate(samples, Now, Zone);

        Assert.Equal(18, report.MeasuredDays, precision: 6);
        Assert.Equal(100d / 3, report.AverageDaysPerFullBattery!.Value, precision: 6);
    }

    [Fact]
    public void DaysWithoutReadingsStillCountAsTimeTheBatteryDrained()
    {
        // 30 points between Monday 08:00 and Saturday 20:00 (5.5 days), with the PC off in between.
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(14, 8, 0, 100), S(14, 20, 0, 95), S(19, 8, 0, 76), S(19, 20, 0, 70)], Now, Zone);

        Assert.Equal(5.5, report.MeasuredDays, precision: 6);
        Assert.Equal(100 * 5.5 / 30, report.AverageDaysPerFullBattery!.Value, precision: 6);
    }

    [Fact]
    public void JitterIsNotCountedAsUse()
    {
        // 2 points a day, but the level bounces up by a point after every drop: 100, 98, 99, 96, 97, 94.
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(1, 8, 0, 100), S(2, 8, 0, 98), S(3, 8, 0, 99), S(4, 8, 0, 96), S(5, 8, 0, 97), S(6, 8, 0, 94)], Now, Zone);

        // The running floor counts 6 points over 5 days; summing every drop would count 8.
        Assert.Equal(100 * 5d / 6, report.AverageDaysPerFullBattery!.Value, precision: 6);
    }

    [Fact]
    public void AChargeEndsASegmentAndTheChargingTimeIsLeftOut()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(1, 8, 0, 100),
            S(3, 8, 0, 80),
            S(3, 9, 0, 80, charging: true),
            S(3, 12, 0, 100, charging: true),
            S(3, 12, 10, 100),
            S(5, 12, 10, 90)
        ], Now, Zone);

        // 20 points in 2 days, then 10 points in 2 days.
        Assert.Equal(4, report.MeasuredDays, precision: 6);
        Assert.Equal(100 * 4d / 30, report.AverageDaysPerFullBattery!.Value, precision: 6);
    }

    [Fact]
    public void AChargingReadingAfterAGapCountsTheDropDownToIt()
    {
        // Monday 08:00 at 80%, the PC off until Friday 08:00, when the device is plugged in and first seen charging at 30%.
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(16, 8, 0, 80),
            S(20, 8, 0, 30, charging: true),
            S(20, 10, 0, 100, charging: true)
        ], Now, Zone);

        Assert.Equal(4, report.MeasuredDays, precision: 6);
        Assert.Equal(100 * 4d / 50, report.AverageDaysPerFullBattery!.Value, precision: 6);
    }

    [Fact]
    public void AChargingReadingAboveTheFloorAddsNoTime()
    {
        // Charged to 90% somewhere before it was first seen: how low it got is not known, so the gap is left out.
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(10, 8, 0, 100),
            S(14, 8, 0, 80),
            S(18, 8, 0, 90, charging: true)
        ], Now, Zone);

        Assert.Equal(4, report.MeasuredDays, precision: 6);
        Assert.Equal(100 * 4d / 20, report.AverageDaysPerFullBattery!.Value, precision: 6);
    }

    [Fact]
    public void AnUnseenChargeEndsASegmentAndTheTimeBeforeItIsLeftOut()
    {
        // 100 to 70 over 3 days; then 85 appears (charged on another PC), which is a rise of 15 points; then 85 to 70 over 3 days.
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(1, 8, 0, 100), S(4, 8, 0, 70), S(4, 20, 0, 85), S(7, 20, 0, 70)], Now, Zone);

        Assert.Equal(6, report.MeasuredDays, precision: 6);
        Assert.Equal(100 * 6d / 45, report.AverageDaysPerFullBattery!.Value, precision: 6);
        Assert.Equal(Local(2026, 11, 4, 20, 0), report.LastCharge!.EndedAt);
        Assert.Equal(85, report.LastCharge.ChargedTo);
    }

    [Fact]
    public void ASmallRiseAfterALongGapIsAChargeButNotAfterAShortOne()
    {
        var afterGap = BatteryAnalyticsCalculator.Calculate([S(18, 8, 0, 50), S(19, 8, 0, 54)], Now, Zone);
        Assert.True(DayOf(afterGap, 19).WasCharged);
        Assert.Equal(54, afterGap.LastCharge!.ChargedTo);

        var shortGap = BatteryAnalyticsCalculator.Calculate([S(19, 8, 0, 50), S(19, 8, 30, 53)], Now, Zone);
        Assert.False(DayOf(shortGap, 19).WasCharged);
        Assert.Null(shortGap.LastCharge);

        var smallerRise = BatteryAnalyticsCalculator.Calculate([S(18, 8, 0, 50), S(19, 8, 0, 52)], Now, Zone);
        Assert.False(DayOf(smallerRise, 19).WasCharged);
    }

    [Fact]
    public void ARiseOfTenPointsIsAnUnseenChargeEvenWithinAShortGap()
    {
        var report = BatteryAnalyticsCalculator.Calculate([S(19, 8, 0, 50), S(19, 9, 0, 60)], Now, Zone);

        Assert.True(DayOf(report, 19).WasCharged);
        Assert.Equal(Local(2026, 11, 19, 9, 0), report.LastCharge!.EndedAt);
        Assert.Equal(60, report.LastCharge.ChargedTo);
    }

    [Fact]
    public void ReadingsOlderThanThirtyDaysAreNotUsed()
    {
        var old = Local(2026, 10, 1, 8, 0);
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            new BatterySample("d", old, 100, false),
            new BatterySample("d", old.AddDays(10), 50, false),
            S(19, 8, 0, 50),
            S(19, 9, 0, 50)
        ], Now, Zone);

        Assert.Null(report.AverageDaysPerFullBattery);
    }

    [Fact]
    public void TooLittleDataGivesNoAverage()
    {
        // Under three days measured.
        var shortTime = BatteryAnalyticsCalculator.Calculate([S(18, 8, 0, 100), S(19, 20, 0, 80)], Now, Zone);
        Assert.Null(shortTime.AverageDaysPerFullBattery);

        // Enough time, but only 4 points lost.
        var tiny = BatteryAnalyticsCalculator.Calculate([S(10, 8, 0, 100), S(14, 8, 0, 96)], Now, Zone);
        Assert.True(tiny.MeasuredDays >= BatteryAnalyticsCalculator.MinimumMeasuredDays);
        Assert.Null(tiny.AverageDaysPerFullBattery);
    }

    [Fact]
    public void ADeviceThatOnlyChargedHasNoAverage()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(10, 8, 0, 73, charging: true), S(14, 20, 0, 73, charging: true)], Now, Zone);

        Assert.Equal(0, report.MeasuredDays);
        Assert.Null(report.AverageDaysPerFullBattery);
    }

    [Fact]
    public void AVeryLongBatteryLifeIsReportedBeyondThirtyDays()
    {
        // About 2 points a day: a full battery lasts around 50 days.
        var samples = Enumerable.Range(0, 20).Select(day => S(1 + day, 8, 0, 100 - 2 * day)).ToList();

        var report = BatteryAnalyticsCalculator.Calculate(samples, Now, Zone);

        Assert.Equal(50, report.AverageDaysPerFullBattery!.Value, precision: 6);
    }

    // --- charges ---

    [Fact]
    public void AChargeInTheMiddleOfADayIsMarkedAndFound()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(19, 8, 0, 80),
            S(19, 10, 0, 60),
            S(19, 11, 0, 60, charging: true),
            S(19, 12, 0, 90, charging: true),
            S(19, 13, 0, 90),
            S(19, 18, 0, 80)
        ], Now, Zone);

        var day = DayOf(report, 19);
        Assert.True(day.WasCharged);
        Assert.Equal((80, 80), (day.FirstPercent, day.LastPercent));
        Assert.Equal(Local(2026, 11, 19, 13, 0), report.LastCharge!.EndedAt);
        Assert.Equal(90, report.LastCharge.ChargedTo);
        Assert.False(report.LastCharge.IsChargingNow);
    }

    [Fact]
    public void AKeychronChargeThatEndsWithTheFullByteChargedToOneHundred()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(19, 8, 0, 40),
            S(19, 9, 0, 98, charging: true),
            S(19, 9, 5, 99, charging: true),
            S(19, 9, 10, 100)
        ], Now, Zone);

        Assert.Equal(100, report.LastCharge!.ChargedTo);
        Assert.Equal(Local(2026, 11, 19, 9, 10), report.LastCharge.EndedAt);
    }

    [Fact]
    public void ADockedHeadsetThatStaysChargingAtOneHundredIsOneCharge()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(19, 8, 0, 30),
            S(19, 9, 0, 60, charging: true),
            S(19, 10, 0, 100, charging: true),
            S(19, 14, 0, 100, charging: true),
            S(19, 16, 0, 100, charging: true)
        ], Now, Zone);

        Assert.Equal(100, report.LastCharge!.ChargedTo);
        Assert.Equal(Local(2026, 11, 19, 16, 0), report.LastCharge.EndedAt);
        Assert.False(report.LastCharge.IsChargingNow);
    }

    [Fact]
    public void AFollowingSampleMoreThanTwoHoursLaterDoesNotRaiseTheChargedToLevel()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(19, 8, 0, 60, charging: true), S(19, 9, 0, 80, charging: true), S(19, 12, 0, 85)], Now, Zone);

        Assert.Equal(80, report.LastCharge!.ChargedTo);
        Assert.Equal(Local(2026, 11, 19, 9, 0), report.LastCharge.EndedAt);
    }

    [Fact]
    public void AChargeSeenBeforeThePcWasOffForDaysEndsWhenLastSeenCharging()
    {
        // Charging 40 -> 70 on the 16th, PC off for two days, 100 not charging on the 19th.
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(16, 18, 0, 40, charging: true),
            S(16, 20, 0, 70, charging: true),
            S(19, 8, 0, 100),
            S(19, 18, 0, 90)
        ], Now, Zone);

        Assert.Equal(Local(2026, 11, 16, 20, 0), report.LastCharge!.EndedAt);
        Assert.Equal(70, report.LastCharge.ChargedTo);
        Assert.False(report.LastCharge.IsChargingNow);

        var chargeDay = DayOf(report, 16);
        Assert.True(chargeDay.WasCharged);
        Assert.Equal(30, chargeDay.Charged);
        Assert.Null(DayOf(report, 17).FirstPercent);
        Assert.Null(DayOf(report, 18).FirstPercent);

        // The rise across the gap belongs to neither day, and the days off are not measured.
        var dayBack = DayOf(report, 19);
        Assert.False(dayBack.WasCharged);
        Assert.Equal((0, 10), (dayBack.Charged, dayBack.Discharged));
        Assert.Equal(10 / 24d, report.MeasuredDays, precision: 6);
    }

    [Fact]
    public void TheLatestOfSeveralChargesIsReported()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
        [
            S(17, 8, 0, 20, charging: true), S(17, 9, 0, 70, charging: true), S(17, 9, 30, 70),
            S(18, 8, 0, 30, charging: true), S(18, 9, 0, 95, charging: true), S(18, 9, 30, 95)
        ], Now, Zone);

        Assert.Equal(95, report.LastCharge!.ChargedTo);
        Assert.Equal(Local(2026, 11, 18, 9, 30), report.LastCharge.EndedAt);
    }

    [Fact]
    public void ChargingIsNowOnlyWhenTheNewestSampleIsFresh()
    {
        var fresh = BatteryAnalyticsCalculator.Calculate(
            [S(20, 11, 0, 20, charging: true), S(20, 11, 50, 40, charging: true)], Now, Zone);
        Assert.True(fresh.LastCharge!.IsChargingNow);
        Assert.Equal(40, fresh.LastCharge.ChargedTo);

        var stale = BatteryAnalyticsCalculator.Calculate(
            [S(20, 8, 0, 20, charging: true), S(20, 9, 0, 40, charging: true)], Now, Zone);
        Assert.False(stale.LastCharge!.IsChargingNow);
    }

    [Fact]
    public void ADeviceThatWasNeverChargedHasNoLastCharge()
    {
        var report = BatteryAnalyticsCalculator.Calculate([S(18, 8, 0, 90), S(19, 8, 0, 85)], Now, Zone);

        Assert.Null(report.LastCharge);
        Assert.All(report.Days, day => Assert.False(day.WasCharged));
    }

    private static DailyUsage DayOf(BatteryAnalyticsReport report, int dayOfNovember) =>
        report.Days.SingleOrDefault(day => day.Date == new DateOnly(2026, 11, dayOfNovember))
        ?? new DailyUsage(new DateOnly(2026, 11, dayOfNovember), null, null, false);

    private static BatterySample S(int dayOfNovember, int hour, int minute, int percentage, bool charging = false) =>
        new("d", Local(2026, 11, dayOfNovember, hour, minute), percentage, charging);

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute)
    {
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }
}
