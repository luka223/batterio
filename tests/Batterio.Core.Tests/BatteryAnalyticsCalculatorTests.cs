using Batterio.Core.Analytics;

namespace Batterio.Core.Tests;

public sealed class BatteryAnalyticsCalculatorTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Central Europe Standard Time");

    // Midday on 20 November 2026, local time.
    private static readonly DateTimeOffset Now = Local(2026, 11, 20, 12, 0);

    [Fact]
    public void ThereAreAlwaysTenDaysEndingToday()
    {
        var report = BatteryAnalyticsCalculator.Calculate([], Now, Zone);

        Assert.Equal(10, report.Days.Count);
        Assert.Equal(new DateOnly(2026, 11, 11), report.Days[0].Date);
        Assert.Equal(new DateOnly(2026, 11, 20), report.Days[^1].Date);
        Assert.All(report.Days, day =>
        {
            Assert.Null(day.PercentUsed);
            Assert.False(day.WasCharged);
        });
        Assert.Null(report.LastCharge);
        Assert.Null(report.AverageDaysPerFullBattery);
        Assert.False(report.HasSamples);
    }

    [Fact]
    public void SteadyDrainGivesTheDailyLossAndTheAverageBatteryLife()
    {
        // 3 points a day from 1 to 19 November, then a sample today.
        var samples = new List<BatterySample>();
        for (var day = 1; day <= 19; day++)
        {
            samples.Add(S(day, 8, 0, 100 - 3 * (day - 1)));
            samples.Add(S(day, 20, 0, 100 - 3 * day));
        }

        samples.Add(S(20, 8, 0, 43));

        var report = BatteryAnalyticsCalculator.Calculate(samples, Now, Zone);

        Assert.All(report.Days.Take(9), day => Assert.Equal(3, day.PercentUsed));
        Assert.Equal(0, report.Days[^1].PercentUsed);
        // Today is partial and 1 November is the first day: 18 complete days count.
        Assert.Equal(18, report.CountedDays);
        Assert.Equal(100d / 3, report.AverageDaysPerFullBattery!.Value, precision: 6);
        Assert.Null(report.LastCharge);
    }

    [Fact]
    public void JitterIsNotCountedAsUse()
    {
        var report = BatteryAnalyticsCalculator.Calculate(
            [S(19, 8, 0, 50), S(19, 9, 0, 51), S(19, 10, 0, 50), S(19, 11, 0, 51), S(19, 12, 0, 50)], Now, Zone);

        Assert.Equal(0, DayOf(report, 19).PercentUsed);

        report = BatteryAnalyticsCalculator.Calculate(
            [S(19, 8, 0, 50), S(19, 9, 0, 51), S(19, 10, 0, 50), S(19, 11, 0, 49)], Now, Zone);
        Assert.Equal(1, DayOf(report, 19).PercentUsed);
    }

    [Fact]
    public void ADropAfterAnOvernightGapBelongsToTheDayItWasSeen()
    {
        var report = BatteryAnalyticsCalculator.Calculate([S(18, 22, 0, 60), S(19, 8, 0, 55)], Now, Zone);

        Assert.Equal(0, DayOf(report, 18).PercentUsed);
        Assert.Equal(5, DayOf(report, 19).PercentUsed);
    }

    [Fact]
    public void AChargeInTheMiddleOfADaySplitsTheDay()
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
        Assert.Equal(30, day.PercentUsed);
        Assert.True(day.WasCharged);
        Assert.Equal(Local(2026, 11, 19, 13, 0), report.LastCharge!.EndedAt);
        Assert.Equal(90, report.LastCharge.ChargedTo);
        Assert.False(report.LastCharge.IsChargingNow);
    }

    [Fact]
    public void ARiseOfTenPointsIsAnUnseenChargeButASmallRiseIsNot()
    {
        var jump = BatteryAnalyticsCalculator.Calculate([S(19, 8, 0, 50), S(19, 18, 0, 60), S(19, 19, 0, 55)], Now, Zone);

        Assert.True(DayOf(jump, 19).WasCharged);
        Assert.Equal(5, DayOf(jump, 19).PercentUsed);
        Assert.Equal(Local(2026, 11, 19, 18, 0), jump.LastCharge!.EndedAt);
        Assert.Equal(60, jump.LastCharge.ChargedTo);
        Assert.False(jump.LastCharge.IsChargingNow);

        var small = BatteryAnalyticsCalculator.Calculate([S(19, 8, 0, 50), S(19, 18, 0, 53), S(19, 19, 0, 52)], Now, Zone);

        Assert.False(DayOf(small, 19).WasCharged);
        Assert.Equal(0, DayOf(small, 19).PercentUsed);
        Assert.Null(small.LastCharge);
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
        Assert.Equal(Local(2026, 11, 19, 12, 0), report.LastCharge.EndedAt);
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
    public void ADaySpentChargingIsNotCountedInTheAverage()
    {
        var samples = new List<BatterySample>();
        for (var day = 1; day <= 9; day++)
        {
            samples.Add(S(day, 8, 0, 100 - 3 * (day - 1)));
            samples.Add(S(day, 20, 0, 100 - 3 * day));
        }

        samples.Add(S(10, 8, 0, 73, charging: true));
        samples.Add(S(10, 20, 0, 73, charging: true));
        var report = BatteryAnalyticsCalculator.Calculate(samples, Local(2026, 11, 11, 12, 0), Zone);

        Assert.Equal(8, report.CountedDays);
        Assert.Equal(100d / 3, report.AverageDaysPerFullBattery!.Value, precision: 6);
        Assert.Equal(0, DayOf(report, 10).PercentUsed);
        Assert.True(DayOf(report, 10).WasCharged);
    }

    [Fact]
    public void TooLittleDataGivesNoAverage()
    {
        var twoDays = new List<BatterySample>();
        for (var day = 1; day <= 3; day++)
        {
            twoDays.Add(S(day, 8, 0, 100 - 10 * (day - 1)));
            twoDays.Add(S(day, 20, 0, 100 - 10 * day));
        }

        var report = BatteryAnalyticsCalculator.Calculate(twoDays, Local(2026, 11, 4, 12, 0), Zone);
        Assert.Equal(2, report.CountedDays);
        Assert.Null(report.AverageDaysPerFullBattery);

        // Enough days, but only a point lost per day for four days: under 5 points counted in total.
        var tiny = new List<BatterySample>();
        for (var day = 1; day <= 6; day++)
        {
            var morning = 100 - Math.Min(day - 1, 4);
            tiny.Add(S(day, 8, 0, morning));
            tiny.Add(S(day, 20, 0, 100 - Math.Min(day, 4)));
        }

        var few = BatteryAnalyticsCalculator.Calculate(tiny, Local(2026, 11, 7, 12, 0), Zone);
        Assert.True(few.CountedDays >= BatteryAnalyticsCalculator.MinimumCountedDays);
        Assert.Null(few.AverageDaysPerFullBattery);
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

        Assert.Equal(10, report.Days.Single(day => day.Date == new DateOnly(2026, 10, 25)).PercentUsed);
        Assert.Equal(1, report.Days.Single(day => day.Date == new DateOnly(2026, 10, 26)).PercentUsed);
        Assert.Null(report.Days.Single(day => day.Date == new DateOnly(2026, 10, 27)).PercentUsed);
    }

    [Fact]
    public void DaysWithoutSamplesShowNoDataWhileDaysWithoutADropShowZero()
    {
        var report = BatteryAnalyticsCalculator.Calculate([S(15, 8, 0, 50), S(15, 9, 0, 50), S(17, 8, 0, 50)], Now, Zone);

        Assert.Equal(0, DayOf(report, 15).PercentUsed);
        Assert.Null(DayOf(report, 16).PercentUsed);
        Assert.Equal(0, DayOf(report, 17).PercentUsed);
        Assert.Equal(3, report.SampleCount);
    }

    [Fact]
    public void UnsortedSamplesAreHandledInTimeOrder()
    {
        var report = BatteryAnalyticsCalculator.Calculate([S(19, 12, 0, 40), S(19, 8, 0, 50), S(19, 10, 0, 45)], Now, Zone);

        Assert.Equal(10, DayOf(report, 19).PercentUsed);
    }

    private static DailyUsage DayOf(BatteryAnalyticsReport report, int dayOfNovember) =>
        report.Days.Single(day => day.Date == new DateOnly(2026, 11, dayOfNovember));

    private static BatterySample S(int dayOfNovember, int hour, int minute, int percentage, bool charging = false) =>
        new("d", Local(2026, 11, dayOfNovember, hour, minute), percentage, charging);

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute)
    {
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }
}
