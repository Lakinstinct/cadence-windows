using Cadence.Platform;
using Xunit;

namespace Cadence.Tests;

/// <summary>
/// F-098's rules, ported from windows-shell/src/update_check.rs and tested the way that port tested them: the tag's meaning, which release
/// counts, when a check is due, and what an unreadable preference file means. No network, no release, no clock.
/// </summary>
public sealed class UpdateCheckTests
{
    [Theory]
    [InlineData("v1.2.3", 1, 2, 3)]
    [InlineData("1.2.3", 1, 2, 3)]
    [InlineData("0.1", 0, 1, 0)]
    [InlineData("2.0.0-rc1", 2, 0, 0)]
    [InlineData("  v3 ", 3, 0, 0)]
    public void ATagIsAThreePartVersion(string tag, int major, int minor, int patch) =>
        Assert.Equal(new ReleaseVersion(major, minor, patch), UpdateCheck.ParseVersion(tag));

    [Theory]
    [InlineData("nightly")]
    [InlineData("1.2.3.4")]
    [InlineData("v")]
    [InlineData("")]
    [InlineData(null)]
    public void ATagWithNoVersionInItIsNotAVersion(string? tag) => Assert.Null(UpdateCheck.ParseVersion(tag));

    [Theory]
    [InlineData("0.1.0", "v0.1.1", true)]
    [InlineData("0.9.0", "v0.10.0", true)]
    [InlineData("0.1.0", "v0.1.0", false)]
    [InlineData("0.2.0", "v0.1.9", false)]
    [InlineData("0.1.0", "garbage", false)]
    [InlineData("garbage", "v9.9.9", false)]
    public void OnlyAStrictlyNewerTagIsAnUpdate(string current, string tag, bool newer) =>
        Assert.Equal(newer, UpdateCheck.IsNewer(current, tag));

    private const string Good =
        """{"tag_name":"v0.2.0","html_url":"https://github.com/Lakinstinct/Cadence-winV2/releases/tag/v0.2.0","draft":false,"prerelease":false}""";

    [Fact]
    public void APublishedReleaseOfThisAppIsRead() =>
        Assert.Equal(
            new UpdateRelease("v0.2.0", "https://github.com/Lakinstinct/Cadence-winV2/releases/tag/v0.2.0"),
            UpdateCheck.ParseRelease(Good));

    [Theory]
    [InlineData("\"prerelease\":false", "\"prerelease\":true")]
    [InlineData("\"draft\":false", "\"draft\":true")]
    [InlineData("github.com/Lakinstinct/Cadence-winV2", "evil.example/x")]
    public void ADraftAPreReleaseOrSomebodyElsesPageIsNothing(string from, string to) =>
        Assert.Null(UpdateCheck.ParseRelease(Good.Replace(from, to, StringComparison.Ordinal)));

    [Theory]
    [InlineData("""{"message":"Not Found"}""")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData(null)]
    public void AnythingElseIsNothing(string? body) => Assert.Null(UpdateCheck.ParseRelease(body));

    [Fact]
    public void AReleaseWithNoVersionInItsTagIsNothing() =>
        Assert.Null(UpdateCheck.ParseRelease(Good.Replace("v0.2.0", "nightly", StringComparison.Ordinal)));

    [Fact]
    public void OffNeverChecksAndOnChecksOnceADay()
    {
        Assert.False(UpdateCheck.Due(UpdatePreferences.Off, 10_000_000));
        var on = new UpdatePreferences(true, 1_000);
        Assert.False(UpdateCheck.Due(on, 1_000 + UpdateCheck.DaySeconds - 1));
        Assert.True(UpdateCheck.Due(on, 1_000 + UpdateCheck.DaySeconds));
        // A fresh opt-in has never checked, so it is due at once rather than a day later. The clock is a real epoch second here, because
        // that is what the app records: the rule is a subtraction, so a test with a tiny number would be asking a different question.
        Assert.True(UpdateCheck.Due(new UpdatePreferences(true, 0), 1_700_000_000));
    }

    [Fact]
    public void APreferenceFileThatIsMissingOrUnreadableMeansOff()
    {
        var folder = Path.Combine(Path.GetTempPath(), "cadence-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "update-check.json");
            Assert.Equal(UpdatePreferences.Off, UpdateCheck.Load(path));

            File.WriteAllText(path, "{ not json");
            Assert.Equal(UpdatePreferences.Off, UpdateCheck.Load(path));

            Assert.True(UpdateCheck.Save(path, new UpdatePreferences(true, 1_700_000_000)));
            Assert.Equal(new UpdatePreferences(true, 1_700_000_000), UpdateCheck.Load(path));

            Assert.True(UpdateCheck.Save(path, UpdatePreferences.Off));
            Assert.Equal(UpdatePreferences.Off, UpdateCheck.Load(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void TheFeedIsThisAppsOwnRepository()
    {
        // A feed that pointed anywhere else would be a request this app should never make, so the constant is pinned rather than trusted.
        Assert.Equal("https://api.github.com/repos/Lakinstinct/Cadence-winV2/releases/latest", UpdateCheck.FeedUrl);
        Assert.StartsWith(UpdateCheck.PagePrefix, "https://github.com/Lakinstinct/Cadence-winV2/releases/tag/v0.2.0", StringComparison.Ordinal);
    }
}

/// <summary>
/// F-098's request and decision, with the process faked: off makes no request, a due check records the time whatever the answer was, and only
/// a strictly newer published release of this app is reported as available.
/// </summary>
public sealed class UpdateFeedTests
{
    private sealed class FakeFetcher : UpdateCheck.IFeedFetcher
    {
        private readonly string? _body;
        private readonly string? _problem;
        public int Calls { get; private set; }
        public string? LastUrl { get; private set; }

        public FakeFetcher(string? body, string? problem = null) => (_body, _problem) = (body, problem);

        public string? Fetch(string url, out string? problem)
        {
            Calls++;
            LastUrl = url;
            problem = _problem;
            return _body;
        }
    }

    private const string Published =
        """{"tag_name":"v0.2.0","html_url":"https://github.com/Lakinstinct/Cadence-winV2/releases/tag/v0.2.0","draft":false,"prerelease":false}""";

    private static string PathIn(string folder) => System.IO.Path.Combine(folder, "update-check.json");

    private static string Folder()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cadence-feed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void OffMakesNoRequestAtAll()
    {
        var folder = Folder();
        try
        {
            var fetcher = new FakeFetcher(Published);
            var result = UpdateFeed.Check(PathIn(folder), "0.1.0", 1_700_000_000, fetcher);
            Assert.Equal(UpdateFeed.Outcome.Off, result.Outcome);
            Assert.Equal(0, fetcher.Calls);
            Assert.Null(fetcher.LastUrl);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ANewerPublishedReleaseIsReportedWithItsPage()
    {
        var folder = Folder();
        try
        {
            UpdateCheck.Save(PathIn(folder), new UpdatePreferences(true, 0));
            var fetcher = new FakeFetcher(Published);
            var result = UpdateFeed.Check(PathIn(folder), "0.1.0", 1_700_000_000, fetcher);

            Assert.Equal(UpdateFeed.Outcome.Available, result.Outcome);
            Assert.Equal("v0.2.0", result.Release!.Tag);
            Assert.EndsWith("/releases/tag/v0.2.0", result.Release.PageUrl, StringComparison.Ordinal);
            Assert.Equal(UpdateCheck.FeedUrl, fetcher.LastUrl);
            // The time is recorded, so the next check is a day away rather than now.
            Assert.Equal(1_700_000_000, UpdateCheck.Load(PathIn(folder)).LastCheckedUnixSeconds);
            Assert.False(UpdateCheck.Due(UpdateCheck.Load(PathIn(folder)), 1_700_000_001));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void TheSameOrAnOlderReleaseIsUpToDate()
    {
        var folder = Folder();
        try
        {
            UpdateCheck.Save(PathIn(folder), new UpdatePreferences(true, 0));
            Assert.Equal(UpdateFeed.Outcome.UpToDate, UpdateFeed.Check(PathIn(folder), "0.2.0", 1_700_000_000, new FakeFetcher(Published)).Outcome);
            UpdateCheck.Save(PathIn(folder), new UpdatePreferences(true, 0));
            Assert.Equal(UpdateFeed.Outcome.UpToDate, UpdateFeed.Check(PathIn(folder), "0.9.0", 1_700_000_000, new FakeFetcher(Published)).Outcome);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void AFailedRequestIsAFailureAndStillRecordsTheTime()
    {
        var folder = Folder();
        try
        {
            UpdateCheck.Save(PathIn(folder), new UpdatePreferences(true, 0));
            var result = UpdateFeed.Check(PathIn(folder), "0.1.0", 1_700_000_000, new FakeFetcher(null, "curl.exe exited 6"));
            Assert.Equal(UpdateFeed.Outcome.Failed, result.Outcome);
            Assert.Equal("curl.exe exited 6", result.Problem);
            // A failing feed must not become a request on every launch.
            Assert.Equal(1_700_000_000, UpdateCheck.Load(PathIn(folder)).LastCheckedUnixSeconds);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void AnAnswerThatIsNotAReleaseOfThisAppIsAFailureNotAnUpdate()
    {
        var folder = Folder();
        try
        {
            UpdateCheck.Save(PathIn(folder), new UpdatePreferences(true, 0));
            var result = UpdateFeed.Check(PathIn(folder), "0.1.0", 1_700_000_000, new FakeFetcher("""{"message":"Not Found"}"""));
            Assert.Equal(UpdateFeed.Outcome.Failed, result.Outcome);
            Assert.Null(result.Release);
            Assert.NotNull(result.Problem);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ACheckThatIsNotDueDoesNothingEvenWhenTheFetcherWouldAnswer()
    {
        var folder = Folder();
        try
        {
            UpdateCheck.Save(PathIn(folder), new UpdatePreferences(true, 1_700_000_000));
            var fetcher = new FakeFetcher(Published);
            var result = UpdateFeed.Check(PathIn(folder), "0.1.0", 1_700_000_100, fetcher);
            Assert.Equal(UpdateFeed.Outcome.Off, result.Outcome);
            Assert.Equal(0, fetcher.Calls);
        }
        finally { Directory.Delete(folder, true); }
    }
}
