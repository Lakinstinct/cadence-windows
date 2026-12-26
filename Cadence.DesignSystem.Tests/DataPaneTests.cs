using System.Globalization;
using Cadence.Contracts;
using Cadence.DesignSystem.Settings;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// The Data pane, pinned against the Mac's <c>SettingsRows.data</c>: the folder, the size, the newest backup and the three
/// buttons, in that order. A store that could not be read shows dashes rather than a plausible empty folder.
/// </summary>
public sealed class DataPaneTests
{
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    private static StoreFactsDto Store(long? bytes = 1024L * 1024 * 3 / 2, params DateOnly[] backups) =>
        new("/home/me/Cadence", bytes, [.. backups.Select(day => new BackupDto($"/backups/{day:yyyy-MM-dd}.db", day, 4096, false))], false);

    [Fact]
    public void ThePaneIsTheFolderTheSizeTheBackupThenTheButtons()
    {
        var rows = DataPane.Rows(Store(backups: Today), Today, Culture);

        Assert.Equal(new SettingsValueRow("folder", "Your log", null, "/home/me/Cadence"), rows[0]);
        Assert.Equal(new SettingsValueRow("size", "Size", null, "1.5 MB"), rows[1]);
        Assert.Equal("Today. 14 daily and 8 weekly are kept.", Assert.IsType<SettingsValueRow>(rows[2]).Value);
        // Five, not the Mac's three: F-064 asks for an export and a deletion of all data, and the pane is where a person looks
        // for both. The Mac's own three stay in their order and the two new ones follow them.
        Assert.Equal(
            ["Back up now", "Show folder", "Restore", "Export data", "Delete all data"],
            Assert.IsType<SettingsButtonRow>(rows[3]).Buttons);
        Assert.Equal(new SettingsHintRow(DataPane.Hint), rows[4]);
    }

    [Fact]
    public void AStoreWithNoBackupsSaysSoRatherThanShowingADash()
    {
        Assert.Equal("None yet. 14 daily and 8 weekly are kept.", DataPane.Latest([], Today, Culture));
    }

    [Fact]
    public void TheNewestBackupIsTheOneNamed()
    {
        var backups = new[]
        {
            new BackupDto("a", Today.AddDays(-5), 1, false),
            new BackupDto("b", Today.AddDays(-1), 1, false),
            new BackupDto("c", Today.AddDays(-3), 1, false),
        };

        Assert.Equal("Yesterday. 14 daily and 8 weekly are kept.", DataPane.Latest(backups, Today, Culture));
    }

    [Fact]
    public void ABackupDayIsTodayYesterdayOrItsDate()
    {
        Assert.Equal("Today", DataPane.Day(Today, Today, Culture));
        Assert.Equal("Yesterday", DataPane.Day(Today.AddDays(-1), Today, Culture));
        Assert.Equal("Sat 12 Dec", DataPane.Day(new DateOnly(2026, 12, 12), Today, Culture));
    }

    [Theory]
    [InlineData(null, "-")]
    [InlineData(512L, "512 B")]
    [InlineData(2048L, "2.0 KB")]
    [InlineData(1572864L, "1.5 MB")]
    public void TheSizeIsInTheLargestUnitThatKeepsADecimal(long? bytes, string expected)
    {
        Assert.Equal(expected, DataPane.Size(bytes, Culture));
    }

    [Fact]
    public void AStoreThatCouldNotBeReadShowsDashesRatherThanAFolder()
    {
        var rows = DataPane.Rows(null, Today, Culture);
        Assert.Equal("-", Assert.IsType<SettingsValueRow>(rows[0]).Value);
        Assert.Equal("-", Assert.IsType<SettingsValueRow>(rows[1]).Value);
        Assert.Equal("None yet. 14 daily and 8 weekly are kept.", Assert.IsType<SettingsValueRow>(rows[2]).Value);
    }

    [Fact]
    public void AButtonLabelNamesItsActionBothWays()
    {
        foreach (var action in DataPane.Actions)
        {
            Assert.Equal(action, DataPane.Action(DataPane.Label(action)));
        }

        Assert.Null(DataPane.Action("Delete everything"));
    }

    [Fact]
    public void TheTwoActionsOfAllDataAreOfferedAfterTheMacsThree()
    {
        Assert.Equal(
            [DataAction.BackUpNow, DataAction.ShowFolder, DataAction.Restore, DataAction.ExportData, DataAction.DeleteAll],
            DataPane.Actions);
        Assert.Equal("Export data", DataPane.Label(DataAction.ExportData));
        Assert.Equal("Delete all data", DataPane.Label(DataAction.DeleteAll));
        // The sheet's destructive button is not a pane action: a label that named one would let the sheet's own words press a
        // button on the pane behind it.
        Assert.NotEqual("Delete everything", DataPane.Label(DataAction.DeleteAll));
    }
}
