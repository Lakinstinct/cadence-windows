using System.Globalization;
using System.Text.Json;

namespace Cadence.Platform;

/// <summary>A version as a release tag spells it: "v1.2.3", "1.2", "2.0.0-rc1".</summary>
public readonly record struct ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    public int CompareTo(ReleaseVersion other)
    {
        var major = Major.CompareTo(other.Major);
        if (major != 0) return major;
        var minor = Minor.CompareTo(other.Minor);
        return minor != 0 ? minor : Patch.CompareTo(other.Patch);
    }

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

/// <summary>A published release of this app: the tag and the page a person reads it on.</summary>
public sealed record UpdateRelease(string Tag, string PageUrl);

/// <summary>
/// Whether the update check is on, and when it last ran. Off is the default and there is no file until somebody turns it on, so an app that has
/// never been asked makes no request at all.
/// </summary>
public sealed record UpdatePreferences(bool Enabled, long LastCheckedUnixSeconds)
{
    public static UpdatePreferences Off { get; } = new(false, 0);
}

/// <summary>
/// F-098: the update check, ported from the Windows shell that had one (windows-shell/src/update_check.rs) rather than invented.
///
/// Three things about it are the point, and all three are the Rust port's own rules:
/// - it is off until somebody turns it on, and while it is off nothing is requested;
/// - at most once a day, and a fresh opt-in checks soon rather than a day later;
/// - it notifies and never installs. The reference build downloaded and applied nothing, and this one does not either: an updater that replaces
///   the app it is running inside is a different and much larger promise than a line that says a newer version exists.
///
/// The rules here are the pure half - what a tag means, which release counts, when a check is due, what was decided last time - so they can be
/// tested without a network, a release, or a clock. The request itself is one <c>curl.exe</c> call behind <see cref="IFeedFetcher"/>: the app's own
/// process still makes no HTTP request, which is what the About pane's line about network calls has always meant, and that line has to say this
/// request exists before any of this is turned on.
/// </summary>
public static class UpdateCheck
{
    /// <summary>The release feed: the latest published release of this app's own repository.</summary>
    public const string FeedUrl = "https://api.github.com/repos/Lakinstinct/Cadence-winV2/releases/latest";

    /// <summary>A release page must live under this prefix. A feed that points anywhere else is not a release of this app.</summary>
    public const string PagePrefix = "https://github.com/Lakinstinct/Cadence-winV2/";

    public const long DaySeconds = 24 * 60 * 60;

    /// <summary>
    /// "v1.2.3", "1.2", "1.2.3-rc1" become a version; anything without a leading number, or with a fourth part, does not. A tag this cannot read
    /// is never treated as newer, so a malformed feed cannot make the app claim an update exists.
    /// </summary>
    public static ReleaseVersion? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim().TrimStart('v', 'V');
        var core = trimmed.Split('-', '+')[0];
        var parts = core.Split('.');
        if (parts.Length is < 1 or > 3) return null;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)) return null;
        var minor = 0;
        var patch = 0;
        if (parts.Length > 1 && !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor)) return null;
        if (parts.Length > 2 && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch)) return null;
        return new ReleaseVersion(major, minor, patch);
    }

    /// <summary>True only when both sides parse and the tag is strictly newer.</summary>
    public static bool IsNewer(string? current, string? tag)
    {
        var running = ParseVersion(current);
        var offered = ParseVersion(tag);
        return running is { } a && offered is { } b && b.CompareTo(a) > 0;
    }

    /// <summary>
    /// Reads GitHub's "latest release" answer. Only a published, non-prerelease release whose page is this app's own counts; a draft, a
    /// pre-release, an odd page URL, a "Not Found" body and anything that is not JSON are all nothing.
    /// </summary>
    public static UpdateRelease? ParseRelease(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Flag(root, "draft") || Flag(root, "prerelease")) return null;
            if (!root.TryGetProperty("tag_name", out var tagElement) || tagElement.ValueKind != JsonValueKind.String) return null;
            if (!root.TryGetProperty("html_url", out var urlElement) || urlElement.ValueKind != JsonValueKind.String) return null;
            var tag = tagElement.GetString();
            var url = urlElement.GetString();
            if (string.IsNullOrWhiteSpace(tag) || string.IsNullOrWhiteSpace(url)) return null;
            if (!url.StartsWith(PagePrefix, StringComparison.Ordinal)) return null;
            if (ParseVersion(tag) is null) return null;
            return new UpdateRelease(tag, url);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool Flag(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Off never checks. On checks once a day, and a fresh opt-in has a last-checked of zero, so it checks soon.</summary>
    public static bool Due(UpdatePreferences preferences, long atUnixSeconds)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return preferences.Enabled && atUnixSeconds - preferences.LastCheckedUnixSeconds >= DaySeconds;
    }

    /// <summary>
    /// What a check decided, kept so the next one can say "checked an hour ago" rather than checking again. A missing or unreadable file is off,
    /// which is the safe reading: a preference that cannot be read must not turn a network request on.
    /// </summary>
    public static UpdatePreferences Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return UpdatePreferences.Off;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var enabled = root.TryGetProperty("enabled", out var on) && on.ValueKind == JsonValueKind.True;
            var last = root.TryGetProperty("last_checked", out var at) && at.TryGetInt64(out var seconds) ? seconds : 0;
            return new UpdatePreferences(enabled, last);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException)
        {
            return UpdatePreferences.Off;
        }
    }

    public static bool Save(string path, UpdatePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonSerializer.Serialize(new { enabled = preferences.Enabled, last_checked = preferences.LastCheckedUnixSeconds }));
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The one request, behind a seam so the rule above can be tested without a network.</summary>
    public interface IFeedFetcher
    {
        /// <summary>The feed's body, or null with a short reason when the request did not happen or did not succeed.</summary>
        string? Fetch(string url, out string? problem);
    }
}
