using Cadence.Contracts;
using Cadence.DesignSystem;
using Cadence.DesignSystem.Capture;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Cadence.UI.Tempo;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Cadence.UI.Screens.Capture;

/// <summary>
/// The floating capture bar's content (the Mac's <c>CaptureBarView</c>): one line to type, the chips the core's parser read
/// from it, and the line under the field that says what is missing or what went wrong.
///
/// The rules live in <see cref="CaptureBar"/>, which is tested without a window; this draws them and routes the keys. The
/// chips are never built here: each one is a <see cref="CaptureChipDto"/> from <c>entry.parse</c>, so the bar and the CLI
/// cannot disagree about what a line says.
///
/// What this does not do yet, said rather than implied: the kind chip does not cycle, no chip opens for an inline edit, and
/// the duplicate offer is not shown because the core does not send one (its contract always answers with none). The Mac has
/// all three; until then the chips read the line and nothing more.
/// </summary>
public sealed class CaptureBarView : UserControl
{
    /// <summary>
    /// The app icon's slot on the line row, in points. The Mac's own number (CaptureBarView.Layout.icon = 26, drawn with
    /// TempoAppIcon(size: 26) from main.swift:302), kept here as a constant rather than read from a token because the Mac
    /// keeps it in the view's own Layout too.
    /// </summary>
    private const double IconSlot = 26;

    private readonly TextBox _field;

    /// <summary>
    /// The line as a person sees it while the bar's field is not being edited. The Mac's field truncates at the tail with an
    /// ellipsis when it is unfocused and scrolls while it is edited (CaptureBarView.swift:390-393); a WinUI text box only
    /// clips, so the same block that carries the panel's line carries this one. It is out of the accessibility tree: the field
    /// itself holds the words.
    /// </summary>
    private readonly TextBlock _trimmed = new()
    {
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };

    private readonly Grid _fieldSlot = new();
    private readonly CadenceWrapPanel _chips = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _message;
    private readonly TextBlock _hint;
    private readonly StackPanel _column = new() { Spacing = CadenceSpace.S8 };
    private IReadOnlyList<CaptureChipDto> _current = [];
    private int? _focused;
    private DuplicateOfferDto? _offer;
    private string? _answered;
    /// <summary>Whether the text box raised TextChanged for the set that is happening now.</summary>
    private bool _textChangedRan;
    private readonly Border _offerRow;
    private readonly TextBlock _offerText;

    public CaptureBarView()
    {
        _field = new TextBox
        {
            PlaceholderText = "Log something",
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontFamily = new FontFamily(CadenceTypeface.Current.FamilyFor(Face.Text)),
            FontSize = CadenceType.PanelField.Size,
            VerticalAlignment = VerticalAlignment.Center,
            AcceptsReturn = false,
        };
        // The line's type is the Mac's own capture field token: 18/24 at weight 500 (CadenceType.CaptureField, which is
        // CaptureBarView.Layout.field). It was set to PanelField, the body token at 14/20, so the row's own words - "one line,
        // 18/24 medium" - were not what the bar drew. The trimmed line that stands in for the field while it is unfocused is set
        // in the same token: the bar has one line, and it must not change size when the keyboard leaves it.
        var fieldType = CadenceTypeface.Current.Block(CadenceType.CaptureField);
        _field.FontSize = fieldType.FontSize;
        _field.FontWeight = fieldType.FontWeight;
        _field.CharacterSpacing = fieldType.CharacterSpacing;
        _trimmed.FontFamily = fieldType.FontFamily;
        _trimmed.FontSize = fieldType.FontSize;
        _trimmed.FontWeight = fieldType.FontWeight;
        _trimmed.CharacterSpacing = fieldType.CharacterSpacing;
        _trimmed.LineHeight = fieldType.LineHeight;
        _trimmed.LineStackingStrategy = fieldType.LineStackingStrategy;
        _trimmed.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink);

        _field.TextChanged += async (_, _) =>
        {
            _textChangedRan = true;
            await Parsed();
        };
        _field.KeyDown += OnFieldKeyDown;
        AutomationProperties.SetName(_field, "Log something");
        // The trimmed line follows the words and the caret, so the field shows an ellipsis while it is idle and scrolls while
        // it is edited, which is the Mac's own behaviour for this field.
        _field.TextChanged += (_, _) => SyncTrimmed();
        _field.GotFocus += (_, _) => SyncTrimmed();
        _field.LostFocus += (_, _) => SyncTrimmed();
        _fieldSlot.Children.Add(_field);
        _fieldSlot.Children.Add(_trimmed);
        AutomationProperties.SetAccessibilityView(_trimmed, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);

        // The line row is the Mac's own three parts: the app's face in a 26-point slot, the field, and the Return key hint
        // (CaptureBarView.swift:55-62, Layout.icon = 26, and main.swift:302 draws TempoAppIcon(size: 26) in that slot). The
        // icon is out of the accessibility tree here as it is on the Mac, which hides the slot (accessibilityHidden(true)),
        // so a reader hears the field and the key's own label rather than a drawing with no words on it.
        var icon = new TempoAppIcon(IconSlot) { VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Grid.SetColumn(icon, 0);

        Grid.SetColumn(_fieldSlot, 1);

        var keyCap = KeyCap("\u21A9", "Return saves");
        keyCap.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(keyCap, 2);

        var lineRow = new Grid { ColumnSpacing = CadenceSpace.S8, VerticalAlignment = VerticalAlignment.Center };
        lineRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lineRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lineRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lineRow.Children.Add(icon);
        lineRow.Children.Add(_fieldSlot);
        lineRow.Children.Add(keyCap);
        AutomationProperties.SetAccessibilityView(lineRow, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content);

        // The hint under the bar: what the keys do, and what saving means. It is the Mac's own line and it stands while the bar
        // is open, so it is drawn once here and only its words change.
        _hint = CadenceTypeface.Current.Block(CadenceType.Comparison, CaptureBar.Hint);
        _hint.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink3);
        _hint.TextWrapping = TextWrapping.Wrap;

        // The status line starts empty. It used to start holding the empty-line message, so the bar told a person with a line
        // typed in it to write a few words first. The message belongs to the moment a save is refused, not to the bar's birth.
        _message = CadenceTypeface.Current.Block(CadenceType.Comparison, string.Empty);
        _message.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink3);
        _message.TextWrapping = TextWrapping.Wrap;
        _message.Visibility = Visibility.Collapsed;

        // The duplicate offer, between the field and the chips: the core's own sentence, and the two answers it names.
        _offerText = CadenceTypeface.Current.Block(CadenceType.Comparison, string.Empty);
        _offerText.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink2);
        _offerText.TextWrapping = TextWrapping.Wrap;
        _offerText.VerticalAlignment = VerticalAlignment.Center;

        var link = new Button { Content = CaptureBar.LinkThemText };
        link.Click += (_, _) => LinkThem();
        var separately = new Button { Content = CaptureBar.LogSeparatelyText };
        separately.Click += async (_, _) => await LogSeparately();

        var offerAnswers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S8 };
        offerAnswers.Children.Add(link);
        offerAnswers.Children.Add(separately);

        var offerColumn = new StackPanel { Spacing = CadenceSpace.S4 };
        offerColumn.Children.Add(_offerText);
        offerColumn.Children.Add(offerAnswers);

        _offerRow = new Border
        {
            Child = offerColumn,
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(0, CadenceSpace.S4, 0, 0),
        };
        _column.Children.Add(_offerRow);
        _column.Children.Add(lineRow);
        _column.Children.Add(_chips);
        _column.Children.Add(_message);
        _column.Children.Add(_hint);

        var surface = new CadenceSurface
        {
            Kind = SurfaceKind.Card,
            InnerPadding = new Thickness(CadenceSpace.S16),
            Inner = _column,
        };
        Content = surface;

        // UI-CAP-01's shadow is carried by the ShadowHost the bar's window wraps this view in, which also gives it the 48 points
        // of margin the shadow needs; the bar itself keeps its 620 width.

        Loaded += (_, _) =>
        {
            if (AutoFocus) FocusField();
        };
    }

    /// <summary>
    /// Whether the bar takes the keyboard when it appears. True in the app, where the bar opens so a line can be typed, and
    /// false for a capture sheet that has to show the bar at rest: a focused field shows its text box and scrolls, and the
    /// trimmed line with its ellipsis is what the unfocused bar draws (the Mac's lineBreakMode, CaptureBarView.swift:390-393).
    /// </summary>
    public bool AutoFocus { get; set; } = true;

    /// <summary>Reads a line through the core's parser. The host owns the bridge call; the view owns the drawing.</summary>
    public Func<string, Task<CaptureParseDto?>>? Parse { get; set; }

    /// <summary>Saves the line. Returns null when it landed, or the words to show under the field when it did not.</summary>
    public Func<string, Task<string?>>? Save { get; set; }

    /// <summary>
    /// The last line logged today, for the up arrow. The host answers it, because the last entry is the store's business and
    /// the bar only knows what it was given.
    /// </summary>
    public Func<Task<string?>>? LastLine { get; set; }

    /// <summary>Takes back the entry the up arrow brought into the bar, once its new version is saved.</summary>
    public Func<Task>? DismissRecalled { get; set; }

    /// <summary>
    /// The kind the bar is opened for: a quick note starts as a note, a capture starts with none, so the parser reads the kind
    /// from the words. It is sent with the parse and with the save, so both agree about what the line is.
    /// </summary>
    public EntryKind? KindHint { get; set; }

    /// <summary>
    /// Whether discreet mode is on, which the up arrow respects: a title is never put back on screen. The host answers it,
    /// because discreet mode is a setting and not a property of this view.
    /// </summary>
    public Func<bool> Discreet { get; set; } = () => false;

    /// <summary>Whether the line in the field came back from the up arrow and still has to take the old one's place.</summary>
    private bool _recalled;

    /// <summary>Raised when the bar should close: Escape, or a save that landed.</summary>
    public event Action? Closed;

    /// <summary>The line as it stands.</summary>
    public string Text => _field.Text;

    /// <summary>Sets the line, as reopening the bar with a kept draft does. The parser runs from the text change, as it does on typing.</summary>
    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var changed = !string.Equals(_field.Text, text, StringComparison.Ordinal);
        _textChangedRan = false;
        _field.Text = text;
        _field.SelectionStart = text.Length;
        // The parse is run here when the set did not raise TextChanged, which is what this method promises. A text box that is
        // not in the tree yet has no template applied, and a programmatic set on it raises nothing: a bar built and given its
        // line before it is shown - a harness sheet, or a bar reopened with a kept draft - therefore kept an empty chip row,
        // and the sheet drew a bar with no chips on it while the run said only that three words were missing.
        if (Cadence.DesignSystem.Capture.CaptureBar.ParsesOnSet(changed, _textChangedRan)) _ = Parsed();
        // The trimmed line is decided here as well as on the change event, for the same reason the parse is: a set on a field
        // that is not in the tree yet raises nothing, so a bar given its line before it is shown - a capture sheet, or the bar
        // reopened with a kept draft - would show the text box's own clipped drawing instead of the trimmed line.
        SyncTrimmed();
    }

    /// <summary>Puts the bar in front of the person with the caret in the field.</summary>
    public void FocusField() => _field.Focus(FocusState.Programmatic);

    private async Task Parsed()
    {
        if (Parse is null) return;
        var answer = await Parse(_field.Text);
        _current = CaptureBar.Chips(answer?.Chips);
        _offer = CaptureBar.Offer(answer?.DuplicateOffers);
        DrawChips();
        DrawOffer();
        ShowMessage(CaptureBar.Message(_field.Text, null));
    }

    /// <summary>Shows the duplicate offer while it stands, and takes it away once it is answered or the line changes.</summary>
    private void DrawOffer()
    {
        if (!CaptureBar.OfferStands(_offer, _answered) || _offer is not { } offer)
        {
            _offerRow.Visibility = Visibility.Collapsed;
            return;
        }

        _offerText.Text = offer.Message.Length > 0
            ? offer.Message
            : $"Looks like the same entry already found: {offer.Title}.";
        _offerRow.Visibility = Visibility.Visible;
    }

    /// <summary>Link them: the found entry already counts, so nothing is written and the bar closes.</summary>
    private void LinkThem()
    {
        _answered = _offer?.EntryId;
        DrawOffer();
        Closed?.Invoke();
    }

    /// <summary>Log separately: the line is written as its own entry, and the offer does not come back for it.</summary>
    private async Task LogSeparately()
    {
        _answered = _offer?.EntryId;
        DrawOffer();
        await SaveNow(keepOpen: false);
    }

    private void DrawChips()
    {
        _chips.Children.Clear();
        foreach (var chip in _current)
        {
            // The chip carries the two facts the Mac draws it from: the family, which is the dot before the label, and whether its value
            // is a figure - a ticket, a time - which is the face the value is set in (CaptureBarView.swift:207-214).
            var drawn = new CadenceChip
            {
                Text = ChipText(chip),
                Family = chip.Family is { } family ? FamilyOf(family) : null,
                IsFigure = chip.IsFigure,
            };
            // The kind chip is the one chip a click changes, and it changes the kind rather than the words: the Mac's rule, and the
            // reason the chip is a button and the others are not (CaptureBarModel.swift:156-170, CaptureAdapter.swift:31-32). Every
            // other chip edits inline, which needs the chip's character range in the line - the contract does not carry one, which is
            // the same gap that stops Backspace removing a chip (UI-CAP-13).
            if (Cadence.DesignSystem.Capture.CaptureBar.Cycles(chip))
            {
                drawn.Clickable = () => CycleKind();
            }
            // The name is the chip's whole visible words, not its label alone. A chip whose name is "ticket" tells a screen
            // reader nothing about the ticket, and an expectation written against names could not tell a chip that read the
            // line from one that read nothing: "ticket" is present either way, "ticket ACME-482913 assigned" is not.
            AutomationProperties.SetName(drawn, ChipText(chip));
            _chips.Children.Add(drawn);
        }

        // The bar grows as its chips wrap, which is what the Mac does: the window is placed once, so the one thing that can make
        // it taller is the chip row growing a line, and this is the only place that happens. The host asks for the new height
        // rather than the view resizing itself, because a view inside a window cannot move that window.
        HeightWanted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raised when the chip row has changed, which is when the bar may need to be taller. The host measures and resizes; nothing
    /// here touches a window.
    /// </summary>
    public event EventHandler? HeightWanted;

    /// <summary>
    /// How tall the bar's content wants to be at the width it has, measured rather than guessed: the column's own desired height.
    /// Zero before the first layout, which the host reads as "not yet".
    /// </summary>
    public double WantedHeight
    {
        get
        {
            var width = ActualWidth > 0 ? ActualWidth : Cadence.DesignSystem.Capture.CaptureBar.BarWidth;
            _column.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            return _column.DesiredSize.Height;
        }
    }

    /// <summary>
    /// The kind chip's click: the next kind in the Mac's own cycle, held as the bar's kind so the next parse reads it. The bar keeps the
    /// kind rather than the words because the kind is the one thing a person can change without retyping the line.
    /// </summary>
    public void CycleKind()
    {
        KindHint = Cadence.DesignSystem.Capture.CaptureBar.NextKind(KindHint ?? CurrentKind() ?? EntryKind.WorkDone);
        _ = Parsed();
    }

    /// <summary>The kind the chips are currently showing, read back from the parse rather than guessed at.</summary>
    private EntryKind? CurrentKind()
    {
        foreach (var chip in _current)
        {
            if (chip.Type != CaptureChipType.Kind) continue;
            return Enum.TryParse<EntryKind>(chip.Value, ignoreCase: true, out var kind) ? kind : null;
        }

        return null;
    }

    /// <summary>
    /// The contract's family as the design system's own work family, so a chip's dot and a row's dot in Today are the same colour for the
    /// same family. The two enums are separate because the contract is the core's; this is the one place they meet in the bar.
    /// </summary>
    private static Cadence.DesignSystem.Colour.WorkFamily FamilyOf(Family family) => family switch
    {
        Family.Review => Cadence.DesignSystem.Colour.WorkFamily.Review,
        Family.Initiative => Cadence.DesignSystem.Colour.WorkFamily.Initiative,
        Family.Ownership => Cadence.DesignSystem.Colour.WorkFamily.Ownership,
        Family.Leadership => Cadence.DesignSystem.Colour.WorkFamily.Leadership,
        Family.Ai => Cadence.DesignSystem.Colour.WorkFamily.Ai,
        Family.Presence => Cadence.DesignSystem.Colour.WorkFamily.Presence,
        _ => Cadence.DesignSystem.Colour.WorkFamily.Delivery,
    };

    /// <summary>The chip's words: its own text, its value, and its quiet note when it has one.</summary>
    private static string ChipText(CaptureChipDto chip) =>
        chip.Detail is { Length: > 0 } detail ? $"{chip.Text} {chip.Value} {detail}" : $"{chip.Text} {chip.Value}";

    private async void OnFieldKeyDown(object sender, KeyRoutedEventArgs args)
    {
        switch (args.Key)
        {
            case VirtualKey.Enter:
                args.Handled = true;
                // Ctrl+Enter saves and keeps the bar open for the next line, which is the Mac's rule for a run of captures.
                await SaveNow(CaptureBar.KeepsOpen(ControlDown()));
                break;
            case VirtualKey.Up:
                // Up on an empty field brings back the last line logged today, to change rather than retype.
                if (await Recall()) args.Handled = true;
                break;
            case VirtualKey.Escape:
                args.Handled = true;
                Closed?.Invoke();
                break;
            case VirtualKey.Tab:
                // The ring is the model's, so the caret comes back to the field at either end. Shift is read from the keyboard
                // state: the key itself does not carry it, and without it Shift+Tab moved forward like Tab.
                args.Handled = true;
                _focused = CaptureBar.Next(_focused, _current.Count, backward: ShiftDown());
                _field.Focus(FocusState.Programmatic);
                break;
        }
    }

    /// <summary>
    /// What the bar says when the line it holds cannot be saved: the empty-line refusal, which an Enter shows and a capture
    /// cannot press. It is the same call the save makes, not a copy of it, so a sheet that shows the refusal is showing the
    /// thing the app does. Returns whether it refused.
    /// </summary>
    /// <summary>Whether the field is showing its line trimmed with an ellipsis rather than letting the text box clip it.</summary>
    public bool ShowsTrimmedLine => _trimmed.Visibility == Visibility.Visible;

    private void SyncTrimmed()
    {
        var trimmed = _field.Text.Length > 0 && _field.FocusState == FocusState.Unfocused;
        _trimmed.Text = _field.Text;
        _trimmed.Visibility = trimmed ? Visibility.Visible : Visibility.Collapsed;
        _field.Opacity = trimmed ? 0 : 1;
    }

    /// <summary>
    /// The up arrow's recall, for the same reason: a sheet cannot press a key, and the two things worth seeing about the
    /// recalled state are the hint the field carries and what a save does with it. Returns whether it acted, as the key does.
    /// </summary>
    public Task<bool> RecallLast() => Recall();

    /// <summary>
    /// The save Enter makes, for the two callers that cannot press a key: the window's Enter path goes through the field, and a
    /// sheet that has to show a save that did not land asks for the save here. It is the same method either way, so a picture
    /// of a failed save is a picture of the real path rather than of a status line set by hand.
    /// </summary>
    public Task SaveOnce() => SaveNow(keepOpen: false);

    public bool ShowRefusal()
    {
        if (CaptureBar.CanSave(_field.Text)) return false;
        ShowMessage(CaptureBar.Message(_field.Text, null));
        return true;
    }

    private async Task SaveNow(bool keepOpen)
    {
        if (ShowRefusal()) return;

        // The offer stands until it is answered: Enter never logs a second copy past it, which is the Mac's own rule.
        if (CaptureBar.OfferStands(_offer, _answered))
        {
            DrawOffer();
            return;
        }

        if (Save is null) return;
        var line = _field.Text;
        var failure = await Save(line);
        if (failure is not null)
        {
            ShowMessage(CaptureBar.Message(_field.Text, failure));
            return;
        }

        // The line that came back from the up arrow has been replaced by its new version, so the old one goes.
        if (_recalled)
        {
            _recalled = false;
            _hint.Text = CaptureBar.Hint;
            if (DismissRecalled is not null) await DismissRecalled();
        }

        if (!keepOpen)
        {
            Closed?.Invoke();
            return;
        }

        // Kept open for the next line: the field empties, the chips go with it, and a quick-note session stays a note session.
        _field.Text = string.Empty;
        _current = [];
        DrawChips();
        ShowMessage(CaptureBar.Message(string.Empty, null));
        FocusField();
    }

    /// <summary>
    /// The up arrow: brings back the last line logged today, or does nothing when the field has words of its own, in discreet
    /// mode, or when there is nothing to bring back. Returns whether it acted, so the key is not swallowed for nothing.
    /// </summary>
    private async Task<bool> Recall()
    {
        if (LastLine is null) return false;
        var last = await LastLine();
        var line = CaptureBar.Recall(_field.Text, last, Discreet());
        if (line is null) return false;

        _recalled = true;
        _hint.Text = CaptureBar.EditingHint;
        SetText(line);
        return true;
    }

    /// <summary>Whether Ctrl is down, read from the keyboard state rather than guessed from the key.</summary>
    private static bool ControlDown() =>
        Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>
    /// Whether Shift is down, for Shift+Tab. The Tab key arrives with no memory of what was held with it, so the state is read
    /// rather than guessed: the bar moved forward for Shift+Tab as well until this was written, which made the Mac's two
    /// directions (docs/SPEC.md 4.8: tab and shift-tab move between chips) one direction in this build.
    /// </summary>
    private static bool ShiftDown() =>
        Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void ShowMessage(string? text)
    {
        _message.Text = text ?? string.Empty;
        _message.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        _message.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink3);
    }

    /// <summary>
    /// A key cap: the Mac's CaptureKeyHint (CaptureBarView.swift:313-325), which is the key token at 11/16 in ink2 on the
    /// track's own fill, in a rounded rectangle at the small radius, one ticket high, with the label a reader hears. The
    /// panel's key hint is the same construction with its own metrics; the two are separate because the Mac's are.
    /// </summary>
    private FrameworkElement KeyCap(string keys, string label)
    {
        var text = CadenceTypeface.Current.Block(CadenceType.PanelKey, keys);
        text.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink2);
        text.VerticalAlignment = VerticalAlignment.Center;

        var cap = new Border
        {
            Height = CadenceSize.Ticket,
            CornerRadius = new CornerRadius(CadenceRadius.Small),
            Padding = new Thickness(CadenceSpace.S6, 0, CadenceSpace.S6, 0),
            Background = CadenceTheme.Current.Brush(CadenceColor.Track),
            Child = text,
        };
        AutomationProperties.SetName(cap, label);
        return cap;
    }
}
