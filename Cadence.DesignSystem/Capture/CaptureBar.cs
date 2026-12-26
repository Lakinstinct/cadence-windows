using System.Globalization;
using Cadence.Contracts;

namespace Cadence.DesignSystem.Capture;

/// <summary>
/// The capture bar's rules that do not need a window (the Mac's <c>CaptureBarModel</c>, docs/SPEC.md 4.3 and 4.8): what the
/// line under the field says, where Tab moves between the chips, and when there is something to save.
///
/// The chips themselves are the core's: every one comes from <c>CaptureParser</c> through <c>entry.parse</c>, the same parser
/// <c>cadence log</c> runs, so the bar and the CLI cannot disagree about what a line says. Nothing here parses text.
/// </summary>
/// <summary>How the bar was opened: a capture, or the quick-note shortcut, whose line starts as a note.</summary>
public enum CaptureMode { Capture, Note }

public static class CaptureBar
{
    /// <summary>The bar's width (the Mac's 620, docs/SPEC.md 4.8), named once so the window and a capture agree.</summary>
    public const int BarWidth = 620;

    /// <summary>What the bar says when there is nothing to save yet, in the Mac's words.</summary>
    public const string EmptyMessage = "Write a few words first, and I will work out the rest";

    /// <summary>
    /// The line under the bar that says what the keys do, in the Mac's words (CaptureAdapter.hint). It is not a status: it
    /// stands while the bar is open, and the status row takes its place when there is something to say.
    /// </summary>
    public const string Hint = "Tab moves between chips. Click a chip to change it. Saved as logged by you.";

    /// <summary>The same line while an earlier entry is being edited, which the Mac swaps in (CaptureBarView.swift).</summary>
    public const string EditingHint = "Editing your last entry. Saving replaces it.";

    /// <summary>Whether the line has anything to save: whitespace is not a capture.</summary>
    public static bool CanSave(string? text) => !string.IsNullOrWhiteSpace(text);

    /// <summary>
    /// Where Tab moves to. The Mac's rule exactly: with nothing focused, forward goes to the first chip and backward to the
    /// last; from a chip, forward walks to the end and then back into the field (null), and backward walks to the start and
    /// then back into the field. So the field is both ends of the ring and the caret always has somewhere to return to.
    /// </summary>
    public static int? Next(int? focused, int count, bool backward)
    {
        if (count <= 0) return null;
        if (focused is null) return backward ? count - 1 : 0;
        var index = Math.Clamp(focused.Value, 0, count - 1);
        if (backward) return index > 0 ? index - 1 : null;
        return index + 1 < count ? index + 1 : null;
    }

    /// <summary>
    /// Whether a set of the line runs the parse itself rather than waiting for the text change to raise it. A text box that
    /// is not in the tree yet has no template applied, and a programmatic set on it raises no TextChanged at all, so a bar
    /// built and given its line before it is shown would never parse: that is how every capture-bar sheet came to draw a bar
    /// with no chips on it. Exactly one of the two paths parses - never both, which would parse a loaded bar twice, and
    /// never neither, which is what happened.
    /// </summary>
    public static bool ParsesOnSet(bool changed, bool eventRaised) => changed && !eventRaised;

    /// <summary>The chips in the order the parser gave them, each with the role the core named. Never re-ordered here.</summary>
    public static IReadOnlyList<CaptureChipDto> Chips(IReadOnlyList<CaptureChipDto>? chips) => chips ?? [];

    /// <summary>Whether a chip takes an inline edit rather than a cycle. Only the kind chip cycles.</summary>
    public static bool Cycles(CaptureChipDto chip)
    {
        ArgumentNullException.ThrowIfNull(chip);
        return chip.Type == CaptureChipType.Kind;
    }

    /// <summary>
    /// The kinds the kind chip steps through, in the lexicon's order and then note, which is the Mac's own list
    /// (CaptureAdapter.swift:151-157). A kind the list does not carry - a presence span, a session - is not in the cycle, because a
    /// person does not capture one by clicking.
    /// </summary>
    public static IReadOnlyList<EntryKind> KindCycle { get; } =
    [
        EntryKind.ReviewGiven,
        EntryKind.PrMerged,
        EntryKind.Shipped,
        EntryKind.WorkDone,
        EntryKind.DiscussionRaised,
        EntryKind.DecisionChallenged,
        EntryKind.MeetingLed,
        EntryKind.MeetingAttended,
        EntryKind.Mentoring,
        EntryKind.IncidentHandled,
        EntryKind.InitiativeStarted,
        EntryKind.DocWritten,
        EntryKind.Note,
    ];

    /// <summary>
    /// The kind after this one in the cycle, wrapping at the end, and the first kind for one the cycle does not carry. The Mac's
    /// nextKind(after:) is the same rule, so the two builds step the same way (CaptureAdapter.swift:159-162).
    /// </summary>
    public static EntryKind NextKind(EntryKind kind)
    {
        var index = -1;
        for (var i = 0; i < KindCycle.Count; i++)
        {
            if (KindCycle[i] == kind)
            {
                index = i;
                break;
            }
        }

        return index < 0 ? KindCycle[0] : KindCycle[(index + 1) % KindCycle.Count];
    }

    /// <summary>
    /// What Enter does. A plain Enter saves and closes the bar; Ctrl+Enter saves and keeps it open for the next line, which is
    /// the Mac's rule for a run of captures.
    /// </summary>
    public static bool KeepsOpen(bool controlDown) => controlDown;

    /// <summary>
    /// The kind a bar starts with: the quick-note shortcut opens it as a note, and a capture opens with no kind at all, so the
    /// parser reads the kind from the words.
    /// </summary>
    public static EntryKind? StartKind(CaptureMode mode) => mode == CaptureMode.Note ? EntryKind.Note : null;

    /// <summary>
    /// The line an up arrow brings back: the last entry logged today, as words the parser reads the same way. Null when the
    /// field already has something in it (up belongs to the caret then), in discreet mode where a title is never put back on
    /// screen, or when there is nothing to bring back.
    /// </summary>
    public static string? Recall(string? text, string? lastLine, bool discreet) =>
        string.IsNullOrWhiteSpace(text) && !discreet && !string.IsNullOrWhiteSpace(lastLine) ? lastLine : null;

    /// <summary>
    /// An entry as a line the parser reads back the same way (the Mac's <c>line(for:)</c>): its title, then its ticket when the
    /// title does not already carry it, then its time and its duration.
    /// </summary>
    public static string LineFor(EntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var parts = new List<string> { entry.Title };
        if (entry.Ticket is { } ticket && !entry.Title.Contains(ticket.Key, StringComparison.Ordinal)) parts.Add(ticket.Key);
        if (entry.OccurredAt is { } at)
        {
            // The clock time the entry was recorded at, in its own offset, which is the Mac's rule: it takes the timestamp's
            // own clock part rather than converting it, so a line reads the same on any machine.
            parts.Add("@" + at.ToString("HH:mm", CultureInfo.InvariantCulture));
        }

        if (entry.DurationSeconds is { } seconds) parts.Add("~" + DurationText(seconds));
        return string.Join(' ', parts);
    }

    /// <summary>A duration as the parser writes it: minutes up to an hour, then hours and minutes.</summary>
    public static string DurationText(int seconds)
    {
        var minutes = Math.Max(1, (int)Math.Round(seconds / 60.0, MidpointRounding.AwayFromZero));
        return minutes < 60 ? $"{minutes}m" : $"{minutes / 60}h{minutes % 60:00}m";
    }

    /// <summary>The offer's two answers, in the Mac's own words.</summary>
    public const string LinkThemText = "Link them";

    public const string LogSeparatelyText = "Log separately";

    /// <summary>
    /// The duplicate offer to answer, if the parser named one: an entry a collector already found that this line looks like.
    /// The core works the match out and writes the sentence; the bar only shows it.
    /// </summary>
    public static DuplicateOfferDto? Offer(IReadOnlyList<DuplicateOfferDto>? offers) =>
        offers is { Count: > 0 } ? offers[0] : null;

    /// <summary>
    /// Whether the offer still stands. It stands until it is answered, and a save is not written while it does: the Mac's rule
    /// is that Enter never logs a second copy past an unanswered offer.
    /// </summary>
    public static bool OfferStands(DuplicateOfferDto? offer, string? answered) =>
        offer is not null && offer.EntryId != answered;

    /// <summary>
    /// The line under the field: the empty-input message when there is nothing to save, a failure's own words when a save
    /// failed, and nothing otherwise. The Mac never shows an empty message on a line that has content.
    /// </summary>
    public static string? Message(string? text, string? failure)
    {
        if (!string.IsNullOrWhiteSpace(failure)) return failure;
        return CanSave(text) ? null : EmptyMessage;
    }
}
