namespace Cadence.DesignSystem.Today;

/// <summary>
/// Today's three designed widths (the Mac's <c>TodayWidth</c>, Window/Today/TodayGeometry.swift): wide, narrow at or below
/// 800, and compact below 480. The thresholds come from the Mac's own numbers - <c>TodayGeometry.stackWidth</c> and
/// <c>CadenceSize.compactWidth</c> - rather than from a number chosen here.
/// </summary>
public enum TodayWidth
{
    /// <summary>The plan beside the metrics, Found today beside Log something.</summary>
    Wide,

    /// <summary>One column, a smaller headline, a smaller Tempo.</summary>
    Narrow,

    /// <summary>Text wraps instead of truncating, and Tempo steps aside.</summary>
    Compact,
}

/// <summary>The numbers that go with those widths, named once so no view carries a bare one.</summary>
public static class TodayGeometry
{
    /// <summary>At or below this window width the Mac stacks its cards (the prototype's 800px container query).</summary>
    public const double StackWidth = 800;

    /// <summary>Below this the Mac switches to its compact layout.</summary>
    public const double CompactWidth = 480;

    /// <summary>The hero's side inset at the wide and narrow widths.</summary>
    public const double HeroSide = 24;

    /// <summary>The hero's side inset when compact.</summary>
    public const double HeroSideCompact = 16;

    /// <summary>How wide the day's sentence may run before it wraps.</summary>
    public const double SentenceMaxWidth = 544;

    /// <summary>
    /// The lines the hero reserves for the day's sentence (the Mac's <c>TodayHero</c> reserves two, so the cards under the
    /// hero do not move when a day's sentence is one line instead of two). Named here rather than written as a 2 in the view,
    /// so a test can hold it: the reservation is the same for a three-word sentence and a thirty-word one, which is the whole
    /// claim and the thing a single picture cannot show.
    /// </summary>
    public const int SentenceReservedLines = 2;

    /// <summary>The height that reservation comes to, in the sentence role's own line height.</summary>
    public static double SentenceReservedHeight => SentenceReservedLines * Type.CadenceType.Sentence.LineHeight;

    /// <summary>A learning dot's diameter (the Mac's <c>learnDot</c>).</summary>
    public const double LearnDot = 22;

    /// <summary>The ring on a dot that is not filled yet (the Mac's <c>learnRing</c>).</summary>
    public const double LearnRing = 2;

    /// <summary>The space between learning dots.</summary>
    public const double LearnGap = 6;

    /// <summary>The failure card's vertical padding (the Mac's <c>failurePaddingV</c>).</summary>
    public const double FailurePaddingV = Geometry.CadenceSpace.S20;

    /// <summary>The failure card's side padding (the Mac's <c>failurePaddingH</c>).</summary>
    public const double FailurePaddingH = Geometry.CadenceSpace.S24;

    /// <summary>How many stars the forest world's night sky carries (the Mac's <c>stars</c>).</summary>
    public const int Stars = 18;

    /// <summary>A star's diameter (the Mac's <c>starSize</c>).</summary>
    public const double StarSize = 3;

    /// <summary>How much of the ink a star carries (the Mac's <c>starOpacity</c>).</summary>
    public const double StarOpacity = 0.7;

    /// <summary>The share of the hero's height the star field fills from the top (the Mac's <c>starField</c>).</summary>
    public const double StarField = 0.44;

    /// <summary>The hero's chart slot's height, which the learning dots occupy when there is no band (the Mac's <c>emptyChart</c>).</summary>
    public const double EmptyChart = 48;

    /// <summary>Tempo's slot in the hero at the wide width (the Mac's <c>tempoWide</c>).</summary>
    public const double TempoWide = 150;

    /// <summary>Tempo's slot when narrow (the Mac's <c>tempoNarrow</c>).</summary>
    public const double TempoNarrow = 96;

    /// <summary>Which of the three widths a window of this size gets.</summary>
    public static TodayWidth Of(double windowWidth) =>
        windowWidth < CompactWidth ? TodayWidth.Compact
        : windowWidth <= StackWidth ? TodayWidth.Narrow
        : TodayWidth.Wide;

    /// <summary>Tempo's slot for a width. Compact is zero: the character steps aside rather than shrinking further.</summary>
    public static double TempoFor(TodayWidth width) => width switch
    {
        TodayWidth.Wide => TempoWide,
        TodayWidth.Narrow => TempoNarrow,
        _ => 0,
    };

    /// <summary>The hero's side inset for a width.</summary>
    public static double SideFor(TodayWidth width) => width == TodayWidth.Compact ? HeroSideCompact : HeroSide;

    /// <summary>
    /// The sentence's cap for a width: the Mac's 544 at the wide width, and the available width otherwise, where a cap would
    /// only fight the column it is already in.
    /// </summary>
    public static double SentenceCapFor(TodayWidth width, double availableWidth) =>
        width == TodayWidth.Wide ? Math.Min(SentenceMaxWidth, availableWidth) : availableWidth;
}
