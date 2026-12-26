using System.Globalization;
using Cadence.Contracts;

namespace Cadence.DesignSystem.Today;

/// <summary>
/// The Mac's week card, the one a day off shows (TodayCards.swift:327-342, CardSlots at TodayControls.swift:93-118): a label,
/// the sentence "You sealed", a numeral with its unit, and the line that says days off are never counted against you.
///
/// The words and the numeral rule live here rather than in the view so they can be tested where a test can run: the numeral
/// is the core's own count of sealed workdays out of the workdays the week has had (TodayInput.swift:497-500), and a week the
/// core has not reported draws the Mac's unknown mark instead of a zero, because a zero on a Monday morning would say the
/// person had sealed nothing when the week has not asked anything of them yet.
/// </summary>
public static class TodayWeekCard
{
    /// <summary>The Mac's <c>MetricPart.unknown</c>: one mark, with no unit beside it.</summary>
    public const string Unknown = "-";

    /// <summary>The card's sentence slot.</summary>
    public const string Sentence = "You sealed";

    /// <summary>The card's comparison slot.</summary>
    public const string Comparison = "Days off are never counted against you";

    /// <summary>Whether the card has no week to count, and so draws the unknown mark.</summary>
    public static bool IsUnknown(WeekSealsDto? week) => week is null || week.Workdays <= 0;

    /// <summary>
    /// The numeral: the sealed workdays. The core sends the count; a sender from before it did sends only the dates, which are
    /// the same days counted one by one, so the dates answer when the count is absent.
    /// </summary>
    public static string Number(WeekSealsDto? week)
    {
        if (IsUnknown(week)) return Unknown;
        var sealedCount = week!.SealedCount >= 0 ? week.SealedCount : week.Sealed.Count;
        return sealedCount.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The unit beside the numeral: "of 4 workdays", and "of 1 workday" when the week has had one.</summary>
    public static string Unit(WeekSealsDto? week)
    {
        if (IsUnknown(week)) return string.Empty;
        var workdays = week!.Workdays;
        return $"of {workdays.ToString(CultureInfo.InvariantCulture)} {(workdays == 1 ? "workday" : "workdays")}";
    }
}
