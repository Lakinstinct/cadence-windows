using Cadence.Contracts;
using Cadence.DesignSystem.Today;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// The Mac's week card values (TodayInput.swift:497-500): "You sealed 3 of 4 workdays", the unknown mark when there is no
/// week to count, and the two words beside the numeral. Each case is one the core can actually send.
/// </summary>
public sealed class TodayWeekCardTests
{
    private static WeekSealsDto Week(int sealedDays, int workdays, int sealedCount = -1) =>
        new(Enumerable.Range(1, sealedDays).Select(i => new DateOnly(2026, 10, 30).AddDays(-i)).ToArray(),
            new DateOnly(2026, 10, 26), workdays, sealedCount);

    [Fact]
    public void ADayOffReadsTheSealedWorkdaysOutOfTheWorkdaysTheWeekHasHad()
    {
        // The day-off sheet's own week: three sealed, four workdays, because the day off is not one of them.
        var week = Week(3, 4, 3);

        Assert.Equal("3", TodayWeekCard.Number(week));
        Assert.Equal("of 4 workdays", TodayWeekCard.Unit(week));
        Assert.Equal("You sealed", TodayWeekCard.Sentence);
        Assert.Equal("Days off are never counted against you", TodayWeekCard.Comparison);
    }

    [Fact]
    public void AWeekWithNoWorkdayYetDrawsTheUnknownMarkRatherThanAZero()
    {
        // Monday morning, before the day has asked anything of anyone: the Mac draws its unknown mark, not "0 of 0 workdays".
        var week = Week(0, 0, 0);

        Assert.True(TodayWeekCard.IsUnknown(week));
        Assert.Equal("-", TodayWeekCard.Number(week));
        Assert.Equal(string.Empty, TodayWeekCard.Unit(week));
    }

    [Fact]
    public void AWeekTheCoreDidNotSendDrawsTheUnknownMark()
    {
        Assert.True(TodayWeekCard.IsUnknown(null));
        Assert.Equal("-", TodayWeekCard.Number(null));
        Assert.Equal(string.Empty, TodayWeekCard.Unit(null));
    }

    [Fact]
    public void AWeekOfOneWorkdaySaysWorkdayNotWorkdays()
    {
        var week = Week(1, 1, 1);

        Assert.Equal("1", TodayWeekCard.Number(week));
        Assert.Equal("of 1 workday", TodayWeekCard.Unit(week));
    }

    [Fact]
    public void ASenderFromBeforeTheCountsFallsBackToTheSealedDates()
    {
        // SealedCount is -1 on a sender that predates the counts, so the dates it does send answer for it.
        var week = Week(3, 5);

        Assert.Equal("3", TodayWeekCard.Number(week));
        Assert.Equal("of 5 workdays", TodayWeekCard.Unit(week));
    }

    [Fact]
    public void TheCountWinsOverTheDatesWhenBothAreSent()
    {
        // A sealed day off is in the dates but not in the count, which is the Mac's own rule: days off never count.
        var week = Week(4, 5, 3);

        Assert.Equal("3", TodayWeekCard.Number(week));
    }
}
