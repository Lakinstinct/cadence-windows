using Cadence.Contracts;

namespace Cadence.DesignSystem.Settings;

/// <summary>
/// What the General pane knows when it draws (the Mac's <c>SettingsRows.general</c>): the login item as Windows answered it,
/// the four preferences, and the sound level.
/// </summary>
public sealed record GeneralSnapshot(
    bool? OpenAtLogin,
    bool ShowTempo,
    bool ShowStreak,
    bool AgentSound,
    bool Discreet,
    SoundLevel Sounds,
    // F-098: off unless somebody turns it on. It is here rather than in the About pane because it is a setting; the About pane says what
    // the setting costs, and the two have to be drawn together or the network line becomes a lie.
    bool CheckForUpdates = false);

/// <summary>
/// The General pane. It draws a switch only where this build has a surface the setting actually changes - open at login,
/// which is a logon task, the streak, which Today draws, and Tempo, which the panel draws when the core names a pose - and
/// states the rest as facts: what the setting does on the Mac, and that it does not apply here yet. A switch that changed
/// nothing would be worse than a sentence that says so.
/// </summary>
public static class GeneralPane
{
    public static IReadOnlyList<SettingsRow> Rows(GeneralSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return
        [
            new SettingsToggleRow(
                "openAtLogin",
                "Open Cadence at login",
                snapshot.OpenAtLogin is null
                    ? "Windows did not say whether Cadence starts at login."
                    : "Cadence keeps your day running in the background.",
                snapshot.OpenAtLogin ?? false,
                snapshot.OpenAtLogin is not null),
            new SettingsToggleRow(
                "showStreak",
                "Show my streak",
                // The Mac says "Appears only in Insights." (SettingsRows.swift:233) and its Today hero does not read the setting, so
                // there the toggle takes the chapter and nothing else. This build's Today view does read it, so the count goes
                // from Today as well, and the sentence says what this build does. The divergence is the code's, and it is
                // recorded rather than papered over: making Today ignore the setting is a behaviour change of its own.
                "Appears only in Insights. Reminders never mention it.",
                snapshot.ShowStreak,
                true),
            new SettingsToggleRow(
                "showTempo",
                "Show Tempo",
                "The little metronome beside the day. Everything still works without it.",
                snapshot.ShowTempo,
                true),
            new SettingsToggleRow(
                "agentSound",
                "Sound when an agent logs work",
                "The agent's own sound, on top of the level. Off until you ask for it.",
                snapshot.AgentSound,
                true),
            // The Mac's Discreet mode, which this build now honours on Today, the Log, the detail and the mark. The shortcut is
            // in the detail line because a mode you cannot turn on while a call is starting is a mode you will not use.
            new SettingsToggleRow(
                "discreet",
                "Discreet mode",
                "Hides titles and Tempo, for screen sharing. Press Ctrl+Alt+D to turn it on or off.",
                snapshot.Discreet,
                true),
            // F-098's switch. Off is the default and the sentence says what on costs: one request a day, to this app's own release page,
            // and that it installs nothing - because a person reading "check for updates" may reasonably expect an updater.
            new SettingsToggleRow(
                "checkForUpdates",
                "Check for updates",
                "One request a day to this app's own release page. Off unless you turn it on, and it only tells you - nothing is downloaded or installed.",
                snapshot.CheckForUpdates,
                true),
            new SettingsLevelRow(snapshot.Sounds),
            new SettingsHintRow(
                "Sound plays for all six of the Mac's moments: a captured line that is saved, a plan that is committed, the "
                    + "day starting, an agent logging work, the ring closing when the day is sealed, and a streak milestone at "
                    + "5, 10, 20, 50, 100 and 200 workdays, once each."),
            // The Mac's "show the count beside the menu-bar icon" is not ported: the Windows tray draws the mark and nothing else,
            // and a row stating a value that cannot be changed is a dead control pretending to be a setting. The sentence at the
            // foot of the pane says what this build offers instead.
            // At the very foot: a sentence about a setting that does not exist here is a footnote. In the middle of the list it
            // read as a caption for the row above it.
            new SettingsHintRow(
                "The tray shows the day's mark and nothing else: the Mac's option to show the count beside its menu-bar icon is "
                    + "not ported, so no row offers it."),
        ];
    }

    /// <summary>
    /// Whether the panel draws Tempo: the setting is on and the core named a pose. Both, because a day whose pose the core did
    /// not send has nothing to draw, and drawing some other character would be worse than drawing none.
    /// </summary>
    public static bool TempoVisible(bool showTempo, string? pose) => showTempo && !string.IsNullOrWhiteSpace(pose);

    /// <summary>
    /// Whether Today shows a streak. Both have to be true: the person asked for it, and there is a streak to show. The view
    /// asks this rather than deciding it, so the setting is tested where it can be.
    /// </summary>
    /// <summary>
    /// What to say when the login item could not be set. A switch that moved and then snapped back needs a reason beside it.
    /// </summary>
    public static string LoginFailure(string? detail) =>
        string.IsNullOrWhiteSpace(detail)
            ? "Cadence could not change whether it starts at login."
            : $"Cadence could not change whether it starts at login: {detail}";
}
