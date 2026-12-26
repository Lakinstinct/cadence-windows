using Cadence.Contracts;
using Cadence.DesignSystem.Capture;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cadence.UI.Components;

/// <summary>What the chips do to the element a host puts after them.</summary>
public enum LogFieldAfter
{
    /// <summary>The chips take its place while they are drawn: the panel's key hint.</summary>
    ReplacedByChips,

    /// <summary>It stays visible whether or not there are chips: Today's Log button.</summary>
    Always,
}

/// <summary>
/// One log field: the line, the parser's answer for it, and the two chips that answer draws (the Mac's field in the panel and on
/// Today, PanelView.swift:335-370 and TodayControls.swift:330-390).
///
/// The control owns the text, which is the point of it. <see cref="Text"/> is the only way to set a line, and it always parses: a
/// typed line, a pasted one, one restored from a draft and one a sheet sets all take the same path. Three surfaces had this fault in
/// one afternoon - the capture bar, then the panel, then Today - and each was fixed where it showed, by adding a parse call to the
/// caller. A caller that has to remember is the fault; here there is nothing to remember.
/// </summary>
public sealed class LogFieldBox : Grid
{
    private readonly TextBox _field;

    /// <summary>
    /// The line as a person sees it while the field is not being edited. A WinUI TextBox has no ellipsis of its own: it clips
    /// its words at its edge, which cut "Review the retry budget" to "Review the retry budge" on the panel's own sheet. The
    /// Mac's field is single-line, scrollable and truncating at the tail (CaptureBarView.swift:390-393), so this draws the
    /// same line with the ellipsis while the field is unfocused, and steps aside the moment the field takes the caret, where
    /// the TextBox scrolls sideways as the Mac's does.
    /// </summary>
    private readonly TextBlock _display = new()
    {
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    private readonly StackPanel _chips = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = CadenceSpace.S6,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly StackPanel _trailing = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = CadenceSpace.S6,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly LogFieldState _line;
    private FrameworkElement? _after;
    private LogFieldAfter _afterRule = LogFieldAfter.ReplacedByChips;
    // True while Text is setting the field, so the change event it may raise does not ask the parser a second time.
    private bool _setting;

    public LogFieldBox(double fontSize, string accessKey, string placeholder)
    {
        ColumnSpacing = CadenceSpace.S6;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _field = new TextBox
        {
            AccessKey = accessKey,
            PlaceholderText = placeholder,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontFamily = new FontFamily(CadenceTypeface.Current.FamilyFor(Face.Text)),
            FontSize = fontSize,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _trailing.Children.Add(_chips);
        Children.Add(_field);
        // The display sits over the field, in the field's own cell: one or the other is visible, never both.
        Children.Add(_display);
        AutomationProperties.SetAccessibilityView(_display, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        SetColumn(_trailing, 1);
        Children.Add(_trailing);

        _line = new LogFieldState();
        // Typing and setting both go through the same call: the change event is a notification, not the rule.
        _field.TextChanged += (_, _) =>
        {
            if (_setting) return;
            _ = ReparseAsync();
        };
        _field.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter) return;
            args.Handled = true;
            Submit();
        };
        // The trimmed line follows the words and the caret: shown whenever there are words and the field is not being edited.
        _field.TextChanged += (_, _) => SyncDisplay();
        _field.GotFocus += (_, _) => SyncDisplay();
        _field.LostFocus += (_, _) => SyncDisplay();
    }

    /// <summary>The parser this field asks. Setting it re-reads the current line, so a field wired after it was given one still draws.</summary>
    public Func<string, Task<CaptureParseDto?>>? Parse
    {
        get => _parse;
        set
        {
            _parse = value;
            _ = ReparseAsync();
        }
    }

    private Func<string, Task<CaptureParseDto?>>? _parse;

    /// <summary>Whether discreet mode is on, where a link is "Link" and never its name.</summary>
    public Func<bool> Discreet { get; set; } = () => false;

    /// <summary>
    /// Whether the field is showing its line trimmed with an ellipsis rather than letting the text box clip it. A sheet cannot
    /// see an ellipsis in the tree - the text is the same either way - so this is what a capture asserts, and the picture is
    /// what a person reads.
    /// </summary>
    public bool ShowsTrimmedLine => _display.Visibility == Visibility.Visible;

    private void SyncDisplay()
    {
        var trimmed = _field.Text.Length > 0 && _field.FocusState == FocusState.Unfocused;
        _display.Text = _field.Text;
        _display.Visibility = trimmed ? Visibility.Visible : Visibility.Collapsed;
        // The text box keeps its words and its caret while it is being edited; while it is not, its own clipped drawing steps
        // under the trimmed one so the two never show at once.
        _field.Opacity = trimmed ? 0 : 1;
    }

    /// <summary>The line. Setting it parses, whoever set it.</summary>
    public string Text
    {
        get => _field.Text;
        set
        {
            if (_field.Text == value) return;
            _setting = true;
            try
            {
                _field.Text = value;
            }
            finally
            {
                _setting = false;
            }

            // The set parses here, and not through the change event: a set that raises nothing - which is what a box not yet in the
            // tree does - would otherwise leave the chips empty, which is the fault this control exists to end.
            _ = ReparseAsync();
            // The trimmed line for the same reason: without this the display block stayed collapsed on a box set before it was
            // in the tree, so the field drew the text box's clipped line and no sheet could see the ellipsis at all.
            SyncDisplay();
        }
    }

    /// <summary>The field's own placeholder, which the panel changes once a line has landed.</summary>
    public string Placeholder
    {
        get => _field.PlaceholderText;
        set => _field.PlaceholderText = value;
    }

    /// <summary>
    /// Puts an element after the chips, with the rule that governs it. The rule is the host's to declare because the box cannot tell a
    /// hint from a control: the panel's key hint is replaced by the chips, and Today's Log button must stay visible or the field hides
    /// the one thing that submits the line. There is no setter without a rule, so a third host cannot inherit the panel's rule by
    /// accident - which is what happened when the box guessed and hid a button behind a condition it invented.
    /// </summary>
    public void SetAfter(FrameworkElement? element, LogFieldAfter rule)
    {
        if (_after is not null) _trailing.Children.Remove(_after);
        _after = element;
        _afterRule = rule;
        if (_after is not null) _trailing.Children.Add(_after);
        Draw();
    }

    /// <summary>Raised after the line changes, whoever changed it. A host that has a button beside the field listens to this.</summary>
    public event Action<string>? LineChanged;

    /// <summary>Raised when the line is submitted, with the kind picked on the chip if there is one.</summary>
    public event Action<string, EntryKind?>? Submitted;

    /// <summary>Submits the current line. A blank line submits nothing.</summary>
    public void Submit()
    {
        var text = _field.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        Submitted?.Invoke(text, _line.Picked);
    }

    /// <summary>Clears the line and the pick, which is what the Mac does once a line lands.</summary>
    public void Clear() => Text = string.Empty;

    /// <summary>Takes focus, which is what the panel does when it opens.</summary>
    public new bool Focus(FocusState state = FocusState.Programmatic) => _field.Focus(state);

    /// <summary>The kind picked on the chip, for a host that has to send it with the save.</summary>
    public EntryKind? Picked => _line.Picked;

    private async Task ReparseAsync()
    {
        _line.ParseWith(_parse);
        await _line.SetAsync(_field.Text);
        Draw();
        LineChanged?.Invoke(_field.Text);
    }

    /// <summary>Draws the chips the parser's answer makes, and the host's trailing element in the place they do not take.</summary>
    private void Draw()
    {
        _chips.Children.Clear();
        var chips = LogFieldChips.Build(_line.Answer, _line.Picked, Discreet(), picked =>
        {
            _line.Pick(picked);
            Draw();
        });

        foreach (var chip in chips) _chips.Children.Add(chip);

        // The host said which rule its element follows. The hint is what the panel's field gives up for the chips (the Mac's rule);
        // a control beside them stays, because a field that hides its own submit button the moment there is something to submit is
        // worse than one with no button at all.
        if (_after is not null)
        {
            _after.Visibility = _afterRule == LogFieldAfter.Always || chips.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }
}
