namespace Cadence.Contracts;

/// <summary>
/// F-064: what an export wrote. One JSON file listing everything the store holds, and the proof written beside it when the
/// call named a range - a proof is a range artifact, so the dump alone is what an export with no range produces.
/// </summary>
public sealed record ExportDataDto(string Path, long Bytes, int Files, string? Proof, string Summary);

/// <summary>What a deletion removed, relative to the store folder, and where that folder was.</summary>
public sealed record DeleteAllDataDto(string Folder, IReadOnlyList<string> Removed, string Summary);
