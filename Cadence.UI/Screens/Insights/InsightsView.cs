using Cadence.Contracts;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Insights;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cadence.UI.Screens.Insights;

/// <summary>
/// Insights (the Mac's <c>Window/InsightsSection.swift</c>, <c>Insights/</c> and <c>Charts/</c>): the nine chapters in order,
/// each with the figure the core computed, the sentence it wrote about it, and the table behind it.
///
/// Each chapter draws the picture the core named in `ChartKind` (see <see cref="InsightCharts"/>) and prints the table twin
/// under it. A chapter with nothing to draw says why in the core's own note instead of drawing an empty box.
/// </summary>
public sealed class InsightsView : UserControl
{
    private readonly StackPanel _column = new() { Spacing = CadenceSpace.S16 };
    private readonly TextBlock _range;
    private readonly StackPanel _head = new() { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S12 };
    private readonly StackPanel _segment = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = CadenceSpace.S2,
        Height = 28,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Raised when the segment asks for another range. The section answers it, because the read is the bridge's.</summary>
    public event EventHandler<Cadence.DesignSystem.Insights.InsightsRange>? RangeChosen;

    /// <summary>The range the segment is showing, so the chosen one reads as chosen.</summary>
    public Cadence.DesignSystem.Insights.InsightsRange Range { get; private set; } =
        Cadence.DesignSystem.Insights.InsightsRange.Month;

    public InsightsView()
    {
        _range = CadenceTypeface.Current.Block(CadenceType.Label);
        _range.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink3);

        // The segment is the Mac's own: Week, Month, Cycle, 28 high, with the chosen one in ink and the others quiet. The row
        // that holds it is built once and kept: a UIElement has one parent, so a fresh row on every draw would take the segment
        // away from the row it already belongs to and the collection would refuse it.
        _head.Children.Add(_segment);
        _head.Children.Add(_range);
        _column.Children.Add(_head);
        DrawSegment();
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _column,
            Padding = new Thickness(CadenceSpace.WindowContent),
        };
    }

    /// <summary>Draws the segment: one button per range, the chosen one in ink.</summary>
    private void DrawSegment()
    {
        _segment.Children.Clear();
        foreach (var range in Cadence.DesignSystem.Insights.InsightsRanges.All)
        {
            var chosen = range == Range;
            var button = new Button
            {
                Content = range.Title(),
                Height = 24,
                Padding = new Thickness(CadenceSpace.S8, 0, CadenceSpace.S8, 0),
                Background = chosen
                    ? CadenceTheme.Current.Brush(CadenceColor.Line)
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Foreground = CadenceTheme.Current.Brush(chosen ? CadenceColor.Ink : CadenceColor.Ink2),
            };
            var picked = range;
            button.Click += (_, _) => RangeChosen?.Invoke(this, picked);
            _segment.Children.Add(button);
        }
    }

    /// <summary>The segment a core range belongs to, or null for one the segment does not offer.</summary>
    // The rule is the design system's now (InsightsRanges.Segment), so the two kinds with no segment of their own are
    // checked by a test rather than by reading this switch.
    private static Cadence.DesignSystem.Insights.InsightsRange? RangeFor(RangeKind kind) =>
        Cadence.DesignSystem.Insights.InsightsRanges.Segment(kind);

    /// <summary>Marks the range the page is showing, so the segment and the chapters cannot disagree.</summary>
    public void SetRange(Cadence.DesignSystem.Insights.InsightsRange range)
    {
        Range = range;
        DrawSegment();
    }

    /// <summary>
    /// Whether the streak chapter is drawn. The setting is the person's, and the streak is the only chapter it can take away:
    /// off hides the chapter rather than drawing a zero (InsightsView.swift:39-52).
    /// </summary>
    public bool ShowsStreak { get; set; } = true;

    /// <summary>
    /// The chapters the person is reading as a table rather than as a picture. The Mac keeps one of these per chapter and shows
    /// one half at a time behind a quiet capsule that says what the other half is (InsightsView.swift:328: a chapter with no chart
    /// gets no twin at all, and the label is Show table until it is pressed, then Show chart).
    /// </summary>
    private readonly HashSet<InsightsChapter> _asTable = [];

    /// <summary>The page as last drawn, so a twin press can redraw it without reading the core again.</summary>
    private InsightsDto? _drawn;

    /// <summary>
    /// Shows the other half of a chapter: the table if the picture is up, the picture if the table is. The page is redrawn from
    /// the answer it already has, because a twin press is a change of view rather than a read.
    /// </summary>
    public void ToggleTwin(InsightsChapter chapter)
    {
        if (!_asTable.Remove(chapter)) _asTable.Add(chapter);
        if (_drawn is { } drawn) Show(drawn);
    }

    /// <summary>Whether a chapter is being read as a table, which is what the twin's own label follows.</summary>
    public bool ShowsTable(InsightsChapter chapter) => _asTable.Contains(chapter);

    /// <summary>Draws the page. A range with too few workdays says so in the core's own note instead of drawing chapters.</summary>
    public void Show(InsightsDto insights)
    {
        ArgumentNullException.ThrowIfNull(insights);
        _drawn = insights;
        _column.Children.Clear();
        // The segment follows the range the core answered with, not the last one anybody clicked: the page opens on a cycle,
        // and a segment still reading "Month" over a label reading "1 AUG TO 30 OCT" is the page disagreeing with itself.
        // Custom and SinceDate have no segment of their own, so the segment keeps the range it was showing for those.
        if (RangeFor(insights.Range.Kind) is { } shown) SetRange(shown);
        _range.Text = insights.Range.Label.ToUpperInvariant();
        _column.Children.Add(_head);

        if (insights.Forming)
        {
            _column.Children.Add(FormingCard(insights));
            return;
        }

        foreach (var chapter in Cadence.DesignSystem.Insights.InsightsChapters.Shown(insights.Chapters, ShowsStreak))
        {
            _column.Children.Add(Chapter(chapter));
        }
    }

    /// <summary>
    /// The Mac's <c>FormingCard</c> (InsightsView.swift:385-411): under fifteen counted workdays the page does not say only
    /// that patterns are forming. It gives the count it has - "Your patterns, 5 of 15 workdays" - then the reason and what is
    /// still true, in a card of the same shape as a chapter. The sentence this replaces said one thing and gave the person
    /// nothing to read, and the count is the whole point of the state.
    ///
    /// The Mac draws Tempo beside the words when the page is wide; this page has no figure yet, so the words stand alone,
    /// which is the Mac's own layout for a narrow page or a page without Tempo.
    /// </summary>
    private static CadenceSurface FormingCard(InsightsDto insights)
    {
        var stack = new StackPanel { Spacing = CadenceSpace.S8 };

        stack.Children.Add(Text(CadenceType.Label, "YOUR PATTERNS", CadenceColor.Ink3));

        var figure = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S6 };
        figure.Children.Add(Text(CadenceType.Numeral, insights.FormingWorkdays.ToString(System.Globalization.CultureInfo.InvariantCulture), CadenceColor.Ink));
        var unit = Text(CadenceType.NumeralUnit, $"of {insights.FormingOf} workdays", CadenceColor.Ink3);
        unit.VerticalAlignment = VerticalAlignment.Bottom;
        unit.Margin = new Thickness(0, 0, 0, CadenceSpace.S6);
        figure.Children.Add(unit);
        stack.Children.Add(figure);

        stack.Children.Add(Text(
            CadenceType.Claim,
            insights.FormingNote ?? "Trends appear after three weeks, because two points are not a pattern.",
            CadenceColor.Ink));
        stack.Children.Add(Text(CadenceType.Comparison, "Until then, here is what is already true.", CadenceColor.Ink3));

        return new CadenceSurface
        {
            Kind = SurfaceKind.Card,
            InnerPadding = new Thickness(CadenceSpace.S16),
            Inner = stack,
        };
    }

    private CadenceSurface Chapter(InsightsChapterDto chapter)
    {
        var stack = new StackPanel { Spacing = CadenceSpace.S8 };

        stack.Children.Add(Text(CadenceType.Label, chapter.Label.ToUpperInvariant(), CadenceColor.Ink3));

        // The figure, its unit beside it, and the claim underneath: the Mac's own order.
        var figure = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S6 };
        figure.Children.Add(Text(CadenceType.Numeral, chapter.Number, CadenceColor.Ink));
        if (!string.IsNullOrEmpty(chapter.Unit))
        {
            var unit = Text(CadenceType.NumeralUnit, chapter.Unit, CadenceColor.Ink3);
            unit.VerticalAlignment = VerticalAlignment.Bottom;
            unit.Margin = new Thickness(0, 0, 0, CadenceSpace.S6);
            figure.Children.Add(unit);
        }

        stack.Children.Add(figure);
        stack.Children.Add(Text(CadenceType.Claim, chapter.Claim, CadenceColor.Ink));
        if (!string.IsNullOrEmpty(chapter.Comparison))
        {
            stack.Children.Add(Text(CadenceType.Comparison, chapter.Comparison, CadenceColor.Ink3));
        }

        // The picture and the table are one thing seen two ways, and the Mac shows one at a time: a chapter with a picture carries
        // a quiet capsule reading Show table, and pressing it puts the table up and the capsule reading Show chart. This build drew
        // both, one under the other, so a chapter showed two answers to the same question at once - the fault UI-INSIGHT-13 names.
        var picture = chapter.Chart is { } kind && chapter.Figures is { } figures ? InsightCharts.Draw(kind, figures) : null;
        var table = chapter.TableRows.Count > 0 ? Table(chapter) : null;

        // The chart reads to a screen reader as its one sentence, which is the Mac's own rule (ChartSupport.swift:262-274: the chart
        // is one accessibility element, its children ignored, its label the summary the core sent with the figures). A picture with no
        // name is a picture a screen reader announces as "image" and nothing else.
        if (picture is not null && chapter.Figures is { } drawn)
        {
            AutomationProperties.SetName(picture, drawn.Summary);
            AutomationProperties.SetAccessibilityView(picture, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content);
        }

        if (picture is not null && table is not null)
        {
            var asTable = ShowsTable(chapter.Id);
            picture.Visibility = asTable ? Visibility.Collapsed : Visibility.Visible;
            table.Visibility = asTable ? Visibility.Visible : Visibility.Collapsed;
            stack.Children.Add(picture);
            stack.Children.Add(table);
            stack.Children.Add(Twin(chapter.Id, asTable));
        }
        else if (picture is not null)
        {
            stack.Children.Add(picture);
        }
        else if (table is not null)
        {
            // No picture, so no twin: the table is the only answer the chapter has, which is the Mac's rule too.
            stack.Children.Add(table);
        }
        else if (!string.IsNullOrEmpty(chapter.Note))
        {
            stack.Children.Add(Text(CadenceType.Comparison, chapter.Note, CadenceColor.Ink3));
        }

        return new CadenceSurface
        {
            Kind = SurfaceKind.Card,
            InnerPadding = new Thickness(CadenceSpace.S16),
            Inner = stack,
        };
    }

    /// <summary>
    /// The twin link: a quiet capsule that says which half you are not looking at. The Mac's is a capsule in the track colour with
    /// its own type token and a focus ring in the design's focus colour (InsightsView.swift:215-235); this is the same shape drawn
    /// with the platform's button, so keyboard, focus and the pressed state stay the platform's.
    /// </summary>
    private UIElement Twin(InsightsChapter chapter, bool asTable)
    {
        var button = new Button
        {
            Content = asTable ? "Show chart" : "Show table",
            Height = 24,
            Padding = new Thickness(CadenceSpace.S8, 0, CadenceSpace.S8, 0),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(0),
            Background = CadenceTheme.Current.Brush(CadenceColor.Track),
            Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink2),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(button, asTable ? "Show chart" : "Show table");
        button.Click += (_, _) => ToggleTwin(chapter);
        return button;
    }

    /// <summary>The chapter's own table: the header row the core named, then its rows.</summary>
    private static UIElement Table(InsightsChapterDto chapter)
    {
        var grid = new Grid { ColumnSpacing = CadenceSpace.S12, RowSpacing = CadenceSpace.S4 };
        var columns = chapter.TableRows.Max(row => row.Count);
        for (var i = 0; i < columns; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (var r = 0; r < chapter.TableRows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = chapter.TableRows[r];
            for (var c = 0; c < row.Count; c++)
            {
                var cell = Text(
                    r == 0 ? CadenceType.Label : CadenceType.Comparison,
                    row[c],
                    r == 0 ? CadenceColor.Ink3 : CadenceColor.Ink);
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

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
