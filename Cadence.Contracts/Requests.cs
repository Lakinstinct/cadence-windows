namespace Cadence.Contracts;

/// <summary>
/// Every request carries an id the caller makes, so it can be cancelled from anywhere without holding the task: a search
/// field cancels the previous query while the next one is already in flight, and the view model never needs a token.
/// Ids are ULIDs, the same string form the store uses.
/// </summary>
public abstract record CadenceRequest
{
    protected CadenceRequest(string id) => Id = id;

    /// <summary>Client-generated ULID. Unique for the lifetime of the app.</summary>
    public string Id { get; init; }
}

/// <summary>A request that reads the day, optionally a day other than today.</summary>
public sealed record DayRequest(string Id, DateOnly? Date = null) : CadenceRequest(Id);

/// <summary>A request with no arguments.</summary>
public sealed record PlainRequest(string Id) : CadenceRequest(Id);

/// <summary>How long a call may take before it reports a timeout. Named here so both sides use the same numbers.</summary>
public static class CadenceTimeouts
{
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(5);
    /// <summary>Collector runs, proof export, rebuild and restore.</summary>
    public static readonly TimeSpan Long = TimeSpan.FromSeconds(60);
}

/// <summary>What a call names in its timeout message.</summary>
public static class CadenceCalls
{
    public const string CollectRun = "collector.run";
    public const string ProofExport = "proof.export";
    public const string Rebuild = "store.rebuild";
    public const string BackupRestore = "backup.restore";
    public const string DataExport = "data.export";
    public const string DataDelete = "data.delete";
}
