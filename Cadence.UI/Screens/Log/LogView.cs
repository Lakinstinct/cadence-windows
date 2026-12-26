using System.Globalization;
using Cadence.Contracts;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace Cadence.UI.Screens.Log;

/// <summary>
/// Log (the Mac's <c>Window/LogSection.swift</c> and <c>Log/</c>): the entries in a range, newest first, one row each with
/// the family's own colour, its day and the time it happened.
///
/// The search field and the two chip rows narrow the list by asking the core again, never by filtering what is on screen:
/// the core owns what matches. The edit and link flows arrive with their own commits, so nothing here is a control that
/// does nothing.
/// </summary>
public sealed class LogView : UserControl
{
    private readonly StackPanel _column = new() { Spacing = CadenceSpace.S12 };
    private readonly StackPanel _rows = new() { Spacing = CadenceSpace.S4 };
    private readonly TextBlock _count;
    private readonly TextBox _search = SearchField();

    /// <summary>
    /// Puts the keyboard in the search field, which is what Ctrl+F asks for on the Log (LogView.swift:188) and what the frame
    /// asks for from another page. A focus on a field that is not in a window yet does nothing, so the caller that builds a
    /// section and focuses it in the same pass needs the section to hold the request until it is loaded; that is
    /// <see cref="LogSection.FocusSearch"/>'s job rather than this one's.
    /// </summary>
    public void FocusSearch() => _search.Focus(FocusState.Programmatic);
    private readonly List<CadenceFilterChip> _familyChips = [];
    private readonly List<CadenceFilterChip> _originChips = [];
    private readonly CadenceButton _clear;
    private bool _quiet;

    /// <summary>
    /// The search field, painted rather than left to the platform. A bare TextBox takes Windows' control chrome, which drew as a
    /// heavy grey bar across the top of the Log and read as a disabled control rather than as a field to type in.
    /// </summary>
    private static TextBox SearchField()
    {
        var field = new TextBox
        {
            PlaceholderText = "Search titles, tickets and notes",
            Background = CadenceTheme.Current.Brush(CadenceColor.Card),
            BorderBrush = CadenceTheme.Current.Brush(CadenceColor.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(CadenceSize.ControlSecondary / 2),
            Padding = new Thickness(CadenceSpace.S12, CadenceSpace.S8, CadenceSpace.S12, CadenceSpace.S8),
            FontFamily = new FontFamily(CadenceTypeface.Current.FamilyFor(CadenceType.Body.Face)),
            FontSize = CadenceType.Body.Size,
        };
        return field;
    }

    public LogView()
    {
        _count = CadenceTypeface.Current.Block(CadenceType.Label);
        _count.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink3);

        _clear = new CadenceButton { Kind = ButtonKind.Quiet, Label = "Clear filters", Visibility = Visibility.Collapsed };
        _clear.Click += (_, _) => ApplyFilter(new LogFilterState(), notify: true);

        // The bar stays put and the list scrolls under it, which is the Mac's own arrangement: its search field sits in the
        // section head and its filters above the ScrollView, not inside it. A search field that scrolls away is a control
        // you cannot reach while reading the thing you searched.
        _column.Children.Add(_count);
        _column.Children.Add(_rows);
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _column,
            Padding = new Thickness(CadenceSpace.WindowContent, 0, CadenceSpace.WindowContent, CadenceSpace.WindowContent),
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // The Mac's SectionHead: the label and the control on the first line, the page's own title on the second, both at the
        // secondary control's height (LogParts.swift:57-80). The search field lives here rather than in the filter bar,
        // because it is the section's control and the chips are the list's.
        var head = new StackPanel { Spacing = 0 };
        var label = new CadenceSectionHead { Label = "LOG", Action = _search };
        _search.Width = 320;
        head.Children.Add(label);
        var title = CadenceTypeface.Current.Block(CadenceType.Section, "Everything, in order.");
        title.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.MaxLines = 1;
        head.Children.Add(title);
        head.Margin = new Thickness(CadenceSpace.WindowContent, CadenceSpace.WindowContent, CadenceSpace.WindowContent, CadenceSpace.S12);
        root.Children.Add(head);

        var bar = FilterBar();
        bar.Margin = new Thickness(CadenceSpace.WindowContent, 0, CadenceSpace.WindowContent, CadenceSpace.S12);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);
        Grid.SetRow(scroller, 2);
        root.Children.Add(scroller);
        Content = root;
    }

    /// <summary>
    /// Discreet mode (docs/SPEC.md 6.7): each day's titles become "Item 1", "Item 2" in that day's own order. The numbering
    /// restarts per day, as the Mac's does, because the count a person reads is "which one of today's".
    /// </summary>
    public bool Discreet { get; set; }

    /// <summary>The rules, from the one place Today uses too.</summary>
    private Cadence.DesignSystem.Privacy.Discreet Privacy => new(Discreet);

    /// <summary>The filter the list is showing, and the one the core was asked about.</summary>
    public LogFilterState Filter { get; private set; } = new();

    /// <summary>Raised when the person changes the filter, so the section can ask the core again.</summary>
    public event Action<LogFilterState>? FilterChanged;

    /// <summary>Draws the entries. Every string is one the core answered; the only words added are the count's.</summary>
    public void Show(IReadOnlyList<EntryDto> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _rows.Children.Clear();
        _count.Text = entries.Count == 1 ? "1 ENTRY" : $"{entries.Count} ENTRIES";
        if (entries.Count == 0)
        {
            // Two different facts, so two different sentences: nothing logged, or nothing matching what was asked for.
            // The Mac's own words, both cases: LogContent.nothingMatches and .nothingLogged, each with its hint line.
            var filtered = !Filter.IsClear;
            _rows.Children.Add(filtered
                ? new ListEmptyState("Nothing matches.", "Try a ticket key or clear the filters.")
                : new ListEmptyState("Nothing logged yet.", "Entries appear here as you log them."));
            // Clear lives in the filter bar and only there: two live controls doing the same thing, one above the other,
            // reads as two different resets.
            return;
        }

        // Grouped by day, newest first, as the Mac's Log is: a heading per day, then that day's rows under it. The
        // grouping is done here from the day the core gave each entry rather than by reading a second time.
        var today = DateOnly.FromDateTime(DateTime.Now);
        DateOnly? showing = null;
        StackPanel? group = null;
        var index = 0;
        var inDay = 0;
        var inDayCount = 0;
        // The order is the design system's rule (LogDays.Group), so the day grouping and the order inside a day are asserted by
        // a test rather than by whatever a picture happens to show.
        foreach (var entry in Cadence.DesignSystem.Log.LogDays.Group(entries).SelectMany(day => day.Entries))
        {
            if (showing != entry.Day)
            {
                _rows.Children.Add(DayHead(entry.Day, today, first: showing is null));
                // The Mac's LogDayRows: one card per day, ruled by hairlines, clipped to the inner-control corner. A card per
                // row, which is what this used to be, draws a rounded outline round every row and reads as a stack of brackets.
                group = new StackPanel { Spacing = 0 };
                _rows.Children.Add(new Border
                {
                    Background = CadenceTheme.Current.Brush(CadenceColor.Card),
                    CornerRadius = new CornerRadius(CadenceRadius.Control),
                    BorderThickness = new Thickness(0),
                    Child = group,
                });
                showing = entry.Day;
                // A discreet title counts within its day, so the numbering starts again at each heading.
                index = 0;
                inDay = 0;
                inDayCount = entries.Count(e => e.Day == entry.Day);
            }

            // The rule between two rows of the same day, never above the first or below the last.
            if (inDay > 0)
            {
                group!.Children.Add(new Border
                {
                    Height = 1,
                    Background = CadenceTheme.Current.Brush(CadenceColor.Line),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                });
            }

            group!.Children.Add(Row(entry, index, first: inDay == 0, last: inDay == inDayCount - 1));
            index++;
            inDay++;
        }
    }

    /// <summary>
    /// The search field, the two chip rows and Clear. A chip row picks one value or none: pressing the one that is on turns
    /// it off, which is the Mac's own behaviour.
    /// </summary>
    private FrameworkElement FilterBar()
    {
        var bar = new StackPanel { Spacing = CadenceSpace.S8 };
        _search.TextChanged += (_, _) =>
        {
            if (_quiet) return;
            ApplyFilter(Filter.WithSearch(_search.Text), notify: true);
        };

        // Both rows wrap: six families and five origins do not fit in a narrow detail column, and a chip that is simply
        // absent cannot be pressed. The Mac's own bar wraps at the same point.
        var families = new CadenceWrapPanel { Spacing = CadenceSpace.S8 };
        foreach (var family in LogFilterState.Families)
        {
            var chip = new CadenceFilterChip { Label = EntryWords.FamilyName(family) };
            chip.Toggled += (_, on) =>
            {
                if (_quiet) return;
                ApplyFilter(Filter.WithFamily(on ? family : null), notify: true);
            };
            _familyChips.Add(chip);
            families.Children.Add(chip);
        }
        bar.Children.Add(families);

        var origins = new CadenceWrapPanel { Spacing = CadenceSpace.S8 };
        foreach (var origin in LogFilterState.Origins)
        {
            var chip = new CadenceFilterChip { Label = EntryWords.OriginChipName(origin) };
            chip.Toggled += (_, on) =>
            {
                if (_quiet) return;
                ApplyFilter(Filter.WithOrigin(on ? origin : null), notify: true);
            };
            _originChips.Add(chip);
            origins.Children.Add(chip);
        }
        origins.Children.Add(_clear);
        bar.Children.Add(origins);
        return bar;
    }

    /// <summary>
    /// Sets the filter and paints it. `notify` is false when the caller is drawing a capture or restoring a filter, so the
    /// controls are set without asking the core again for what it already answered.
    /// </summary>
    public void ApplyFilter(LogFilterState filter, bool notify = false)
    {
        ArgumentNullException.ThrowIfNull(filter);
        Filter = filter;
        _quiet = true;
        if (_search.Text != filter.Search) _search.Text = filter.Search;
        for (var i = 0; i < _familyChips.Count; i++) _familyChips[i].IsOn = LogFilterState.Families[i] == filter.Family;
        for (var i = 0; i < _originChips.Count; i++) _originChips[i].IsOn = LogFilterState.Origins[i] == filter.Origin;
        _quiet = false;
        _clear.Visibility = filter.IsClear ? Visibility.Collapsed : Visibility.Visible;
        if (notify) FilterChanged?.Invoke(filter);
    }

    /// <summary>A day heading: "Today", or the date as the locale writes it ("Fri 30 Oct").</summary>
    private static FrameworkElement DayHead(DateOnly day, DateOnly today, bool first)
    {
        var head = Text(
            CadenceType.ListDay,
            day == today ? "Today" : day.ToString("ddd d MMM", CultureInfo.CurrentCulture),
            CadenceColor.Ink);
        head.Margin = new Thickness(0, first ? 0 : CadenceSpace.S12, 0, CadenceSpace.S4);
        return head;
    }

    /// <summary>Raised when a row is opened, so the section can show the entry's detail and its versions.</summary>
    public event Action<EntryDto>? EntrySelected;

    private UIElement Row(EntryDto entry, int index, bool first, bool last)
    {
        // The Mac's row: ListMetrics.row high, rowInset to each side, and the group's own corner on the first and last row so
        // the run reads as one card. Height rather than vertical padding, because a row that grows with its title makes a list
        // whose rows no longer line up down the page.
        var row = new Grid
        {
            ColumnSpacing = CadenceSpace.S8,
            Height = CadenceSize.TaskRow,
            Padding = new Thickness(CadenceSpace.S12, 0, CadenceSpace.S12, 0),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // A work-colour dot in a list is 9 points, the Mac's own familyDot; the larger one leads an Inbox card.
        var dot = new Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = CadenceTheme.Current.Brush(ColourFor(entry.Family)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(dot, 0);
        row.Children.Add(dot);

        // The title, and beside it the Mac's after-wrap-up mark: an entry logged after its day was wrapped is a fact about
        // the entry, so it is printed rather than implied.
        // A Grid, not a horizontal StackPanel: a StackPanel measures its children with infinite width, so the title never
        // had a width to trim against and simply overflowed into the clip at 340 - cut mid-word with no ellipsis. With the
        // title in a star column and the badge in its own auto column, the trimming has something to trim to.
        var line = new Grid { ColumnSpacing = CadenceSpace.S6, VerticalAlignment = VerticalAlignment.Center };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var shown = Privacy.Title(entry.Title, index);
        var title = Text(CadenceType.Body, shown, CadenceColor.Ink);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(title, 0);
        line.Children.Add(title);
        if (entry.AfterSeal)
        {
            var badge = AfterWrapUp();
            Grid.SetColumn(badge, 1);
            line.Children.Add(badge);
        }
        Grid.SetColumn(line, 1);
        row.Children.Add(line);

        // The day and the time as the entry records them; an entry with no time shows only its day.
        var when = entry.OccurredAt is { } at
            ? $"{entry.Day:ddd d MMM} {at:HH:mm}"
            : $"{entry.Day:ddd d MMM}";
        var stamp = Text(CadenceType.Figure, when, CadenceColor.Ink3);
        stamp.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(stamp, 2);
        row.Children.Add(stamp);

        // A row is a button that happens to look like a row: the platform then supplies focus, the keyboard and the
        // automation peer, and the paint comes from the template's own brush names so Windows' grey never shows.
        var theme = CadenceTheme.Current;
        // Transparent, not card: the card belongs to the day's group, so a row that paints its own background paints over the
        // hairline above it and every row gets an outline again. The corner is the group's, on the rows that are its ends.
        var corner = new CornerRadius(
            first ? CadenceRadius.Control : 0,
            first ? CadenceRadius.Control : 0,
            last ? CadenceRadius.Control : 0,
            last ? CadenceRadius.Control : 0);
        var button = new Button
        {
            Content = row,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = corner,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            UseSystemFocusVisuals = true,
        };
        button.Resources["ButtonBackground"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Resources["ButtonBackgroundPointerOver"] = theme.Brush(CadenceColor.Track);
        button.Resources["ButtonBackgroundPressed"] = theme.Brush(CadenceColor.Track);
        button.Resources["ButtonBorderBrush"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Resources["ButtonBorderBrushPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Resources["ButtonBorderBrushPressed"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // A row's content is a Grid, so the platform cannot name it: it would announce "button" and nothing else, which is the
        // same defect as a button reading nothing. The Mac gives each row a spoken line (LogContent.row's `spoken`: the time,
        // the family, the title, the late mark, the ticket and the origin), and this is that line.
        AutomationProperties.SetName(button, Spoken(entry, shown));
        button.Click += (_, _) => EntrySelected?.Invoke(entry);
        return button;
    }

    /// <summary>
    /// The Mac's after-wrap-up mark (LogParts.swift, AfterWrapUpMark): an 11/16 badge on the brand at 18 per cent, so the
    /// mark reads as a note beside the title rather than as a warning about it.
    /// </summary>
    private static FrameworkElement AfterWrapUp()
    {
        var badge = CadenceTypeface.Current.Block(new TypeToken("list badge", Face.Text, 11, 16, 600, 0, "collected"), "After wrap-up");
        badge.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink);
        badge.VerticalAlignment = VerticalAlignment.Center;
        var brand = CadenceTheme.Current.Brush(CadenceColor.Brand).Color;
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(46, brand.R, brand.G, brand.B)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(CadenceSpace.S6, 0, CadenceSpace.S6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badge,
        };
    }

    /// <summary>
    /// One row as a screen reader reads it, in the Mac's order: the time, the family, the title, the after-wrap-up mark, the
    /// ticket and the origin. The title is the one on the sheet, so a discreet row does not read its real words aloud.
    /// </summary>
    private static string Spoken(EntryDto entry, string shown)
    {
        var parts = new List<string>
        {
            entry.OccurredAt is { } at ? at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) : "No time",
            EntryWords.FamilyName(entry.Family),
            shown,
        };
        if (entry.AfterSeal) parts.Add("After wrap-up");
        if (entry.Ticket is { } ticket) parts.Add($"ticket {ticket.Key}");
        parts.Add(EntryWords.OriginName(entry.Origin));
        return string.Join(", ", parts);
    }

    /// <summary>The family's colour, from the six the design system defines plus presence's own.</summary>
    private static ColorToken ColourFor(Family family) => family switch
    {
        Family.Delivery => CadenceColor.Delivery,
        Family.Review => CadenceColor.Review,
        Family.Initiative => CadenceColor.Initiative,
        Family.Ownership => CadenceColor.Ownership,
        Family.Leadership => CadenceColor.Leadership,
        Family.Ai => CadenceColor.Ai,
        _ => CadenceColor.Ink3,
    };

    private static TextBlock Text(TypeToken token, string text, ColorToken colour)
    {
        var block = CadenceTypeface.Current.Block(token, text);
        block.Foreground = CadenceTheme.Current.Brush(colour);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }
}
