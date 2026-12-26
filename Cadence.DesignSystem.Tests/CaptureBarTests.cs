using Cadence.Contracts;
using Cadence.DesignSystem.Capture;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>The capture bar's rules that do not need a window: the line under the field, Tab's ring, and when there is a save.</summary>
public sealed class CaptureBarTests
{
    [Fact]
    public void WhitespaceIsNotACapture()
    {
        Assert.False(CaptureBar.CanSave(null));
        Assert.False(CaptureBar.CanSave(""));
        Assert.False(CaptureBar.CanSave("   \t "));
        Assert.True(CaptureBar.CanSave("shipped the parser"));
    }

    [Fact]
    public void TabWalksTheChipsAndComesBackToTheField()
    {
        // From the field, forward goes to the first chip, backward to the last.
        Assert.Equal(0, CaptureBar.Next(null, 3, backward: false));
        Assert.Equal(2, CaptureBar.Next(null, 3, backward: true));

        // From a chip, forward walks to the end and then back into the field.
        Assert.Equal(1, CaptureBar.Next(0, 3, backward: false));
        Assert.Equal(2, CaptureBar.Next(1, 3, backward: false));
        Assert.Null(CaptureBar.Next(2, 3, backward: false));

        // Backward walks to the start and then back into the field.
        Assert.Equal(1, CaptureBar.Next(2, 3, backward: true));
        Assert.Equal(0, CaptureBar.Next(1, 3, backward: true));
        Assert.Null(CaptureBar.Next(0, 3, backward: true));
    }

    [Fact]
    public void ExactlyOnePathParsesASetLine()
    {
        // A loaded bar: the text box raises TextChanged, and the set must not parse a second time. Two parses produce the same
        // chips and the same picture, so nothing but this rule distinguishes them.
        Assert.False(CaptureBar.ParsesOnSet(changed: true, eventRaised: true));

        // A bar that is not in the tree yet: no template, no TextChanged, so the set parses. This is the case that drew every
        // capture-bar sheet with an empty chip row.
        Assert.True(CaptureBar.ParsesOnSet(changed: true, eventRaised: false));

        // The same line again is not a change, and neither path runs.
        Assert.False(CaptureBar.ParsesOnSet(changed: false, eventRaised: false));
        Assert.False(CaptureBar.ParsesOnSet(changed: false, eventRaised: true));
    }

    [Fact]
    public void NoChipsMeansTheFieldIsTheOnlyPlace()
    {
        Assert.Null(CaptureBar.Next(null, 0, backward: false));
        Assert.Null(CaptureBar.Next(0, 0, backward: true));
    }

    [Fact]
    public void OnlyTheKindChipCycles()
    {
        Assert.True(CaptureBar.Cycles(new CaptureChipDto(CaptureChipType.Kind, "kind", "Shipped", Editable: true)));
        Assert.False(CaptureBar.Cycles(new CaptureChipDto(CaptureChipType.Ticket, "ticket", "ACME-12", Editable: true)));
    }

    [Fact]
    public void EnterSavesAndCtrlEnterKeepsTheBarOpen()
    {
        Assert.False(CaptureBar.KeepsOpen(controlDown: false));
        Assert.True(CaptureBar.KeepsOpen(controlDown: true));
    }

    [Fact]
    public void AQuickNoteStartsAsANoteAndACaptureStartsWithNoKind()
    {
        Assert.Equal(EntryKind.Note, CaptureBar.StartKind(CaptureMode.Note));
        Assert.Null(CaptureBar.StartKind(CaptureMode.Capture));
    }

    [Fact]
    public void UpBringsBackTheLastLineOnlyOnAnEmptyFieldAndNeverInDiscreetMode()
    {
        Assert.Equal("Review ACME-4821 @14:30", CaptureBar.Recall("", "Review ACME-4821 @14:30", discreet: false));
        Assert.Equal("Review ACME-4821 @14:30", CaptureBar.Recall("   ", "Review ACME-4821 @14:30", discreet: false));

        // The field's own words win: up is the caret's key once there is text.
        Assert.Null(CaptureBar.Recall("half a line", "Review ACME-4821", discreet: false));
        // A title is never put back on screen in discreet mode.
        Assert.Null(CaptureBar.Recall("", "Review ACME-4821", discreet: true));
        Assert.Null(CaptureBar.Recall("", null, discreet: false));
    }

    [Fact]
    public void AnEntryBecomesALineTheParserReadsBackTheSameWay()
    {
        var at = new DateTimeOffset(2026, 10, 30, 14, 30, 0, TimeSpan.FromHours(5.5));
        var entry = new EntryDto(
            "e1", new DateOnly(2026, 10, 30), EntryKind.ReviewGiven, Family.Review, "Reviewed the retry budget", at,
            45 * 60, 1, new TicketDto("ACME-4821", SelfInitiated: false), [], [], Origin.SelfReported, null, null,
            EntryStatus.Accepted, false, false, ExportPolicy.TitlesAndKeys);

        Assert.Equal("Reviewed the retry budget ACME-4821 @14:30 ~45m", CaptureBar.LineFor(entry));

        // A title that already carries its ticket does not have it twice.
        var carrying = entry with { Title = "Reviewed ACME-4821" };
        Assert.Equal("Reviewed ACME-4821 @14:30 ~45m", CaptureBar.LineFor(carrying));
    }

    [Fact]
    public void ADuplicateOfferStandsUntilItIsAnswered()
    {
        var offer = new DuplicateOfferDto(
            "e1", "Merged the retry fix", new DateOnly(2026, 10, 30), EntryKind.PrMerged,
            "Looks like the same merge GitHub already found.");

        Assert.Equal(offer, CaptureBar.Offer([offer]));
        Assert.Null(CaptureBar.Offer([]));
        Assert.Null(CaptureBar.Offer(null));

        // Unanswered, the offer stands and a save is not written past it.
        Assert.True(CaptureBar.OfferStands(offer, answered: null));
        // Log separately answers this one, and only this one.
        Assert.False(CaptureBar.OfferStands(offer, answered: "e1"));
        Assert.True(CaptureBar.OfferStands(offer, answered: "another"));

        Assert.Equal("Link them", CaptureBar.LinkThemText);
        Assert.Equal("Log separately", CaptureBar.LogSeparatelyText);
    }

    [Fact]
    public void TheLineSaysWhatIsMissingOrWhatWentWrong()
    {
        Assert.Equal("Write a few words first, and I will work out the rest", CaptureBar.Message("", null));
        Assert.Null(CaptureBar.Message("shipped the parser", null));
        // A failure outranks the empty line: the person needs to know the save did not land.
        Assert.Equal("The store is busy.", CaptureBar.Message("shipped the parser", "The store is busy."));
    }

    [Fact]
    public void TheKindCycleIsTheMacsThirteenKindsThenNote()
    {
        // The Mac's list, in the lexicon's order and then note (CaptureAdapter.swift:151-157). The order is the claim: a cycle that
        // stepped alphabetically would be a different feature with the same name.
        Assert.Equal(13, CaptureBar.KindCycle.Count);
        Assert.Equal(EntryKind.ReviewGiven, CaptureBar.KindCycle[0]);
        Assert.Equal(EntryKind.PrMerged, CaptureBar.KindCycle[1]);
        Assert.Equal(EntryKind.Shipped, CaptureBar.KindCycle[2]);
        Assert.Equal(EntryKind.Note, CaptureBar.KindCycle[^1]);
        Assert.DoesNotContain(EntryKind.PresenceSpan, CaptureBar.KindCycle);
        Assert.DoesNotContain(EntryKind.GenaiSession, CaptureBar.KindCycle);
    }

    [Fact]
    public void TheNextKindStepsThroughTheListAndWrapsAtTheEnd()
    {
        Assert.Equal(EntryKind.PrMerged, CaptureBar.NextKind(EntryKind.ReviewGiven));
        Assert.Equal(EntryKind.Shipped, CaptureBar.NextKind(EntryKind.PrMerged));
        // The last one wraps to the first, which is what makes it a cycle rather than a list that stops.
        Assert.Equal(EntryKind.ReviewGiven, CaptureBar.NextKind(EntryKind.Note));
    }

    [Fact]
    public void AKindTheCycleDoesNotCarryStepsToTheFirstKind()
    {
        // A presence span is not something a person captures by clicking, so a bar showing one steps to the first kind rather than
        // doing nothing, which would look like a dead control.
        Assert.Equal(EntryKind.ReviewGiven, CaptureBar.NextKind(EntryKind.PresenceSpan));
        Assert.Equal(EntryKind.ReviewGiven, CaptureBar.NextKind(EntryKind.GenaiSession));
    }
}
