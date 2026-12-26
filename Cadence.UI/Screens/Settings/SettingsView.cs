using Cadence.Contracts;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Settings;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cadence.UI.Screens.Settings;

/// <summary>
/// Settings (the Mac's <c>Window/SettingsSection.swift</c> and <c>Settings/</c>): the eight panes down the left, their rows
/// on the right.
///
/// Every row is a fact the core answered — a boundary time, a hotkey, a collector's last run, the folder, the backup count.
/// Every pane that has editing controls now writes through the bridge and reads the answer back: the switches in General, the
/// wrap-time chips in Reminders, the recorders in Capture, the backup buttons in Data and the approvals in Sources. The panes
/// without controls are Privacy and Tickets, which read what the core answered.
/// </summary>
public sealed class SettingsView : UserControl
{
    private readonly StackPanel _nav = new() { Spacing = CadenceSpace.S2, Width = SettingsMetrics.NavWidth };
    private readonly StackPanel _rows = new() { Spacing = CadenceSpace.S8 };
    private readonly TextBlock _heading;
    private readonly Dictionary<string, Button> _navButtons = [];
    private readonly Dictionary<string, IReadOnlyList<(string Label, string Value)>> _panes;

    public SettingsView(IReadOnlyList<string> paneNames, Dictionary<string, IReadOnlyList<(string Label, string Value)>> panes)
    {
        ArgumentNullException.ThrowIfNull(paneNames);
        _panes = panes ?? throw new ArgumentNullException(nameof(panes));
        _heading = CadenceTypeface.Current.Block(CadenceType.Section);
        _heading.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink);

        foreach (var name in paneNames)
        {
            var button = new CadenceButton { Kind = ButtonKind.Quiet, Label = name, HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => Open(name);
            _navButtons[name] = button;
            _nav.Children.Add(button);
        }

        var body = new StackPanel
        {
            Spacing = CadenceSpace.S12,
            Margin = new Thickness(CadenceSpace.S24, 0, 0, 0),
            // The Mac's body cap: a wide window gets more margin, not longer lines. The pane sits at the left of its column,
            // where the Mac puts it, rather than floating in the middle.
            MaxWidth = SettingsMetrics.BodyMaxWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        body.Children.Add(_heading);
        body.Children.Add(_rows);

        var root = new Grid { Padding = new Thickness(CadenceSpace.WindowContent) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_nav, 0);
        root.Children.Add(_nav);
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body,
        };
        Grid.SetColumn(scroller, 1);
        root.Children.Add(scroller);
        Content = root;

        if (paneNames.Count > 0) Open(paneNames[0]);
    }

    /// <summary>
    /// Panes drawn from the row union, which is the panes that have controls. A pane here takes the control path; a pane that
    /// is not here keeps the read-only one, so the panes can move across one at a time.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<SettingsRow>> Controls { get; set; } =
        new Dictionary<string, IReadOnlyList<SettingsRow>>(StringComparer.Ordinal);

    /// <summary>What the controls in those panes do.</summary>
    public Handlers ControlHandlers { get; set; } = new();

    /// <summary>Which pane is showing, so a pane that re-reads its facts can come back to where the person was.</summary>
    public string? CurrentPane { get; private set; }

    /// <summary>Shows one pane. A pane with no rows says so rather than showing an empty card.</summary>
    public void Open(string pane)
    {
        if (Controls.TryGetValue(pane, out var controlled))
        {
            Show(pane, controlled, ControlHandlers);
            return;
        }

        _heading.Text = pane;
        CurrentPane = pane;
        _rows.Children.Clear();
        foreach (var (name, button) in _navButtons) button.IsEnabled = name != pane;

        if (!_panes.TryGetValue(pane, out var rows) || rows.Count == 0)
        {
            _rows.Children.Add(Text(CadenceType.Body, "Nothing to show here yet.", CadenceColor.Ink3));
            return;
        }

        foreach (var (label, value) in rows)
        {
            _rows.Children.Add(Row(label, value));
        }
    }

    private static UIElement Row(string label, string value)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S12, Height = CadenceSize.SettingsRow };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var name = Text(CadenceType.SettingsRow, label, CadenceColor.Ink2);
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 0);
        grid.Children.Add(name);

        var answer = Text(CadenceType.SettingsValue, value, CadenceColor.Ink);
        answer.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(answer, 1);
        grid.Children.Add(answer);
        return grid;
    }

    /// <summary>
    /// What a control in a pane does. The view draws and reports; the section owns the bridge, so a control never talks to
    /// the core itself and a pane can be drawn in a capture with handlers that do nothing.
    /// </summary>
    public sealed class Handlers
    {
        public Action<SettingsToggleRow, bool> Toggle { get; set; } = (_, _) => { };
        public Action<string> RemoveTime { get; set; } = _ => { };
        public Action<int, int> AddTime { get; set; } = (_, _) => { };
        public Action<SettingsButtonRow, string> Button { get; set; } = (_, _) => { };
        public Action<SettingsSourceRowData> Source { get; set; } = _ => { };
        public Action<SettingsHotkeyRow, HotkeyBinding> Record { get; set; } = (_, _) => { };

        /// <summary>A sound level was chosen. Null until a host wires it, so a capture draws the chips without pretending.</summary>
        public Action<SoundLevel>? Level { get; set; }
    }

    /// <summary>
    /// Shows a pane from the rows it is made of. This is the path a pane with controls takes: each row knows what it draws,
    /// so a switch is a switch and a chip is a chip rather than both being a line of text.
    /// </summary>
    public void Show(string pane, IReadOnlyList<SettingsRow> rows, Handlers? handlers = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var acts = handlers ?? new Handlers();

        _heading.Text = pane;
        CurrentPane = pane;
        _rows.Children.Clear();
        foreach (var (name, button) in _navButtons) button.IsEnabled = name != pane;

        if (rows.Count == 0)
        {
            _rows.Children.Add(Text(CadenceType.Body, "Nothing to show here yet.", CadenceColor.Ink3));
            return;
        }

        foreach (var row in rows) _rows.Children.Add(Draw(row, acts));
    }

    private UIElement Draw(SettingsRow row, Handlers handlers) => row switch
    {
        SettingsToggleRow toggle => ToggleRow(toggle, handlers),
        SettingsValueRow value => Row(value.Title, value.Value, value.Mono),
        SettingsSoundRow sound => Row("Sounds", sound.Level),
        SettingsLevelRow level => LevelRow(level, handlers),
        SettingsWrapTimesRow times => WrapTimesRow(times, handlers),
        SettingsHotkeyRow hotkey => HotkeyRow(hotkey, handlers),
        SettingsStatusRow status => StatusRow(status),
        SettingsHintRow hint => HintRow(hint),
        SettingsSourceRowData source => SourceRow(source, handlers),
        SettingsButtonRow buttons => ButtonRow(buttons, handlers),
        SettingsAboutHeaderRow about => AboutRow(about),
        _ => Row(row.Id, string.Empty),
    };

    private UIElement ToggleRow(SettingsToggleRow row, Handlers handlers)
    {
        var grid = LabelAndControl(row.Title, row.Detail);
        // The designed switch, not a bare ToggleSwitch: the bare one paints Windows' accent blue, which is the system's palette
        // and not this app's. CadenceToggle keeps the platform control for keyboard and automation and paints it brand.
        var toggle = CadenceToggle.Create();
        toggle.Label = row.Title;
        toggle.IsOn = row.IsOn;
        toggle.IsEnabled = row.Enabled;
        toggle.VerticalAlignment = VerticalAlignment.Center;
        toggle.Margin = new Thickness(0, 0, -CadenceSpace.S12, 0);
        toggle.Toggled += (_, _) => handlers.Toggle(row, toggle.IsOn);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        return grid;
    }

    /// <summary>The reminder chips: the presets and any configured time, each a chip that removes itself, then Add time.</summary>
    /// <summary>
    /// The sound level as three chips: off, subtle or full. The chip that matches the config is on, and pressing one asks the
    /// host to save it - the row does not decide whether the write landed.
    /// </summary>
    private UIElement LevelRow(SettingsLevelRow row, Handlers handlers)
    {
        var grid = LabelAndControl("Sound level", null);
        var chips = new CadenceWrapPanel { HorizontalAlignment = HorizontalAlignment.Right };

        foreach (var level in new[] { SoundLevel.Off, SoundLevel.Subtle, SoundLevel.Full })
        {
            var chip = new CadenceFilterChip { Label = LevelName(level), IsOn = row.Selected == level };
            var chosen = level;
            chip.Click += (_, _) => handlers.Level?.Invoke(chosen);
            chips.Children.Add(chip);
        }

        Grid.SetColumn(chips, 1);
        grid.Children.Add(chips);
        return grid;
    }

    /// <summary>The Mac's three words for the level.</summary>
    public static string LevelName(SoundLevel level) => level switch
    {
        SoundLevel.Off => "Off",
        SoundLevel.Full => "Full",
        _ => "Subtle",
    };

    private UIElement WrapTimesRow(SettingsWrapTimesRow row, Handlers handlers)
    {
        var grid = LabelAndControl("Wrap-up reminders", null);
        var chips = new CadenceWrapPanel { HorizontalAlignment = HorizontalAlignment.Right };

        foreach (var time in row.Shown)
        {
            var chip = new CadenceFilterChip { Label = time, IsOn = row.Selected.Contains(time) };
            var at = time;
            chip.Click += (_, _) => handlers.RemoveTime(at);
            chips.Children.Add(chip);
        }

        var add = new CadenceButton { Kind = ButtonKind.Quiet, Label = "Add time", Height = CadenceSize.Chip };
        add.Click += (_, _) => handlers.AddTime(18, 30);
        chips.Children.Add(add);

        Grid.SetColumn(chips, 1);
        grid.Children.Add(chips);
        return grid;
    }

    /// <summary>
    /// A shortcut, as the recorder: the chip shows the chord the config holds and takes a new one when it is pressed. The
    /// recorder reports the chord; whether it may be used is the rule's answer, not the chip's.
    /// </summary>
    private static UIElement HotkeyRow(SettingsHotkeyRow row, Handlers handlers)
    {
        var grid = LabelAndControl(row.Title, null);
        var recorder = new HotkeyRecorder(row.Binding.Action, row.Title, row.Binding.Display, binding => handlers.Record(row, binding))
        {
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(recorder, 1);
        grid.Children.Add(recorder);
        return grid;
    }

    private UIElement StatusRow(SettingsStatusRow row) => new Border
    {
        CornerRadius = new CornerRadius(CadenceRadius.Small),
        Background = CadenceTheme.Current.Brush(row.Good ? CadenceColor.Good : CadenceColor.Warn),
        Padding = new Thickness(CadenceSpace.S12, CadenceSpace.S8, CadenceSpace.S12, CadenceSpace.S8),
        Child = Text(CadenceType.SettingsState, row.Text, CadenceColor.Canvas),
    };

    private UIElement HintRow(SettingsHintRow row) => Text(CadenceType.SettingsState, row.Text, CadenceColor.Ink3);

    /// <summary>
    /// A source as the Mac draws it: its title, the exact command in mono, what it reads, then where it stands and the one
    /// action that stands offers. The command is truncated at its end rather than its start so the program stays readable.
    /// </summary>
    private UIElement SourceRow(SettingsSourceRowData row, Handlers handlers)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S12, MinHeight = CadenceSize.SettingsRow };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        words.Children.Add(Text(CadenceType.SettingsRow, row.Title, CadenceColor.Ink));
        if (row.Command.Length > 0)
        {
            var command = Text(CadenceType.SettingsCode, row.Command, CadenceColor.Ink3);
            command.TextTrimming = TextTrimming.CharacterEllipsis;
            command.MaxLines = 1;
            words.Children.Add(command);
        }

        if (row.Reads.Length > 0) words.Children.Add(Text(CadenceType.SettingsState, row.Reads, CadenceColor.Ink3));
        Grid.SetColumn(words, 0);
        grid.Children.Add(words);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = CadenceSpace.S8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        right.Children.Add(Text(CadenceType.SettingsState, row.State, StateColour(row.Level)));

        var button = new CadenceButton
        {
            Kind = row.Action == SourceAction.Approve ? ButtonKind.Primary : ButtonKind.Secondary,
            Label = SourcePane.ActionLabel(row.Action),
            Height = CadenceSize.ControlSecondary,
        };
        button.Click += (_, _) => handlers.Source(row);
        right.Children.Add(button);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>A source's state in its own colour: good when it is fine, warn when it is failing or cannot run.</summary>
    private static ColorToken StateColour(CollectorState level) => level switch
    {
        CollectorState.Ok => CadenceColor.Good,
        CollectorState.Failing or CollectorState.Invalid => CadenceColor.Warn,
        _ => CadenceColor.Ink3,
    };

    private UIElement ButtonRow(SettingsButtonRow row, Handlers handlers)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S8 };
        foreach (var label in row.Buttons)
        {
            var button = new CadenceButton { Kind = ButtonKind.Secondary, Label = label, Height = CadenceSize.ControlSecondary };
            var name = label;
            button.Click += (_, _) => handlers.Button(row, name);
            line.Children.Add(button);
        }

        return line;
    }

    private UIElement AboutRow(SettingsAboutHeaderRow row) => Text(CadenceType.SettingsProduct, row.Version, CadenceColor.Ink);

    /// <summary>A row with a name and a detail on the left, and whatever the control is on the right.</summary>
    private static Grid LabelAndControl(string title, string? detail)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S12, MinHeight = CadenceSize.SettingsRow };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Text(CadenceType.SettingsRow, title, CadenceColor.Ink2));
        if (detail is { Length: > 0 } line) words.Children.Add(Text(CadenceType.SettingsState, line, CadenceColor.Ink3));
        Grid.SetColumn(words, 0);
        grid.Children.Add(words);

        return grid;
    }

    private static UIElement Row(string label, string value, bool mono = false)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S12, MinHeight = CadenceSize.SettingsRow };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var name = Text(CadenceType.SettingsRow, label, CadenceColor.Ink2);
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 0);
        grid.Children.Add(name);

        var answer = Text(mono ? CadenceType.SettingsCode : CadenceType.SettingsValue, value, CadenceColor.Ink);
        answer.VerticalAlignment = VerticalAlignment.Center;
        answer.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(answer, 1);
        grid.Children.Add(answer);
        return grid;
    }

    private static TextBlock Text(TypeToken token, string text, ColorToken colour)
    {
        var block = CadenceTypeface.Current.Block(token, text);
        block.Foreground = CadenceTheme.Current.Brush(colour);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }
}
