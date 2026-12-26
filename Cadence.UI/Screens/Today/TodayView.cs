using Cadence.Contracts;
using TaskStatus = Cadence.Contracts.TaskStatus;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Panel;
using Cadence.DesignSystem.Settings;
using Cadence.DesignSystem.Today;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cadence.UI.Screens.Today;

/// <summary>
/// Today (docs/SPEC.md 4.6, the Mac's <c>Sources/CadenceUI/Window/Today/</c>): the hero, then the cards the day's layout
/// calls for.
///
/// Built in code rather than XAML so that every colour, face, radius and space comes from the design system by
/// construction: there is no markup in which a colour could be typed by hand. The Mac's layout arithmetic is
/// <c>CadenceLogic/TodayGeometry.swift</c> and <c>TodayBandModel.swift</c>, ported already; what this draws is the
/// populated day. The other day states (first run, a store problem, a day off, an unplanned day, an earlier day) arrive
/// with their own layout in the next slice, and until then a state this view has no layout for says so in its own words
/// rather than drawing an empty card.
/// </summary>
public sealed class TodayView : UserControl
{

    /// <summary>Whether Tempo is drawn in the hero, from the same preference. The pose is the core's; this only decides.</summary>
    public bool ShowTempo { get; set; } = true;

    /// <summary>
    /// Discreet mode (docs/SPEC.md 6.7): a plan title is "Task 1", an entry's title is "Item 1", a ticket key is not printed,
    /// and Tempo is not drawn even when it is switched on. One flag for the page, because a page that hid some of its words and
    /// showed others is worse than one that hid none.
    /// </summary>
    public bool Discreet { get; set; }

    /// <summary>
    /// Draws the band as its table rather than its picture, which is what the pill does and what a capture of the table needs.
    /// The pill itself is still in the tree, so a person can switch back.
    /// </summary>
    public bool BandAsTable { get; set; }

    /// <summary>The rules, from the one place the Log uses too.</summary>
    private Cadence.DesignSystem.Privacy.Discreet Privacy => new(Discreet);

    /// <summary>
    /// Whether the page scrolls. A window scrolls; a capture does not, because a scroller measured without a height reports
    /// the height it was given rather than the height of what it holds, and a sheet taller than its own ink is a sheet that
    /// is hard to judge.
    /// </summary>
    public bool Scrolls
    {
        get => _scroller.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;
        set
        {
            _scroller.VerticalScrollBarVisibility = value ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;

            // A capture holds the page itself rather than a scroller around it: a ScrollViewer measured without a height still
            // reports a viewport, and the sheet came out two to four times taller than the ink on it.
            Content = value ? _scroller : _column;
        }
    }

    private Image? _tempo;
    private double _windowWidth;
    private readonly ScrollViewer _scroller;

    private readonly StackPanel _column = new() { Spacing = CadenceSpace.S16 };
    private readonly StackPanel _hero = new() { Spacing = CadenceSpace.S4 };
    private readonly Border _heroCard = new() { BorderThickness = new Thickness(0) };
    private ColorToken _ink = CadenceColor.Ink;
    private readonly StackPanel _planRows = new() { Spacing = CadenceSpace.S8 };

    private TextBlock? _sentence;
    private Grid? _sentenceSlot;

    /// <summary>The name the sentence's reserved slot is announced by, which is how a capture finds it to measure.</summary>
    public const string SentenceSlotName = "The day's sentence";
    /// <summary>The day the page is showing, kept so a window that crosses a designed width can rebuild the page it is on.</summary>
    private DayStateDto? _day;
    /// <summary>The width class the page in the tree was built at, which is not the same thing as the window's current width.</summary>
    private Cadence.DesignSystem.Today.TodayWidth _builtAt;

    public TodayView()
    {
        // The Mac's three designed widths are decided from the window's width, so the view asks as the window resizes rather
        // than choosing one at build time.
        SizeChanged += (_, size) => ApplyWidth(size.NewSize.Width);

        // The page is the arrow keys' target, so it has to be able to hold focus. Controls inside it keep their own keys:
        // the handler below steps only when what has focus is not a field (TodayView.swift:142-155).
        IsTabStop = true;
        Loaded += (_, _) => Focus(FocusState.Programmatic);
        KeyDown += OnKeyDown;

        _scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _column,
            Padding = new Thickness(CadenceSpace.WindowContent),
        };
        Content = _scroller;
        _column.Children.Add(_hero);
    }

    /// <summary>Left and right step a day; the page asks for it rather than deciding what an earlier day is.</summary>
    public event Action<int>? StepRequested;

    /// <summary>Reopen puts a sealed day back into play, so it can be changed and sealed again.</summary>
    public event Action? ReopenRequested;

    /// <summary>
    /// Whether the day on the page is an earlier one. The section knows, because it is the one that asked the core for that
    /// day; the page only draws the way back (TodayHero.swift:78-95).
    /// </summary>
    public bool EarlierDay { get; set; }

    /// <summary>Escape puts the live day back, as leaving the page does.</summary>
    public event Action? BackToTodayRequested;

    /// <summary>
    /// The arrow keys and Escape (TodayView.swift:145-155). A field that is being typed in keeps its own keys, because the
    /// arrows move a caret before they move a day.
    /// </summary>
    private void OnKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (XamlRoot is { } root && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is TextBox) return;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Left:
                StepRequested?.Invoke(-1);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Right:
                StepRequested?.Invoke(1);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Escape:
                BackToTodayRequested?.Invoke();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Draws the day. Nothing here computes a fact: every string is one the core answered.</summary>
    /// <summary>
    /// Saves a line typed into Today's own field. The host answers it, because the write is the bridge's and this view only
    /// draws; a null answer means it landed.
    /// </summary>
    public Func<string, EntryKind?, Task<string?>>? Save { get; set; }

    /// <summary>
    /// The parser's answer for a line typed into Today's field: the same answer the capture bar and the panel draw, read through the
    /// same adapter, so the three surfaces cannot disagree about a kind. Null while nothing has been read.
    /// </summary>
    public Func<string, Task<CaptureParseDto?>>? Parse { get; set; }

    private LogFieldBox? _field;

    /// <summary>
    /// Puts a line in the field, which is what a sheet does. The field parses it because setting the text parses, and the previous
    /// comment here claimed the two paths were the same while they were not - which is how this surface kept the fault the panel had
    /// already fixed.
    /// </summary>
    public void SetLine(string text) => _field?.Text = text;

    /// <summary>Opens the Log, which is what the found card's "See everything" asks for.</summary>
    public Action? OpenLog { get; set; }

    /// <summary>
    /// Why the store could not be read, when it could not. The host sets this from the error it got, because the kind is the
    /// error's own reading (<see cref="FailureCopy.KindOf"/>) and this view never sees the error.
    /// </summary>
    public StoreFailureKind FailureKind { get; set; } = StoreFailureKind.Other;

    /// <summary>What a failure card's buttons ask the host to do. Unanswered, a button is drawn and does nothing.</summary>
    public Action<FailureAction>? OnFailure { get; set; }

    /// <summary>
    /// The day's one action, from the same table the panel uses (PanelContent), so the page and the panel cannot disagree about
    /// what the day needs. Null draws no button rather than a button that stands for nothing.
    /// </summary>
    public PanelAction? Action { get; set; }

    /// <summary>What the day's action asks the host to do. The host opens the sheet or makes the call; this only draws.</summary>
    public Action<PanelAction>? RunAction { get; set; }

    /// <summary>
    /// The last workday's card asks the host to wrap that day up. The page is on today, so the host is the only one that can
    /// fetch the previous day and open its sheet; a card that drew a button and raised nothing would be a dead control.
    /// </summary>
    public Action<YesterdayDto>? WrapUpYesterday { get; set; }

    /// <summary>Ticks a plan row. The host writes it and re-reads the day, so the page never shows a tick the store refused.</summary>
    public Action<PlanTaskDto>? Tick { get; set; }

    public void Show(DayStateDto day)
    {
        ArgumentNullException.ThrowIfNull(day);
        _day = day;
        // What the page in the tree is about to be built at. ApplyWidth compares the window's class against this, so a window
        // that crosses one of the designed widths rebuilds the page instead of keeping the arrangement it was first drawn with.
        _builtAt = Cadence.DesignSystem.Today.TodayGeometry.Of(_windowWidth);
        _hero.Children.Clear();
        _planRows.Children.Clear();
        _column.Children.Clear();

        var story = day.Story;

        // The hero's ground: the day's colour world, full bleed inside the card radius, with the world's own ink. It is the one
        // surface on the page that changes colour with the day (TodayHero.swift), and without it the page looks the same at
        // nine in the morning and nine at night.
        var world = Cadence.DesignSystem.Colour.ColorWorld.For(story.State);
        _heroCard.Background = CadenceTheme.Current.Brush(world.Bg);
        _heroCard.CornerRadius = new CornerRadius(CadenceRadius.Card);
        _heroCard.Padding = new Thickness(
            Cadence.DesignSystem.Today.TodayGeometry.SideFor(Cadence.DesignSystem.Today.TodayGeometry.Of(_windowWidth)),
            CadenceSpace.S20,
            Cadence.DesignSystem.Today.TodayGeometry.SideFor(Cadence.DesignSystem.Today.TodayGeometry.Of(_windowWidth)),
            CadenceSpace.S20);
        _ink = world.Ink;

        // The Mac's hero puts Tempo at the trailing edge of the day's words (TodayHero.swift), so the two share a row rather
        // than Tempo sitting under the sentence. The pose is the core's own choice; an empty one draws nothing at all.
        var heroRow = new Grid { ColumnSpacing = CadenceSpace.S16 };
        heroRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heroRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel { Spacing = CadenceSpace.S4 };
        heroRow.Children.Add(words);
        // Discreet mode is the reason this is a decision rather than a flag: Tempo is a face, and a face on a shared screen
        // says more about the day than the words do.
        // The world's own ground, not the card's: the pose is rasterised into a bitmap, so whatever colour sits behind it is
        // part of the picture. Without it the figure arrived in a white box on a coloured hero - the exact failure the overload's
        // own comment names, and the way FirstRunView already calls it with the lilac panel's ground.
        _tempo = Privacy.Tempo(ShowTempo)
            ? TempoView.For(story.Pose, CadenceTheme.Current.IsDark, world.Bg.Value(CadenceTheme.Current.IsDark))
            : null;
        if (_tempo is not null)
        {
            // Named, so a run can check that discreet mode leaves it out of the tree. A face on a shared screen is a picture
            // with no words on it, which is exactly the kind of thing a text-only check would miss.
            AutomationProperties.SetName(_tempo, "Tempo");
            _tempo.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(_tempo, 1);
            heroRow.Children.Add(_tempo);
        }

        // The kicker: the date, the first activity and on call, in the Mac's own line, above the headline.
        var kicker = CadenceTypeface.Current.Block(CadenceType.Label, TodayKicker.For(
            day.Date,
            day.StartedAt is { } started ? TimeOnly.FromDateTime(started.ToLocalTime().DateTime) : null,
            day.OnCall is not null));
        kicker.Foreground = CadenceTheme.Current.Brush(_ink);
        kicker.TextWrapping = TextWrapping.NoWrap;
        kicker.TextTrimming = TextTrimming.CharacterEllipsis;
        words.Children.Add(kicker);

        // An earlier day says how to get back, and a sealed one offers to be reopened. Both are quiet pills on the hero's own
        // ink, because the hero is the only part of the page that changes colour with the day.
        var ways = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S6 };
        if (EarlierDay)
        {
            var back = HeroPill("Back to today", "Back to today (esc)");
            back.Click += (_, _) => BackToTodayRequested?.Invoke();
            ways.Children.Add(back);
        }

        if (day.SealedAt is not null)
        {
            var reopen = HeroPill("Reopen day", "Reopen the seal on this day");
            reopen.Click += (_, _) => ReopenRequested?.Invoke();
            ways.Children.Add(reopen);
        }

        if (ways.Children.Count > 0)
        {
            ways.Margin = new Thickness(0, CadenceSpace.S6, 0, 0);
            words.Children.Add(ways);
        }

        var headline = CadenceTypeface.Current.Block(
            Cadence.DesignSystem.Today.TodayGeometry.Of(_windowWidth) == Cadence.DesignSystem.Today.TodayWidth.Wide
                ? CadenceType.Answer
                : CadenceType.Claim,
            story.Headline);
        headline.Foreground = CadenceTheme.Current.Brush(_ink);
        // One line, as the Mac has it: a headline that wraps is a headline that pushes the band down the page.
        headline.TextWrapping = TextWrapping.NoWrap;
        headline.TextTrimming = TextTrimming.CharacterEllipsis;
        headline.Margin = new Thickness(0, CadenceSpace.S4, 0, CadenceSpace.S4);
        words.Children.Add(headline);

        _sentence = Text(CadenceType.Sentence, story.Sentence, _ink);
        _sentence.MaxLines = 2;
        // Two lines reserved, so the hero never changes height with the words (TodayHero.swift:62). The reservation is a slot
        // around the text, not a minimum on it: a MinHeight on the text block measured 20 for a one-line sentence on run
        // 51541026948, which is the box fitting its words after all. The Mac gives the sentence a frame of exactly two line
        // heights, and none at the compact width, so this does the same. The number and its reason live on TodayGeometry, where
        // a test holds them rather than in a comment beside a bare 2.
        _sentenceSlot = new Grid
        {
            Height = TodayGeometry.SentenceReservedHeight,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _sentenceSlot.Children.Add(_sentence);
        AutomationProperties.SetName(_sentenceSlot, SentenceSlotName);
        words.Children.Add(_sentenceSlot);

        // The chart lives inside the hero card, under the words, on the world's own ground: it was being added to the page
        // beside the card, which put the band on the canvas and pulled its axis labels off the left edge.
        FrameworkElement? chart = null;
        if (day.Band is { } band)
        {
            // The band with its table twin: the picture, the pill that swaps it for the same figures as a table, and the
            // legend under the picture (TodayBandView.swift:9-60). The table is not a fallback - it is the form of the same
            // data for a person who reads tables rather than pictures.
            // The world goes with the band because its ribbon is drawn in the world's two tones, as the Mac draws it
            // (TodayBandView.swift:131-133): the same card, the same colours, and the contrast edge on the same shape.
            chart = new BandBlock(band, _ink, showTable: BandAsTable, world: Cadence.DesignSystem.Colour.ColorWorld.For(story.State));
        }
        else if (story.State == DayState.Learning && day.Context?.Rhythm is { } rhythm)
        {
            var done = TodayLearning.DoneFor(rhythm.CountedDays, firstSync: false);
            chart = (FrameworkElement)LearningDots(done);
        }

        // The forest world's night sky: eighteen stars in the top of the hero, at the Mac's own positions rather than a random
        // field, so the same day looks the same twice.
        var stage = new Grid();
        stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // The stars go in first so the words paint over them: the sky is behind the headline, not sprinkled on it.
        if (Cadence.DesignSystem.Colour.ColorWorld.For(story.State).Name == Cadence.DesignSystem.Colour.ColorWorld.Forest.Name)
        {
            stage.Children.Add(StarField());
        }

        stage.Children.Add(heroRow);

        if (chart is not null)
        {
            chart.Margin = new Thickness(0, CadenceSpace.S16, 0, 0);
            Grid.SetRow(chart, 1);
            stage.Children.Add(chart);
        }

        _hero.Children.Add(_heroCard);
        _heroCard.Child = stage;

        // The story's voice is what a screen reader says, not a third line on the page: the Mac hands it to
        // accessibilityLabel and never draws it (TodayBandModel.swift's band.voice, TodayCards.swift's metric.voice). Drawn,
        // it repeated the headline in smaller type, which is exactly what it is not for.
        AutomationProperties.SetName(words, $"{story.Headline} {story.Sentence} {story.Voice}".Trim());

        // The counts are the day's own facts, so they are drawn only for a day that has them: a store that could not be read
        // cannot know that nothing is planned, and "0 of 0 done" on the failure sheet read as "nothing done" at the moment the
        // app should have said nothing at all.
        if (LayoutOf(day) is not (TodayLayout.StoreProblem or TodayLayout.FirstRun))
        {
            var ring = day.Ring;
            words.Children.Add(Text(
                CadenceType.Label,
                $"{ring.Done} of {ring.Planned} done · {ring.Slipped} slipped · {ring.Dropped} dropped",
                _ink));
        }

        // The Mac's Today hero never reads the streak setting (no Today view in the Mac reads it), so the count is drawn
        // whenever the day has one and the toggle takes the Insights chapter and nothing else.
        if (day.Streak is { } streak)
        {
            words.Children.Add(Text(
                CadenceType.Comparison,
                streak.SealedWorkdays == 1 ? "1 sealed workday" : $"{streak.SealedWorkdays} sealed workdays",
                _ink));
        }

        // The hero's chart slot. A band when there is a usual range to draw it against; otherwise, while the app is still
        // learning the rhythm, the dots and the caption that says how many workdays are left (the Mac's HeroChart).
        ApplyWidth(_windowWidth);

        _column.Children.Add(_hero);

        // The layout, exactly as the Mac's TodayInput decides it: the state first, then whether the day has anything in it.
        var layout = LayoutOf(day);

        // The last workday's card, first in the column, in the two layouts the Mac draws it in (TodayView.swift:41-58): an
        // unplanned day and a populated one. A first run, a store problem or a day off has nothing to wrap up, and the Mac draws
        // no card there either. It is drawn above the day's own cards because it is the one thing on the page with a deadline.
        if (day.Yesterday is { } yesterday && layout is TodayLayout.Unplanned or TodayLayout.Full)
        {
            _column.Children.Add(YesterdayCard(yesterday));
        }

        switch (layout)
        {
            case TodayLayout.FirstRun:
                // The setup steps are a later slice, so the card is the Mac's own placeholder for the case where setup cannot
                // be shown: it says what it is and what to do about it rather than leaving the page blank
                // (TodayCards.swift:450-460, FirstRunPlaceholder).
                _column.Children.Add(FirstRunPlaceholderCard());
                break;
            case TodayLayout.StoreProblem:
                // The Mac's FailureCard: what happened, what is safe and what to do. The hero's sentence is the day's own
                // voice, so the card is not a second copy of it: it names the failure, says what is safe and offers the two
                // actions (TodayCards.swift, FailureCard).
                _column.Children.Add(new FailureCard(FailureCopy.For(FailureKind), OnFailure));
                break;
            case TodayLayout.DayOff:
                // The Mac's WeekCard (TodayCards.swift:327-342, CardSlots at TodayControls.swift:93-118): four slots, not a
                // sentence of our own. The card used to read "3 sealed workdays this week", which dropped the numeral, the
                // "You sealed" sentence and the line that tells a person on a day off that the day costs them nothing.
                _column.Children.Add(WeekCard(day));
                break;
            case TodayLayout.Unplanned:
                // The Mac's UnplannedCard (TodayCards.swift:343-380): its own headline, the carried tasks when there are any,
                // and inside the card the log field and the day's action. It used to be a label reading TODAY with one
                // sentence and an action, which named nothing a person would recognise as their own day.
                _column.Children.Add(UnplannedCard(day));
                // The hint is the page's, not the card's, and only where logging is possible: the Mac draws it after the
                // card for the same reason (TodayView.swift:42-47).
                if (Save is not null) _column.Children.Add(Note(Strings.Unplanned));
                break;
            default:
                if (day.Tasks.Count == 0)
                {
                    _planRows.Children.Add(Text(CadenceType.Body, Strings.NoPlan, CadenceColor.Ink3));
                }
                else
                {
                    // The index is what a discreet title is: the row's place in the plan, not the words on it.
                    for (var i = 0; i < day.Tasks.Count; i++)
                    {
                        _planRows.Children.Add(Row(day.Tasks[i], i));
                    }
                }

                if (Action is { } dayAction) _planRows.Children.Add(ActionButton(dayAction));
                var plan = Card(Strings.Plan, _planRows);
                var cards = TodayMetrics.InOrder(day.Metrics);
                if (cards.Count == 0)
                {
                    _column.Children.Add(plan);
                }
                else if (Cadence.DesignSystem.Today.TodayGeometry.Of(_windowWidth) == Cadence.DesignSystem.Today.TodayWidth.Wide)
                {
                    // The Mac's wide layout: the plan beside the metrics, two to a row inside the metrics card. Narrow and
                    // compact stack them, which is what the Mac does at 800 and below.
                    var pair = new Grid { ColumnSpacing = CadenceSpace.S16 };
                    pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                    pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                    pair.Children.Add(plan);
                    var metrics = MetricsCard(cards);
                    Grid.SetColumn(metrics, 1);
                    pair.Children.Add(metrics);
                    _column.Children.Add(pair);
                }
                else
                {
                    _column.Children.Add(plan);
                    _column.Children.Add(MetricsCard(cards));
                }

                if (day.Context is { Entries.Count: > 0 } context)
                {
                    _column.Children.Add(Card(Strings.FoundToday, FoundRows(context.Entries)));
                }

                // Log something: one line and the hotkey that also opens it. The Mac's Today has the same field, and it saves
                // through the same path the panel does rather than a second one.
                _column.Children.Add(Card(Strings.LogSomething, LogField()));

                break;
        }
    }

    /// <summary>
    /// The Mac's <c>TodayInput.layout</c>: the day's own state decides first, and only a day with nothing in it falls
    /// through to the unplanned layout.
    /// </summary>
    private static TodayLayout LayoutOf(DayStateDto day) => day.Story.State switch
    {
        DayState.FirstRun => TodayLayout.FirstRun,
        DayState.StoreProblem => TodayLayout.StoreProblem,
        DayState.Leave or DayState.Sick or DayState.Holiday or DayState.Weekend => TodayLayout.DayOff,
        _ => day.Tasks.Count == 0 && (day.Context?.Entries.Count ?? 0) == 0 ? TodayLayout.Unplanned : TodayLayout.Full,
    };

    /// <summary>
    /// The Mac's <c>WeekCard</c>: the label, "You sealed", the numeral with its unit ("3 of 5 workdays"), and the line
    /// that says days off are never counted against you. Each is drawn in the Mac's own slot height, so the card keeps its
    /// shape whether or not the core has a week to report: a week the core did not send draws the Mac's unknown numeral and
    /// keeps the other three slots, because the rule about days off is true on every day off.
    /// </summary>
    private static CadenceSurface WeekCard(DayStateDto day)
    {
        var stack = new StackPanel { Spacing = 0 };
        stack.Children.Add(Text(CadenceType.Label, Strings.ThisWeek, CadenceColor.Ink3));

        var sentence = Text(CadenceType.Sentence, TodayWeekCard.Sentence, CadenceColor.Ink);
        sentence.MinHeight = CadenceSize.SentenceSlot;
        sentence.Margin = new Thickness(0, CadenceSpace.S4, 0, 0);
        stack.Children.Add(sentence);

        stack.Children.Add(WeekNumeral(day.Context?.Week));

        var comparison = Text(CadenceType.Comparison, TodayWeekCard.Comparison, CadenceColor.Ink3);
        comparison.MinHeight = CadenceSize.ComparisonSlot;
        stack.Children.Add(comparison);

        var surface = new CadenceSurface
        {
            Kind = SurfaceKind.Card,
            InnerPadding = new Thickness(CadenceSpace.S16),
            Inner = stack,
        };
        // The card announces what it is, so a screen reader hears one named card rather than a run of loose words.
        AutomationProperties.SetName(surface, Strings.ThisWeek);
        return surface;
    }

    /// <summary>
    /// The week card's numeral: the sealed workdays out of the workdays the week has had (the Mac's <c>weekValue</c>,
    /// TodayInput.swift:497-500). A week the core did not send, or one with no workday in it yet, draws the Mac's unknown
    /// mark rather than a zero, which would read as "you sealed nothing" on a Monday morning.
    /// </summary>
    private static StackPanel WeekNumeral(WeekSealsDto? week)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = CadenceSpace.S4,
            Height = CadenceSize.NumberSlot,
        };

        var number = Text(CadenceType.Numeral, TodayWeekCard.Number(week), CadenceColor.Ink);
        number.VerticalAlignment = VerticalAlignment.Bottom;
        row.Children.Add(number);

        // "of 4 workdays", and "of 1 workday" when the week has had one: the rule is the portable one, tested beside it.
        var unitText = TodayWeekCard.Unit(week);
        if (unitText.Length == 0) return row;

        var unit = Text(CadenceType.NumeralUnit, unitText, CadenceColor.Ink);
        unit.VerticalAlignment = VerticalAlignment.Bottom;
        unit.Margin = new Thickness(0, 0, 0, CadenceSpace.S6);
        row.Children.Add(unit);
        return row;
    }

    /// <summary>What the day holds: one line per entry, titled as the entry is titled.</summary>
    /// <summary>
    /// The found card's rows: up to five, each with its family's own dot, its time in a column of its own, its title and its
    /// ticket when it has one, then the way to the whole list. The dot is never the only sign of a family: the row's own
    /// words carry the rest.
    /// </summary>
    private UIElement FoundRows(IReadOnlyList<EntryDto> entries)
    {
        var stack = new StackPanel { Spacing = CadenceSpace.S4 };
        var index = 0;
        foreach (var entry in entries.Take(5))
        {
            var row = new Grid { ColumnSpacing = CadenceSpace.S8, Height = Cadence.DesignSystem.Geometry.CadenceSize.FoundRow };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = Cadence.DesignSystem.Geometry.CadenceSpace.S8,
                Height = Cadence.DesignSystem.Geometry.CadenceSpace.S8,
                Fill = CadenceTheme.Current.Brush(CadenceColor.Family(FamilyOf(entry.Family))),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(dot, 0);
            row.Children.Add(dot);

            var time = Text(CadenceType.Body, entry.OccurredAt?.ToLocalTime().ToString("HH:mm") ?? string.Empty, CadenceColor.Ink2);
            time.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(time, 1);
            row.Children.Add(time);

            var title = Text(CadenceType.Body, Privacy.Title(entry.Title, index), CadenceColor.Ink);
            title.VerticalAlignment = VerticalAlignment.Center;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(title, 2);
            row.Children.Add(title);

            // A key the title already carries is not shown twice, and discreet mode hides it either way.
            if (Privacy.Ticket(entry.Ticket?.Key) is { } key)
            {
                var chip = Text(CadenceType.Body, key, CadenceColor.Ink2);
                chip.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(chip, 3);
                row.Children.Add(chip);
            }

            stack.Children.Add(row);
            index++;
        }

        if (entries.Count > 5)
        {
            var see = new Button
            {
                Content = Strings.SeeEverything,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            see.Click += (_, _) => OpenLog?.Invoke();
            stack.Children.Add(see);
        }

        return stack;
    }

    /// <summary>The contract's family as the design system's own work family, so a row's dot and its word agree.</summary>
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

    /// <summary>
    /// The log field: one line, the hotkey that opens the bar, and Enter to save it. A failed save keeps the line and says why
    /// underneath, which is the panel's own rule.
    /// </summary>
    private UIElement LogField()
    {
        var stack = new StackPanel { Spacing = CadenceSpace.S4 };

        // The same field the panel draws, from the same control: the Mac's row is the field, the two chips once there are words, and
        // the Log button (TodayControls.swift:335-372). The button is the host's, so it is the box's trailing element; everything about
        // the line and its parse belongs to the box, which is why a line set in code draws its chips here too.
        var box = new LogFieldBox(CadenceType.Body.Size, Cadence.DesignSystem.Panel.AccessKeys.TodayLog, "Log something")
        {
            Parse = Parse,
            Discreet = () => Discreet,
        };

        var log = new CadenceButton { Kind = ButtonKind.Quiet, Label = "Log", VerticalAlignment = VerticalAlignment.Center };
        log.IsEnabled = false;
        log.Click += (_, _) => box.Submit();
        // The button stays: it is the row's submit, not a hint the chips can take the place of.
        box.SetAfter(log, LogFieldAfter.Always);

        var message = Text(CadenceType.Body, string.Empty, CadenceColor.Ink3);
        message.Visibility = Visibility.Collapsed;

        box.LineChanged += line => log.IsEnabled = !string.IsNullOrWhiteSpace(line) && Save is not null;

        box.Submitted += async (line, kind) =>
        {
            if (Save is null) return;

            var failure = await Save(line, kind);
            if (failure is null)
            {
                box.Clear();
                message.Visibility = Visibility.Collapsed;
                return;
            }

            message.Text = failure;
            message.Visibility = Visibility.Visible;
        };

        stack.Children.Add(box);
        stack.Children.Add(message);
        _field = box;
        return stack;
    }

    /// <summary>
    /// The star field: a canvas with one small circle per star, placed by the Mac's own arithmetic so the pattern is a design
    /// rather than a scatter, and marked decorative for a screen reader.
    /// </summary>
    private Canvas StarField()
    {
        var canvas = new Canvas { IsHitTestVisible = false, Height = TodayGeometry.EmptyChart + CadenceSpace.S24 };
        AutomationProperties.SetAccessibilityView(canvas, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        canvas.SizeChanged += (_, size) =>
        {
            canvas.Children.Clear();
            for (var i = 0; i < TodayGeometry.Stars; i++)
            {
                var star = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = TodayGeometry.StarSize,
                    Height = TodayGeometry.StarSize,
                    Fill = CadenceTheme.Current.Tint(_ink, TodayGeometry.StarOpacity),
                };
                Canvas.SetLeft(star, size.NewSize.Width * ((i * 37) % 100) / 100.0);
                Canvas.SetTop(star, size.NewSize.Height * TodayGeometry.StarField * ((i * 23) % 44) / 44.0);
                canvas.Children.Add(star);
            }
        };
        return canvas;
    }

    /// <summary>The day's one action as a primary capsule, which is the only filled button on the page.</summary>
    private CadenceButton ActionButton(PanelAction action)
    {
        var button = new CadenceButton
        {
            Kind = ButtonKind.Primary,
            Label = action.Title,
            Margin = new Thickness(0, CadenceSpace.S12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            AccessKey = Cadence.DesignSystem.Panel.AccessKeys.TodayAction,
        };
        AutomationProperties.SetHelpText(button, $"Ctrl+Enter, Alt+{Cadence.DesignSystem.Panel.AccessKeys.TodayAction}");
        button.Click += (_, _) => RunAction?.Invoke(action);
        return button;
    }

    /// <summary>
    /// The Mac's <c>YesterdayCard</c> (TodayCards.swift:381-410): the last workday's summary in two lines and the one action that
    /// closes it, side by side at the wide and narrow widths and stacked when compact, which is how the Mac lays it out.
    /// </summary>
    private UIElement YesterdayCard(YesterdayDto yesterday)
    {
        var words = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        var line = Text(CadenceType.Sentence, yesterday.Line, CadenceColor.Ink);
        // The Mac sets the summary line in the sentence role and then makes it bold (TodayCards.swift:394-396), so the card's
        // first line is the heaviest thing in it and the detail under it is the quieter comparison.
        line.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
        words.Children.Add(line);
        words.Children.Add(Text(CadenceType.Comparison, yesterday.Detail, CadenceColor.Ink3));

        var action = new CadenceButton
        {
            Kind = ButtonKind.Primary,
            Label = yesterday.Action,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(action, yesterday.Action);
        AutomationProperties.SetHelpText(action, $"Wrap up {yesterday.Name}, the day before this one.");
        action.Click += (_, _) => WrapUpYesterday?.Invoke(yesterday);

        var compact = Cadence.DesignSystem.Today.TodayGeometry.Of(_windowWidth) == Cadence.DesignSystem.Today.TodayWidth.Compact;
        FrameworkElement inner;
        if (compact)
        {
            var stack = new StackPanel { Spacing = CadenceSpace.S12 };
            stack.Children.Add(words);
            stack.Children.Add(action);
            inner = stack;
        }
        else
        {
            var row = new Grid { ColumnSpacing = CadenceSpace.S12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(words);
            Grid.SetColumn(action, 1);
            row.Children.Add(action);
            inner = row;
        }

        var card = new CadenceSurface
        {
            Kind = SurfaceKind.Card,
            InnerPadding = new Thickness(CadenceSpace.S16),
            Inner = inner,
        };
        // The Mac's card is one element to a screen reader and reads as its two lines together (TodayCards.swift:407-409).
        AutomationProperties.SetName(card, $"{yesterday.Line}. {yesterday.Detail}");
        return card;
    }

    /// <summary>A card's own line with the day's action under it, for a state that has nothing else to draw.</summary>
    private UIElement ActionRow(string line)
    {
        var stack = new StackPanel { Spacing = 0 };
        stack.Children.Add(Text(CadenceType.Body, line, CadenceColor.Ink2));
        if (Action is { } action) stack.Children.Add(ActionButton(action));
        return stack;
    }

    /// <summary>A line of the app's own words, not a card: a day off, an empty day, a refusal.</summary>
    private UIElement Note(string text) => Text(CadenceType.Sentence, text, CadenceColor.Ink2);

    /// <summary>The Mac's FirstRunPlaceholder: a card that names setup and says how to try it again.</summary>
    private FrameworkElement FirstRunPlaceholderCard()
    {
        var stack = new StackPanel { Spacing = CadenceSpace.S4 };
        stack.Children.Add(Text(CadenceType.Claim, "Setup", CadenceColor.Ink));
        stack.Children.Add(Text(
            CadenceType.Sentence,
            "Cadence could not start setup. Quit Cadence and open it again to try once more.",
            CadenceColor.Ink2));
        return new CadenceSurface { Kind = SurfaceKind.Card, InnerPadding = new Thickness(CadenceSpace.S16), Inner = stack };
    }

    private enum TodayLayout { FirstRun, StoreProblem, DayOff, Unplanned, Full }

    /// <summary>One plan row: its title, and its state in the words the Mac uses for that state.</summary>
    private UIElement Row(PlanTaskDto task, int index)
    {
        var row = new Grid { Height = CadenceSize.TaskRow, ColumnSpacing = CadenceSpace.S8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // The state's own mark: a filled bead for done, a hollow one otherwise, drawn from the same tokens as the ring.
        var bead = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = CadenceTheme.Current.Brush(task.Status == TaskStatus.Done ? CadenceColor.Good : CadenceColor.Ink3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(bead, 0);
        row.Children.Add(bead);

        var shown = Privacy.Title(task.Title, index, "Task");
        var title = Text(CadenceType.Body, shown, CadenceColor.Ink);
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 1);
        row.Children.Add(title);

        var state = Text(CadenceType.Comparison, StateWord(task), CadenceColor.Ink3);
        state.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(state, 2);
        row.Children.Add(state);

        // A row that is still open can be ticked from the page it lives on. A settled row has nothing left to do, so it has no
        // button rather than a disabled one.
        if (task.Status == TaskStatus.Open && Tick is not null)
        {
            var tick = new CadenceButton
            {
                Kind = ButtonKind.Quiet,
                Label = "Done",
                Height = CadenceSize.ControlSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(tick, $"Done: {shown}");
            tick.Click += (_, _) => Tick(task);
            Grid.SetColumn(tick, 3);
            row.Children.Add(tick);
        }

        return row;
    }

    /// <summary>
    /// A quiet pill on the hero's ground: the Mac's capsule at the chip height, in the world's ink at its own tint, with the
    /// shortcut in its help text rather than its label.
    /// </summary>
    private CadenceButton HeroPill(string label, string help)
    {
        var pill = new CadenceButton
        {
            Kind = ButtonKind.Quiet,
            Label = label,
            Height = CadenceSize.Chip,
        };
        // The world's ink at the Mac's onWorldTint over the hero's ground: the same brush the dots and the bracket use.
        var ink = CadenceTheme.Current.Brush(_ink).Color;
        pill.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(28, ink.R, ink.G, ink.B));
        pill.Foreground = CadenceTheme.Current.Brush(_ink);
        pill.Resources["ButtonBackground"] = pill.Background;
        pill.Resources["ButtonBackgroundPointerOver"] = pill.Background;
        pill.Resources["ButtonBackgroundPressed"] = pill.Background;
        AutomationProperties.SetHelpText(pill, help);
        return pill;
    }

    /// <summary>The word for a task's state, the same set the Mac shows beside a plan row.</summary>
    private static string StateWord(PlanTaskDto task) => task.Status switch
    {
        TaskStatus.Open => "open",
        TaskStatus.Done => "done",
        TaskStatus.Slipped => task.SlipReason is { } reason ? "slipped, " + ReasonWord(reason) : "slipped",
        TaskStatus.Dropped => "dropped",
        _ => task.Status.ToString().ToLowerInvariant(),
    };

    private static string ReasonWord(SlipReason reason) => reason switch
    {
        SlipReason.Reprioritised => "reprioritised",
        SlipReason.Blocked => "blocked",
        SlipReason.TooBig => "too big",
        SlipReason.WaitingOnSomeone => "waiting on someone",
        _ => reason.ToString().ToLowerInvariant(),
    };

    private static TextBlock Text(TypeToken token, string text, ColorToken colour)
    {
        var block = CadenceTypeface.Current.Block(token, text);
        block.Foreground = CadenceTheme.Current.Brush(colour);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    /// <summary>
    /// The learning dots: one circle per workday, filled for the days counted, ringed for the rest, with the Mac's caption
    /// underneath. The count is the core's own <c>countedWorkdays</c>; this only draws it.
    /// </summary>
    private static UIElement LearningDots(int done)
    {
        var of = TodayLearning.MinimumDays;
        var row = new CadenceWrapPanel { HorizontalAlignment = HorizontalAlignment.Left };
        for (var i = 0; i < of; i++)
        {
            var filled = i < done;
            row.Children.Add(new Border
            {
                Width = Cadence.DesignSystem.Today.TodayGeometry.LearnDot,
                Height = Cadence.DesignSystem.Today.TodayGeometry.LearnDot,
                CornerRadius = new CornerRadius(Cadence.DesignSystem.Today.TodayGeometry.LearnDot / 2),
                Background = filled ? CadenceTheme.Current.Brush(CadenceColor.Ink) : null,
                BorderBrush = CadenceTheme.Current.Brush(CadenceColor.Ink),
                BorderThickness = new Thickness(filled ? 0 : Cadence.DesignSystem.Today.TodayGeometry.LearnRing),
                Margin = new Thickness(0, 0, Cadence.DesignSystem.Today.TodayGeometry.LearnGap, 0),
            });
        }

        var stack = new StackPanel
        {
            Spacing = CadenceSpace.S6,
            MinHeight = Cadence.DesignSystem.Today.TodayGeometry.EmptyChart,
            VerticalAlignment = VerticalAlignment.Top,
        };
        stack.Children.Add(row);
        var caption = Text(CadenceType.Body, TodayLearning.Caption(done, firstSync: false), CadenceColor.Ink2);
        caption.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        stack.Children.Add(caption);
        AutomationProperties.SetName(stack, $"{done} of {of} workdays. {TodayLearning.Caption(done, firstSync: false)}");
        return stack;
    }

    /// <summary>
    /// The four metric cards, two to a row as the Mac draws them. Each is the core's own label, value, sentence and
    /// comparison; the picture is not sent yet, so a tile is its words and its number rather than a chart pretending to be one.
    /// </summary>
    private static CadenceSurface MetricsCard(IReadOnlyList<DayMetricDto> cards)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S12, RowSpacing = CadenceSpace.S12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < cards.Count; i++)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tile = MetricTile(cards[i]);
            Grid.SetRow(tile, i / 2);
            Grid.SetColumn(tile, i % 2);
            grid.Children.Add(tile);
        }

        return Card(Strings.Metrics, grid);
    }

    private static StackPanel MetricTile(DayMetricDto card)
    {
        var stack = new StackPanel { Spacing = CadenceSpace.S4 };
        stack.Children.Add(Text(CadenceType.Label, card.Label, CadenceColor.Ink3));
        stack.Children.Add(Text(CadenceType.Answer, TodayMetrics.Value(card.Value), CadenceColor.Ink));
        if (card.Sentence.Length > 0) stack.Children.Add(Text(CadenceType.Body, card.Sentence, CadenceColor.Ink2));
        if (card.Comparison.Length > 0) stack.Children.Add(Text(CadenceType.Comparison, card.Comparison, CadenceColor.Ink3));
        AutomationProperties.SetName(stack, card.Voice);

        // Every card has a table twin (TodayCards.swift:154-172): the same numbers as rows, reached by the toggle in the card's
        // own corner, whose word is what pressing it shows rather than what is showing. A card the core sent no rows for has
        // nothing to twin, so it gets no toggle rather than a dead one.
        if (!TodayMetrics.HasTwin(card)) return stack;

        // The card's picture, when the core sent one: the twin replaces it rather than stacking under it, which is the Mac's
        // own arrangement (TodayCards.swift:180-216) - a card showing its chart and its table at once is a card that says
        // everything twice.
        FrameworkElement? picture = card.Picture is { } shape ? MetricPicture(shape) : null;
        if (picture is not null) stack.Children.Add(picture);

        var showsTable = false;
        var table = TwinTable(card.TableRows);
        table.Visibility = Visibility.Collapsed;
        stack.Children.Add(table);

        var toggle = new CadenceButton
        {
            Kind = ButtonKind.Quiet,
            Label = TodayMetrics.ToggleLabel(showsTable: false),
            Height = CadenceSize.ControlSecondary,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetName(toggle, TodayMetrics.ToggleVoice(showsTable: false));
        toggle.Click += (_, _) =>
        {
            showsTable = !showsTable;
            table.Visibility = showsTable ? Visibility.Visible : Visibility.Collapsed;
            if (picture is not null) picture.Visibility = showsTable ? Visibility.Collapsed : Visibility.Visible;
            toggle.Label = TodayMetrics.ToggleLabel(showsTable);
            AutomationProperties.SetName(toggle, TodayMetrics.ToggleVoice(showsTable));
        };
        stack.Children.Add(toggle);
        return stack;
    }

    /// <summary>
    /// A metric card's picture, from the core's closed set (TodayCards.swift:180-216): one square per item eight to a row, the
    /// day's span as a bar filled to its share, or the counts by family as words beside their colours. Each is marked
    /// decorative, because the card's own voice already says what it shows.
    /// </summary>
    private static FrameworkElement MetricPicture(MetricPictureDto picture)
    {
        FrameworkElement drawn = picture.Kind switch
        {
            MetricPictureKind.Blocks => Blocks(picture),
            MetricPictureKind.Span => SpanBar(picture),
            _ => Legend(picture),
        };
        AutomationProperties.SetAccessibilityView(
            drawn, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        drawn.Margin = new Thickness(0, CadenceSpace.S4, 0, 0);
        return drawn;
    }

    /// <summary>
    /// A work family's colour. The contract's <c>Family</c> and the design system's <c>WorkFamily</c> are two closed sets with
    /// the same members, kept apart so the contract does not depend on the drawing; this is the one place they meet.
    /// </summary>
    private static ColorToken FamilyColour(Cadence.Contracts.Family family) => family switch
    {
        Cadence.Contracts.Family.Delivery => CadenceColor.Delivery,
        Cadence.Contracts.Family.Review => CadenceColor.Review,
        Cadence.Contracts.Family.Initiative => CadenceColor.Initiative,
        Cadence.Contracts.Family.Ownership => CadenceColor.Ownership,
        Cadence.Contracts.Family.Leadership => CadenceColor.Leadership,
        Cadence.Contracts.Family.Ai => CadenceColor.Ai,
        _ => CadenceColor.Ink3,
    };

    /// <summary>One square per item, eight to a row, in the family's colour (TodayCards.swift:219-235).</summary>
    private static FrameworkElement Blocks(MetricPictureDto picture)
    {
        // Eight to a row and a four-point gap, the Mac's own numbers: a grid that reflowed with the width would put the same
        // count on a different shape at every window size.
        const int columns = 8;
        const double size = 12;
        var count = Math.Max(0, picture.Count ?? 0);
        var grid = new Grid { ColumnSpacing = CadenceSpace.S4, RowSpacing = CadenceSpace.S4, HorizontalAlignment = HorizontalAlignment.Left };
        for (var column = 0; column < columns; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(size) });
        }

        for (var i = 0; i < count; i++)
        {
            if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(size) });
            var square = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(CadenceRadius.Small / 2),
                Background = CadenceTheme.Current.Brush(FamilyColour(picture.Family ?? Cadence.Contracts.Family.Delivery)),
            };
            Grid.SetRow(square, i / columns);
            Grid.SetColumn(square, i % columns);
            grid.Children.Add(square);
        }

        return grid;
    }

    /// <summary>
    /// The day's span: the track, and the share of it the day has filled, starting seven per cent in as the Mac's spanStart
    /// does so a bar at zero still reads as a bar (TodayCards.swift:188-204).
    /// </summary>
    private static FrameworkElement SpanBar(MetricPictureDto picture)
    {
        const double height = 16;
        // The Mac's spanStart: the fill begins seven per cent in, so a day at zero still reads as a bar rather than a line.
        const double start = 0.07;
        var track = new Grid { Height = height, HorizontalAlignment = HorizontalAlignment.Stretch };
        track.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(height / 2),
            Background = CadenceTheme.Current.Brush(CadenceColor.Track),
        });

        if (picture.Share is { } share && share > 0)
        {
            var fill = new Border
            {
                CornerRadius = new CornerRadius(height / 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0.5),
                    EndPoint = new Windows.Foundation.Point(1, 0.5),
                    GradientStops =
                    {
                        new GradientStop { Color = CadenceTheme.Current.Brush(CadenceColor.Ownership).Color, Offset = 0 },
                        new GradientStop { Color = CadenceTheme.Current.Brush(CadenceColor.Initiative).Color, Offset = 0.5 },
                        new GradientStop { Color = CadenceTheme.Current.Brush(CadenceColor.Leadership).Color, Offset = 1 },
                    },
                },
            };
            track.Children.Add(fill);

            // Measured rather than assumed: the bar's width is the card's, and a share of it means nothing until the card has
            // one. The fill starts seven per cent in and covers the share of the room that is left, so a full day fills the bar
            // instead of overflowing it.
            void Place(double width)
            {
                var inset = width * start;
                fill.Margin = new Thickness(inset, 0, 0, 0);
                fill.Width = Math.Max(0, (width - inset) * Math.Clamp(share, 0, 1));
            }

            Place(track.ActualWidth);
            track.SizeChanged += (_, size) => Place(size.NewSize.Width);
        }

        return track;
    }

    /// <summary>Counts by family as words beside their colours (TodayCards.swift:205-215).</summary>
    private static FrameworkElement Legend(MetricPictureDto picture)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S16 };
        foreach (var item in picture.Legend ?? [])
        {
            var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S6, VerticalAlignment = VerticalAlignment.Center };
            pair.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = CadenceTheme.Current.Brush(FamilyColour(item.Family)),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var words = Text(CadenceType.Body, item.Text, CadenceColor.Ink);
            words.MaxLines = 1;
            pair.Children.Add(words);
            line.Children.Add(pair);
        }

        return line;
    }

    /// <summary>
    /// The Mac's <c>TwinTable</c> (TodayCards.swift:238-253): the words on the left in the quieter ink and the figure on the
    /// right in the ink, eight apart across and four between rows.
    /// </summary>
    private static UIElement TwinTable(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S8, RowSpacing = CadenceSpace.S4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (left, right) = TodayMetrics.Cells(rows[i]);
            var words = Text(CadenceType.Comparison, left, CadenceColor.Ink2);
            var figure = Text(CadenceType.Comparison, right, CadenceColor.Ink);
            figure.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(words, i);
            Grid.SetColumn(words, 0);
            Grid.SetRow(figure, i);
            Grid.SetColumn(figure, 1);
            grid.Children.Add(words);
            grid.Children.Add(figure);
        }

        return grid;
    }

    /// <summary>
    /// The Mac's <c>UnplannedCard</c>: a card for a day with nothing planned and nothing found. Its headline is the Mac's
    /// own rule (TodayInput.swift:333-338) - "Pick up where you left off" when tasks were carried, otherwise "You have not
    /// planned today yet" - then a row per carried task, then the log field and the day's action inside the same card, because
    /// a person with an empty day needs the place to write in it rather than a sentence telling them the day is empty.
    /// </summary>
    private UIElement UnplannedCard(DayStateDto day)
    {
        var carried = day.Carried ?? [];
        var title = carried.Count > 0 ? Strings.UnplannedCarried : Strings.UnplannedEmpty;

        var stack = new StackPanel { Spacing = CadenceSpace.S8 };
        stack.Children.Add(Text(CadenceType.Claim, title, CadenceColor.Ink));

        for (var index = 0; index < carried.Count; index++)
        {
            if (index > 0)
            {
                stack.Children.Add(new Border { Height = 1, Background = CadenceTheme.Current.Brush(CadenceColor.Line) });
            }

            stack.Children.Add(CarriedRow(carried[index], index));
        }

        // The field and the action, side by side as the Mac draws them, and only what this page can actually do: no field
        // where there is nothing to save through, and no button where the day has no action.
        if (Save is not null || Action is { })
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = CadenceSpace.S8,
                Margin = new Thickness(0, CadenceSpace.S12, 0, 0),
            };
            if (Save is not null) row.Children.Add(LogField());
            if (Action is { } action) row.Children.Add(ActionButton(action));
            stack.Children.Add(row);
        }

        var surface = new CadenceSurface
        {
            Kind = SurfaceKind.Card,
            InnerPadding = new Thickness(CadenceSpace.S16),
            Inner = stack,
        };
        AutomationProperties.SetName(surface, title);
        return surface;
    }

    /// <summary>
    /// A task carried from an earlier day: its name, and the word the Mac puts beside it. It has no tick, because a carried
    /// task is not this day's to finish from here - the Mac's own row is not editable either (TodayCards.swift:353-360).
    /// </summary>
    private UIElement CarriedRow(PlanTaskDto task, int index)
    {
        var row = new Grid { Height = CadenceSize.TaskRow, ColumnSpacing = CadenceSpace.S8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var shown = Privacy.Title(task.Title, index, "Task");
        var title = Text(CadenceType.Body, shown, CadenceColor.Ink);
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 0);
        row.Children.Add(title);

        var note = Text(CadenceType.Comparison, Strings.Carried, CadenceColor.Ink3);
        note.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(note, 1);
        row.Children.Add(note);
        return row;
    }

    private static CadenceSurface Card(string label, UIElement content)
    {
        var stack = new StackPanel { Spacing = CadenceSpace.S12 };
        stack.Children.Add(Text(CadenceType.Label, label, CadenceColor.Ink3));
        stack.Children.Add(content);
        var surface = new CadenceSurface
        {
            Kind = SurfaceKind.Card,
            InnerPadding = new Thickness(CadenceSpace.S16),
            Inner = stack,
        };
        // The card announces what it is - "PLAN", "TODAY", "FOUND TODAY" - so a screen reader hears one named card rather than a
        // run of loose words, and a check can ask where the plan card is rather than guessing from a heading drawn inside it.
        AutomationProperties.SetName(surface, label);
        return surface;
    }

    /// <summary>
    /// Applies the Mac's three designed widths: the hero's side inset tightens when compact, and the day's sentence is capped
    /// at the Mac's 544 only at the wide width. The classification is the portable model's, so the boundaries are tested where
    /// they can be rather than only in a window someone has to resize.
    /// </summary>
    private void ApplyWidth(double windowWidth)
    {
        _windowWidth = windowWidth;
        var width = Cadence.DesignSystem.Today.TodayGeometry.Of(windowWidth);
        var side = Cadence.DesignSystem.Today.TodayGeometry.SideFor(width);
        // The hero is full bleed: the card itself carries the side inset, so the page does not inset it a second time.
        _hero.Margin = new Thickness(-CadenceSpace.WindowContent, 0, -CadenceSpace.WindowContent, 0);
        _heroCard.Padding = new Thickness(side, CadenceSpace.S20, side, CadenceSpace.S20);

        if (_sentence is not null)
        {
            _sentence.MaxWidth = Cadence.DesignSystem.Today.TodayGeometry.SentenceCapFor(width, Math.Max(0, windowWidth));
        }

        // A width of zero is not a width: an element that has not been laid out reports one, and treating it as compact cleared the
        // sentence's reservation on the way past. The same guard the rebuild has, for the same reason.
        if (_sentenceSlot is not null && windowWidth > 0)
        {
            // The Mac reserves the sentence's two lines at every width but the compact one, where the sentence is as tall as it
            // is (TodayHero.swift:62). NaN is auto in this framework, which is the Mac's nil.
            _sentenceSlot.Height = width == Cadence.DesignSystem.Today.TodayWidth.Compact
                ? double.NaN
                : TodayGeometry.SentenceReservedHeight;
        }

        if (_tempo is not null)
        {
            // The Mac's hero Tempo: 150 wide, 96 when narrow, and gone when compact, where it steps aside for the words.
            _tempo.Width = Cadence.DesignSystem.Today.TodayGeometry.TempoFor(width);
            _tempo.Visibility = width == Cadence.DesignSystem.Today.TodayWidth.Compact
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        // Whether the plan sits beside the metrics or under them is decided inside Show, so a page built at one width keeps that
        // arrangement until it is built again. Without this a window resized across the 800 point boundary kept the stacked
        // arrangement it started with, and a page built before its first layout pass - a capture sheet is built before it is
        // measured - was built at a width of zero, which is the compact class, so every width sheet drew the stacked page.
        // Only a window that is on screen and has a real width rebuilds. A page built off-screen - a capture sheet is built before
        // it is measured - reports a width of zero on its first layout pass, and rebuilding on that pass threw the page away and
        // built it again as the compact one: it is why a one-word sentence measured 0 high on run 51546203692. The harness sets
        // WindowWidth instead, so its pages are built at the right width the first time and never rebuilt at all.
        if (IsLoaded && windowWidth > 0 && _day is { } day && width != _builtAt)
        {
            Show(day);
        }
    }

    /// <summary>
    /// The width the page is laid out for. A host that knows the width before the first layout pass - a capture sheet does, and so
    /// does anything that builds a page off-screen - sets this so the page is built at that width rather than at zero and then
    /// rebuilt once the window reports its size.
    /// </summary>
    public double WindowWidth
    {
        get => _windowWidth;
        set => ApplyWidth(value);
    }

    /// <summary>The words this view says itself, kept in one place so they can be translated later.</summary>
    private static class Strings
    {
        public const string Plan = "PLAN";
        public const string FoundToday = "FOUND TODAY";
        public const string LogSomething = "LOG SOMETHING";
        public const string SeeEverything = "See everything";
        public const string Metrics = "TODAY";
        public const string ThisWeek = "THIS WEEK";
        public const string NoPlan = "Nothing is planned for today yet.";
        // The Mac's own headline rules (TodayInput.swift:333-338). The card used to be labelled TODAY, which is a page
        // name rather than anything about the day in front of the person reading it.
        public const string UnplannedEmpty = "You have not planned today yet";
        public const string UnplannedCarried = "Pick up where you left off";
        public const string Carried = "Carried";
        public const string Unplanned =
            "Merges, reviews and sessions appear here as they happen.";
    }
}
