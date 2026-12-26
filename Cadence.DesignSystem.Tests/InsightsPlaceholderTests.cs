using Cadence.DesignSystem.Insights;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// When Insights shows its placeholder (CORE-UI-151): after a hundred milliseconds, and only while the read that asked for it
/// is still the one out. The second half is the one learned the hard way - a fast read drew the page and had a skeleton thrown
/// over it, where it stayed.
/// </summary>
public sealed class InsightsPlaceholderTests
{
    [Fact]
    public void TheThresholdIsAHundredMilliseconds()
    {
        Assert.Equal(100, InsightsPlaceholder.ThresholdMilliseconds);
    }

    [Fact]
    public void APlaceholderStandsOnlyWhileItsOwnReadIsStillOut()
    {
        // Read 3 is the newest and has not answered: the placeholder is right.
        Assert.True(InsightsPlaceholder.Stands(readToken: 3, currentRead: 3, settledRead: 2));
    }

    [Fact]
    public void AFastReadNeverShowsIt()
    {
        // The read answered before the timer fired: nothing to cover.
        Assert.False(InsightsPlaceholder.Stands(readToken: 3, currentRead: 3, settledRead: 3));
    }

    [Fact]
    public void ASupersededReadNeverShowsIt()
    {
        // The person changed the range, so read 4 is the one out and read 3's placeholder would cover the wrong page.
        Assert.False(InsightsPlaceholder.Stands(readToken: 3, currentRead: 4, settledRead: 2));
    }
}
