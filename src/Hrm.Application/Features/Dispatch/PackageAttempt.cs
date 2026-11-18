using System.Diagnostics;
using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Features.WorkRequests.Execution;

namespace Hrm.Application.Features.Dispatch;

internal enum PackageAttemptKind
{
    Accepted,
    Rejected,
    Failed,
    Blocked,
}

/// <summary>Kết quả của một lượt chạy implementer (kèm review gate nếu có).</summary>
internal sealed record PackageAttempt(
    PackageAttemptKind Kind,
    string? Reason = null,
    RunFailureKind FailureKind = RunFailureKind.Other,
    RunResult? Result = null,
    string? Branch = null,
    string? RepoPath = null,
    IReadOnlyList<ReviewFinding>? Findings = null
);

/// <summary>Trạng thái tích luỹ của một package qua các lượt chạy, vòng sửa và lần leo tier.</summary>
internal sealed class PackageRunState
{
    public bool CandidateMode { get; init; }
    public CandidateScore? CandidateScore { get; set; }
    public required RoutingDecision Decision { get; set; }
    public int Runs { get; set; }
    public int Escalations { get; set; }
    public int Rejections { get; set; }
    public int RejectionsAtTier { get; set; }
    public int ReviewRounds { get; set; }
    public string? Feedback { get; set; }
    public bool IsFixRound { get; set; }
    public string? FixBaseBranch { get; set; }
    public string? LineageBaseCommit { get; set; }
    public IReadOnlyList<ReviewFinding>? LastFindings { get; set; }
    public Stopwatch Clock { get; } = Stopwatch.StartNew();
    public IReadOnlyList<PolicyViolation>? PolicyViolations { get; set; }
}

/// <summary>Làm sạch văn bản lý do/lỗi trước khi đưa vào kết quả package.</summary>
internal static class PackageText
{
    private const int MaxErrorChars = 2000;
    private const int TailChars = 500;

    public static string Safe(string text) =>
        SecretRedactor.Truncate(SecretRedactor.Redact(text), MaxErrorChars);

    public static string Tail(string text)
    {
        text = text.Trim();
        return text.Length <= TailChars ? text : text[^TailChars..];
    }
}
