using System.Diagnostics;
using Cadence.Bridge;
using Cadence.Contracts;
using Cadence.Diagnostics;
using Cadence.Platform;
using Cadence.Security;
using Microsoft.Extensions.Logging;

namespace Cadence.App;

/// <summary>
/// Everything the shell owns, built in one place so the window has nothing to assemble for itself: the store's folders,
/// the log, the crash reporter, the Windows settings, the single-instance guard and the bridge to the core.
///
/// It is disposable as a unit, because half a shell is worse than none: if the folders cannot be made owner-only, or the
/// log cannot be opened, the app says so and stops.
/// </summary>
public sealed class Shell : IDisposable
{
    private readonly ILogger _log;
    private readonly RollingFileLogger _file;
    private readonly CrashReporter _crashes;
    private readonly SingleInstance _instance;
    private readonly CoreBridge _bridge;
    private readonly CadenceLoggerProvider _provider;
    private bool _disposed;

    private Shell(DataFolders folders, RollingFileLogger file, CrashReporter crashes, WindowsSettings settings,
        SingleInstance instance, CoreBridge bridge, CadenceLoggerProvider provider, ILogger log)
    {
        _provider = provider;
        Folders = folders;
        _file = file;
        _crashes = crashes;
        Settings = settings;
        _instance = instance;
        _bridge = bridge;
        _log = log;
        // The identity Windows needs before it will show this app's notifications: written here rather than only by the
        // installer, so a build run from a folder and an install whose shortcut was deleted both end up able to show one.
        var shortcut = StartMenuShortcut.Ensure(
            Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, AppIdentity.AppExecutable),
            AppIdentity.NotificationAppUserModelId);
        log.LogInformation("start menu shortcut: {Detail}", shortcut.Detail);

        Notifications = Cadence.UI.Notifications.ToastChannel.Probe();
        log.LogInformation("{Notifications}", Notifications.Describe());
        Sounds = new Cadence.UI.Sound.SoundPlayer(Cadence.UI.Sound.SoundPlayer.DefaultFolder, SoundSettings);
        if (Sounds.Loaded.Count == 0)
            log.LogInformation("no sounds were loaded from {Folder}; cues will be silent", Cadence.UI.Sound.SoundPlayer.DefaultFolder);
    }

    public DataFolders Folders { get; }
    public WindowsSettings Settings { get; private set; }
    public ICadenceBridge Bridge => _bridge;

    /// <summary>
    /// Writes the Windows preferences and keeps the shell's copy in step, so a surface that reads the preference after the
    /// switch was pressed sees the new answer rather than the one from start-up.
    /// </summary>
    /// <summary>Remembers the window's frame, which is the Mac's <c>setFrameAutosaveName</c> by another name.</summary>
    public void SaveWindow(Cadence.Platform.WindowFrameSize frame)
    {
        Settings = Settings with { Window = frame };
        Settings.Save(Folders);
    }

    public void SavePreferences(WindowsPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        Settings = Settings with { Preferences = preferences };
        Settings.Save(Folders);
    }
    /// <summary>The streak milestones whose sound has already played, kept in <c>windows.json</c>.</summary>
    public IReadOnlySet<int> MilestonesPlayed() => (Settings.MilestonesPlayed ?? []).ToHashSet();

    /// <summary>
    /// Records the milestones whose sound has played. Written immediately: a milestone replayed on the next launch because the
    /// file was not written yet would be a sound the person has already heard for a morning they have already had.
    /// </summary>
    public void RecordMilestones(IReadOnlySet<int> played)
    {
        ArgumentNullException.ThrowIfNull(played);
        Settings = Settings with { MilestonesPlayed = played.OrderBy(value => value).ToList() };
        Settings.Save(Folders);
    }

    /// <summary>
    /// Records that first run was finished, so the next launch opens the day rather than setup again. Written only after the
    /// person reached the end: a flag set on the way in would skip setup for someone who closed the window.
    /// </summary>
    public void MarkSetupCompleted()
    {
        Settings = Settings with { SetupCompleted = true };
        Settings.Save(Folders);
    }

    /// <summary>
    /// Re-reads <c>windows.json</c> from disk, for the one case where this process did not write it: deleting all data removes
    /// the file that records setup, so the shell's copy has to be re-read rather than remembered, or the window would go on
    /// believing setup was finished after everything it recorded was gone.
    /// </summary>
    public void ReloadSettings() => Settings = WindowsSettings.Load(Folders);

    public bool IsAnotherInstance => !_instance.IsFirst;
    public bool IsCoreRunning => _bridge.IsCoreRunning;
    public string LogPath => _file.Path;
    public string? LastCrashPath => _crashes.LastCrashPath;

    /// <summary>Raised when a later launch asked this instance to show itself.</summary>
    public event Action? BringToFrontRequested;

    /// <summary>A global shortcut was pressed. Raised on the UI thread, where the window that owns the shortcut lives.</summary>
    public event Action<GlobalHotkeyAction>? HotkeyPressed;

    /// <summary>
    /// What this machine can do about reminders, asked once at startup. Kept for the life of the app so the Settings row and the
    /// startup log say the same thing, and so a toast is only attempted where it can actually be delivered.
    /// </summary>
    public Cadence.UI.Notifications.ToastChannel Notifications { get; }

    /// <summary>
    /// The six sounds, loaded once for the life of the app. The level is read when a cue plays rather than when the player is
    /// made, so changing the sound setting takes effect on the next cue instead of the next launch.
    /// </summary>
    public Cadence.UI.Sound.SoundPlayer Sounds { get; }

    /// <summary>
    /// What a cue should sound like now: the level from <c>config.json</c> and the agent switch from <c>windows.json</c>. A
    /// config that cannot be read plays at the Mac's default level rather than silencing the app on a damaged file.
    /// </summary>
    public Cadence.DesignSystem.Sound.SoundSettings SoundSettings()
    {
        var level = new ConfigStore(Folders).Read() switch
        {
            { IsOk: true, Value: { } config } => config.Sounds,
            _ => Cadence.Contracts.SoundLevel.Subtle,
        };
        return new Cadence.DesignSystem.Sound.SoundSettings(level, Settings.EffectivePreferences.AgentSound);
    }

    /// <summary>
    /// The shortcuts the app holds, or null when the window that receives them could not be made. A shortcut host that does
    /// not exist is a fact the app records in its log rather than a reason not to start.
    /// </summary>
    public HotkeyWindow? Hotkeys { get; private set; }

    /// <summary>
    /// Builds the shell. The order matters: folders first, because everything else lives in them; the log second, so a
    /// failure in anything after it can be recorded; the crash reporter third, so an unhandled exception is captured
    /// from that point on; then settings and the instance guard; the bridge last, because it may need to start the core.
    /// </summary>
    public static Shell Start(DataFolders? folders = null)
    {
        var store = folders ?? DataFolders.Default();
        var folderOutcomes = store.Ensure();
        var denied = folderOutcomes.Where(outcome => outcome.Result == AclResult.Failed).ToList();

        var file = new RollingFileLogger(store.Log);
        var provider = new CadenceLoggerProvider(file, LogLevel.Information);
        var log = provider.CreateLogger("cadence.shell");

        var crashes = new CrashReporter(file, store.Crashes, () => "the shell is starting");
        crashes.Hook();

        log.LogInformation("Cadence starting; store at {Store}", store.Root);
        foreach (var outcome in denied)
            log.LogWarning("the store's access rule is not right: {Detail}", outcome.Detail);

        var settings = WindowsSettings.Load(store);
        new ConfigStore(store).EnsureDefault(TimeZoneInfo.Local.Id);

        var instance = SingleInstance.Acquire(store);
        if (!instance.IsFirst)
        {
            SingleInstance.SignalRunningInstance();
            log.LogInformation("another instance is running; this one is leaving");
        }

        var bridge = new CoreBridge(new BridgeOptions
        {
            PipeName = PipeAcl.PipeName(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        });

        var shell = new Shell(store, file, crashes, settings, instance, bridge, provider, log);
        instance.ActivationRequested += () => shell.BringToFrontRequested?.Invoke();
        shell.StartHotkeys(log);
        return shell;
    }

    /// <summary>
    /// Makes the window that receives the global shortcuts and registers the three the settings file names. A chord another
    /// app already holds is logged with the system's own reason: the shortcut does not work, and the person can change it in
    /// Settings rather than wondering why nothing happened.
    /// </summary>
    private void StartHotkeys(ILogger log)
    {
        var window = HotkeyWindow.Create();
        if (window.Center is null)
        {
            log.LogWarning("global shortcuts are off: {Reason}", window.Failure ?? "the shortcut window could not be made");
            window.Dispose();
            return;
        }

        window.Pressed += action => HotkeyPressed?.Invoke(action);
        foreach (var clash in window.Apply(HotkeySettingsMap.From(Settings.Hotkeys ?? WindowsSettings.DefaultHotkeys)))
        {
            log.LogWarning("shortcut refused: {Message}", clash.Message);
        }

        Hotkeys = window;
    }

    /// <summary>Writes a crash report for a failure the app caught itself, and returns where it went.</summary>
    public string? ReportCrash(string source, Exception failure) => _crashes.Capture(source, failure);

    /// <summary>
    /// The text behind "Copy diagnostics": the facts a person can paste into a message when something is wrong. It
    /// names the build, the folders, the log, the last crash and whether the core answered, and it holds no secret.
    /// </summary>
    public string Diagnostics()
    {
        var builder = new System.Text.StringBuilder(1024);
        builder.AppendLine("Cadence for Windows, diagnostics");
        builder.AppendLine($"at: {DateTimeOffset.UtcNow:O}");
        builder.AppendLine($"version: {typeof(Shell).Assembly.GetName().Version}");
        builder.AppendLine($"os: {Environment.OSVersion}");
        builder.AppendLine($"runtime: {Environment.Version}");
        builder.AppendLine($"store: {Folders.Root}");
        builder.AppendLine($"store exists: {Folders.Exists()}");
        builder.AppendLine($"database bytes: {Size(Folders.Database)}");
        builder.AppendLine($"config: {Folders.Config} ({(File.Exists(Folders.Config) ? "present" : "absent")})");
        builder.AppendLine($"log: {Folders.Log} ({Size(Folders.Log)} bytes)");
        builder.AppendLine($"last crash: {_crashes.LastCrashPath ?? "none this session"}");
        builder.AppendLine($"core: {(_bridge.IsCoreRunning ? "connected" : "not running")}");
        builder.AppendLine($"isolation: {Settings.Isolation}");
        // What this machine can do about reminders, in the diagnostics text, so a build run on a machine nobody can sit in front
        // of says whether a toast would be delivered rather than leaving it to be discovered when one is due.
        builder.AppendLine($"notifications: {Notifications.Describe()}");
        var access = OwnerOnlyAcl.CheckDirectory(Folders.Root);
        builder.AppendLine($"store access: {access.Result} ({access.Detail})");
        return builder.ToString();
    }

    /// <summary>
    /// Writes the diagnostics text where a person asked for it, atomically, and records that it happened. This is the
    /// same text the "Copy diagnostics" button puts on the clipboard, so a support message and a checked build show
    /// the same facts.
    /// </summary>
    public string WriteDiagnostics(string path, string? extra = null)
    {
        var full = System.IO.Path.GetFullPath(path);
        var text = Diagnostics();
        if (!string.IsNullOrEmpty(extra)) text += extra;
        AtomicFile.WriteAllText(full, text);
        _log.LogInformation("diagnostics written to {Path}", full);
        return full;
    }
    private static string Size(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none";
        }
        catch (IOException)
        {
            return "unreadable";
        }
    }

    /// <summary>Opens the store's folder in Explorer, the way the Mac's failure card offers "Show the folder".</summary>
    public void OpenStoreFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Folders.Root) { UseShellExecute = true });
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _log.LogWarning("could not open the store folder: {Message}", failure.Message);
        }
    }

    public void Dispose()
    {
        Hotkeys?.Dispose();
        Hotkeys = null;
        Sounds.Dispose();

        if (_disposed) return;
        _disposed = true;
        _instance.Dispose();
        _bridge.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _crashes.Dispose();
        _provider.Dispose();
        _file.Dispose();
    }
}
