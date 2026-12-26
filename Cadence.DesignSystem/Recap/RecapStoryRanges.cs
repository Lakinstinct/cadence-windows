namespace Cadence.DesignSystem.Recap;

/// <summary>
/// The captions the story frame draws for the three ranges beyond the week (CORE-UI-115). The harness draws these and the
/// capture sheet requires them, both from this one place, so a caption cannot change without the check changing with it.
///
/// They are sentence case because that is what the frame draws. The recap's own uppercase name ("OCTOBER", "THIS CYCLE") is
/// drawn on the recap hub, not on the story frame, and requiring it on the story sheet is what failed run 51469135324 on a
/// sheet that was drawing exactly what it should.
/// </summary>
public static class RecapStoryRanges
{
    /// <summary>The month recap's caption, as the frame draws it.</summary>
    public const string Month = "October, 1 to 30 Oct";

    /// <summary>The cycle recap's caption, as the frame draws it.</summary>
    public const string Cycle = "This cycle, 1 Sep to 30 Oct";

    /// <summary>The since-1:1 recap's caption, as the frame draws it.</summary>
    public const string OneOnOne = "Since your last 1:1, 12 Oct to 30 Oct";

    /// <summary>The three captions in the order the sheet draws them.</summary>
    public static IReadOnlyList<string> Captions { get; } = [Month, Cycle, OneOnOne];
}
