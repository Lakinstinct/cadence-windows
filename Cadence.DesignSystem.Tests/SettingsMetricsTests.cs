using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Settings;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// The Mac's two Settings widths, read from <c>Settings/SettingsStyle.swift</c> at b720f22: <c>navWidth</c> is
/// <c>CadenceSpace.s40 * 4</c> and <c>bodyMaxWidth</c> is <c>CadenceSpace.s48 * 15</c>. The numbers are pinned so a token
/// change that moves them has to say so here, and the formulas are checked so the numbers cannot drift from the tokens.
/// </summary>
public sealed class SettingsMetricsTests
{
    [Fact]
    public void TheSideListIsThePrototypesFourFortyPointSteps()
    {
        Assert.Equal(160, SettingsMetrics.NavWidth);
        Assert.Equal(CadenceSpace.S40 * 4, SettingsMetrics.NavWidth);
    }

    [Fact]
    public void TheBodyStopsAtFifteenFortyEightPointSteps()
    {
        Assert.Equal(720, SettingsMetrics.BodyMaxWidth);
        Assert.Equal(CadenceSpace.S48 * 15, SettingsMetrics.BodyMaxWidth);
    }

    /// <summary>
    /// The Mac's row height (CadenceSpace.swift:49, <c>settingsRow</c> 44), which the Windows token carries and nothing
    /// asserted: UI-SET-02 asks for 44-high rows and had only the width half proved.
    /// </summary>
    [Fact]
    public void ASettingsRowIsFortyFourPointsHighAsTheMacsIs()
    {
        Assert.Equal(44, CadenceSize.SettingsRow);
        Assert.Equal(CadenceSpace.S40 + CadenceSpace.S4, CadenceSize.SettingsRow);
    }

    [Fact]
    public void TheBodyCapIsWiderThanTheListSoTheTwoColumnsCannotCollide()
    {
        Assert.True(SettingsMetrics.BodyMaxWidth > SettingsMetrics.NavWidth);
    }

    /// <summary>
    /// The switch, which the Mac writes as the prototype's <c>.sw i</c> (SettingsStyle.swift:57-62): 38 by 22, an 18 point knob inset 2. The
    /// numbers are pinned so a token change has to say so, and the formulas are checked so they cannot drift from the tokens.
    /// </summary>
    [Fact]
    public void TheSwitchIsThePrototypesThirtyEightByTwentyTwo()
    {
        Assert.Equal(38, SettingsMetrics.SwitchWidth);
        Assert.Equal(22, SettingsMetrics.SwitchHeight);
        Assert.Equal(CadenceSpace.S40 - CadenceSpace.S2, SettingsMetrics.SwitchWidth);
        Assert.Equal(CadenceSpace.S24 - CadenceSpace.S2, SettingsMetrics.SwitchHeight);
    }

    [Fact]
    public void TheKnobIsTheHeightLessItsInsetAtBothEnds()
    {
        Assert.Equal(2, SettingsMetrics.SwitchInset);
        Assert.Equal(18, SettingsMetrics.SwitchKnob);
        Assert.Equal(SettingsMetrics.SwitchHeight - SettingsMetrics.SwitchInset * 2, SettingsMetrics.SwitchKnob);
        // A knob taller than the track is the mistake this pairing exists to catch.
        Assert.True(SettingsMetrics.SwitchKnob < SettingsMetrics.SwitchHeight);
    }

    [Fact]
    public void ADisabledControlIsDimmedToTheMacsFortyFive()
    {
        Assert.Equal(0.45, SettingsMetrics.DisabledOpacity, 3);
    }
}
