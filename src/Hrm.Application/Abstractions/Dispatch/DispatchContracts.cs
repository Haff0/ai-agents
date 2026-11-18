using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Validation;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Application.Abstractions.Dispatch;

/// <summary>A unit of work cut from a plan (see director/work-package-template.md).</summary>
/// <param name="TimeoutMinutes">0 = không chỉ định: dùng timeout của tier đã định tuyến.</param>
/// <param name="RoutingSource">rule | triage | fallback | manual: nguồn của <paramref name="Tier"/> khi Director đã định tuyến sẵn.</param>
public sealed record WorkPackage(
    string Id,
    string PlanId,
    string Title,
    string Role,
    string? Tier,
    string? Cli,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> FilesScope,
    IReadOnlyList<string> ReadScope,
    string Branch,
    int TimeoutMinutes,
    string Body,
    string? RoutingSource = null,
    int Candidates = 1,
    string? RepoAlias = null
);

/// <summary>Trạng thái cuối của một package trong một lần điều phối.</summary>
public enum PackageOutcomeStatus
{
    /// <summary>Qua validate + review gate và đã hợp nhất vào nhánh tích hợp.</summary>
    Accepted,

    /// <summary>Reviewer từ chối và hết vòng sửa/leo tier/run.</summary>
    Rejected,

    /// <summary>Run lỗi (contract, timeout, CLI) và hết lượt thử.</summary>
    Failed,

    /// <summary>Cần người: agent báo blocked, phụ thuộc không đạt, xung đột merge, hết tier/ngân sách...</summary>
    Blocked,

    /// <summary>Bị huỷ (huỷ hàng loạt hoặc fail-fast) trước khi xong.</summary>
    Cancelled,
}

/// <param name="Reason">Lý do máy đọc được/đã che secret; null khi Accepted.</param>
/// <param name="Runs">Số lượt chạy CLI của implementer (không tính reviewer).</param>
/// <param name="Escalations">Số lần leo tier.</param>
/// <param name="ReviewRounds">Số lượt reviewer đã chạy.</param>
/// <param name="Rejections">Số lần reviewer từ chối.</param>
/// <param name="RepoPath">Thư mục repo cache chứa nhánh <see cref="Branch"/> (để hợp nhất).</param>
public sealed record PackageOutcome(
    string PackageId,
    PackageOutcomeStatus Status,
    string? Reason,
    RunResult? Result,
    string? Tier,
    int Runs,
    string? Branch,
    string? Cli = null,
    string? Model = null,
    int Escalations = 0,
    int ReviewRounds = 0,
    int Rejections = 0,
    TimeSpan Duration = default,
    IReadOnlyList<ReviewFinding>? Findings = null,
    string? RepoPath = null
)
{
    public bool IsAccepted => Status == PackageOutcomeStatus.Accepted;
    public Hrm.Application.Abstractions.Candidates.CandidateScore? CandidateScore { get; init; }
    public IReadOnlyList<Hrm.Application.Abstractions.Candidates.CandidateResult>? Candidates { get; init; }
    public IReadOnlyList<Hrm.Application.Abstractions.Guardrails.PolicyViolation>? PolicyViolations { get; init; }
}

/// <summary>
/// Ngân sách lượt chạy CLI (implementer + reviewer) của cả plan (<c>max_runs</c> trong director/model-registry.md).
/// An toàn khi nhiều package chạy song song. Giới hạn &lt;= 0 = không giới hạn.
/// </summary>
public sealed class PlanRunBudget
{
    private int _used;

    public PlanRunBudget(int limit) => Limit = limit;

    public int Limit { get; }

    public int Used => Volatile.Read(ref _used);

    public bool Exhausted => Limit > 0 && Used >= Limit;

    /// <summary>Xin một lượt chạy. False = hết ngân sách (không tăng bộ đếm).</summary>
    public bool TryConsume()
    {
        if (Limit <= 0)
        {
            Interlocked.Increment(ref _used);
            return true;
        }

        while (true)
        {
            var current = Volatile.Read(ref _used);
            if (current >= Limit)
                return false;
            if (Interlocked.CompareExchange(ref _used, current + 1, current) == current)
                return true;
        }
    }
}

/// <summary>Runs one package end to end: route -> provision -> CLI run -> validate -> review -> escalate/retry.</summary>
public interface IPackageExecutor
{
    Task<PackageOutcome> ExecuteAsync(PackageExecutionRequest request, CancellationToken ct);
}

/// <param name="WorkRequestId">Định danh lần điều phối (để log/tương quan); mỗi lượt chạy có thư mục workspace riêng.</param>
/// <param name="BaseBranch">Nhánh để tạo worktree (nhánh gốc, hoặc <c>integration/&lt;plan&gt;</c> khi đã có package được hợp nhất).</param>
/// <param name="WorkspaceNamespace">Đoạn thư mục theo tenant+project (null = mặc định).</param>
/// <param name="Policy">Chính sách model/CLI của project (plan 015); null = không ràng buộc thêm.</param>
/// <param name="Budget">Ngân sách lượt chạy của plan; null = không giới hạn.</param>
public sealed record PackageExecutionRequest(
    WorkPackage Package,
    Guid WorkRequestId,
    string? RepoUrl,
    string BaseBranch,
    string? WorkspaceNamespace = null,
    ProjectRoutingPolicy? Policy = null,
    PlanRunBudget? Budget = null,
    Guid? ProjectId = null,
    Hrm.Application.Abstractions.Guardrails.ProjectChangePolicy? ChangePolicy = null,
    bool? AllowNetwork = null,
    bool RequireHostVerification = false,
    IReadOnlyList<string>? HostVerificationCommands = null
);

public enum ReviewDecisionKind
{
    Accept,
    Reject,
}

public sealed record ReviewFinding(string File, int Line, string Severity, string Issue);

/// <param name="Reviewer">Nhãn "cli/model (tier)" của reviewer, để ghi vào báo cáo.</param>
public sealed record ReviewDecision(
    ReviewDecisionKind Decision,
    IReadOnlyList<ReviewFinding> Findings,
    string? Reviewer = null
);

/// <summary>Reviewer không cho ra quyết định hợp lệ (CLI lỗi, thiếu/sai review.json). Không bao giờ được coi là Accept.</summary>
public sealed class ReviewUnavailableException : Exception
{
    public ReviewUnavailableException(string message)
        : base(message) { }
}

/// <param name="PackageDecision">Quyết định định tuyến của implementer: reviewer chạy ở tier &gt;= tier này.</param>
/// <param name="BaseCommit">Commit gốc của package (để reviewer đối chiếu diff).</param>
/// <param name="Round">Lượt review thứ mấy của package (từ 1).</param>
public sealed record PackageReviewRequest(
    WorkPackage Package,
    AppWorkspace Workspace,
    RunResult Result,
    RoutingDecision PackageDecision,
    string BaseCommit,
    int Round,
    Guid? WorkRequestId = null,
    Guid? ProjectId = null,
    bool? AllowNetwork = null,
    PlanRunBudget? RetryBudget = null
);

/// <summary>Independent reviewer (separate CLI run, tier >= package tier).</summary>
public interface IPackageReviewer
{
    /// <exception cref="ReviewUnavailableException">Không có quyết định hợp lệ.</exception>
    Task<ReviewDecision> ReviewAsync(PackageReviewRequest request, CancellationToken ct);
}

public sealed record IntegrationBranch(string PackageId, string Branch);

public sealed record IntegrationReport(
    string IntegrationBranch,
    IReadOnlyList<string> Merged,
    IReadOnlyList<string> Conflicts,
    bool BuildPassed,
    string? BuildLogTail
);

/// <param name="Merged">false = không hợp nhất được (xem <see cref="ConflictFiles"/>/<see cref="Detail"/>); nhánh tích hợp giữ nguyên.</param>
public sealed record MergeOutcome(
    bool Merged,
    string IntegrationBranch,
    IReadOnlyList<string> ConflictFiles,
    string? Detail
);

public sealed record IntegrationVerification(bool Passed, string? LogTail);

/// <summary>Merges accepted package branches into integration/&lt;plan&gt; (never into the base branch).</summary>
public interface IBranchIntegrator
{
    /// <summary>Hợp nhất tuần tự theo thứ tự đã cho, rồi chạy build/test một lần. Nhánh xung đột bị bỏ qua và liệt kê trong báo cáo.</summary>
    Task<IntegrationReport> IntegrateAsync(
        string planId,
        string repoPath,
        string baseBranch,
        IReadOnlyList<IntegrationBranch> orderedBranches,
        CancellationToken ct
    );

    /// <summary>
    /// Dựng lại <c>integration/&lt;plan&gt;</c> từ <paramref name="baseBranch"/> cho một lần điều phối mới. Nhánh cũ (nếu có)
    /// được đổi tên thành <c>integration/&lt;plan&gt;-prev-&lt;mốc&gt;</c> chứ không bị xoá.
    /// </summary>
    Task PrepareAsync(string planId, string repoPath, string baseBranch, CancellationToken ct);

    /// <summary>
    /// Hợp nhất một nhánh vào <c>integration/&lt;plan&gt;</c> (tạo từ <paramref name="baseBranch"/> nếu chưa có). Gọi tuần tự;
    /// xung đột ⇒ huỷ merge, nhánh tích hợp không đổi.
    /// </summary>
    Task<MergeOutcome> MergeAsync(
        string planId,
        string repoPath,
        string baseBranch,
        IntegrationBranch branch,
        CancellationToken ct
    );

    /// <summary>Chạy build/test (trong sandbox) trên đầu nhánh tích hợp hiện tại.</summary>
    Task<IntegrationVerification> VerifyAsync(string planId, string repoPath, CancellationToken ct);

    /// <summary>Gỡ worktree tích hợp (giữ nhánh). Idempotent.</summary>
    Task ReleaseAsync(string planId, string repoPath, CancellationToken ct);
}

/// <summary>Chạy lệnh kiểm chứng (build/test) trên một thư mục, trong sandbox khi có thể.</summary>
public interface IIntegrationVerifier
{
    Task<IntegrationVerification> VerifyAsync(
        string workDir,
        IReadOnlyList<string> commandLines,
        TimeSpan timeout,
        CancellationToken ct
    );
}

/// <summary>Trạng thái working tree của một workspace tại một thời điểm.</summary>
public sealed record WorkspaceSnapshot(string Head, string StatusDigest);

/// <summary>Thao tác git trên worktree của một lượt chạy package (nằm ngoài sandbox, do hệ thống thực hiện).</summary>
public interface IWorkspaceGit
{
    Task<WorkspaceSnapshot> SnapshotAsync(string workspacePath, CancellationToken ct);

    /// <summary>Đưa working tree về đúng <paramref name="snapshot"/> (reset cứng về HEAD và xoá file mới chưa bị ignore).</summary>
    Task RestoreAsync(string workspacePath, WorkspaceSnapshot snapshot, CancellationToken ct);

    /// <summary>Commit mọi thay đổi còn dang dở (không gồm .ai-run/). Trả về true nếu đã tạo commit.</summary>
    Task<bool> CommitPendingAsync(string workspacePath, string message, CancellationToken ct);
}
