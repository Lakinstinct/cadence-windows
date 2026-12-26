using Cadence.Contracts;
using Cadence.DesignSystem.Settings;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// The General pane, pinned against the Mac's <c>SettingsRows.general</c> with one deliberate difference: a setting this
/// build has no surface for is stated as a fact rather than drawn as a switch that would change nothing.
/// </summary>
public sealed class GeneralPaneTests
{
    private static GeneralSnapshot Snapshot(
        bool? openAtLogin = true,
        bool showTempo = true,
        bool showStreak = true,
        bool agentSound = false,
        bool discreet = false) =>
        new(openAtLogin, showTempo, showStreak, agentSound, discreet, SoundLevel.Subtle);

    [Fact]
    public void OpenAtLoginIsASwitchThatReadsTheLoginItem()
    {
        var row = Assert.IsType<SettingsToggleRow>(GeneralPane.Rows(Snapshot(openAtLogin: true))[0]);
        Assert.Equal("Open Cadence at login", row.Title);
        Assert.True(row.IsOn);
        Assert.True(row.Enabled);
        Assert.Equal("Cadence keeps your day running in the background.", row.Detail);
    }

    [Fact]
    public void ALoginItemWindowsCouldNotAnswerIsOffAndSaysWhy()
    {
        var row = Assert.IsType<SettingsToggleRow>(GeneralPane.Rows(Snapshot(openAtLogin: null))[0]);
        Assert.False(row.IsOn);
        Assert.False(row.Enabled);
        Assert.Equal("Windows did not say whether Cadence starts at login.", row.Detail);
    }

    [Fact]
    public void TheStreakIsASwitchThatFollowsThePreference()
    {
        var off = Assert.IsType<SettingsToggleRow>(GeneralPane.Rows(Snapshot(showStreak: false))[1]);
        Assert.Equal("Show my streak", off.Title);
        Assert.False(off.IsOn);
        Assert.True(off.Enabled);
    }

    [Fact]
    public void TheSettingsWithNoSurfaceHereAreSentencesRatherThanDeadSwitches()
    {
        var rows = GeneralPane.Rows(Snapshot());

        // Two hints, and no row carrying the keys of the settings that have no surface here.
        //
        // This expectation changed twice, each time deliberately and for the same reason: a sentence became a switch when the
        // build grew something the setting changes. On 22 December it was the agent sound, once the panel played the cue. On
        // 23 December it was discreet mode, once Today, the Log, the detail and the mark honoured it - the pane said "this build
        // has no discreet mode yet", which stopped being true, so the sentence is gone and the switch is here.
        Assert.Equal(2, rows.Count(row => row is SettingsHintRow));
        // The sound level is a row of choices now, not a sentence about the Mac's.
        var level = Assert.IsType<SettingsLevelRow>(rows.Single(row => row is SettingsLevelRow));
        Assert.Equal(Snapshot().Sounds, level.Selected);
        Assert.Contains(rows, row => row is SettingsToggleRow toggle && toggle.Key == "agentSound" && toggle.Enabled);
        Assert.Contains(rows, row => row is SettingsHintRow hint && hint.Text.StartsWith("Sound plays for all six of the Mac's moments", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row is SettingsHintRow hint && hint.Text.StartsWith("Discreet mode is a Mac setting", StringComparison.Ordinal));

        // The sentences about what this build does not offer sit at the foot of the pane, after the rows they explain.
        var list = rows.ToList();
        var levelRow = list.FindIndex(row => row is SettingsLevelRow);
        var tray = list.FindIndex(row => row is SettingsHintRow hint && hint.Text.StartsWith("The tray shows the day's mark", StringComparison.Ordinal));
        Assert.True(tray > levelRow, $"the tray's sentence is at {tray}, the level row at {levelRow}");
        Assert.True(list[^1] is SettingsHintRow, "the pane ends with a sentence, not a control");
    }

    [Fact]
    public void DiscreetModeIsASwitchNowThatTheSurfacesHonourIt()
    {
        var on = Assert.IsType<SettingsToggleRow>(GeneralPane.Rows(Snapshot(discreet: true)).Single(row => row is SettingsToggleRow toggle && toggle.Key == "discreet"));
        Assert.Equal("Discreet mode", on.Title);
        Assert.True(on.IsOn);
        Assert.True(on.Enabled);
        // The shortcut is in the detail line: a mode you cannot turn on while a call is starting is a mode nobody uses.
        Assert.Contains("Ctrl+Alt+D", on.Detail, StringComparison.Ordinal);

        var off = Assert.IsType<SettingsToggleRow>(GeneralPane.Rows(Snapshot(discreet: false)).Single(row => row is SettingsToggleRow toggle && toggle.Key == "discreet"));
        Assert.False(off.IsOn);
    }

    [Fact]
    public void ShowTempoIsASwitchNowThatThePanelDrawsTheCharacter()
    {
        var off = Assert.IsType<SettingsToggleRow>(GeneralPane.Rows(Snapshot(showTempo: false))[2]);
        Assert.Equal("showTempo", off.Key);
        Assert.Equal("Show Tempo", off.Title);
        Assert.False(off.IsOn);
        Assert.True(off.Enabled);
    }

    [Fact]
    public void TempoDrawsOnlyWhenItWasAskedForAndTheCoreNamedAPose()
    {
        Assert.True(GeneralPane.TempoVisible(showTempo: true, "sleep"));
        Assert.False(GeneralPane.TempoVisible(showTempo: false, "sleep"));
        Assert.False(GeneralPane.TempoVisible(showTempo: true, ""));
        Assert.False(GeneralPane.TempoVisible(showTempo: true, null));
    }

    [Fact]
    public void TheTrayIconIsASentenceRatherThanARowThatCannotChange()
    {
        // Changed deliberately on 23 December: the pane carried a value row reading "Tray icon - Icon only". It looked like a
        // setting and was not one - the Windows tray draws the mark and nothing else, and no control could change it. A row that
        // states a fixed value is a dead control, so the row is gone and a sentence says what this build offers.
        var rows = GeneralPane.Rows(Snapshot());
        Assert.DoesNotContain(rows, row => row is SettingsValueRow value && value.Key == "trayIcon");
        Assert.Contains(rows, row => row is SettingsHintRow hint && hint.Text.Contains("tray shows the day's mark"));
    }

    [Fact]
    public void ALoginItemThatCouldNotBeSetIsSaidOutLoud()
    {
        Assert.Equal(
            "Cadence could not change whether it starts at login: schtasks exited 1: access denied",
            GeneralPane.LoginFailure("schtasks exited 1: access denied"));
        Assert.Equal("Cadence could not change whether it starts at login.", GeneralPane.LoginFailure(null));
    }
}

/// <summary>F-098's switch lives with the other settings, is off unless somebody turns it on, and says what on costs.</summary>
public sealed class GeneralPaneUpdateTests
{
    private static IReadOnlyList<SettingsRow> Rows(bool on) =>
        GeneralPane.Rows(new GeneralSnapshot(true, true, true, false, false, SoundLevel.Subtle, CheckForUpdates: on));

    [Fact]
    public void TheSwitchIsInThePaneAndOffByDefault()
    {
        var off = Assert.IsType<SettingsToggleRow>(Rows(false).Single(row => row is SettingsToggleRow toggle && toggle.Key == "checkForUpdates"));
        Assert.Equal("Check for updates", off.Title);
        Assert.False(off.IsOn);
        Assert.True(off.Enabled);
        Assert.Contains("One request a day", off.Detail);
        // The sentence has to say it installs nothing: a person reading "check for updates" may expect an updater.
        Assert.Contains("nothing is downloaded or installed", off.Detail);

        var on = Assert.IsType<SettingsToggleRow>(Rows(true).Single(row => row is SettingsToggleRow toggle && toggle.Key == "checkForUpdates"));
        Assert.True(on.IsOn);
    }
}
