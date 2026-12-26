using Cadence.Contracts;
using TaskStatus = Cadence.Contracts.TaskStatus;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Panel;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.ViewManagement;

namespace Cadence.UI.Screens.Panel;

/// <summary>
/// What the panel's controls do. The Mac splits this into <c>PanelView</c> (which reads the app) and <c>PanelHandlers</c>
/// (what each control calls); on Windows the view is given the handlers, so a capture harness can draw every state.
/// </summary>
public sealed class PanelHandlers
{
    public Action<string> Tick { get; set; } = _ => { };
    public Action Undo { get; set; } = () => { };

    /// <summary>Returns true when the line was logged. The kind is the one picked on the field's chip, if any: the Mac's
    /// <c>onLog(line, picked)</c> (TodayControls.swift:352-353), so a pick reaches the entry rather than only the picture.</summary>
    public Func<string, EntryKind?, Task<bool>> Log { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>
    /// The parser's answer for a typed line, which is the same answer the capture bar draws: <c>entry.parse</c>, read through the
    /// same adapter, so the panel's chips and the bar's cannot disagree. Null while nothing has been read, which is an empty field.
    /// </summary>
    public Func<string, Task<CaptureParseDto?>>? Parse { get; set; }

    /// <summary>Whether discreet mode is on, where a link is "Link" and never its name.</summary>
    public Func<bool> Discreet { get; set; } = () => false;

    public Action<PanelAction> Action { get; set; } = _ => { };
    public Action<PanelNoteButton> Note { get; set; } = _ => { };
    public Action WorkingAfterAll { get; set; } = () => { };
    public Action<DayState> DayOff { get; set; } = _ => { };
    public Action OpenToday { get; set; } = () => { };
    public Action OpenInsights { get; set; } = () => { };
    public Action OpenRecap { get; set; } = () => { };
    public Action Close { get; set; } = () => { };
}

/// <summary>
/// The menu-bar panel (docs/SPEC.md section 4.2): the plan first, a log field, and only the one action the day needs.
/// It draws a <see cref="PanelContent"/>, so every state is drawn from the same data the Mac draws from.
/// <para>
/// Two things are the port's own, and say so: the key hints name the Windows keys rather than the Mac's, and the tick's
/// dashed ring is expressed in stroke widths because WinUI measures dashes that way.
/// </para>
/// </summary>
public sealed class PanelView : UserControl
{
    private readonly PanelContent _content;
    private readonly PanelHandlers _handlers;
    private LogFieldBox? _field;
    private bool _logged;
    private readonly Dictionary<string, Button> _rows = [];
    private Button? _more;
    private PanelFocus? _focus;
    private readonly FrameworkElement? _tempo;

    private static CadenceTheme Theme => CadenceTheme.Current;

    public PanelView(PanelContent content, PanelHandlers? handlers = null, FrameworkElement? tempo = null)
    {
        _content = content;
        _handlers = handlers ?? new PanelHandlers();
        _tempo = tempo;

        Width = PanelMetrics.Width;
        HorizontalAlignment = HorizontalAlignment.Left;

        var body = new StackPanel { Spacing = 0 };
        body.Children.Add(Header());

        if (_content.Note is { } note)
        {
            var element = NoteView(note);
            element.Margin = new Thickness(0, PanelMetrics.Block, 0, 0);
            body.Children.Add(element);
        }

        if (Area() is { } area) body.Children.Add(area);

        var field = LogField();
        field.Margin = new Thickness(0, PanelMetrics.Block, 0, 0);
        body.Children.Add(field);

        if (_content.Action is { } action)
        {
            var button = ActionButton(action);
            button.Margin = new Thickness(0, CadenceSpace.S8, 0, 0);
            body.Children.Add(button);
        }

        var padded = new Border
        {
            Padding = new Thickness(PanelMetrics.Padding, PanelMetrics.Padding, PanelMetrics.Padding, 0),
            Child = body,
        };

        var root = new StackPanel { Spacing = 0 };
        root.Children.Add(padded);
        root.Children.Add(Footer());

        var ground = new Border
        {
            CornerRadius = new CornerRadius(CadenceRadius.Card),
            Background = Theme.ReduceTransparency ? Theme.ReducedGlass : Theme.Brush(CadenceColor.Card),
            Child = root,
        };
        Content = ground;

        // UI-PANEL-01's shadow is carried by the ShadowHost the panel's window wraps this view in, which also gives it the 48
        // points of margin the shadow needs; the ground itself stays a plain rounded border.

        AutomationProperties.SetName(this, "Cadence panel");

        // The panel's row keys are answered here rather than by the field, because they have to work wherever the keyboard
        // is inside the panel: the field first, then the rows it moves to.
        AddHandler(KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler(OnPanelKeyDown), handledEventsToo: true);
    }

    /// <summary>
    /// Up and down move between the log field and the rows the keyboard can reach, Ctrl+Enter runs the day's one action and
    /// Ctrl+O opens the window. The order and the edges are <see cref="PanelKeys"/>' own, so they are the Mac's and tested.
    /// </summary>
    private void OnPanelKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        var control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
        var controlDown = control.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        switch (e.Key)
        {
            case Windows.System.VirtualKey.Enter when controlDown:
                if (_content.Action is { } action)
                {
                    e.Handled = true;
                    _handlers.Action(action);
                }

                return;

            case Windows.System.VirtualKey.O when controlDown:
                e.Handled = true;
                _handlers.OpenToday();
                return;

            case Windows.System.VirtualKey.Down:
            case Windows.System.VirtualKey.Up:
                if (MoveFocus(e.Key == Windows.System.VirtualKey.Down ? 1 : -1)) e.Handled = true;
                return;
        }
    }

    /// <summary>Moves the keyboard to where <see cref="PanelKeys"/> says it goes, and puts the focus ring there.</summary>
    private bool MoveFocus(int step)
    {
        var target = PanelKeys.Move(_focus, step, _content);
        if (target is not { } next || next == _focus) return false;

        _focus = next;
        switch (next.Kind)
        {
            case PanelFocusKind.Log:
                _field?.Focus(FocusState.Programmatic);
                return true;
            case PanelFocusKind.Row when _rows.TryGetValue(next.RowId ?? string.Empty, out var row):
                row.Focus(FocusState.Programmatic);
                return true;
            case PanelFocusKind.More when _more is not null:
                _more.Focus(FocusState.Programmatic);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Tempo's slot in the header, at 44 points. It arrives in the constructor rather than as a property set afterwards:
    /// the header is built while the view is built, so a property set after that was read too late to be drawn - the panel
    /// showed no character at all, in the app and on every sheet, while the tree said one had been given.
    /// </summary>
    public FrameworkElement? Tempo => _tempo;

    private TextBlock Block(TypeToken token, string text) => CadenceTypeface.Current.Block(token, text);

    // MARK: header and note

    private FrameworkElement Header()
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S12, MinHeight = CadenceSize.PanelTempo };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (_content.ShowsTempo && _tempo is { } tempo)
        {
            tempo.Width = CadenceSize.PanelTempo;
            tempo.Height = CadenceSize.PanelTempo;
            Grid.SetColumn(tempo, 0);
            grid.Children.Add(tempo);
        }

        var words = new StackPanel { Spacing = 0 };
        var headline = Block(CadenceType.PanelHeadline, _content.Headline);
        headline.Foreground = Theme.Brush(CadenceColor.Ink);
        headline.MaxLines = 1;
        headline.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetHeadingLevel(headline, AutomationHeadingLevel.Level2);

        var line = Block(CadenceType.PanelLine, _content.Line);
        line.Foreground = Theme.Brush(CadenceColor.Ink2);
        line.MaxLines = 1;
        line.TextTrimming = TextTrimming.CharacterEllipsis;

        words.Children.Add(headline);
        words.Children.Add(line);
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);

        return grid;
    }

    private FrameworkElement NoteView(PanelNote note)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = Block(CadenceType.Comparison, note.Text);
        text.Foreground = Theme.Brush(CadenceColor.Ink2);
        text.MaxLines = 1;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 0);
        grid.Children.Add(text);

        var button = TextButton(note.ButtonTitle, CadenceType.PanelSmallStrong, PanelMetrics.SmallButton, CadenceColor.Ink);
        button.Click += (_, _) => _handlers.Note(note.Button);
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);

        return new Border
        {
            Height = PanelMetrics.Note,
            CornerRadius = new CornerRadius(CadenceRadius.Small),
            Background = Theme.Brush(CadenceColor.Line),
            Padding = new Thickness(CadenceSpace.S12, 0, CadenceSpace.S4, 0),
            Child = grid,
        };
    }

    // MARK: plan area

    private FrameworkElement? Area()
    {
        var area = _content.Area;
        switch (area.Kind)
        {
            case PanelAreaKind.Plan:
            {
                var head = SectionHead(area.Title ?? string.Empty, CountView(area));
                return Stack(new[] { head, RowList(area.Rows, area.MoreText) });
            }

            case PanelAreaKind.Carried:
            {
                var count = Block(CadenceType.PanelHead, area.Rows.Count.ToString());
                count.Foreground = Theme.Brush(CadenceColor.Ink2);
                count.VerticalAlignment = VerticalAlignment.Center;
                return Stack(new[] { SectionHead(area.Title ?? string.Empty, count), RowList(area.Rows, null) });
            }

            case PanelAreaKind.Enjoy:
            {
                var more = TextButton(PanelContent.WorkingAfterAll, CadenceType.PanelSmallStrong, PanelMetrics.SmallButton, CadenceColor.Ink);
                more.Click += (_, _) => _handlers.WorkingAfterAll();
                return EmptyLine(PanelContent.EnjoyText, more);
            }

            case PanelAreaKind.NoPlan:
                return EmptyLine(PanelContent.NoPlanText, null);

            default:
                return null;
        }
    }

    private static StackPanel Stack(IEnumerable<FrameworkElement> children)
    {
        var panel = new StackPanel { Spacing = 0 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private FrameworkElement SectionHead(string title, FrameworkElement trailing)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S4, Height = PanelMetrics.Head };
        grid.Margin = new Thickness(0, PanelMetrics.Block, 0, CadenceSpace.S2);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var head = Block(CadenceType.PanelHead, title);
        head.Foreground = Theme.Brush(CadenceColor.Ink2);
        head.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(head, AutomationHeadingLevel.Level3);
        Grid.SetColumn(head, 0);
        grid.Children.Add(head);

        trailing.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(trailing, 1);
        grid.Children.Add(trailing);

        return grid;
    }

    private FrameworkElement CountView(PanelArea area)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S2, VerticalAlignment = VerticalAlignment.Center };

        var count = area.Count ?? new PanelCount(0, 0, false);
        var text = Block(CadenceType.PanelHead, count.Text);
        text.Foreground = Theme.Brush(CadenceColor.Ink2);
        text.VerticalAlignment = VerticalAlignment.Center;

        // The count is a live region, so a tick is announced instead of only changing on screen: "Done, 3 of 5" reaches a
        // screen reader as a polite announcement, which is the Mac's VoiceOver behaviour for the same number. The name carries
        // the word "Done" because the visible text is a bare fraction, and a fraction read on its own says nothing.
        AutomationProperties.SetName(text, $"Done, {count.Done} of {count.Planned}");
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        text.Loaded += (_, _) => FrameworkElementAutomationPeer.FromElement(text)?
            .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        row.Children.Add(text);

        if (count.Held)
        {
            var undo = TextButton("Undo", CadenceType.PanelSmallStrong, PanelMetrics.Undo, CadenceColor.Ink);
            undo.Margin = new Thickness(0, 0, -CadenceSpace.S8, 0);
            undo.Click += (_, _) => _handlers.Undo();
            row.Children.Add(undo);
        }

        return row;
    }

    private FrameworkElement RowList(IReadOnlyList<PanelRow> rows, string? moreText)
    {
        var list = new StackPanel { Spacing = 0, Margin = new Thickness(-PanelMetrics.RowInset, 0, -PanelMetrics.RowInset, 0) };
        foreach (var row in rows) list.Children.Add(PlanRowView(row));

        if (moreText is { } more)
        {
            var button = TextButton(more, CadenceType.PanelSmall, PanelMetrics.Row, CadenceColor.Ink2, fullWidth: true);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Click += (_, _) => _handlers.OpenToday();
            _more = button;
            list.Children.Add(button);
        }

        return list;
    }

    private FrameworkElement PlanRowView(PanelRow row)
    {
        var interactive = row.Tickable || row.Held;
        var grid = new Grid { ColumnSpacing = CadenceSpace.S8, Height = PanelMetrics.Row };
        grid.Padding = new Thickness(PanelMetrics.RowInset, 0, PanelMetrics.RowInset, 0);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tick = TickMark(row.Status);
        tick.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(tick, 0);
        grid.Children.Add(tick);

        var title = Block(CadenceType.PanelRow, row.Title);
        title.Foreground = Theme.Brush(row.Status switch
        {
            TaskStatus.Done or TaskStatus.Slipped => CadenceColor.Ink2,
            TaskStatus.Dropped => CadenceColor.Ink3,
            _ => CadenceColor.Ink,
        });
        title.MaxLines = 1;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        if (row.Status == TaskStatus.Dropped) title.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);

        var surface = new Border
        {
            CornerRadius = new CornerRadius(CadenceRadius.Small),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = grid,
        };

        if (!interactive) return surface;

        // A row that can be pressed is a button, so the keyboard reaches it: Space and Enter press it, and it carries the
        // system's own focus ring rather than one drawn here.
        var button = new Button
        {
            Content = surface,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        // The content is a row, not a word, so the platform cannot name the button: it would announce "button" alone. The
        // row's own title is what a person would call it, and the state is what pressing it does.
        AutomationProperties.SetName(button, row.Held ? $"{row.Title}, held" : row.Title);
        surface.PointerEntered += (_, _) => surface.Background = Theme.Brush(CadenceColor.Line);
        surface.PointerExited += (_, _) => surface.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Click += (_, _) => _handlers.Tick(row.Id);
        _rows[row.Id] = button;
        AutomationProperties.SetName(button, $"{row.Title}, {StatusWord(row.Status)}");
        return button;
    }

    /// <summary>A task's state as it is said aloud, the same in the panel and in Today.</summary>
    private static string StatusWord(TaskStatus status) => status switch
    {
        TaskStatus.Done => "done",
        TaskStatus.Slipped => "slipped",
        TaskStatus.Dropped => "dropped",
        _ => "open",
    };

    /// <summary>
    /// The task glyph: a ring when open, filled with a check when done, dashed when slipped, a cross when dropped. Every
    /// state has its own form, so none relies on colour.
    /// </summary>
    private FrameworkElement TickMark(TaskStatus status)
    {
        var canvas = new Canvas { Width = PanelMetrics.Tick, Height = PanelMetrics.Tick };
        var stroke = CadenceIcon.Stroke(PanelMetrics.TickStroke, Theme.IncreaseContrast);
        var size = PanelMetrics.Tick - stroke;
        var inset = stroke / 2;

        switch (status)
        {
            case TaskStatus.Done:
            {
                canvas.Children.Add(new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = Theme.Brush(CadenceColor.Ink2),
                });
                var check = Glyph("\uE73E", CadenceColor.Card);
                check.VerticalAlignment = VerticalAlignment.Center;
                check.HorizontalAlignment = HorizontalAlignment.Center;
                check.Width = size;
                check.Height = size;
                canvas.Children.Add(check);
                break;
            }

            case TaskStatus.Dropped:
            {
                canvas.Children.Add(new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = Theme.Brush(CadenceColor.Track),
                });
                var cross = Glyph("\uE711", CadenceColor.Ink3);
                cross.Width = size;
                cross.Height = size;
                canvas.Children.Add(cross);
                break;
            }

            case TaskStatus.Slipped:
            {
                // The Mac dashes at 3 points on a 2-point stroke. WinUI measures dashes in multiples of the stroke, so the
                // same dash is 1.5 of it, with the same gap.
                var ring = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Stroke = Theme.Brush(CadenceColor.Ink3),
                    StrokeThickness = stroke,
                    StrokeDashArray = new DoubleCollection { 1.5, 1.5 },
                };
                Canvas.SetLeft(ring, inset);
                Canvas.SetTop(ring, inset);
                canvas.Children.Add(ring);
                break;
            }

            default:
            {
                var ring = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Stroke = Theme.Brush(CadenceColor.Ink3),
                    StrokeThickness = stroke,
                };
                Canvas.SetLeft(ring, inset);
                Canvas.SetTop(ring, inset);
                canvas.Children.Add(ring);
                break;
            }
        }

        return canvas;
    }

    private FrameworkElement Glyph(string code, ColorToken colour) => new FontIcon
    {
        FontFamily = new FontFamily("Segoe Fluent Icons"),
        FontSize = PanelMetrics.TickGlyph,
        Glyph = code,
        Foreground = Theme.Brush(colour),
    };

    private FrameworkElement EmptyLine(string text, FrameworkElement? trailing)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S8, Height = PanelMetrics.Note };
        grid.Margin = new Thickness(0, PanelMetrics.Block, 0, 0);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var words = Block(CadenceType.PanelRow, text);
        words.Foreground = Theme.Brush(CadenceColor.Ink2);
        words.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(words, 0);
        grid.Children.Add(words);

        if (trailing is not null)
        {
            trailing.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(trailing, 1);
            grid.Children.Add(trailing);
        }

        return grid;
    }

    // MARK: log field and action

    private FrameworkElement LogField()
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (_content.LogEnabled)
        {
            // One field, which owns its own line and parse: the chips are drawn from the parser's answer however the line arrived.
            var box = new LogFieldBox(
                CadenceType.PanelField.Size,
                Cadence.DesignSystem.Panel.AccessKeys.PanelLog,
                _logged ? PanelContent.LoggedPlaceholder : PanelContent.LogPlaceholder)
            {
                Parse = _handlers.Parse,
                Discreet = _handlers.Discreet,
            };
            // The key hint is what the chips replace: the Mac's own rule for this field.
            box.SetAfter(KeyHint("Ctrl+Alt+L"), LogFieldAfter.ReplacedByChips);
            box.Submitted += async (text, kind) =>
            {
                var logged = await _handlers.Log(text, kind);
                if (!logged) return;
                box.Clear();
                _logged = true;
                box.Placeholder = PanelContent.LoggedPlaceholder;
            };
            Grid.SetColumn(box, 0);
            Grid.SetColumnSpan(box, 2);
            grid.Children.Add(box);
            _field = box;
        }
        else
        {
            // A disabled field would grey the reason out; it is the one thing to read here.
            var off = Block(CadenceType.PanelField, PanelContent.LogOffPlaceholder);
            off.Foreground = Theme.Brush(CadenceColor.Ink2);
            off.MaxLines = 1;
            off.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(off, 0);
            grid.Children.Add(off);

            var hint = KeyHint("Ctrl+Alt+L");
            hint.Opacity = PanelMetrics.Disabled;
            hint.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(hint, 1);
            grid.Children.Add(hint);
        }

        return new Border
        {
            Height = PanelMetrics.Field,
            CornerRadius = new CornerRadius(CadenceRadius.Small),
            Background = Theme.Brush(CadenceColor.Line),
            Padding = new Thickness(CadenceSpace.S12, 0, CadenceSpace.S4, 0),
            Child = grid,
        };
    }

    /// <summary>
    /// Puts a line in the field, which is what a sheet or a kept draft does. The field parses it because setting the text parses -
    /// there is no second path here to keep in step.
    /// </summary>
    public void SetLine(string text) => _field?.Text = text;

    /// <summary>A key hint such as Ctrl+Alt+L. Decorative: the action it names carries its own words.</summary>
    private FrameworkElement KeyHint(string keys, bool inverted = false)
    {
        var text = Block(CadenceType.PanelKey, keys);
        text.Foreground = Theme.Brush(inverted ? CadenceColor.Canvas : CadenceColor.Ink2);
        text.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Height = PanelMetrics.Key,
            CornerRadius = new CornerRadius(CadenceRadius.Small),
            Padding = new Thickness(CadenceSpace.S6, 0, CadenceSpace.S6, 0),
            Background = inverted ? Theme.Tint(CadenceColor.Canvas, PanelMetrics.InvertedKey) : Theme.Brush(CadenceColor.Track),
            Child = text,
        };
    }

    private FrameworkElement ActionButton(PanelAction action)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = Block(CadenceType.PanelAction, action.Title);
        title.Foreground = Theme.Brush(CadenceColor.Canvas);
        title.MaxLines = 1;
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 0);
        grid.Children.Add(title);

        var hint = KeyHint("Ctrl+Enter", inverted: true);
        hint.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(hint, 1);
        grid.Children.Add(hint);

        var surface = new Border
        {
            Height = PanelMetrics.Action,
            CornerRadius = new CornerRadius(PanelMetrics.Action / 2),
            Background = Theme.Brush(CadenceColor.Ink),
            Padding = new Thickness(CadenceSpace.S16, 0, CadenceSpace.S6, 0),
            Child = grid,
        };

        surface.Tapped += (_, _) => _handlers.Action(action);
        AutomationProperties.SetName(surface, action.Title);
        AutomationProperties.SetHelpText(surface, $"Ctrl+Enter, Alt+{Cadence.DesignSystem.Panel.AccessKeys.PanelAction}");

        // The action is a Border rather than a Button, so it has no access key of its own: an Alt accelerator on the panel is the
        // same promise to a keyboard user, and it works wherever the keyboard is inside the panel.
        var key = new KeyboardAccelerator
        {
            Key = Windows.System.VirtualKey.A,
            Modifiers = Windows.System.VirtualKeyModifiers.Menu,
        };
        key.Invoked += (_, args) =>
        {
            args.Handled = true;
            _handlers.Action(action);
        };
        KeyboardAccelerators.Add(key);

        if (new UISettings().AnimationsEnabled)
        {
            var scale = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
            surface.RenderTransform = scale;
            surface.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            surface.PointerPressed += (_, _) => SetScale(scale, PanelMetrics.PressScale);
            surface.PointerReleased += (_, _) => SetScale(scale, 1);
            surface.PointerExited += (_, _) => SetScale(scale, 1);
        }

        return surface;
    }

    private static void SetScale(ScaleTransform scale, double value)
    {
        scale.ScaleX = value;
        scale.ScaleY = value;
    }

    // MARK: footer

    private FrameworkElement Footer()
    {
        var inner = new StackPanel { Spacing = 0 };
        inner.Children.Add(new Rectangle { Height = CadenceStroke.Hair, Fill = Theme.Brush(CadenceColor.Line) });

        var row = new Grid { ColumnSpacing = CadenceSpace.S2, Margin = new Thickness(0, CadenceSpace.S8, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var open = TextButton("Open Cadence", CadenceType.PanelSmall, PanelMetrics.Footer, CadenceColor.Ink2);
        open.Click += (_, _) => _handlers.OpenToday();
        Grid.SetColumn(open, 0);
        row.Children.Add(open);

        var insights = TextButton("Insights", CadenceType.PanelSmall, PanelMetrics.Footer, CadenceColor.Ink2);
        insights.Click += (_, _) => _handlers.OpenInsights();
        Grid.SetColumn(insights, 1);
        row.Children.Add(insights);

        var recap = TextButton("Recap", CadenceType.PanelSmall, PanelMetrics.Footer, CadenceColor.Ink2);
        recap.Click += (_, _) => _handlers.OpenRecap();
        Grid.SetColumn(recap, 2);
        row.Children.Add(recap);

        if (_content.ShowsDayOff)
        {
            var dayOff = TextButton("Day off", CadenceType.PanelSmall, PanelMetrics.Footer, CadenceColor.Ink2);
            var menu = new MenuFlyout();
            foreach (var (state, title) in new[]
                     {
                         (DayState.Leave, "Leave"),
                         (DayState.Sick, "Sick"),
                         (DayState.Holiday, "Holiday"),
                         (DayState.Weekend, "Weekend"),
                     })
            {
                var item = new MenuFlyoutItem { Text = title };
                var chosen = state;
                item.Click += (_, _) => _handlers.DayOff(chosen);
                menu.Items.Add(item);
            }

            dayOff.Flyout = menu;
            Grid.SetColumn(dayOff, 4);
            row.Children.Add(dayOff);
        }

        inner.Children.Add(row);

        return new Border
        {
            Padding = new Thickness(PanelMetrics.RowInset, PanelMetrics.Block, PanelMetrics.RowInset, PanelMetrics.RowInset),
            Child = inner,
        };
    }

    /// <summary>A small text button: Undo, Resume, Sources, Working after all, the footer and "2 more in Today".</summary>
    private Button TextButton(string label, TypeToken type, double height, ColorToken colour, bool fullWidth = false)
    {
        var text = Block(type, label);
        text.Foreground = Theme.Brush(colour);
        text.MaxLines = 1;
        text.VerticalAlignment = VerticalAlignment.Center;

        var button = new Button
        {
            Height = height,
            Padding = new Thickness(CadenceSpace.S8, 0, CadenceSpace.S8, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(CadenceRadius.Small),
            Content = text,
            HorizontalAlignment = fullWidth ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            HorizontalContentAlignment = fullWidth ? HorizontalAlignment.Left : HorizontalAlignment.Center,
        };
        // A button whose content is a TextBlock is not named by the platform, unlike one whose content is a string.
        AutomationProperties.SetName(button, label);

        button.PointerEntered += (_, _) =>
        {
            button.Background = Theme.Brush(CadenceColor.Line);
            text.Foreground = Theme.Brush(CadenceColor.Ink);
        };
        button.PointerExited += (_, _) =>
        {
            button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            text.Foreground = Theme.Brush(colour);
        };

        return button;
    }
}
