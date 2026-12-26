using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cadence.Contracts;

namespace Cadence.Bridge;

/// <summary>
/// <see cref="ICadenceBridge"/> over the local pipe. Every method is the same four steps: put the request on the wire
/// under its own id, wait no longer than the contract's timeout, turn whatever comes back into a result, and never let an
/// exception reach the caller. The method names are the vocabulary the command line and the MCP server already use, so
/// the core implements one set of operations rather than three.
/// </summary>
public sealed class CoreBridge : ICadenceBridge, IAsyncDisposable
{
    private readonly PipeTransport _transport;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _inFlight = new(StringComparer.Ordinal);
    private readonly ChangeStream _changes;

    public CoreBridge(BridgeOptions options)
    {
        _transport = new PipeTransport(options ?? throw new ArgumentNullException(nameof(options)));
        _changes = new ChangeStream(_transport);
    }

    /// <summary>True when the core is listening. Used by the shell's status line, not by the contract.</summary>
    public bool IsCoreRunning => _transport.IsConnected;

    public void Cancel(string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return;
        if (_inFlight.TryGetValue(requestId, out var cancellation))
        {
            try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
        }
        _ = _transport.CancelAsync(requestId);
    }

    // ---- Day and state -------------------------------------------------------------------------------------

    public Task<CadenceResult<DayStateDto>> GetDayAsync(DayRequest request) =>
        CallAsync<DayStateDto>("day.get", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "day.get");

    public Task<CadenceResult<DayStateDto>> GetDayStateAsync(DayRequest request) =>
        CallAsync<DayStateDto>("day.state", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "day.state");

    public Task<CadenceResult<DayStoryDto>> GetDayStoryAsync(DayRequest request) =>
        CallAsync<DayStoryDto>("day.story", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "day.story");

    public Task<CadenceResult<DayStateDto>> DeclareDayAsync(DeclareDayRequest request) =>
        CallAsync<DayStateDto>("day.declare", request.Id, new { date = request.Date, kind = request.Kind, label = request.Label }, CadenceTimeouts.Default, "day.declare");

    public Task<CadenceResult<DayStateDto>> SetOnCallAsync(SetOnCallRequest request) =>
        CallAsync<DayStateDto>("day.oncall.set", request.Id, new { date = request.Date, range = request.Range }, CadenceTimeouts.Default, "day.oncall.set");

    public Task<CadenceResult<DayStateDto>> SetDayNoteAsync(SetDayNoteRequest request) =>
        CallAsync<DayStateDto>("day.note.set", request.Id, new { date = request.Date, focus = request.Focus, note = request.Note }, CadenceTimeouts.Default, "day.note.set");

    public Task<CadenceResult<SealResultDto>> SealDayAsync(SealDayRequest request) =>
        CallAsync<SealResultDto>("day.seal", request.Id, new { date = request.Date, copy_standup = request.CopyStandup }, CadenceTimeouts.Default, "day.seal");

    public Task<CadenceResult<DayStateDto>> ReopenDayAsync(DayRequest request) =>
        CallAsync<DayStateDto>("day.reopen", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "day.reopen");

    public Task<CadenceResult<IReadOnlyList<DayHistoryLineDto>>> GetDayHistoryAsync(DayRequest request) =>
        CallAsync<IReadOnlyList<DayHistoryLineDto>>("day.history", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "day.history");

    public Task<CadenceResult<StreakDto>> GetStreakAsync(DayRequest request) =>
        CallAsync<StreakDto>("day.streak", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "day.streak");

    // ---- Plan and entries ----------------------------------------------------------------------------------

    public Task<CadenceResult<PlanTaskDto>> AddPlanTaskAsync(AddPlanTaskRequest request) =>
        CallAsync<PlanTaskDto>("plan.add", request.Id, new { date = request.Date, title = request.Title, ticket = request.Ticket, estimate_min = request.EstimateMin, origin = request.Origin }, CadenceTimeouts.Default, "plan.add");

    public Task<CadenceResult<PlanTaskDto>> ResolvePlanTaskAsync(ResolvePlanTaskRequest request) =>
        CallAsync<PlanTaskDto>("plan.resolve", request.Id, new { task_id = request.TaskId, resolution = request.Resolution, reason = request.Reason, reason_note = request.ReasonNote }, CadenceTimeouts.Default, "plan.resolve");

    public Task<CadenceResult<DayStateDto>> CommitPlanAsync(DayRequest request) =>
        CallAsync<DayStateDto>("plan.commit", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "plan.commit");

    public Task<CadenceResult<IReadOnlyList<PlanTaskDto>>> ListPlanAsync(DayRequest request) =>
        CallAsync<IReadOnlyList<PlanTaskDto>>("plan.list", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "plan.list");

    public Task<CadenceResult<IReadOnlyList<PlanSuggestionDto>>> SuggestPlanTasksAsync(DayRequest request) =>
        CallAsync<IReadOnlyList<PlanSuggestionDto>>("plan.suggest", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "plan.suggest");

    public Task<CadenceResult<EntryDto>> LogEntryAsync(CaptureRequestDto request) =>
        CallAsync<EntryDto>("entry.log", request.Id, new { text = request.Text, kind = request.KindHint, day = request.Day, occurred_at = request.OccurredAt, backfilled = request.Backfilled }, CadenceTimeouts.Default, "entry.log");

    public Task<CadenceResult<CaptureParseDto>> ParseCaptureAsync(ParseCaptureRequest request) =>
        CallAsync<CaptureParseDto>("entry.parse", request.Id, new { text = request.Text, kind = request.KindHint }, CadenceTimeouts.Default, "entry.parse");

    public Task<CadenceResult<EntryDto>> UpdateEntryAsync(UpdateEntryRequest request) =>
        CallAsync<EntryDto>("entry.update", request.Id, new { entry_id = request.EntryId, title = request.Title, kind = request.Kind, ticket = request.Ticket, links = request.Links, tags = request.Tags, export_policy = request.ExportPolicy }, CadenceTimeouts.Default, "entry.update");

    public Task<CadenceResult<EntryDto>> SetEntryStatusAsync(SetEntryStatusRequest request) =>
        CallAsync<EntryDto>("entry.status", request.Id, new { entry_id = request.EntryId, status = request.Status }, CadenceTimeouts.Default, "entry.status");

    public Task<CadenceResult<EntryPageDto>> QueryEntriesAsync(QueryEntriesRequest request) =>
        CallAsync<EntryPageDto>("entry.query", request.Id, new { from = request.From, to = request.To, families = request.Families, origins = request.Origins, kinds = request.Kinds, search = request.Search, cursor = request.Cursor, limit = request.Limit }, CadenceTimeouts.Default, "entry.query");

    public Task<CadenceResult<IReadOnlyList<EntryVersionDto>>> GetEntryHistoryAsync(EntryRequest request) =>
        CallAsync<IReadOnlyList<EntryVersionDto>>("entry.history", request.Id, new { entry_id = request.EntryId }, CadenceTimeouts.Default, "entry.history");

    public Task<CadenceResult<IReadOnlyList<InboxItemDto>>> ListInboxAsync(PlainRequest request) =>
        CallAsync<IReadOnlyList<InboxItemDto>>("inbox.list", request.Id, null, CadenceTimeouts.Default, "inbox.list");

    public Task<CadenceResult<InboxResultDto>> AcceptInboxAsync(InboxAcceptRequest request) =>
        CallAsync<InboxResultDto>("inbox.accept", request.Id, new { ids = request.Ids, all = request.All }, CadenceTimeouts.Default, "inbox.accept");

    public Task<CadenceResult<InboxResultDto>> DismissInboxAsync(InboxDismissRequest request) =>
        CallAsync<InboxResultDto>("inbox.dismiss", request.Id, new { ids = request.Ids }, CadenceTimeouts.Default, "inbox.dismiss");

    // ---- Insights, recap, summary, proof -------------------------------------------------------------------

    public Task<CadenceResult<SummaryDto>> GetSummaryAsync(RangeRequest request) =>
        CallAsync<SummaryDto>("summary.get", request.Id, new { range = request.Range }, CadenceTimeouts.Default, "summary.get");

    public Task<CadenceResult<IReadOnlyList<FindingDto>>> GetFindingsAsync(RangeRequest request) =>
        CallAsync<IReadOnlyList<FindingDto>>("findings.get", request.Id, new { range = request.Range }, CadenceTimeouts.Default, "findings.get");

    public Task<CadenceResult<InsightsDto>> GetInsightsAsync(RangeRequest request) =>
        CallAsync<InsightsDto>("insights.get", request.Id, new { range = request.Range }, CadenceTimeouts.Default, "insights.get");

    public Task<CadenceResult<RecapDto>> GetRecapAsync(RecapRequest request) =>
        CallAsync<RecapDto>("recap.get", request.Id, new { range = request.Range }, CadenceTimeouts.Default, "recap.get");

    public Task<CadenceResult<RecapHubDto>> GetRecapHubAsync(RecapHubRequest request) =>
        CallAsync<RecapHubDto>(
            "recap.hub", request.Id, new { one_on_one = request.OneOnOne }, CadenceTimeouts.Default, "recap.hub");

    public Task<CadenceResult<IReadOnlyList<RecapRefDto>>> ListRecapsAsync(PlainRequest request) =>
        CallAsync<IReadOnlyList<RecapRefDto>>("recap.list", request.Id, null, CadenceTimeouts.Default, "recap.list");

    public Task<CadenceResult<ProofCoverageDto>> GetProofCoverageAsync(RangeRequest request) =>
        CallAsync<ProofCoverageDto>("proof.coverage", request.Id, new { range = request.Range }, CadenceTimeouts.Default, "proof.coverage");

    public Task<CadenceResult<IReadOnlyList<WitnessDto>>> ListWitnessesAsync(RangeRequest request) =>
        CallAsync<IReadOnlyList<WitnessDto>>("proof.witnesses", request.Id, new { range = request.Range }, CadenceTimeouts.Default, "proof.witnesses");

    public Task<CadenceResult<ProofExportDto>> ExportProofAsync(ExportProofRequest request) =>
        CallAsync<ProofExportDto>("proof.export", request.Id, new { from = request.From, to = request.To, destination_path = request.DestinationPath }, CadenceTimeouts.Long, CadenceCalls.ProofExport);

    public Task<CadenceResult<ProofVerifyDto>> VerifyProofAsync(VerifyProofRequest request) =>
        CallAsync<ProofVerifyDto>("proof.verify", request.Id, new { path = request.Path }, CadenceTimeouts.Long, "proof.verify");

    // ---- Config, collectors, presence, housekeeping --------------------------------------------------------

    public Task<CadenceResult<ConfigDto>> GetConfigAsync(PlainRequest request) =>
        CallAsync<ConfigDto>("config.get", request.Id, null, CadenceTimeouts.Default, "config.get");

    public Task<CadenceResult<ConfigDto>> SetConfigAsync(SetConfigRequest request) =>
        CallAsync<ConfigDto>("config.set", request.Id, new { patch = request.Patch }, CadenceTimeouts.Default, "config.set");

    public Task<CadenceResult<IReadOnlyList<CollectorStatusDto>>> GetCollectorStatusAsync(PlainRequest request) =>
        CallAsync<IReadOnlyList<CollectorStatusDto>>("collectors.status", request.Id, null, CadenceTimeouts.Default, "collectors.status");

    public Task<CadenceResult<CollectorStatusDto>> ApproveCollectorAsync(ApproveCollectorRequest request) =>
        CallAsync<CollectorStatusDto>("collectors.approve", request.Id, new { name = request.Name, argv = request.Argv, env_keys = request.EnvKeys }, CadenceTimeouts.Default, "collectors.approve");

    public Task<CadenceResult<CollectorRunDto>> RunCollectorAsync(RunCollectorRequest request) =>
        CallAsync<CollectorRunDto>("collectors.run", request.Id, new { name = request.Name }, CadenceTimeouts.Long, CadenceCalls.CollectRun);

    public Task<CadenceResult<IReadOnlyList<PresenceSpanDto>>> GetPresenceSpansAsync(DayRequest request) =>
        CallAsync<IReadOnlyList<PresenceSpanDto>>("presence.spans", request.Id, new { date = request.Date }, CadenceTimeouts.Default, "presence.spans");

    public async Task<CadenceResult<Unit>> RecordPresenceSampleAsync(PresenceSampleRequest request)
    {
        var outcome = await CallAsync<JsonObject>("presence.sample", request.Id, new { at = request.At, idle_seconds = request.IdleSeconds, locked = request.Locked, session_event = request.SessionEvent }, CadenceTimeouts.Default, "presence.sample").ConfigureAwait(false);
        return outcome.IsOk ? CadenceResult<Unit>.Ok(Unit.Value) : CadenceResult<Unit>.Fail(outcome.Error!);
    }

    public Task<CadenceResult<PresenceImportDto>> ImportPresenceSpoolAsync(ImportPresenceRequest request) =>
        CallAsync<PresenceImportDto>("presence.import", request.Id, new { path = request.Path, since = request.Since }, CadenceTimeouts.Long, "presence.import");

    public Task<CadenceResult<PauseStateDto>> GetPauseStateAsync(PlainRequest request) =>
        CallAsync<PauseStateDto>("pause.get", request.Id, null, CadenceTimeouts.Default, "pause.get");

    public Task<CadenceResult<PauseStateDto>> SetPauseStateAsync(SetPauseRequest request) =>
        CallAsync<PauseStateDto>("pause.set", request.Id, new { until = request.Until, reason = request.Reason }, CadenceTimeouts.Default, "pause.set");

    public Task<CadenceResult<NotificationPlanDto>> GetNotificationPlanAsync(NotificationPlanRequest request) =>
        CallAsync<NotificationPlanDto>("notifications.plan", request.Id, new { now = request.Now }, CadenceTimeouts.Default, "notifications.plan");

    public Task<CadenceResult<HousekeepingDto>> RunHousekeepingAsync(PlainRequest request) =>
        CallAsync<HousekeepingDto>("housekeeping.run", request.Id, null, CadenceTimeouts.Long, "housekeeping.run");

    public Task<CadenceResult<IReadOnlyList<BackupDto>>> ListBackupsAsync(PlainRequest request) =>
        CallAsync<IReadOnlyList<BackupDto>>("backups.list", request.Id, null, CadenceTimeouts.Default, "backups.list");

    public Task<CadenceResult<DayStateDto>> RestoreBackupAsync(RestoreRequest request) =>
        CallAsync<DayStateDto>("backups.restore", request.Id, new { path = request.Path }, CadenceTimeouts.Long, CadenceCalls.BackupRestore);

    public Task<CadenceResult<DoctorDto>> DoctorAsync(PlainRequest request) =>
        CallAsync<DoctorDto>("doctor", request.Id, null, CadenceTimeouts.Long, "doctor");

    public Task<CadenceResult<RebuildDto>> RebuildProjectionsAsync(PlainRequest request) =>
        CallAsync<RebuildDto>("rebuild", request.Id, null, CadenceTimeouts.Long, CadenceCalls.Rebuild);

    public Task<CadenceResult<StoreFactsDto>> GetStoreFactsAsync(PlainRequest request) =>
        CallAsync<StoreFactsDto>("store.facts", request.Id, null, CadenceTimeouts.Default, "store.facts");

    public Task<CadenceResult<PrivacyFactsDto>> GetPrivacyFactsAsync(PlainRequest request) =>
        CallAsync<PrivacyFactsDto>("privacy.facts", request.Id, null, CadenceTimeouts.Default, "privacy.facts");

    // ---- All of a person's data (F-064) --------------------------------------------------------------------

    public Task<CadenceResult<ExportDataDto>> ExportDataAsync(ExportDataRequest request) =>
        CallAsync<ExportDataDto>(
            "data.export", request.Id,
            new { destination_path = request.DestinationPath, from = request.From, to = request.To },
            CadenceTimeouts.Long, CadenceCalls.DataExport);

    public Task<CadenceResult<DeleteAllDataDto>> DeleteAllDataAsync(DeleteAllDataRequest request) =>
        CallAsync<DeleteAllDataDto>("data.delete", request.Id, null, CadenceTimeouts.Long, CadenceCalls.DataDelete);

    // ---- Change stream -------------------------------------------------------------------------------------

    public IAsyncEnumerable<ChangeEvent> WatchChangesAsync(CancellationToken cancellationToken) =>
        _changes.WatchAsync(cancellationToken);

    // ---- One call -------------------------------------------------------------------------------------------

    private async Task<CadenceResult<T>> CallAsync<T>(string method, string requestId, object? parameters, TimeSpan timeout, string callName)
    {
        if (string.IsNullOrWhiteSpace(requestId))
            return CadenceResult<T>.Fail(CadenceError.Invalid("A request id is required.", $"missing id for {callName}"));

        var cancellation = new CancellationTokenSource();
        if (!_inFlight.TryAdd(requestId, cancellation))
        {
            cancellation.Dispose();
            return CadenceResult<T>.Fail(CadenceError.Invalid("That request is already in flight.", $"duplicate id for {callName}"));
        }

        try
        {
            var node = parameters is null ? null : Wire.ToNode(parameters);
            var reply = await _transport.CallAsync(method, node, requestId, cancellation.Token).WaitAsync(timeout).ConfigureAwait(false);
            if (reply["error"] is { } error) return CadenceResult<T>.Fail(Wire.ToError(error, callName));
            if (reply["result"] is not { } result)
                return CadenceResult<T>.Fail(CadenceError.Other("The core sent no result.", $"empty reply for {callName}"));
            return CadenceResult<T>.Ok(Wire.FromJson<T>(result.ToJsonString()));
        }
        catch (TimeoutException)
        {
            await _transport.CancelAsync(requestId).ConfigureAwait(false);
            return CadenceResult<T>.Fail(CadenceError.Timeout(callName));
        }
        catch (OperationCanceledException)
        {
            return CadenceResult<T>.Fail(new CadenceError(CadenceErrorKind.Other, "Cancelled.", $"cancelled: {callName}"));
        }
        catch (BridgeUnavailableException)
        {
            return CadenceResult<T>.Fail(CadenceError.Other("Cadence is not running.", $"core unavailable for {callName}"));
        }
        catch (JsonException failure)
        {
            return CadenceResult<T>.Fail(new CadenceError(CadenceErrorKind.Invalid, "The core sent something this build cannot read.", $"{callName}: {failure.Message}"));
        }
        finally
        {
            _inFlight.TryRemove(requestId, out _);
            cancellation.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (_, cancellation) in _inFlight)
        {
            try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
        }
        await _transport.DisposeAsync().ConfigureAwait(false);
    }
}
