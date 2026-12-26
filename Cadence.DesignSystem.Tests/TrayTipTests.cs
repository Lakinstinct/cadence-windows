using Cadence.DesignSystem.Tray;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// The tooltip's limit, which the tray used to carry in two places at once. Windows' field is 128 characters including the terminator, so the
/// cut is at 120, and a cut must never split a surrogate pair - half an emoji is a replacement character in a tooltip that was meant to be the
/// day's own words.
/// </summary>
public sealed class TrayTipTests
{
    [Fact]
    public void AHeadlineThatFitsIsLeftExactlyAsItIs()
    {
        Assert.Equal("Right in your rhythm.", TrayTip.Cut("Right in your rhythm."));
        Assert.Equal(new string('a', TrayTip.Limit), TrayTip.Cut(new string('a', TrayTip.Limit)));
    }

    [Fact]
    public void AHeadlineThatDoesNotFitIsCutAtTheLimit()
    {
        var long_ = new string('a', TrayTip.Limit + 40);
        var cut = TrayTip.Cut(long_);
        Assert.Equal(TrayTip.Limit, cut.Length);
        Assert.Equal(long_[..TrayTip.Limit], cut);
    }

    [Fact]
    public void NothingToSayIsAnEmptyTooltipRatherThanANull()
    {
        Assert.Equal(string.Empty, TrayTip.Cut(null));
        Assert.Equal(string.Empty, TrayTip.Cut(string.Empty));
    }

    [Fact]
    public void ACutNeverSplitsASurrogatePair()
    {
        // One character short of the limit, then a pair that straddles it: cutting at the limit would keep the high half alone.
        var words = new string('a', TrayTip.Limit - 1) + "\U0001F600" + "tail";
        var cut = TrayTip.Cut(words);
        Assert.Equal(TrayTip.Limit - 1, cut.Length);
        Assert.DoesNotContain(cut, char.IsHighSurrogate);
        Assert.DoesNotContain(cut, char.IsLowSurrogate);
    }

    [Fact]
    public void TheFieldIsWhatTheLimitIsUnder()
    {
        // The reason for the number: NOTIFYICONDATA.szTip is 128 with its terminator, and the tray marshals it as a ByValTStr of 128.
        Assert.True(TrayTip.Limit < 128);
        Assert.True(128 - TrayTip.Limit >= 1);
    }
}
