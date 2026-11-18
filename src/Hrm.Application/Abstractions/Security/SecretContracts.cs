namespace Hrm.Application.Abstractions.Security;

/// <summary>Contains locations and a short digest only, never a secret or source text.</summary>
public sealed record SecretFinding(string RuleId, string File, int Line, string Fingerprint);

public interface ISecretScanner
{
    IReadOnlyList<SecretFinding> ScanText(string text, string file = "output");
    IReadOnlyList<SecretFinding> ScanDiff(string patch);
}

public interface IOutputRedactor
{
    string Redact(string? text);
}

public interface ISensitivePathFilter
{
    bool IsSensitive(string path);
}

public interface IWorkspaceSecretGuard
{
    Task<IReadOnlyList<SecretFinding>> ScanAsync(
        string workspacePath,
        string baseCommit,
        CancellationToken ct
    );
}

public sealed class SecretDetectedException(IReadOnlyList<SecretFinding> findings)
    : Exception(
        $"SecretDetected: {findings.Count} finding(s); remove the values or configure a specific false-positive allowlist."
    )
{
    public IReadOnlyList<SecretFinding> Findings { get; } = findings;
}

public enum SecretScanAction
{
    Block,
    RequireApproval,
    Warn,
}

public sealed class SecretScanOptions
{
    public const string SectionName = "Security:SecretScan";
    public SecretScanAction Action { get; set; } = SecretScanAction.Block;
    public int MaxScanChars { get; set; } = 8_000_000;
    public List<SecretAllowEntry> Allow { get; set; } = new();
    public List<SecretRuleOptions> Rules { get; set; } = new();
    public List<string> SensitivePaths { get; set; } = new();
}

public sealed class SecretAllowEntry
{
    public string? Path { get; set; }
    public string? Fingerprint { get; set; }
    public string? RuleId { get; set; }
}

public sealed class SecretRuleOptions
{
    public string Id { get; set; } = string.Empty;
    public string Pattern { get; set; } = string.Empty;
}
