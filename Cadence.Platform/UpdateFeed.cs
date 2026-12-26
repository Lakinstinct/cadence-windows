using System.Diagnostics;

namespace Cadence.Platform;

/// <summary>
/// F-098's request, and the decision around it. One <c>curl.exe</c> call, the way the reference port made it: the app's own process still
/// makes no HTTP request, so the About pane's line about network calls keeps meaning what it says for as long as this is not wired to
/// anything. Nothing calls <see cref="Check"/> today; the switch that would is not built, and the row says so.
///
/// The rules it applies are <see cref="UpdateCheck"/>'s: off means no request at all, at most one a day, only a published release of this app,
/// only a strictly newer tag. What this adds is the part a test cannot fake - the process - behind <see cref="UpdateCheck.IFeedFetcher"/>.
/// </summary>
public static class UpdateFeed
{
    /// <summary>What one check decided.</summary>
    public enum Outcome
    {
        /// <summary>The check is off. Nothing was requested.</summary>
        Off,
        /// <summary>Checked, and this build is the newest published release.</summary>
        UpToDate,
        /// <summary>Checked, and there is a newer published release.</summary>
        Available,
        /// <summary>The request or the answer failed. The reason is on <see cref="UpdateResult.Problem"/>.</summary>
        Failed,
    }

    public sealed record UpdateResult(Outcome Outcome, UpdateRelease? Release, string? Problem, UpdatePreferences Preferences);

    /// <summary>
    /// One check, if it is due. A check that is not due does nothing and answers <see cref="Outcome.Off"/>: the preference is read, not
    /// assumed, so a caller cannot make a request by asking for one.
    /// </summary>
    public static UpdateResult Check(
        string preferencesPath, string runningVersion, long nowUnixSeconds,
        UpdateCheck.IFeedFetcher fetcher, string? feedUrl = null)
    {
        ArgumentNullException.ThrowIfNull(fetcher);
        var preferences = UpdateCheck.Load(preferencesPath);
        if (!UpdateCheck.Due(preferences, nowUnixSeconds))
        {
            return new UpdateResult(Outcome.Off, null, null, preferences);
        }

        // The time is recorded whatever the answer was, so a failing feed cannot turn into a request every launch.
        var after = preferences with { LastCheckedUnixSeconds = nowUnixSeconds };
        var body = fetcher.Fetch(feedUrl ?? UpdateCheck.FeedUrl, out var problem);
        UpdateCheck.Save(preferencesPath, after);
        if (body is null)
        {
            return new UpdateResult(Outcome.Failed, null, problem ?? "the request did not answer", after);
        }

        var release = UpdateCheck.ParseRelease(body);
        if (release is null)
        {
            return new UpdateResult(Outcome.Failed, null, "no published release of this app in the answer", after);
        }

        return UpdateCheck.IsNewer(runningVersion, release.Tag)
            ? new UpdateResult(Outcome.Available, release, null, after)
            : new UpdateResult(Outcome.UpToDate, release, null, after);
    }

    /// <summary>
    /// The request itself: system curl, silent, following redirects, bounded to ten seconds, https or a local file only. A non-zero exit is a
    /// failure with its code, never an empty body that reads as "up to date".
    /// </summary>
    public sealed class CurlFetcher : UpdateCheck.IFeedFetcher
    {
        private readonly TimeSpan _timeout;

        public CurlFetcher(TimeSpan? timeout = null) => _timeout = timeout ?? TimeSpan.FromSeconds(15);

        public string? Fetch(string url, out string? problem)
        {
            problem = null;
            try
            {
                var start = new ProcessStartInfo("curl.exe")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (var argument in new[]
                         {
                             "--silent", "--location", "--max-time", "10", "--proto", "=https,file",
                             "--header", "Accept: application/vnd.github+json",
                             "--header", "User-Agent: Cadence-update-check", url,
                         })
                {
                    start.ArgumentList.Add(argument);
                }

                using var process = Process.Start(start);
                if (process is null)
                {
                    problem = "curl.exe could not be started";
                    return null;
                }

                var body = process.StandardOutput.ReadToEnd();
                // stderr is drained so a full pipe cannot deadlock the wait, and it is never reported: it can hold anything.
                _ = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(_timeout))
                {
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    problem = "curl.exe did not answer in time";
                    return null;
                }

                if (process.ExitCode != 0)
                {
                    problem = $"curl.exe exited {process.ExitCode}";
                    return null;
                }

                return body;
            }
            catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                problem = "curl.exe is not available";
                return null;
            }
        }
    }
}
