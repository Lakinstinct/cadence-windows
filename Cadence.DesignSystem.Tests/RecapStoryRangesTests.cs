using Cadence.DesignSystem.Recap;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// The three range captions the story sheet draws and requires (CORE-UI-115). The capture sheet failed on run 51469135324
/// because it required the recap's uppercase name instead of the caption the frame draws, so the two rules that matter are
/// pinned here: each caption names its own range, and none of them is an all-caps name.
/// </summary>
public sealed class RecapStoryRangesTests
{
    [Fact]
    public void EachCaptionNamesItsOwnRange()
    {
        Assert.Contains("October", RecapStoryRanges.Month);
        Assert.Contains("This cycle", RecapStoryRanges.Cycle);
        Assert.Contains("Since your last 1:1", RecapStoryRanges.OneOnOne);
        Assert.Equal(
            new[] { RecapStoryRanges.Month, RecapStoryRanges.Cycle, RecapStoryRanges.OneOnOne },
            RecapStoryRanges.Captions);
    }

    [Fact]
    public void ACaptionIsNotTheRecapsUppercaseName()
    {
        // The uppercase name ("OCTOBER") is the recap's own name on the hub; the story frame draws the sentence-case caption.
        foreach (var caption in RecapStoryRanges.Captions)
        {
            Assert.NotEqual(caption.ToUpperInvariant(), caption);
            Assert.True(char.IsUpper(caption[0]), $"\"{caption}\" does not start a sentence");
        }
    }

    [Fact]
    public void EveryCaptionCarriesTheDatesItCovers()
    {
        // Each range says which days it runs over, because that is the whole difference between the three frames. All three
        // end on the sheet's own day; the month names its month at the front, so only the right-hand day is worded the same.
        foreach (var caption in RecapStoryRanges.Captions)
        {
            Assert.Contains(" to ", caption);
            Assert.EndsWith("30 Oct", caption);
        }
    }
}
