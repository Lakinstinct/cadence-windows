using Cadence.DesignSystem.Today;
using Cadence.DesignSystem.Type;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// The hero's reserved sentence box (UI-TODAY-05). The Mac reserves two lines for the day's sentence so the cards under the
/// hero do not move when a day's sentence is one line instead of two. A single picture cannot show that the height is
/// reserved rather than fitted, so the number is held here: two lines of the sentence role, whatever the words are.
/// </summary>
public sealed class TodaySentenceTests
{
    [Fact]
    public void TheSentenceBoxReservesTwoLines()
    {
        Assert.Equal(2, TodayGeometry.SentenceReservedLines);
        Assert.Equal(2 * CadenceType.Sentence.LineHeight, TodayGeometry.SentenceReservedHeight);
    }

    [Fact]
    public void TheReservationIsTheSentenceRolesOwnLineHeight()
    {
        // 20 is the sentence role's line height today. The assertion that matters is the one above, that the reservation is
        // derived from the role; this one pins the number so a change to either is a change somebody sees.
        Assert.Equal(20, CadenceType.Sentence.LineHeight);
        Assert.Equal(40, TodayGeometry.SentenceReservedHeight);
    }
}
