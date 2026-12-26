using System.Globalization;
using Cadence.Contracts;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using Cadence.UI.Screens.Log;
using Cadence.UI.Screens.Proof;

namespace Cadence.UI.Screens;

/// <summary>
/// A section that reads something when it opens. The frame calls this once the section is in the tree, so a section never
/// has to start its own work in a constructor, where a failure would have nowhere to go.
/// </summary>
public interface ISection
{
    Task LoadAsync();
}

/// <summary>
/// The window's frame (the Mac's <c>Window/WindowRoot.swift</c>): a toolbar with a segmented control over the five pages, the
/// Inbox and Settings beside it, and the section itself below.
///
/// A section is added here by the commit that builds it — <see cref="Register"/> — so the toolbar can never offer a place
/// to go that leads nowhere. The control is the Mac's own shape (<c>WindowRoot.swift:13</c>, <c>:177-212</c>): five segments
/// for Today, Log, Insights, Recap and Proof, with the Inbox and its count as a control beside them and Settings at the
/// trailing edge. Inbox and Settings are not members of the control, so nothing is highlighted while either is open.
/// </summary>
public sealed class WindowFrame : UserControl
{
    /// <summary>
    /// The sections the segmented control carries, in the Mac's order (<c>WindowRoot.swift:13</c>). Inbox and Settings are
    /// controls beside the segments rather than members of it, which is why they are not here.
    /// </summary>
    private static readonly string[] Pages = ["Today", "Log", "Insights", "Recap", "Proof"];

    private readonly StackPanel _segments = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = CadenceSpace.S4,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The controls beside the segments: the Inbox, when its section arrives, and Settings at the edge.</summary>
    private readonly StackPanel _trailing = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = CadenceSpace.S4,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right,
    };

    private readonly ContentControl _host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };

    /// <summary>
    /// Keeps the scroll bar's column free on every section. Zero while Windows auto-hides scroll bars, which is the default and
    /// takes no room at all; the bar's own width once it is told to always show.
    /// </summary>
    private void ReserveGutter()
    {
        // AutoHideScrollBars arrived in Windows 10.0.18362 and this app's manifest floor is 17763, so a machine between the two
        // gets the no-gutter case rather than a call it cannot support. The gutter is a cosmetic reservation; raising the floor
        // for it would drop machines that can run everything else.
        var autoHide = true;
        if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent(
                "Windows.UI.ViewManagement.UISettings", "AutoHideScrollBars"))
        {
            try
            {
                autoHide = new Windows.UI.ViewManagement.UISettings().AutoHideScrollBars;
            }
            catch (Exception)
            {
                // No settings surface in this context: the platform default is to hide them, which reserves nothing.
            }
        }

        var scale = XamlRoot?.RasterizationScale ?? 1;
        var gutter = Cadence.DesignSystem.Geometry.ScrollGutter.Width(autoHide, scale);
        _host.Padding = new Thickness(0, 0, gutter, 0);
    }
    private readonly ContentControl _notice = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Margin = new Thickness(CadenceSpace.S12, CadenceSpace.S12, CadenceSpace.S12, 0),
        Visibility = Visibility.Collapsed,
    };
    private readonly Dictionary<string, Func<UIElement>> _sections = [];
    private readonly Dictionary<string, Button> _buttons = [];
    private readonly CadenceButton _gear;
    private CadenceButton? _inbox;
    private int? _inboxCount;
    private readonly Border _scrim;
    private readonly ContentControl _sheet;
    private KeyboardAccelerator? _sheetEscape;
    private Control? _sheetOpener;
    private string? _open;

    public WindowFrame()
    {
        var toolbar = new Grid { Padding = new Thickness(CadenceSpace.S12, CadenceSpace.S8, CadenceSpace.S12, CadenceSpace.S8) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_segments, 0);
        toolbar.Children.Add(_segments);
        Grid.SetColumn(_trailing, 1);
        toolbar.Children.Add(_trailing);

        // The gear sits at the trailing edge, always in the same place, and it opens Settings from anywhere. Ctrl+, does the
        // same thing, which is what a Windows user reaches for.
        // The label is the word, not a gear character. A glyph standing in for an icon is a placeholder icon set with one
        // member, which is the thing the design bar rules out; the word is honest until a real icon exists, and the tooltip
        // carries the shortcut either way.
        _gear = new CadenceButton
        {
            Kind = ButtonKind.Quiet,
            Label = "Settings",
            Height = CadenceSize.ControlToolbar,
            AccessKey = Cadence.DesignSystem.Panel.AccessKeys.Settings,
        };
        AutomationProperties.SetName(_gear, "Settings");
        AutomationProperties.SetHelpText(_gear, "Ctrl+,");
        _gear.Click += (_, _) => Open("Settings");
        var gearKey = new KeyboardAccelerator
        {
            Key = (Windows.System.VirtualKey)0xBC, // VK_OEM_COMMA, which the VirtualKey enum does not name
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
        };
        gearKey.Invoked += (_, args) =>
        {
            args.Handled = true;
            Open("Settings");
        };
        _gear.KeyboardAccelerators.Add(gearKey);
        _trailing.Children.Add(_gear);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);
        // The notice row: a thing the window has to say above the section, as the Mac puts its banners above the content.
        Grid.SetRow(_notice, 1);
        root.Children.Add(_notice);
        Grid.SetRow(_host, 2);
        root.Children.Add(_host);

        // The scroll bar's column is reserved here rather than inside each section, so a section that scrolls and one that does
        // not end at the same content edge (WindowRoot.swift:147-155). It is read again on load because the display's scale and
        // the person's scroll bar setting are both known only once the window is on a screen.
        Loaded += (_, _) => ReserveGutter();

        // The sheet layer: a scrim over the whole window and the sheet itself centred on it. A sheet belongs to the window, not
        // to a section, so a section asks the frame to show one and the frame is what puts it above everything.
        _scrim = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Black) { Opacity = 0.32 },
            Visibility = Visibility.Collapsed,
        };
        _sheet = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRowSpan(_scrim, 3);
        Grid.SetRowSpan(_sheet, 3);
        root.Children.Add(_scrim);
        root.Children.Add(_sheet);

        Content = root;
    }

    /// <summary>
    /// The count waiting in the Inbox, or null when it is not known yet. Null and zero both draw no badge: a badge reading
    /// "0" would say the list is clear when the store may not have been read.
    /// </summary>
    public void SetInboxCount(int? count)
    {
        _inboxCount = count;
        ShowInboxCount();
    }

    private void ShowInboxCount()
    {
        if (_inbox is null) return;
        var waiting = _inboxCount is > 0 ? _inboxCount.Value : (int?)null;

        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = CadenceSpace.S6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // The same role the segment's own label is set in, so the word does not change size when a count appears beside it.
        var word = CadenceTypeface.Current.Block(CadenceType.PanelAction, "Inbox");
        word.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink2);
        word.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(word);
        if (waiting is { } count)
        {
            var badge = CadenceTypeface.Current.Block(CadenceType.Label, count.ToString(CultureInfo.InvariantCulture));
            badge.Foreground = CadenceTheme.Current.Brush(CadenceColor.Canvas);
            line.Children.Add(new Border
            {
                Background = CadenceTheme.Current.Brush(CadenceColor.Ink2),
                CornerRadius = new CornerRadius(CadenceSize.Ticket / 2),
                Padding = new Thickness(CadenceSpace.S4, 0, CadenceSpace.S4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = badge,
            });
        }

        _inbox.Content = line;
        // The name is what a screen reader says, and the count is part of it: the badge is a picture of a number otherwise.
        AutomationProperties.SetName(_inbox, waiting is { } waiting_count ? $"Inbox, {waiting_count} waiting" : "Inbox");
    }

    /// <summary>
    /// Puts a notice above the section, or takes it away with null. A notice is the window speaking, not the section, so it
    /// stays put when the person moves between sections.
    /// </summary>
    public void ShowNotice(UIElement? notice)
    {
        _notice.Content = notice;
        _notice.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Shows a sheet over the window: the scrim takes the clicks so nothing behind it moves, and the sheet sits centred. Escape
    /// closes it, which is the one key a sheet must always answer.
    /// </summary>
    public void ShowSheet(UIElement sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        // Remember what had the keyboard, so closing the sheet puts it back where the person left it rather than at the top of
        // the window. A sheet that loses the focus it borrowed is a sheet that moves the person's place on the page.
        //
        // A frame that is not in a tree yet has no XamlRoot and no focused control to give the keyboard back to: the capture
        // harness builds a window and shows a sheet on it before it is rendered, and asking for the focused element of no root
        // throws. There is nothing to restore in that case, so the opener is simply null.
        _sheetOpener = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as Control;

        _sheet.Content = sheet;
        _sheet.Visibility = Visibility.Visible;
        _scrim.Visibility = Visibility.Visible;

        if (_sheetEscape is null)
        {
            _sheetEscape = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
            _sheetEscape.Invoked += (_, args) =>
            {
                args.Handled = true;
                HideSheet();
            };
            KeyboardAccelerators.Add(_sheetEscape);
        }
    }

    /// <summary>Takes the sheet away, and with it the scrim.</summary>
    public void HideSheet()
    {
        _sheet.Visibility = Visibility.Collapsed;
        _scrim.Visibility = Visibility.Collapsed;
        _sheet.Content = null;

        if (_sheetOpener is { } opener)
        {
            opener.Focus(FocusState.Programmatic);
            _sheetOpener = null;
        }
    }

    /// <summary>The section that is showing, or null before the first one is opened.</summary>
    public string? OpenSection => _open;

    /// <summary>
    /// Adds a section, and the control that reaches it. The factory runs the first time the section is opened. A page gets a
    /// segment and its Ctrl+number; the Inbox gets the control beside the segments that carries its count; Settings gets
    /// nothing, because the trailing button the constructor made already opens it.
    /// </summary>
    public void Register(string title, Func<UIElement> factory)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        ArgumentNullException.ThrowIfNull(factory);
        if (_sections.ContainsKey(title)) throw new ArgumentException($"the section {title} is already registered", nameof(title));
        _sections[title] = factory;

        if (Array.IndexOf(Pages, title) < 0)
        {
            // The Inbox carries the count of what is waiting, which is the Mac's tray symbol with its badge
            // (WindowRoot.swift:291-311): a count when something waits, nothing when the list is clear, and nothing before
            // the store has been read - a badge that says "0" is a badge that means "not read".
            if (string.Equals(title, "Inbox", StringComparison.Ordinal))
            {
                var inbox = new CadenceButton
                {
                    Kind = ButtonKind.Quiet,
                    Label = "Inbox",
                    Height = CadenceSize.ControlToolbar,
                };
                inbox.Click += (_, _) => Open(title);
                _inbox = inbox;
                ShowInboxCount();
                _trailing.Children.Insert(0, inbox);
            }

            return;
        }

        var button = new CadenceButton
        {
            Kind = ButtonKind.Quiet,
            Label = title,
            Height = CadenceSize.ControlToolbar,
        };
        button.Click += (_, _) => Open(title);

        // Ctrl+1 to Ctrl+5 open the five pages, which is the Mac's own shortcut set (WindowRoot.swift:27-38: 1 to 5 for the
        // tabs, comma for Settings, and no key for the Inbox). The accelerator is attached to the button so it works wherever
        // the keyboard is inside the window, and the button's own tooltip carries the key so the shortcut is discoverable.
        var number = Array.IndexOf(Pages, title) + 1;
        var accelerator = new KeyboardAccelerator
        {
            Key = Windows.System.VirtualKey.Number0 + number,
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
        };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            Open(title);
        };
        button.KeyboardAccelerators.Add(accelerator);
        AutomationProperties.SetHelpText(button, $"Ctrl+{number}");

        // Ctrl+F and Ctrl+E are the Mac's own pair (WindowRoot.swift:230-236): on any other page Ctrl+F goes to the Log and
        // asks it for the search, and Ctrl+E goes to Proof; on the page itself the page's own shortcut takes over, so Ctrl+F
        // is the search field's key (LogView.swift:188) and Ctrl+E is Export and check (section 4.8). Both are attached to the
        // page's button for the same reason Ctrl+1 to Ctrl+5 are: the key works wherever the keyboard is in the window.
        if (string.Equals(title, "Log", StringComparison.Ordinal))
        {
            var searchKey = new KeyboardAccelerator
            {
                Key = Windows.System.VirtualKey.F,
                Modifiers = Windows.System.VirtualKeyModifiers.Control,
            };
            searchKey.Invoked += (_, args) =>
            {
                args.Handled = true;
                // Opening the Log rebuilds it, so a section that is already open is asked directly rather than replaced under
                // the person's hands: a rebuild would drop the filter they had set.
                if (string.Equals(_open, "Log", StringComparison.Ordinal) && _host.Content is LogSection open)
                {
                    open.FocusSearch();
                    return;
                }

                Open("Log");
                if (_host.Content is LogSection built) built.FocusSearch();
            };
            button.KeyboardAccelerators.Add(searchKey);
            AutomationProperties.SetHelpText(button, $"Ctrl+{number} or Ctrl+F");
        }

        if (string.Equals(title, "Proof", StringComparison.Ordinal))
        {
            var exportKey = new KeyboardAccelerator
            {
                Key = Windows.System.VirtualKey.E,
                Modifiers = Windows.System.VirtualKeyModifiers.Control,
            };
            exportKey.Invoked += (_, args) =>
            {
                args.Handled = true;
                // The Mac navigates from another page and exports from its own; doing both in one press would open a save
                // dialog nobody asked for.
                if (string.Equals(_open, "Proof", StringComparison.Ordinal) && _host.Content is ProofSection proof)
                {
                    proof.ExportAndCheck();
                    return;
                }

                Open("Proof");
            };
            button.KeyboardAccelerators.Add(exportKey);
            AutomationProperties.SetHelpText(button, $"Ctrl+{number} or Ctrl+E");
        }

        _buttons[title] = button;
        _segments.Children.Add(button);
    }

    /// <summary>Shows a registered section, building it the first time.</summary>
    public void Open(string title)
    {
        if (!_sections.TryGetValue(title, out var factory))
        {
            throw new ArgumentException($"no section is registered as {title}", nameof(title));
        }

        // The section is rebuilt on every open rather than cached: a day's numbers change while the window is open, and a
        // cached screen is how a stale figure gets shown as a current one.
        var content = factory();
        _host.Content = content;
        if (content is ISection section) _ = section.LoadAsync();
        _open = title;
        foreach (var (name, button) in _buttons)
        {
            button.IsEnabled = name != title;
        }
    }
}
