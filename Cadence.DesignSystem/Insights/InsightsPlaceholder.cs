namespace Cadence.DesignSystem.Insights;

/// <summary>
/// When Insights shows its placeholder (the Mac's rule, InsightsView.swift:415, and this side's InsightsSection): a read that
/// answers inside a blink must not flash a skeleton, so the placeholder is shown only after a hundred milliseconds and only
/// while the read that asked for it is still the one out.
///
/// The rule is here rather than in the view so it can be tested where a test can run. Two conditions decide it, and both were
/// learned the hard way: the first version checked only the timer, so a fast read drew the page and then had a skeleton thrown
/// over it a hundred milliseconds later, where it stayed until the next read.
/// </summary>
public static class InsightsPlaceholder
{
    /// <summary>How long a read may take before the placeholder is worth drawing.</summary>
    public const int ThresholdMilliseconds = 100;

    /// <summary>
    /// Whether the placeholder still stands once the threshold has passed. <paramref name="readToken"/> is the read that asked
    /// for it, <paramref name="currentRead"/> the newest read, and <paramref name="settledRead"/> the newest read that has
    /// answered. A placeholder stands only for the newest read, and only while that read has not answered.
    /// </summary>
    public static bool Stands(int readToken, int currentRead, int settledRead) =>
        readToken == currentRead && readToken != settledRead;
}
