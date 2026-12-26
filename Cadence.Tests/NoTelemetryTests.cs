using Xunit;

namespace Cadence.Tests;

/// <summary>
/// The Mac's promise, in its own words (docs/PRIVACY.md): "Telemetry: none. There are no analytics, no update checks and no crash upload.
/// Crashes stay in the local DiagnosticReports folder." A promise about what a program does not do is the easiest kind to break by accident -
/// a package added for one convenience brings a client and a default endpoint with it - so it is checked as data here rather than trusted.
///
/// Two halves. No shipped project may reference a package that collects or uploads anything. And no shipped project may contain the types that
/// would let it open a connection: the app talks to the core over stdio through the bridge, so a socket or an HTTP client in the app is not a
/// thing that is merely unused, it is a thing that should not be there at all.
/// </summary>
public class NoTelemetryTests
{
    /// <summary>Package ids that collect, report or phone home, by the names their vendors publish them under.</summary>
    private static readonly string[] ForbiddenPackages =
    {
        "ApplicationInsights", "Microsoft.Extensions.Logging.ApplicationInsights", "Sentry", "AppCenter", "HockeyApp",
        "Mixpanel", "Segment", "Amplitude", "GoogleAnalytics", "Firebase", "NewRelic", "Datadog", "Raygun", "Bugsnag",
        "PostHog", "TelemetryClient", "OpenTelemetry", "Prometheus",
    };

    /// <summary>Types that reach the network. Their absence is the second half of the promise.</summary>
    private static readonly string[] ForbiddenTypes =
    {
        "System.Net.Http", "HttpClient", "WebRequest", "WebClient", "System.Net.Sockets", "Socket", "WebSocket", "Dns.",
        "System.Net.Mail",
    };

    private static DirectoryInfo RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Cadence.Windows.slnx"))) return directory;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException($"the repository root was not found above {AppContext.BaseDirectory}");
    }

    /// <summary>The projects that ship. The tests, the harness and the compare tools are not part of what a person runs.</summary>
    private static IEnumerable<FileInfo> ShippedProjectFiles()
    {
        var root = RepositoryRoot();
        return root.GetFiles("*.csproj", SearchOption.AllDirectories)
            .Where(file => !file.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => !file.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => !file.Name.Contains("Tests", StringComparison.Ordinal))
            .Where(file => !file.Name.Contains("Harness", StringComparison.Ordinal))
            .Where(file => !file.Name.Contains("Compare", StringComparison.Ordinal))
            .Where(file => !file.Name.Contains("Preview", StringComparison.Ordinal))
            .OrderBy(file => file.FullName, StringComparer.Ordinal);
    }

    private static IEnumerable<FileInfo> ShippedSources()
    {
        var projects = ShippedProjectFiles().Select(file => file.DirectoryName!).Distinct().ToList();
        foreach (var project in projects)
        {
            foreach (var source in Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            {
                if (source.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
                if (source.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
                yield return new FileInfo(source);
            }
        }
    }

    [Fact]
    public void NoShippedProjectReferencesAPackageThatCollectsAnything()
    {
        var offenders = new List<string>();
        foreach (var project in ShippedProjectFiles())
        {
            var text = File.ReadAllText(project.FullName);
            foreach (var package in ForbiddenPackages)
            {
                if (text.Contains($"\"{package}", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains($">{package}", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{project.Name} references {package}");
                }
            }
        }
        Assert.Empty(offenders);
    }

    [Fact]
    public void NoShippedSourceCanOpenAConnection()
    {
        var offenders = new List<string>();
        foreach (var source in ShippedSources())
        {
            var text = File.ReadAllText(source.FullName);
            foreach (var type in ForbiddenTypes)
            {
                // using directives and constructed types, not the word inside a comment: a source that says "no HttpClient here" is not a client.
                var usingDirective = $"using {type}";
                var constructed = $"{type.TrimEnd('.')}(";
                if (text.Contains(usingDirective, StringComparison.Ordinal) || text.Contains($"new {type.TrimEnd('.')}(", StringComparison.Ordinal) ||
                    (type.StartsWith("System.Net.", StringComparison.Ordinal) && text.Contains(usingDirective, StringComparison.Ordinal)))
                {
                    offenders.Add($"{source.Name} uses {type}");
                }
            }
        }
        Assert.Empty(offenders);
    }

    [Fact]
    public void TheProjectsScannedAreTheOnesThatShip()
    {
        // A scan that quietly finds no projects would pass both tests above for the wrong reason.
        var projects = ShippedProjectFiles().Select(file => file.Name).ToList();
        Assert.Contains("Cadence.App.csproj", projects);
        Assert.Contains("Cadence.UI.csproj", projects);
        Assert.Contains("Cadence.Platform.csproj", projects);
        Assert.True(projects.Count >= 8, $"only {projects.Count} shipped projects were found: {string.Join(", ", projects)}");
        Assert.NotEmpty(ShippedSources());
    }
}
