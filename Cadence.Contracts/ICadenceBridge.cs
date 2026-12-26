namespace Cadence.Contracts;

/// <summary>
/// Everything the interface may ask of the core. Cadence.CoreBridge implements this; Cadence.ViewModels binds to it and to
/// nothing else. No call blocks the UI thread, no call throws, and no call returns a null payload to mean failure.
///
/// Cancellation is by request id: every request carries one, and <see cref="Cancel"/> works from any thread. A view model
/// therefore never holds a token, and a search field can cancel the query it has already replaced.
/// </summary>
public interface ICadenceBridge
{
    /// <summary>Cancels the call with this id, if it is still running. A no-op once it has finished.</summary>
    void Cancel(string requestId);

    // ---- Day and state -------------------------------------------------------------------------------------

    Task<CadenceResult<DayStateDto>> GetDayAsync(DayRequest request);
    Task<CadenceResult<DayStateDto>> GetDayStateAsync(DayRequest request);
    Task<CadenceResult<DayStoryDto>> GetDayStoryAsync(DayRequest request);
    Task<CadenceResult<DayStateDto>> DeclareDayAsync(DeclareDayRequest request);
    Task<CadenceResult<DayStateDto>> SetOnCallAsync(SetOnCallRequest request);
    Task<CadenceResult<DayStateDto>> SetDayNoteAsync(SetDayNoteRequest request);
    Task<CadenceResult<SealResultDto>> SealDayAsync(SealDayRequest request);
    Task<CadenceResult<DayStateDto>> ReopenDayAsync(DayRequest request);
    Task<CadenceResult<IReadOnlyList<DayHistoryLineDto>>> GetDayHistoryAsync(DayRequest request);
    Task<CadenceResult<StreakDto>> GetStreakAsync(DayRequest request);

    // ---- Plan and entries ----------------------------------------------------------------------------------

    Task<CadenceResult<PlanTaskDto>> AddPlanTaskAsync(AddPlanTaskRequest request);
    Task<CadenceResult<PlanTaskDto>> ResolvePlanTaskAsync(ResolvePlanTaskRequest request);
    Task<CadenceResult<DayStateDto>> CommitPlanAsync(DayRequest request);
    Task<CadenceResult<IReadOnlyList<PlanTaskDto>>> ListPlanAsync(DayRequest request);
    Task<CadenceResult<IReadOnlyList<PlanSuggestionDto>>> SuggestPlanTasksAsync(DayRequest request);
    Task<CadenceResult<EntryDto>> LogEntryAsync(CaptureRequestDto request);
    Task<CadenceResult<CaptureParseDto>> ParseCaptureAsync(ParseCaptureRequest request);
    Task<CadenceResult<EntryDto>> UpdateEntryAsync(UpdateEntryRequest request);
    Task<CadenceResult<EntryDto>> SetEntryStatusAsync(SetEntryStatusRequest request);
    Task<CadenceResult<EntryPageDto>> QueryEntriesAsync(QueryEntriesRequest request);
    Task<CadenceResult<IReadOnlyList<EntryVersionDto>>> GetEntryHistoryAsync(EntryRequest request);
    Task<CadenceResult<IReadOnlyList<InboxItemDto>>> ListInboxAsync(PlainRequest request);
    Task<CadenceResult<InboxResultDto>> AcceptInboxAsync(InboxAcceptRequest request);
    Task<CadenceResult<InboxResultDto>> DismissInboxAsync(InboxDismissRequest request);

    // ---- Insights, recap, summary, proof -------------------------------------------------------------------

    Task<CadenceResult<SummaryDto>> GetSummaryAsync(RangeRequest request);
    Task<CadenceResult<IReadOnlyList<FindingDto>>> GetFindingsAsync(RangeRequest request);
    Task<CadenceResult<InsightsDto>> GetInsightsAsync(RangeRequest request);
    Task<CadenceResult<RecapDto>> GetRecapAsync(RecapRequest request);
    Task<CadenceResult<RecapHubDto>> GetRecapHubAsync(RecapHubRequest request);
    Task<CadenceResult<IReadOnlyList<RecapRefDto>>> ListRecapsAsync(PlainRequest request);
    Task<CadenceResult<ProofCoverageDto>> GetProofCoverageAsync(RangeRequest request);
    Task<CadenceResult<IReadOnlyList<WitnessDto>>> ListWitnessesAsync(RangeRequest request);
    Task<CadenceResult<ProofExportDto>> ExportProofAsync(ExportProofRequest request);
    Task<CadenceResult<ProofVerifyDto>> VerifyProofAsync(VerifyProofRequest request);

    // ---- Config, collectors, presence, housekeeping --------------------------------------------------------

    Task<CadenceResult<ConfigDto>> GetConfigAsync(PlainRequest request);
    Task<CadenceResult<ConfigDto>> SetConfigAsync(SetConfigRequest request);
    Task<CadenceResult<IReadOnlyList<CollectorStatusDto>>> GetCollectorStatusAsync(PlainRequest request);
    Task<CadenceResult<CollectorStatusDto>> ApproveCollectorAsync(ApproveCollectorRequest request);
    Task<CadenceResult<CollectorRunDto>> RunCollectorAsync(RunCollectorRequest request);
    Task<CadenceResult<IReadOnlyList<PresenceSpanDto>>> GetPresenceSpansAsync(DayRequest request);
    Task<CadenceResult<Unit>> RecordPresenceSampleAsync(PresenceSampleRequest request);
    Task<CadenceResult<PresenceImportDto>> ImportPresenceSpoolAsync(ImportPresenceRequest request);
    Task<CadenceResult<PauseStateDto>> GetPauseStateAsync(PlainRequest request);
    Task<CadenceResult<PauseStateDto>> SetPauseStateAsync(SetPauseRequest request);
    Task<CadenceResult<NotificationPlanDto>> GetNotificationPlanAsync(NotificationPlanRequest request);
    Task<CadenceResult<HousekeepingDto>> RunHousekeepingAsync(PlainRequest request);
    Task<CadenceResult<IReadOnlyList<BackupDto>>> ListBackupsAsync(PlainRequest request);
    Task<CadenceResult<DayStateDto>> RestoreBackupAsync(RestoreRequest request);
    Task<CadenceResult<DoctorDto>> DoctorAsync(PlainRequest request);
    Task<CadenceResult<RebuildDto>> RebuildProjectionsAsync(PlainRequest request);
    Task<CadenceResult<StoreFactsDto>> GetStoreFactsAsync(PlainRequest request);
    Task<CadenceResult<PrivacyFactsDto>> GetPrivacyFactsAsync(PlainRequest request);

    // ---- All of a person's data (F-064) --------------------------------------------------------------------

    /// <summary>Writes a JSON dump of the store, and a proof beside it when the request names a range.</summary>
    Task<CadenceResult<ExportDataDto>> ExportDataAsync(ExportDataRequest request);

    /// <summary>Empties the store folder and nothing else. Refused for a folder that is not this app's.</summary>
    Task<CadenceResult<DeleteAllDataDto>> DeleteAllDataAsync(DeleteAllDataRequest request);

    // ---- Change stream -------------------------------------------------------------------------------------

    /// <summary>
    /// One coalesced stream of store changes. The shell holds a single subscription for the app's lifetime and fans it out;
    /// a view model never subscribes directly, so nothing can be left listening after a section closes.
    /// </summary>
    IAsyncEnumerable<ChangeEvent> WatchChangesAsync(CancellationToken cancellationToken);
}

// ---- Request records ---------------------------------------------------------------------------------------

public sealed record DeclareDayRequest(string Id, DateOnly Date, DayKind Kind, string? Label = null) : CadenceRequest(Id);
public sealed record SetOnCallRequest(string Id, DateOnly Date, OnCallRangeDto? Range) : CadenceRequest(Id);
public sealed record SetDayNoteRequest(string Id, DateOnly Date, string? Focus = null, string? Note = null) : CadenceRequest(Id);
public sealed record SealDayRequest(string Id, DateOnly Date, bool CopyStandup) : CadenceRequest(Id);
public sealed record AddPlanTaskRequest(string Id, DateOnly Date, string Title, string? Ticket = null, int? EstimateMin = null, Origin Origin = Origin.SelfReported) : CadenceRequest(Id);
public sealed record ResolvePlanTaskRequest(string Id, string TaskId, TaskResolution Resolution, SlipReason? Reason = null, string? ReasonNote = null) : CadenceRequest(Id);
public sealed record ParseCaptureRequest(string Id, string Text, EntryKind? KindHint = null) : CadenceRequest(Id);
public sealed record SetEntryStatusRequest(string Id, string EntryId, EntryStatus Status) : CadenceRequest(Id);
public sealed record EntryRequest(string Id, string EntryId) : CadenceRequest(Id);
public sealed record QueryEntriesRequest(string Id, DateOnly From, DateOnly To, IReadOnlyList<Family>? Families = null, IReadOnlyList<Origin>? Origins = null, IReadOnlyList<EntryKind>? Kinds = null, string? Search = null, DateOnly? Cursor = null, int Limit = 50) : CadenceRequest(Id);
public sealed record InboxAcceptRequest(string Id, IReadOnlyList<string> Ids, bool All = false) : CadenceRequest(Id);
public sealed record InboxDismissRequest(string Id, IReadOnlyList<string> Ids) : CadenceRequest(Id);
public sealed record RangeRequest(string Id, RangeDto Range) : CadenceRequest(Id);
public sealed record RecapRequest(string Id, RangeDto Range) : CadenceRequest(Id);

/// <summary>The hub, optionally counting the 1:1 card from a chosen day.</summary>
public sealed record RecapHubRequest(string Id, DateOnly? OneOnOne = null) : CadenceRequest(Id);
public sealed record ExportProofRequest(string Id, DateOnly From, DateOnly To, string DestinationPath) : CadenceRequest(Id);
public sealed record VerifyProofRequest(string Id, string Path) : CadenceRequest(Id);
public sealed record SetConfigRequest(string Id, ConfigPatchDto Patch) : CadenceRequest(Id);
public sealed record ApproveCollectorRequest(string Id, string Name, IReadOnlyList<string> Argv, IReadOnlyList<string> EnvKeys) : CadenceRequest(Id);
public sealed record RunCollectorRequest(string Id, string? Name = null) : CadenceRequest(Id);
public sealed record PresenceSampleRequest(string Id, DateTimeOffset At, int IdleSeconds, bool Locked, SessionEvent? SessionEvent = null) : CadenceRequest(Id);
public sealed record ImportPresenceRequest(string Id, string? Path = null, DateOnly? Since = null) : CadenceRequest(Id);
public sealed record SetPauseRequest(string Id, DateTimeOffset? Until, string? Reason = null) : CadenceRequest(Id);
public sealed record NotificationPlanRequest(string Id, DateTimeOffset Now) : CadenceRequest(Id);
public sealed record RestoreRequest(string Id, string Path) : CadenceRequest(Id);

/// <summary>An export of all data. A range is optional: without one there is a dump and no proof, because a proof is a range.</summary>
public sealed record ExportDataRequest(string Id, string? DestinationPath = null, DateOnly? From = null, DateOnly? To = null) : CadenceRequest(Id);

/// <summary>Deletion of all data. It takes nothing, because the folder it empties is the one the core resolved at launch.</summary>
public sealed record DeleteAllDataRequest(string Id) : CadenceRequest(Id);
