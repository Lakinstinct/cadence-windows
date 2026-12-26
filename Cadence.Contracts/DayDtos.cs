namespace Cadence.Contracts;

/// <summary>A plan task as the interface shows it.</summary>
public sealed record PlanTaskDto(
    string Id,
    DateOnly Day,
    int Position,
    string Title,
    Origin Origin,
    TaskStatus Status,
    DateTimeOffset? PlannedAt = null,
    string? Ticket = null,
    SlipReason? SlipReason = null,
    string? ReasonNote = null,
    int? EstimateMin = null);

/// <summary>The day's plan as a ring: what was planned and how each part resolved.</summary>
public sealed record DayRingDto(
    int Planned,
    int Done,
    int Slipped,
    int Dropped,
    IReadOnlyList<TaskStatus> Beads);

/// <summary>The story every surface reads: one state, a headline, a sentence and a voice line.</summary>
/// <summary>
/// The day's story as the core tells it. <c>Pose</c> is the Tempo pose the core's own mapping picks for this state (the Mac's
/// <c>TempoPose.name(for:)</c>); it is empty when the core did not send one, which is not the same as a pose, so the panel
/// draws no character rather than guessing one and a Windows build can never show a different character from the Mac's.
/// </summary>
public sealed record DayStoryDto(
    DayState State,
    string World,
    string Headline,
    string Sentence,
    string Voice,
    string Pose = "");

/// <summary>An on-call range. A range, not a flag: on-call begins and ends.</summary>
public sealed record OnCallRangeDto(DateTimeOffset From, DateTimeOffset To);

/// <summary>One day's seals and reopenings, oldest first.</summary>
public sealed record DayHistoryLineDto(DateOnly Day, string Kind, DateTimeOffset At, string? Actor = null);

/// <summary>A streak, or nothing when it could not be worked out.</summary>
public sealed record StreakDto(int SealedWorkdays, DateOnly? LastSealed = null);

/// <summary>The day as the tray mark, the panel and Today need it. Every field is something the store said.</summary>
public sealed record DayStateDto(
    DateOnly Date,
    DayKind Kind,
    string? KindLabel,
    OnCallRangeDto? OnCall,
    DateTimeOffset? StartedAt,
    DateTimeOffset? SealedAt,
    IReadOnlyList<PlanTaskDto> Tasks,
    DayRingDto Ring,
    StreakDto? Streak,
    DayStoryDto Story,
    DayContextDto? Context = null,
    IReadOnlyList<DayMetricDto>? Metrics = null,
    TodayBandDto? Band = null,
    IReadOnlyList<PlanTaskDto>? Carried = null,
    DayBehindDto? Behind = null,
    string? WrapUpReminder = null,
    YesterdayDto? Yesterday = null);

/// <summary>A source that is behind: its name, and the local clock time of its last run (the Mac's <c>DayStory.Behind</c>).</summary>
public sealed record DayBehindDto(string Source, string LastSync);

/// <summary>
/// The last workday while its grace window is still open, for the card that offers to wrap it up (the Mac's
/// <c>YesterdayCard</c>, TodayCards.swift:381-410). Null when there is nothing to wrap up, so a day with no card is told
/// so rather than given empty words.
///
/// <see cref="Line"/> already carries the weekday - "Wednesday: 4 of 5 planned done, 8 items logged" - because the Mac's
/// <c>TodayInput.yesterdaySummary</c> builds it that way; the shell prints the line as it stands.
/// </summary>
public sealed record YesterdayDto(DateOnly Date, string Name, string Line, string Detail, string Action);

/// <summary>One part of a metric's value: a number and its small unit, as the numeral role sets it.</summary>
public sealed record DayMetricPartDto(string Number, string Unit = "");

/// <summary>
/// One of the day's four metric cards, from the core's own <c>TodayInput.metrics</c>: its label, the sentence it starts with,
/// its value, its comparison, its table twin and the line a screen reader reads. The picture is not sent yet, so a card drawn
/// from this has no chart on it.
/// </summary>
public sealed record DayMetricDto(
    string Label,
    string Sentence,
    IReadOnlyList<DayMetricPartDto> Value,
    string Comparison,
    IReadOnlyList<IReadOnlyList<string>> TableRows,
    string Voice,
    MetricPictureDto? Picture = null);

/// <summary>
/// The picture a metric card draws under its words (the Mac's <c>TodayMetric.Picture</c>): a closed set of three, because a
/// card that could draw anything is a card the view has to guess at.
/// </summary>
public enum MetricPictureKind
{
    /// <summary>One square per item, in a family's colour.</summary>
    Blocks,
    /// <summary>First activity to now, as the share of a bar it fills. A null share draws the empty track.</summary>
    Span,
    /// <summary>Counts by family, as words beside each colour.</summary>
    Legend,
}

/// <summary>
/// One card's picture. <see cref="Kind"/> says which of the fields mean anything: <see cref="Family"/> and
/// <see cref="Count"/> for blocks, <see cref="SharePermille"/> for the span, <see cref="Legend"/> for the legend. The other
/// fields are null rather than zero, so a view cannot draw a block count it was never given.
///
/// The span crosses as thousandths because canonical JSON admits integers only: a fraction sent as a float is a value that
/// survives one parser and not the next. <see cref="Share"/> is that number as the 0-to-1 share the view draws with.
/// </summary>
public sealed record MetricPictureDto(
    MetricPictureKind Kind,
    Family? Family = null,
    int? Count = null,
    int? SharePermille = null,
    IReadOnlyList<MetricLegendItemDto>? Legend = null)
{
    /// <summary>The share a span fills, 0 to 1, or null when the core had no first activity to measure from.</summary>
    public double? Share => SharePermille is { } permille ? Math.Clamp(permille / 1000.0, 0, 1) : null;
}

/// <summary>One entry of a legend picture: the family and the words beside its colour.</summary>
public sealed record MetricLegendItemDto(Family Family, string Text);

/// <summary>One point of the rhythm band: a counted workday's items, and the usual range as it stood on that date.</summary>
public sealed record BandPointDto(
    DateOnly Date, int Items, int? UsualLow, int? UsualHigh, bool Inside, int? UsualMedian = null);

/// <summary>
/// The rhythm band as values (the Mac's <c>TodayBand</c>): counted workdays before today, today's own count when there is one,
/// the usual range and the usual-by-now range, and the words that go with it. Null on the day means there is no band to draw,
/// which is not the same as an empty one.
/// </summary>
public sealed record TodayBandDto(
    IReadOnlyList<BandPointDto> History,
    DateOnly Date,
    int? Today,
    int UsualLow,
    int UsualHigh,
    int? ByNowLow,
    int? ByNowHigh,
    bool Stale,
    string Clock,
    string? Name,
    string Voice,
    string Legend,
    IReadOnlyList<IReadOnlyList<string>> TableRows,
    int? UsualMedian = null);

/// <summary>The usual range: a fact about a count, computed from counted workdays only.</summary>
public sealed record RhythmDto(
    int CountedDays,
    int? UsualLow,
    int? UsualHigh,
    int? UsualByNowLow,
    int? UsualByNowHigh);

/// <summary>One day of AI use, with the source it came from.</summary>
public sealed record GenAiDayDto(int Sessions, int? Prompts, string Source);

/// <summary>This week's sealed workdays, Monday first, for the day-off card.</summary>
/// <summary>
/// This week's seals as the core reports them: the sealed dates, the Monday they belong to, and the two counts the Mac's
/// week card reads (TodayInput.swift:497-500) — how many workdays the week has had so far, and how many of them were sealed.
/// <c>SealedCount</c> is -1 when the sender predates the counts, so a reader falls back to the dates it has.
/// </summary>
public sealed record WeekSealsDto(
    IReadOnlyList<DateOnly> Sealed,
    DateOnly WeekStart,
    int Workdays = 0,
    int SealedCount = -1);

/// <summary>What the day holds besides its plan: entries, presence, the rhythm and the findings.</summary>
public sealed record DayContextDto(
    IReadOnlyList<EntryDto> Entries,
    IReadOnlyList<PresenceSpanDto> PresenceSpans,
    GenAiDayDto? GenAi,
    RhythmDto? Rhythm,
    IReadOnlyList<FindingDto> Findings,
    DateTimeOffset? FirstActivity,
    DateTimeOffset? LastActivity,
    WeekSealsDto? Week,
    int InboxCount);

/// <summary>The result of sealing a day.</summary>
public sealed record SealResultDto(DayStateDto Day, string WitnessCode, string? Standup);

/// <summary>A task the plan sheet suggests, with the reason it is suggested. Never empty.</summary>
public sealed record PlanSuggestionDto(string Title, string Reason, string? Ticket = null, Origin Origin = Origin.Collected);
