using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;
using System.Text.RegularExpressions;

namespace Hrm.Domain.Diagnostics;

/// <summary>Storage index survives run hard deletion until physical cleanup succeeds; authorization always checks the live run.</summary>
public sealed class RunArtifact : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid WorkRequestId { get; private set; }
    public Guid RunId { get; private set; }
    public string Name { get; private set; } = "";
    public long SizeBytes { get; private set; }
    public string? Sha256 { get; private set; }
    public bool Truncated { get; private set; }
    public long LastSequence { get; private set; }
    public bool Sealed { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public Guid Version { get; private set; } = Guid.NewGuid();
    private RunArtifact() { }
    public static bool ValidName(string name) => name is "transcript.jsonl" or "result.json" or "changes.patch" or "stdout.log" or "stderr.log"
        || Regex.IsMatch(name, "^validation-[1-9][0-9]?\\.json$", RegexOptions.NonBacktracking);
    public static RunArtifact Create(Guid tenant, Guid project, Guid work, Guid run, string name, DateTime now)
    {
        if (new[] { tenant, project, work, run }.Contains(Guid.Empty) || !ValidName(name)) throw new ArgumentException("Invalid run artifact identity.");
        return new() { Id = Guid.NewGuid(), TenantId = tenant, ProjectId = project, WorkRequestId = work, RunId = run, Name = name, CreatedUtc = now, UpdatedUtc = now };
    }
    public void Progress(long size, long sequence, bool truncated, bool complete, string? sha256, DateTime now)
    {
        if (Sealed || size < SizeBytes || sequence < LastSequence || sha256 is not null && !Regex.IsMatch(sha256, "^[0-9a-f]{64}$", RegexOptions.NonBacktracking))
            throw new InvalidOperationException("Artifact progress must be append-only and bounded.");
        SizeBytes = size; LastSequence = sequence; Truncated |= truncated; Sealed = complete; Sha256 = sha256; UpdatedUtc = now; Version = Guid.NewGuid();
    }
}
