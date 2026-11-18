namespace Hrm.Application.Abstractions.Validation;

/// <summary>Maps director/result.schema.json (snake_case JSON).</summary>
public sealed record RunResult(
    string SchemaVersion,
    string PackageId,
    string Status,
    string Summary,
    IReadOnlyList<RunFileChange> FilesChanged,
    IReadOnlyList<RunVerification> Verification,
    IReadOnlyList<RunAcceptance> Acceptance,
    RunModel Model,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> Followups,
    RunUsage Usage
);

public sealed record RunFileChange(string Path, string Change);

public sealed record RunVerification(string Command, int ExitCode, bool Passed);

public sealed record RunAcceptance(string Criterion, bool Met, string Evidence);

public sealed record RunModel(string Cli, string Name, string Tier);

public sealed record RunUsage(long DurationMs, long InputTokens, long OutputTokens);
