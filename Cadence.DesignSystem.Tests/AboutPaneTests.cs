using Cadence.Contracts;
using Cadence.DesignSystem.Settings;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// The About pane, pinned against the Mac's <c>SettingsRows.about</c>: the version line, then the network the app can reach,
/// the network its approved sources can reach, whether it is isolated, and the fonts.
/// </summary>
public sealed class AboutPaneTests
{
    private static PrivacyFactsDto Facts(
        string network = "None. Cadence makes no network calls.",
        string sources = "None approved.",
        bool isolated = true,
        string detail = "Running in an AppContainer without the internet capability.",
        string fonts = "Geist Mono, SIL OFL 1.1") =>
        new(network, sources, isolated, detail, fonts);

    [Fact]
    public void ThePaneIsTheVersionThenTheFourFacts()
    {
        var rows = AboutPane.Rows(Facts(), "Cadence 0.1.0");

        Assert.Equal(new SettingsAboutHeaderRow("Cadence 0.1.0"), rows[0]);
        Assert.Equal(new SettingsValueRow("network", "Network calls by this app", null, "None. Cadence makes no network calls."), rows[1]);
        Assert.Equal(new SettingsValueRow("sourcesNetwork", "Network calls by approved sources", null, "None approved."), rows[2]);
        Assert.Equal("On", Assert.IsType<SettingsValueRow>(rows[3]).Value);
        Assert.Equal("Geist Mono, SIL OFL 1.1", Assert.IsType<SettingsValueRow>(rows[4]).Value);
    }

    [Fact]
    public void TheIsolationRowCarriesWhatIsolationMeansHere()
    {
        var rows = AboutPane.Rows(Facts(detail: "A firewall rule blocks the app."), "Cadence 0.1.0");
        Assert.Equal("A firewall rule blocks the app.", Assert.IsType<SettingsValueRow>(rows[3]).Detail);
    }

    [Fact]
    public void AFactThatCouldNotBeReadIsADashRatherThanAnEmptyLine()
    {
        var rows = AboutPane.Rows(Facts(network: "", sources: "  ", fonts: ""), "Cadence 0.1.0");
        Assert.Equal("-", Assert.IsType<SettingsValueRow>(rows[1]).Value);
        Assert.Equal("-", Assert.IsType<SettingsValueRow>(rows[2]).Value);
        Assert.Equal("-", Assert.IsType<SettingsValueRow>(rows[4]).Value);
    }

    [Fact]
    public void APrivacyReadThatFailedShowsADashOnEveryRowItWouldHaveAnswered()
    {
        var rows = AboutPane.Rows(null, "Cadence 0.1.0");
        Assert.Equal("-", Assert.IsType<SettingsValueRow>(rows[1]).Value);
        Assert.Equal("-", Assert.IsType<SettingsValueRow>(rows[2]).Value);
        Assert.Equal("-", Assert.IsType<SettingsValueRow>(rows[3]).Value);
        Assert.Equal("-", Assert.IsType<SettingsValueRow>(rows[4]).Value);
    }

    [Fact]
    public void ABuildWithNoVersionSaysSoRatherThanShowingANumber()
    {
        Assert.Equal("Cadence, version not recorded", AboutPane.Version(null));
        Assert.Equal("Cadence 0.1.0", AboutPane.Version(new Version(0, 1, 0)));
    }
}

/// <summary>
/// F-098's privacy claim, which is why the switch and the About pane were built together: the pane says the app makes no network calls, and
/// that stops being true the moment a check can be switched on. A pane that said "none" with the check on would be a lie told by omission.
/// </summary>
public sealed class AboutPaneUpdateTests
{
    private static PrivacyFactsDto Facts() =>
        new("None. Cadence makes no network calls.", "None approved.", true, "In an AppContainer.", "Geist Mono, SIL OFL 1.1");

    [Fact]
    public void WithTheCheckOffThePaneSaysNone()
    {
        var rows = AboutPane.Rows(Facts(), "Cadence 0.1.0");
        var network = Assert.IsType<SettingsValueRow>(rows[1]);
        Assert.Equal("value.network", network.Id);
        Assert.Equal("None. Cadence makes no network calls.", network.Value);
        Assert.DoesNotContain(rows, row => row.Id == "value.update");
    }

    [Fact]
    public void WithTheCheckOnThePaneSaysWhatItCosts()
    {
        var rows = AboutPane.Rows(Facts(), "Cadence 0.1.0", updateCheckOn: true);
        var network = Assert.IsType<SettingsValueRow>(rows[1]);
        Assert.Equal(AboutPane.UpdateCheckOn, network.Value);
        Assert.Contains("One request a day", network.Value);
        Assert.Contains("only because you turned the update check on", network.Value);
    }

    [Fact]
    public void AnAvailableReleaseIsOneRowAboveTheNetworkLineAndUpToDateIsNoRowAtAll()
    {
        var withRelease = AboutPane.Rows(
            Facts(), "Cadence 0.1.0", updateCheckOn: true, availableTag: "v0.2.0",
            availablePage: "https://github.com/Lakinstinct/Cadence-winV2/releases/tag/v0.2.0");
        var update = Assert.IsType<SettingsValueRow>(withRelease[1]);
        Assert.Equal("value.update", update.Id);
        Assert.Equal("v0.2.0 is available: https://github.com/Lakinstinct/Cadence-winV2/releases/tag/v0.2.0", update.Value);

        var upToDate = AboutPane.Rows(Facts(), "Cadence 0.1.0", updateCheckOn: true);
        Assert.DoesNotContain(upToDate, row => row.Id == "value.update");
    }
}
