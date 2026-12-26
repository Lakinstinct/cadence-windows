using Cadence.DesignSystem.Notifications;
using Cadence.Platform;

namespace Cadence.UI.Screens.Settings;

/// <summary>
/// What the Settings panes need from the app: the login item as Windows answers it, and the Windows preferences. The panes
/// hold no data access of their own, so a switch here asks the app to read or write the thing rather than reaching for it.
///
/// Every member has a default that answers "not wired": a Settings section drawn without a host - in a capture, or in a
/// window built before the shell is up - still draws, and says the login item is unknown rather than that it is off.
/// </summary>
public sealed class SettingsSurface
{
    /// <summary>Whether Cadence starts at login, or null when Windows did not say.</summary>
    public Func<bool?> LoginItem { get; set; } = () => null;

    /// <summary>Turns the login item on or off. Null means it worked; anything else is the reason it did not.</summary>
    public Func<bool, string?> SetLoginItem { get; set; } = _ => "The login item is not wired in this build.";

    /// <summary>The Windows preferences in force.</summary>
    public Func<WindowsPreferences> Preferences { get; set; } = () => new WindowsPreferences();

    /// <summary>Saves the preferences. Null means it worked; anything else is the reason it did not.</summary>
    public Func<WindowsPreferences, string?> SavePreferences { get; set; } = _ => "The preferences are not wired in this build.";

    /// <summary>
    /// What this machine can do about reminders, asked at startup. Null means the app did not ask, and the Reminders pane says
    /// that rather than implying notifications work.
    /// </summary>
    public Func<NotificationCapability?> NotificationDelivery { get; set; } = () => null;

    /// <summary>Where the update check's own preference lives. Null means this host has no store, so the switch says so rather than pretending.</summary>
    public Func<string?> UpdatePreferencesPath { get; set; } = () => null;

    /// <summary>
    /// Runs one update check, if the preference makes it due. Null means no check can be made here - the capture harness leaves it
    /// null on purpose, so a sheet never reaches the network.
    /// </summary>
    public Func<UpdateFeed.UpdateResult?> CheckForUpdates { get; set; } = () => null;
}
