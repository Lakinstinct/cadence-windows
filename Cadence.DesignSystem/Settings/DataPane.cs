using System.Globalization;
using Cadence.Contracts;

namespace Cadence.DesignSystem.Settings;

/// <summary>
/// The things the Data pane offers. The Mac offers three (<c>SettingsRows.data</c>); this build adds the two F-064 asks for,
/// an export of everything the store holds and a deletion of all of it, because the row is a requirement and the Mac has no
/// such action to copy. The Mac's own sentence about quitting and uninstalling is kept as it is, in its words.
/// </summary>
public enum DataAction
{
    BackUpNow,
    ShowFolder,
    Restore,
    ExportData,
    DeleteAll,
}

/// <summary>
/// The Data pane (the Mac's <c>SettingsRows.data</c>): where the log is, how big it is, when the last backup was, and the
/// three things a person can do about it. Restoring is not one of the things this build can do - the core refuses it and
/// says why - so the pane never offers to restore anything, only to show where the backups are.
/// </summary>
public static class DataPane
{
    /// <summary>
    /// How many backups are kept: the core's own <c>Backups.dailyKept</c> and <c>Backups.weeklyKept</c>. They are stated
    /// here because the bridge does not send them, and they are compile-time constants on the core's side.
    /// </summary>
    public const int DailyKept = 14;

    /// <inheritdoc cref="DailyKept"/>
    public const int WeeklyKept = 8;

    public const string Hint = "Quitting never deletes anything, and uninstalling leaves your data in place.";

    /// <summary>The whole pane. A store that could not be read says so rather than showing an empty folder.</summary>
    public static IReadOnlyList<SettingsRow> Rows(StoreFactsDto? store, DateOnly today, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        return
        [
            new SettingsValueRow("folder", "Your log", null, store?.FolderDisplay is { Length: > 0 } folder ? folder : "-"),
            new SettingsValueRow("size", "Size", null, Size(store?.Bytes, culture)),
            new SettingsValueRow("backup", "Latest backup", null, Latest(store?.Backups, today, culture)),
            new SettingsButtonRow([.. Actions.Select(Label)]),
            new SettingsHintRow(Hint),
        ];
    }

    /// <summary>The buttons, in the order the pane offers them.</summary>
    public static IReadOnlyList<DataAction> Actions { get; } =
        [DataAction.BackUpNow, DataAction.ShowFolder, DataAction.Restore, DataAction.ExportData, DataAction.DeleteAll];

    /// <summary>A button's words. "Show folder" is this side's Finder: the log's folder in Explorer.</summary>
    public static string Label(DataAction action) => action switch
    {
        DataAction.BackUpNow => "Back up now",
        DataAction.ShowFolder => "Show folder",
        DataAction.Restore => "Restore",
        DataAction.ExportData => "Export data",
        DataAction.DeleteAll => "Delete all data",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>The action a pressed button names, so the view passes back the label it drew.</summary>
    public static DataAction? Action(string label) =>
        Actions.Cast<DataAction?>().FirstOrDefault(action => Label(action!.Value) == label);

    /// <summary>When the newest backup was, and how many are kept. A store with no backups says so rather than showing a dash.</summary>
    public static string Latest(IReadOnlyList<BackupDto>? backups, DateOnly today, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var kept = $"{DailyKept} daily and {WeeklyKept} weekly are kept.";

        if (backups is null || backups.Count == 0) return $"None yet. {kept}";

        var newest = backups.Max(backup => backup.Day);
        return $"{Day(newest, today, culture)}. {kept}";
    }

    /// <summary>A backup's day, as a person reads it: today, yesterday, or the date.</summary>
    public static string Day(DateOnly day, DateOnly today, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (day == today) return "Today";
        if (day == today.AddDays(-1)) return "Yesterday";
        return day.ToDateTime(TimeOnly.MinValue).ToString("ddd d MMM", culture);
    }

    /// <summary>The size of the log in the largest unit that keeps a decimal, or a dash when the core could not measure it.</summary>
    public static string Size(long? bytes, CultureInfo? culture = null)
    {
        if (bytes is not { } size) return "-";

        culture ??= CultureInfo.CurrentCulture;
        return size switch
        {
            < 1024 => $"{size.ToString(culture)} B",
            < 1024 * 1024 => $"{(size / 1024.0).ToString("0.0", culture)} KB",
            _ => $"{(size / 1024.0 / 1024.0).ToString("0.0", culture)} MB",
        };
    }
}
