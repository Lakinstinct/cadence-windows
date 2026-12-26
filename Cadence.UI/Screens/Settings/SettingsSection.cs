using System.Diagnostics;
using Cadence.Contracts;
using Cadence.Platform;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Settings;
using Cadence.DesignSystem.Type;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Cadence.UI.Screens.Settings;

/// <summary>
/// Settings, wired to the core: it asks for the config, the collectors, the privacy facts and the store facts once, then
/// builds the eight panes from what came back.
///
/// A pane whose facts could not be read says so in the core's words rather than showing a plausible default. That matters
/// most on the privacy pane, where a blank would read as "this app talks to nothing".
/// </summary>
public sealed class SettingsSection : UserControl, ISection
{
    private static readonly string[] Panes =
        ["General", "Reminders", "Capture", "Sources", "Tickets", "Privacy", "Data", "About"];

    private readonly ICadenceBridge _bridge;
    private readonly SettingsSurface _surface;
    private readonly ContentControl _host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _notice;
    private readonly Grid _overlay = new() { Visibility = Visibility.Collapsed };
    private FrameworkElement? _sheet;
    private Action? _sheetPrimary;
    private IReadOnlyList<CollectorStatusDto> _collectors = [];
    private StoreFactsDto? _store;
    private PrivacyFactsDto? _privacy;

    public SettingsSection(ICadenceBridge bridge, SettingsSurface? surface = null)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _surface = surface ?? new SettingsSurface();
        _notice = CadenceTypeface.Current.Block(CadenceType.Body);
        _notice.Foreground = CadenceTheme.Current.Brush(CadenceColor.Warn);
        _notice.TextWrapping = TextWrapping.Wrap;
        _notice.Visibility = Visibility.Collapsed;
        _notice.Margin = new Thickness(CadenceSpace.WindowContent, CadenceSpace.S12, CadenceSpace.WindowContent, 0);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_notice, 0);
        root.Children.Add(_notice);
        Grid.SetRow(_host, 1);
        root.Children.Add(_host);

        // A sheet opens over the pane it came from, the way the Mac's Settings window presents one, and Escape closes it
        // from anywhere in the window rather than only when the sheet itself holds focus.
        _overlay.Background = new SolidColorBrush(Microsoft.UI.Colors.Black) { Opacity = 0.24 };
        Grid.SetRow(_overlay, 0);
        Grid.SetRowSpan(_overlay, 2);
        root.Children.Add(_overlay);
        AddHandler(KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);

        Content = root;
    }

    public async Task LoadAsync()
    {
        var id = Guid.NewGuid().ToString("N");
        var config = await _bridge.GetConfigAsync(new PlainRequest(id));
        var collectors = await _bridge.GetCollectorStatusAsync(new PlainRequest(Guid.NewGuid().ToString("N")));
        var privacy = await _bridge.GetPrivacyFactsAsync(new PlainRequest(Guid.NewGuid().ToString("N")));
        var store = await _bridge.GetStoreFactsAsync(new PlainRequest(Guid.NewGuid().ToString("N")));
        _collectors = collectors.Value ?? [];
        _store = store.Value;
        _privacy = privacy.Value;

        var problems = new List<string>();
        if (!config.IsOk) problems.Add(config.Error!.Message);
        if (!collectors.IsOk) problems.Add(collectors.Error!.Message);
        if (!privacy.IsOk) problems.Add(privacy.Error!.Message);
        if (!store.IsOk) problems.Add(store.Error!.Message);
        _notice.Text = string.Join("\n", problems);
        _notice.Visibility = problems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var panes = new Dictionary<string, IReadOnlyList<(string, string)>>(StringComparer.Ordinal);
        var c = config.Value;
        panes["General"] =
        [
            ("Day starts at", c is null ? NotAnswered : $"{c.DayBoundaryHour:00}:{c.DayBoundaryMinute:00}"),
            ("Wrap-up reminders", c is null || c.WrapTimes.Count == 0 ? NotAnswered : string.Join(", ", c.WrapTimes)),
            ("Notification titles", c is null ? NotAnswered : c.NotificationTitles ? "Shown" : "Hidden"),
            ("Sounds", c is null ? NotAnswered : c.Sounds.ToString()),
        ];
        panes["Reminders"] = c is null
            ? [("Reminders", NotAnswered)]
            : [.. c.Reminders.Select(r => (r.Kind.ToString(), r.At ?? r.After ?? NotAnswered))];
        panes["Capture"] =
        [
            ("Capture hotkey", c is null || c.HotkeyCapture.Length == 0 ? NotAnswered : c.HotkeyCapture),
            ("Quick note hotkey", c is null || c.HotkeyQuickNote.Length == 0 ? NotAnswered : c.HotkeyQuickNote),
            ("Discreet hotkey", c is null || c.HotkeyDiscreet.Length == 0 ? NotAnswered : c.HotkeyDiscreet),
        ];
        panes["Sources"] = collectors.Value is { } list
            ? [.. list.Select(x => (x.Title.Length == 0 ? x.Name : x.Title, $"{x.State} · {x.Reads}"))]
            : [("Sources", NotAnswered)];
        panes["Tickets"] = c is null ? [("Ticket rules", NotAnswered)] : [];

        panes["Data"] = store.Value is { } s
            ?
            [
                ("Folder", s.FolderDisplay),
                ("Size", s.Bytes is { } bytes ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : NotAnswered),
                ("Backups", s.Backups.Count.ToString()),
                ("Encrypted at rest", s.EncryptedAtRest ? "Yes" : "No"),
            ]
            : [("Store", NotAnswered)];


        var open = (_host.Content as SettingsView)?.CurrentPane;
        var view = new SettingsView(Panes, panes);

        // The panes with controls: the wrap-up times are chips, the shortcuts are recorders, and a source opens its own
        // sheet. Each change is written through the bridge and read back, so a pane shows the file rather than what was
        // asked for. Sources is drawn even when the config could not be read, because then it is the pane that has to say
        // so.
        view.ControlHandlers = Handlers(c);
        var controls = new Dictionary<string, IReadOnlyList<SettingsRow>>(StringComparer.Ordinal)
        {
            [SourcesPane] = SourcesRows(config.IsOk ? (collectors.IsOk ? null : collectors.Error!.Message) : config.Error!.Message),
            [DataPaneName] = DataRows(),
            [AboutPaneName] = AboutRows(),
            [GeneralPaneName] = GeneralRows(),
            [PrivacyPaneName] = PrivacyRows(c),
            ["Tickets"] = Cadence.DesignSystem.Settings.TicketPane.Rows(c?.Tickets),
        };
        if (c is not null)
        {
            controls["Reminders"] = ReminderRows(c);
            controls[CapturePane] = CaptureRows(c);
        }

        view.Controls = controls;

        // A change re-reads the config, so the pane a person is working in is the pane they come back to.
        if (open is not null && Panes.Contains(open)) view.Open(open);

        _host.Content = view;
    }

    /// <summary>The words a pane uses when the core had nothing to say about a row. Never a plausible default.</summary>
    private const string NotAnswered = "not answered by the core";

    /// <summary>The pane whose controls write a shortcut, and so the pane a refusal belongs to.</summary>
    private const string CapturePane = "Capture";

    /// <summary>The pane that opens a source sheet, and so the pane an approval or a run belongs to.</summary>
    private const string SourcesPane = "Sources";

    /// <summary>The pane that backs up, shows the folder and explains restoring.</summary>
    private const string DataPaneName = "Data";

    /// <summary>The pane that says what this build talks to.</summary>
    private const string AboutPaneName = "About";

    /// <summary>The pane whose switches are the login item and the streak.</summary>
    private const string GeneralPaneName = "General";

    /// <summary>The pane that says what is private and what is recorded.</summary>
    private const string PrivacyPaneName = "Privacy";

    /// <summary>A refusal or a failure from a pane's own control, shown in that pane rather than at the top of the window.</summary>
    private (string Pane, string Text, bool Good)? _paneNotice;

    /// <summary>The reminder times the pane offers before any it finds in the config.</summary>
    private static readonly string[] WrapPresets = ["17:00", "17:30", "18:00"];

    private IReadOnlyList<Cadence.DesignSystem.Settings.SettingsRow> ReminderRows(ConfigDto config) =>
    [
        .. Cadence.DesignSystem.Settings.ReminderPane.Rows(
            config.WrapTimes,
            Cadence.DesignSystem.Settings.SettingsChips.Shown(WrapPresets, config.WrapTimes),
            config.NotificationTitles,
            config.DayBoundaryHour,
            config.DayBoundaryMinute,
            config.Reminders),
        // The sentence about saving moved into ReminderPane.Rows, where the Mac's pane keeps its hints: a pane whose rows
        // stop short of its own sentences is a fragment, and a sheet that draws the rows has to be able to draw the whole
        // pane. What stays here is the one hint that cannot live in the design system at all, because it is a fact about this
        // machine rather than about the pane: what will actually happen when a reminder is due, and whether Windows can show
        // one. A machine without toasts says so rather than leaving the buttons to go missing silently.
        new Cadence.DesignSystem.Settings.SettingsHintRow(
            _surface.NotificationDelivery() is { } capability
                ? Cadence.DesignSystem.Notifications.NotificationDelivery.Explain(capability)
                : "This build has not asked Windows whether it can show reminders, so it will not claim to."),
    ];

    private SettingsView.Handlers Handlers(ConfigDto? config) => new()
    {
        RemoveTime = time =>
        {
            if (config is not null) _ = SetWrapTimesAsync(WrapTimes.Toggle(config.WrapTimes, time));
        },
        AddTime = (hour, minute) =>
        {
            if (config is not null) _ = SetWrapTimesAsync(WrapTimes.Add(config.WrapTimes, hour, minute));
        },
        Record = (row, binding) =>
        {
            if (config is not null) _ = SetHotkeyAsync(config, binding);
        },
        Source = OpenSource,
        Button = (row, label) => Press(label),
        Level = level =>
        {
            if (config is not null) _ = SetSoundLevelAsync(level);
        },
        Toggle = (row, isOn) =>
        {
            if (row.Key == "openAtLogin") _ = SetLoginAsync(isOn);
            else if (row.Key == "showStreak") SavePreferences(preferences => preferences with { ShowStreak = isOn });
            else if (row.Key == "showTempo") SavePreferences(preferences => preferences with { ShowTempo = isOn });
            else if (row.Key == "agentSound") SavePreferences(preferences => preferences with { AgentSound = isOn });
            else if (row.Key == "discreet") SavePreferences(preferences => preferences with { Discreet = isOn });
            else if (row.Key == "notificationTitles") _ = SetNotificationTitlesAsync(isOn);
            else if (row.Key == "checkForUpdates") _ = SetUpdateCheckAsync(isOn);
        },
    };

    /// <summary>The Sources pane: the rule, a problem if there is one, every source, then what the last action said.</summary>
    private IReadOnlyList<SettingsRow> SourcesRows(string? problem)
    {
        List<SettingsRow> rows = [.. SourcePane.Rows(_collectors, problem)];
        if (_paneNotice is { } notice && notice.Pane == SourcesPane)
        {
            rows.Add(new SettingsStatusRow("notice", notice.Text, notice.Good));
        }

        return rows;
    }

    /// <summary>
    /// Opens a source's sheet over the pane. Approving and running are the sheet's own two events; closing the sheet is
    /// the only thing Cancel does, so nothing is asked for by accident.
    /// </summary>
    private void OpenSource(SettingsSourceRowData row)
    {
        var sheet = new SourceSheetView(row);
        sheet.Cancelled += CloseSheet;
        sheet.Approved += () =>
        {
            CloseSheet();
            _ = ApproveAsync(row);
        };
        sheet.RunNow += () =>
        {
            CloseSheet();
            _ = RunNowAsync(row);
        };

        _sheet = sheet;
        _sheetPrimary = sheet.Primary;
        _overlay.Children.Clear();
        _overlay.Children.Add(sheet);
        _overlay.Visibility = Visibility.Visible;
    }

    /// <summary>Takes the sheet down. Every path out comes through here, so no sheet is left on screen or holding state.</summary>
    private void CloseSheet()
    {
        _overlay.Visibility = Visibility.Collapsed;
        _overlay.Children.Clear();
        _sheet = null;
        _sheetPrimary = null;
    }

    /// <summary>Escape closes the sheet; Ctrl+Enter does what the sheet's own primary does, as the Mac's Command-Return does.</summary>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_sheet is null) return;

        if (e.Key == VirtualKey.Escape)
        {
            CloseSheet();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            _sheetPrimary?.Invoke();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Approves the exact command the sheet showed. What is sent is the collector's own argv and environment keys, not a
    /// rebuilt command: the approval has to be of the thing that will run.
    /// </summary>
    private async Task ApproveAsync(SettingsSourceRowData row)
    {
        var collector = _collectors.FirstOrDefault(candidate => candidate.Name == row.Name);
        if (collector is null)
        {
            _paneNotice = (SourcesPane, $"{row.Title} is no longer in the config, so nothing was approved.", false);
            await LoadAsync();
            return;
        }

        var result = await _bridge.ApproveCollectorAsync(
            new ApproveCollectorRequest(Guid.NewGuid().ToString("N"), collector.Name, collector.Argv, collector.EnvKeys));

        _paneNotice = result is { IsOk: false }
            ? (SourcesPane, $"{row.Title} was not approved: {result.Error?.Message ?? "the core refused it"}.", false)
            : (SourcesPane, $"{row.Title} approved. It runs on the agent's next pass.", true);

        await LoadAsync();
    }

    /// <summary>Asks a source to run now. The run itself happens on the agent's side, so this reports the request, not a result.</summary>
    private async Task RunNowAsync(SettingsSourceRowData row)
    {
        var result = await _bridge.RunCollectorAsync(new RunCollectorRequest(Guid.NewGuid().ToString("N"), row.Name));

        _paneNotice = result is { IsOk: false }
            ? (SourcesPane, $"{row.Title} could not be asked to run. {result.Error?.Message ?? "Try again."}", false)
            : (SourcesPane, $"{row.Title} will run in a moment. Everything else keeps working.", true);

        await LoadAsync();
    }

    /// <summary>
    /// The Capture pane: the three shortcuts as recorders, then whatever the last attempt to change one had to say. The
    /// Mac's own two rows after the shortcuts - a statement that entries added after wrap-up are always marked, and the
    /// default kind - are not drawn here: nothing on this side has answered for either of them yet, and a pane is not the
    /// place to state a behaviour the core has not been asked about.
    /// </summary>
    private IReadOnlyList<SettingsRow> CaptureRows(ConfigDto config)
    {
        List<SettingsRow> rows = [.. Cadence.DesignSystem.Settings.CapturePane.Rows(
            HotkeyRows.From(config.HotkeyCapture, config.HotkeyQuickNote, config.HotkeyDiscreet))];
        if (_paneNotice is { } notice && notice.Pane == CapturePane)
        {
            // The refusal goes above the two stated rows, beside the shortcut it is about.
            rows.Insert(3, new SettingsStatusRow("hotkey", notice.Text, notice.Good));
        }

        return rows;
    }

    /// <summary>
    /// A new shortcut from the recorder. The rule refuses one that another action already holds, and the refusal is the
    /// pane's own note: a shortcut kept in two places would do the wrong thing at random, so nothing is written.
    /// </summary>
    private async Task SetHotkeyAsync(ConfigDto config, HotkeyBinding binding)
    {
        var held = HotkeyRows.From(config.HotkeyCapture, config.HotkeyQuickNote, config.HotkeyDiscreet)
            .Select(row => row.Binding)
            .ToList();

        var result = Cadence.DesignSystem.Settings.Hotkeys.Set(held, binding);
        if (!result.Accepted)
        {
            _paneNotice = (CapturePane, result.Clash ?? "That shortcut is already in use.", false);
            await LoadAsync();
            return;
        }

        var written = await _bridge.SetConfigAsync(
            new SetConfigRequest(Guid.NewGuid().ToString("N"), HotkeyRows.Patch(binding.Action, binding.Display)));

        _paneNotice = written is { IsOk: false }
            ? (CapturePane, written.Error?.Message ?? "The shortcut was not saved.", false)
            : null;

        await LoadAsync();
    }

    /// <summary>
    /// The Privacy pane: what is private by design, what presence records, and whether the log is encrypted at rest. The
    /// network facts stay on About, where the Mac keeps them.
    /// </summary>
    private IReadOnlyList<SettingsRow> PrivacyRows(ConfigDto? config) => [.. PrivacyPane.Rows(_store, config?.NotificationTitles)];

    /// <summary>
    /// The General pane. Its two switches are the settings this build has a surface for; the rest are sentences, because a
    /// switch that changed nothing would be worse than saying so.
    /// </summary>
    private IReadOnlyList<SettingsRow> GeneralRows()
    {
        var preferences = _surface.Preferences();
        var snapshot = new GeneralSnapshot(
            _surface.LoginItem(), preferences.ShowTempo, preferences.ShowStreak, preferences.AgentSound, preferences.Discreet, SoundLevel.Subtle,
            CheckForUpdates());

        List<SettingsRow> rows = [.. GeneralPane.Rows(snapshot)];
        if (_paneNotice is { } notice && notice.Pane == GeneralPaneName)
        {
            rows.Add(new SettingsStatusRow("notice", notice.Text, notice.Good));
        }

        return rows;
    }

    /// <summary>
    /// Turns the login item on or off through the app's own startup task. A refusal is the pane's note, and the pane then
    /// re-reads the login item, so a switch that did not take stays where the task actually is.
    /// </summary>
    private async Task SetLoginAsync(bool on)
    {
        var failure = _surface.SetLoginItem(on);
        _paneNotice = failure is null ? null : (GeneralPaneName, GeneralPane.LoginFailure(failure), false);
        await LoadAsync();
    }

    /// <summary>Saves a Windows preference and re-reads it, so the switch shows what was written rather than what was asked.</summary>
    private void SavePreferences(Func<WindowsPreferences, WindowsPreferences> change)
    {
        var failure = _surface.SavePreferences(change(_surface.Preferences()));
        _paneNotice = failure is null ? null : (GeneralPaneName, failure, false);
        _ = LoadAsync();
    }

    /// <summary>
    /// The About pane: the version, then what this build can reach. The network answers are the core's measurements, so a
    /// read that failed shows a dash on every row it would have answered rather than claiming the app talks to nothing.
    /// </summary>
    private IReadOnlyList<SettingsRow> AboutRows() =>
    [
        .. AboutPane.Rows(
            _privacy, AboutPane.Version(typeof(SettingsSection).Assembly.GetName().Version), CheckForUpdates(),
            _release?.Release?.Tag, _release?.Release?.PageUrl),
    ];

    /// <summary>The last update check's answer, kept so the About pane can show it without checking again.</summary>
    private UpdateFeed.UpdateResult? _release;

    /// <summary>Whether the update check is on. A host with no store answers no, which is also the default.</summary>
    private bool CheckForUpdates()
    {
        var path = _surface.UpdatePreferencesPath();
        return path is not null && UpdateCheck.Load(path).Enabled;
    }

    /// <summary>
    /// Turns the check on or off and, when it goes on, checks once now rather than a day later. The preference is written first, so a check
    /// that fails still leaves the switch where the person put it.
    /// </summary>
    private async Task SetUpdateCheckAsync(bool on)
    {
        var path = _surface.UpdatePreferencesPath();
        if (path is null)
        {
            _paneNotice = (GeneralPaneName, "This build has nowhere to keep that setting, so it was not changed.", false);
            await LoadAsync();
            return;
        }

        var preferences = UpdateCheck.Load(path);
        UpdateCheck.Save(path, on
            ? new UpdatePreferences(true, 0)
            : preferences with { Enabled = false });
        _release = on ? _surface.CheckForUpdates() : null;

        _paneNotice = _release switch
        {
            { Outcome: UpdateFeed.Outcome.Available, Release: { } release } =>
                (GeneralPaneName, $"{release.Tag} is available. The About pane names its page.", true),
            { Outcome: UpdateFeed.Outcome.UpToDate } =>
                (GeneralPaneName, "Checked: this is the newest published version.", true),
            { Outcome: UpdateFeed.Outcome.Failed, Problem: { } problem } =>
                (GeneralPaneName, $"The check could not be made: {problem}", false),
            _ => (GeneralPaneName, on ? "Check for updates is on." : "Check for updates is off. Nothing is requested.", true),
        };
        await LoadAsync();
    }

    /// <summary>The Data pane: the folder, the size, the newest backup, the three buttons and the Mac's hint.</summary>
    private IReadOnlyList<SettingsRow> DataRows()
    {
        List<SettingsRow> rows = [.. DataPane.Rows(_store, DateOnly.FromDateTime(DateTime.Now))];
        if (_paneNotice is { } notice && notice.Pane == DataPaneName)
        {
            rows.Add(new SettingsStatusRow("notice", notice.Text, notice.Good));
        }

        return rows;
    }

    /// <summary>One of the Data pane's three buttons. A label no action answers is ignored rather than guessed at.</summary>
    private void Press(string label)
    {
        switch (DataPane.Action(label))
        {
            case DataAction.BackUpNow:
                _ = BackUpNowAsync();
                break;
            case DataAction.ShowFolder:
                ShowInExplorer(_store?.FolderDisplay);
                break;
            case DataAction.Restore:
                OpenRestore();
                break;
            case DataAction.ExportData:
                _ = ExportDataAsync();
                break;
            case DataAction.DeleteAll:
                OpenDeleteAll();
                break;
        }
    }

    /// <summary>
    /// Raised when everything has been deleted, so the window can put the app back at first run: the file that records setup
    /// went with the rest, and a section that went on drawing the old day would be showing a log that is no longer there.
    /// </summary>
    public event Action? DataDeleted;

    /// <summary>
    /// Writes the export and says where it went. The core picks the name inside the exports folder, so two exports never
    /// overwrite each other and the pane reports the file the core actually wrote rather than one this side guessed.
    /// </summary>
    private async Task ExportDataAsync()
    {
        var result = await _bridge.ExportDataAsync(new ExportDataRequest(Guid.NewGuid().ToString("N")));

        _paneNotice = result is { IsOk: false }
            ? (DataPaneName, result.Error?.Message ?? "The export did not run.", false)
            : (DataPaneName, $"Exported {result.Value!.Files} files to {result.Value.Path}", true);

        await LoadAsync();
    }

    /// <summary>Opens the question before everything goes. It deletes nothing by itself.</summary>
    private void OpenDeleteAll()
    {
        var sheet = new DeleteAllSheetView(_store?.FolderDisplay ?? string.Empty, _store);
        sheet.Closed += CloseSheet;
        sheet.Confirmed += () => _ = DeleteAllAsync();

        _sheet = sheet;
        _sheetPrimary = CloseSheet;
        _overlay.Children.Clear();
        _overlay.Children.Add(sheet);
        _overlay.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Empties the store and hands the window back to first run. A refusal - a folder that is not this app's, or a file
    /// another process still holds open - stays on the pane in the core's words, because the log is still there.
    /// </summary>
    private async Task DeleteAllAsync()
    {
        CloseSheet();
        var result = await _bridge.DeleteAllDataAsync(new DeleteAllDataRequest(Guid.NewGuid().ToString("N")));
        if (result is { IsOk: false })
        {
            _paneNotice = (DataPaneName, result.Error?.Message ?? "Nothing was deleted.", false);
            await LoadAsync();
            return;
        }

        DataDeleted?.Invoke();
    }

    /// <summary>
    /// Today's backup now, through the same housekeeping job the background pass runs. Whether a new copy was made is the
    /// backup count before and after, so the pane says what happened rather than that something did.
    /// </summary>
    private async Task BackUpNowAsync()
    {
        var before = _store?.Backups.Count ?? 0;
        var result = await _bridge.RunHousekeepingAsync(new PlainRequest(Guid.NewGuid().ToString("N")));

        _paneNotice = result is { IsOk: false }
            ? (DataPaneName, $"{result.Error?.Message ?? "The backup did not run"}. Your log is unchanged.", false)
            : (DataPaneName, result.Value!.BackupCount > before
                ? "Backed up. Today's copy is saved."
                : "Today's backup was already there. Nothing was replaced.", true);

        await LoadAsync();
    }

    /// <summary>Opens the restore sheet over the pane. It lists the backups and restores nothing.</summary>
    private void OpenRestore()
    {
        var sheet = new RestoreSheetView(_store?.Backups, _store?.FolderDisplay ?? string.Empty, DateOnly.FromDateTime(DateTime.Now));
        sheet.Closed += CloseSheet;
        sheet.ShowBackup += path => ShowInExplorer(path);

        _sheet = sheet;
        _sheetPrimary = CloseSheet;
        _overlay.Children.Clear();
        _overlay.Children.Add(sheet);
        _overlay.Visibility = Visibility.Visible;
    }

    /// <summary>Shows a path where it lives. A path the shell refuses is said out loud rather than swallowed.</summary>
    private void ShowInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _paneNotice = (DataPaneName, $"That folder could not be opened: {failure.Message}", false);
            _ = LoadAsync();
        }
    }

    /// <summary>Writes the whole list of times, because a reminder list is a list and a patch of one time would race another.</summary>
    /// <summary>
    /// Saves the sound level to <c>config.json</c>, which is where the Mac keeps it and where the player reads it. A refusal is
    /// the pane's notice, not a silent revert: the chips re-read the config, so they show what is actually stored.
    /// </summary>
    private async Task SetSoundLevelAsync(SoundLevel level)
    {
        var result = await _bridge.SetConfigAsync(new SetConfigRequest(
            Guid.NewGuid().ToString("N"),
            new ConfigPatchDto(Sounds: level)));

        _notice.Text = result is { IsOk: false }
            ? result.Error?.Message ?? "The sound level was not saved."
            : "";
        _notice.Visibility = result is { IsOk: false } ? Visibility.Visible : Visibility.Collapsed;
        await LoadAsync();
    }

    private async Task SetNotificationTitlesAsync(bool shown)
    {
        var result = await _bridge.SetConfigAsync(new SetConfigRequest(
            Guid.NewGuid().ToString("N"),
            new ConfigPatchDto(NotificationTitles: shown)));

        if (result is { IsOk: false })
        {
            _notice.Text = result.Error?.Message ?? "Whether reminders name things was not saved.";
            _notice.Visibility = Visibility.Visible;
        }
        else
        {
            _notice.Visibility = Visibility.Collapsed;
        }

        await LoadAsync();
    }

    private async Task SetWrapTimesAsync(IReadOnlyList<string> times)
    {
        var reminders = times.Select(time => new ReminderDto(ReminderKind.Wrap, At: time)).ToList();
        var result = await _bridge.SetConfigAsync(new SetConfigRequest(
            Guid.NewGuid().ToString("N"),
            new ConfigPatchDto(Reminders: reminders, WrapTimes: times)));

        if (result is { IsOk: false })
        {
            _notice.Text = result.Error?.Message ?? "The reminder times were not saved.";
            _notice.Visibility = Visibility.Visible;
        }
        else
        {
            _notice.Visibility = Visibility.Collapsed;
        }

        await LoadAsync();
    }
}
