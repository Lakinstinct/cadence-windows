using System.Runtime.CompilerServices;
using Cadence.Contracts;

namespace Cadence.UI.CaptureHarness;

/// <summary>
/// A bridge that answers with specimens instead of a core, so a sheet can build a *section* the way the app builds it:
/// the section is constructed with this, it asks, this answers, and the section's own read paths run - the notice on a
/// failure, the empty branch, the slow read that draws the skeleton. A sheet that builds a bare view cannot reach any of
/// that, which is why this exists.
/// <para>
/// Every member answers a failure by default, and the message names the member, so a sheet that quietly depends on a read
/// nobody wrote cannot pass: the section draws its error notice and the sheet fails its own Requires. The reads a row
/// actually needs are answered one at a time, deliberately, as rows are taken.
/// </para>
/// </summary>
public sealed class FakeBridge : ICadenceBridge
{
    /// <summary>What the fake does with a read it does answer.</summary>
    public enum Mode
    {
        /// <summary>Answers at once, with the specimen.</summary>
        Answers,
        /// <summary>Answers after a delay long enough to cross the skeleton's threshold, then with the specimen.</summary>
        Slow,
        /// <summary>Answers nothing, which is the empty state rather than a failure.</summary>
        Empty,
        /// <summary>Answers a refusal, so the section draws its notice.</summary>
        Fails,
    }

    public FakeBridge(Mode mode = Mode.Answers, TimeSpan? slowFor = null)
    {
        Current = mode;
        _slowFor = slowFor;
    }

    /// <summary>How long a slow read takes for this bridge, when a sheet needs the window to be wider than the default.</summary>
    private readonly TimeSpan? _slowFor;

    public Mode Current { get; }

    /// <summary>How long a slow read takes. Longer than the 100 ms the skeleton waits for, and short enough to run in CI.</summary>
    private static readonly TimeSpan DefaultSlow = TimeSpan.FromMilliseconds(260);

    private TimeSpan Slow => _slowFor ?? DefaultSlow;

    /// <summary>Answers after this bridge's slow delay, which is how a sheet catches a read still in flight.</summary>
    private async Task<CadenceResult<T>> Delayed<T>(CadenceResult<T> answer)
    {
        await Task.Delay(Slow).ConfigureAwait(false);
        return answer;
    }

    private async Task<CadenceResult<T>> Unanswered<T>(string member)
    {
        if (Current == Mode.Slow) await Task.Delay(Slow).ConfigureAwait(false);
        return Current == Mode.Fails
            ? CadenceResult<T>.Fail(CadenceError.Other($"The store refused {member}.", $"fake bridge: {member}"))
            : CadenceResult<T>.Fail(CadenceError.Other($"{member} is not answered by the capture fake yet.", $"fake bridge: {member}"));
    }

    /// <summary>Cancelling is a no-op here: nothing is in flight long enough to cancel.</summary>
    public void Cancel(string requestId) { }

    public async IAsyncEnumerable<ChangeEvent> WatchChangesAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Nothing changes in a capture: the sheet is drawn once, so the watch yields nothing and completes.
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    /// <summary>The day the harness hands over before the sheets are built, for the same reason the Insights page is: this
    /// file is compiled on its own, so the specimen comes in rather than being reached for.</summary>
    public static DayStateDto? Day { get; set; }

    public Task<CadenceResult<DayStateDto>> GetDayAsync(DayRequest request) => Current switch
    {
        Mode.Fails => Task.FromResult(CadenceResult<DayStateDto>.Fail(
            CadenceError.Other("The store refused the day.", "fake bridge: GetDayAsync"))),
        _ when Day is { } day => Task.FromResult(CadenceResult<DayStateDto>.Ok(day)),
        _ => Unanswered<DayStateDto>("GetDayAsync"),
    };

    public Task<CadenceResult<DayStateDto>> GetDayStateAsync(DayRequest request) => GetDayAsync(request);

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<DayStoryDto>> GetDayStoryAsync(DayRequest request) => Unanswered<DayStoryDto>("GetDayStoryAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<DayStateDto>> DeclareDayAsync(DeclareDayRequest request) => Unanswered<DayStateDto>("DeclareDayAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<DayStateDto>> SetOnCallAsync(SetOnCallRequest request) => Unanswered<DayStateDto>("SetOnCallAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<DayStateDto>> SetDayNoteAsync(SetDayNoteRequest request) => Unanswered<DayStateDto>("SetDayNoteAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<SealResultDto>> SealDayAsync(SealDayRequest request) => Unanswered<SealResultDto>("SealDayAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<DayStateDto>> ReopenDayAsync(DayRequest request) => Unanswered<DayStateDto>("ReopenDayAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<DayHistoryLineDto>>> GetDayHistoryAsync(DayRequest request) => Unanswered<IReadOnlyList<DayHistoryLineDto>>("GetDayHistoryAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<StreakDto>> GetStreakAsync(DayRequest request) => Unanswered<StreakDto>("GetStreakAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<PlanTaskDto>> AddPlanTaskAsync(AddPlanTaskRequest request) => Unanswered<PlanTaskDto>("AddPlanTaskAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<PlanTaskDto>> ResolvePlanTaskAsync(ResolvePlanTaskRequest request) => Unanswered<PlanTaskDto>("ResolvePlanTaskAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<DayStateDto>> CommitPlanAsync(DayRequest request) => Unanswered<DayStateDto>("CommitPlanAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<PlanTaskDto>>> ListPlanAsync(DayRequest request) => Unanswered<IReadOnlyList<PlanTaskDto>>("ListPlanAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<PlanSuggestionDto>>> SuggestPlanTasksAsync(DayRequest request) => Unanswered<IReadOnlyList<PlanSuggestionDto>>("SuggestPlanTasksAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<EntryDto>> LogEntryAsync(CaptureRequestDto request) => Unanswered<EntryDto>("LogEntryAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<CaptureParseDto>> ParseCaptureAsync(ParseCaptureRequest request) => Unanswered<CaptureParseDto>("ParseCaptureAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<EntryDto>> UpdateEntryAsync(UpdateEntryRequest request) => Unanswered<EntryDto>("UpdateEntryAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<EntryDto>> SetEntryStatusAsync(SetEntryStatusRequest request) => Unanswered<EntryDto>("SetEntryStatusAsync");

    /// <summary>The entries the harness hands over, in the page shape the bridge returns.</summary>
    public static IReadOnlyList<EntryDto>? Entries { get; set; }

    public Task<CadenceResult<EntryPageDto>> QueryEntriesAsync(QueryEntriesRequest request) => Current switch
    {
        Mode.Fails => Task.FromResult(CadenceResult<EntryPageDto>.Fail(
            CadenceError.Other("The store refused the log.", "fake bridge: QueryEntriesAsync"))),
        Mode.Empty => Task.FromResult(CadenceResult<EntryPageDto>.Ok(new EntryPageDto([], null))),
        _ when Entries is { } entries => Task.FromResult(CadenceResult<EntryPageDto>.Ok(new EntryPageDto(entries, null))),
        _ => Unanswered<EntryPageDto>("QueryEntriesAsync"),
    };

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<EntryVersionDto>>> GetEntryHistoryAsync(EntryRequest request) => Unanswered<IReadOnlyList<EntryVersionDto>>("GetEntryHistoryAsync");

    /// <summary>
    /// The Inbox as the core would answer it: two proposals, the shape the bridge returns. Answered because the Inbox
    /// section's own read path is under test - the count line, the empty branch and the notice all live above the view.
    /// </summary>
    public Task<CadenceResult<IReadOnlyList<InboxItemDto>>> ListInboxAsync(PlainRequest request) => Current switch
    {
        Mode.Empty => Task.FromResult(CadenceResult<IReadOnlyList<InboxItemDto>>.Ok([])),
        Mode.Fails => Task.FromResult(CadenceResult<IReadOnlyList<InboxItemDto>>.Fail(
            CadenceError.Other("The store refused the Inbox.", "fake bridge: ListInboxAsync"))),
        _ => Task.FromResult(CadenceResult<IReadOnlyList<InboxItemDto>>.Ok(Inbox)),
    };

    /// <summary>The two proposals, in the shape the bridge hands the section.</summary>
    public static IReadOnlyList<InboxItemDto> Inbox { get; } =
    [
        new InboxItemDto("01JA0000000000000000000021", Family.Delivery, "Merged the retry budget for the capture path",
            new DateOnly(2026, 10, 30), new DateTimeOffset(2026, 10, 30, 14, 2, 0, TimeSpan.FromHours(5.5)),
            "A pull request of yours was merged in acme/ledger.", Origin.Collected),
        new InboxItemDto("01JA0000000000000000000022", Family.Review, "Reviewed the ADR for the pipe",
            new DateOnly(2026, 10, 30), new DateTimeOffset(2026, 10, 30, 11, 40, 0, TimeSpan.FromHours(5.5)),
            "You approved a review on someone else's change.", Origin.Collected),
    ];

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<InboxResultDto>> AcceptInboxAsync(InboxAcceptRequest request) => Unanswered<InboxResultDto>("AcceptInboxAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<InboxResultDto>> DismissInboxAsync(InboxDismissRequest request) => Unanswered<InboxResultDto>("DismissInboxAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<SummaryDto>> GetSummaryAsync(RangeRequest request) => Unanswered<SummaryDto>("GetSummaryAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<FindingDto>>> GetFindingsAsync(RangeRequest request) => Unanswered<IReadOnlyList<FindingDto>>("GetFindingsAsync");

    /// <summary>
    /// The Insights page, answered from the specimen the harness hands over before the sheets are built. Held here rather than
    /// built here because the gate compiles this file on its own, so a bridge that reached into the harness would not compile:
    /// the specimen is given to the bridge, and a bridge given nothing answers its named failure rather than an empty page.
    /// </summary>
    public static InsightsDto? Insights { get; set; }

    public Task<CadenceResult<InsightsDto>> GetInsightsAsync(RangeRequest request) => Current switch
    {
        Mode.Fails => Task.FromResult(CadenceResult<InsightsDto>.Fail(
            CadenceError.Other("The store refused the Insights.", "fake bridge: GetInsightsAsync"))),
        Mode.Empty when Insights is { } empty => Task.FromResult(CadenceResult<InsightsDto>.Ok(
            empty with { Chapters = new List<InsightsChapterDto>() })),
        // Slow has to be honoured here too, or a sheet that means to catch a read in flight photographs a page that answered at
        // once - which is exactly what happened the first time this read was answered.
        Mode.Slow when Insights is { } page => Delayed(CadenceResult<InsightsDto>.Ok(page)),
        _ when Insights is { } page => Task.FromResult(CadenceResult<InsightsDto>.Ok(page)),
        _ => Unanswered<InsightsDto>("GetInsightsAsync"),
    };

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<RecapDto>> GetRecapAsync(RecapRequest request) => Unanswered<RecapDto>("GetRecapAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<RecapHubDto>> GetRecapHubAsync(RecapHubRequest request) => Unanswered<RecapHubDto>("GetRecapHubAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<RecapRefDto>>> ListRecapsAsync(PlainRequest request) => Unanswered<IReadOnlyList<RecapRefDto>>("ListRecapsAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<ProofCoverageDto>> GetProofCoverageAsync(RangeRequest request) => Unanswered<ProofCoverageDto>("GetProofCoverageAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<WitnessDto>>> ListWitnessesAsync(RangeRequest request) => Unanswered<IReadOnlyList<WitnessDto>>("ListWitnessesAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<ProofExportDto>> ExportProofAsync(ExportProofRequest request) => Unanswered<ProofExportDto>("ExportProofAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<ProofVerifyDto>> VerifyProofAsync(VerifyProofRequest request) => Unanswered<ProofVerifyDto>("VerifyProofAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<ConfigDto>> GetConfigAsync(PlainRequest request) => Unanswered<ConfigDto>("GetConfigAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<ConfigDto>> SetConfigAsync(SetConfigRequest request) => Unanswered<ConfigDto>("SetConfigAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<CollectorStatusDto>>> GetCollectorStatusAsync(PlainRequest request) => Unanswered<IReadOnlyList<CollectorStatusDto>>("GetCollectorStatusAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<CollectorStatusDto>> ApproveCollectorAsync(ApproveCollectorRequest request) => Unanswered<CollectorStatusDto>("ApproveCollectorAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<CollectorRunDto>> RunCollectorAsync(RunCollectorRequest request) => Unanswered<CollectorRunDto>("RunCollectorAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<PresenceSpanDto>>> GetPresenceSpansAsync(DayRequest request) => Unanswered<IReadOnlyList<PresenceSpanDto>>("GetPresenceSpansAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<Unit>> RecordPresenceSampleAsync(PresenceSampleRequest request) => Unanswered<Unit>("RecordPresenceSampleAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<PresenceImportDto>> ImportPresenceSpoolAsync(ImportPresenceRequest request) => Unanswered<PresenceImportDto>("ImportPresenceSpoolAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<PauseStateDto>> GetPauseStateAsync(PlainRequest request) => Unanswered<PauseStateDto>("GetPauseStateAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<PauseStateDto>> SetPauseStateAsync(SetPauseRequest request) => Unanswered<PauseStateDto>("SetPauseStateAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<NotificationPlanDto>> GetNotificationPlanAsync(NotificationPlanRequest request) => Unanswered<NotificationPlanDto>("GetNotificationPlanAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<HousekeepingDto>> RunHousekeepingAsync(PlainRequest request) => Unanswered<HousekeepingDto>("RunHousekeepingAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<IReadOnlyList<BackupDto>>> ListBackupsAsync(PlainRequest request) => Unanswered<IReadOnlyList<BackupDto>>("ListBackupsAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<DayStateDto>> RestoreBackupAsync(RestoreRequest request) => Unanswered<DayStateDto>("RestoreBackupAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<DoctorDto>> DoctorAsync(PlainRequest request) => Unanswered<DoctorDto>("DoctorAsync");
    public Task<CadenceResult<ExportDataDto>> ExportDataAsync(ExportDataRequest request) => Unanswered<ExportDataDto>("ExportDataAsync");
    public Task<CadenceResult<DeleteAllDataDto>> DeleteAllDataAsync(DeleteAllDataRequest request) => Unanswered<DeleteAllDataDto>("DeleteAllDataAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<RebuildDto>> RebuildProjectionsAsync(PlainRequest request) => Unanswered<RebuildDto>("RebuildProjectionsAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<StoreFactsDto>> GetStoreFactsAsync(PlainRequest request) => Unanswered<StoreFactsDto>("GetStoreFactsAsync");

    /// <summary>Not answered by this fake yet: a row that needs it names it here before the sheet can be trusted.</summary>
    public Task<CadenceResult<PrivacyFactsDto>> GetPrivacyFactsAsync(PlainRequest request) => Unanswered<PrivacyFactsDto>("GetPrivacyFactsAsync");
}
