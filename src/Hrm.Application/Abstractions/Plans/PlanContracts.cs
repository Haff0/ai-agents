using Hrm.Domain.Plans;

namespace Hrm.Application.Abstractions.Plans;

/// <summary>Plan đã chuẩn hoá: nội dung đã che secret, băm ổn định theo nội dung.</summary>
/// <param name="Status">Trạng thái ghi trong plan (<c>approved</c>, <c>in-progress</c>…), chữ thường.</param>
/// <param name="Ref">Commit đã cố định khi đọc từ repo; null khi nội dung được gửi lên.</param>
public sealed record PlanDocument(
    string PlanId,
    string Title,
    string Status,
    string Content,
    string Hash,
    PlanSourceKind Kind,
    string? Ref
);

/// <param name="RepoUrl">Bắt buộc khi <see cref="Kind"/> là Repo.</param>
/// <param name="Ref">Nhánh hoặc commit; luôn được đổi sang commit cố định.</param>
/// <param name="PlanPath">Đường dẫn tương đối trong repo, dạng <c>documentation/plans/[done-verified|done-unverified|not-done/]&lt;id&gt;/&lt;id&gt;.md</c> (chấp nhận thêm dạng phẳng cũ <c>documentation/plans/&lt;id&gt;.md</c>).</param>
/// <param name="PlanId">Bắt buộc khi gửi nội dung; với Repo lấy từ tên tệp.</param>
/// <param name="AllowUnapproved">Cờ rõ ràng để nhận plan <c>draft</c>/<c>done</c>.</param>
public sealed record PlanSourceRequest(
    PlanSourceKind Kind,
    string? RepoUrl = null,
    string? Ref = null,
    string? PlanPath = null,
    string? PlanId = null,
    string? Content = null,
    bool AllowUnapproved = false
);

public sealed class PlanSourceException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public static class PlanSourceCodes
{
    public const string InvalidPath = "PLAN_INVALID_PATH";
    public const string InvalidId = "PLAN_INVALID_ID";
    public const string TooLarge = "PLAN_TOO_LARGE";
    public const string NotApproved = "PLAN_NOT_APPROVED";
    public const string Empty = "PLAN_EMPTY";
    public const string Unreadable = "PLAN_UNREADABLE";
    public const string InvalidRequest = "PLAN_INVALID_REQUEST";
}

public interface IPlanSource
{
    Task<PlanDocument> LoadAsync(PlanSourceRequest request, CancellationToken ct);
}

/// <summary>Đọc một tệp tại một commit cố định của repo; không checkout, không chạy hook.</summary>
public interface IPlanFileReader
{
    /// <returns>Nội dung tệp và commit đã phân giải từ <paramref name="gitRef"/>.</returns>
    Task<(string Content, string Commit)> ReadAsync(
        string repoUrl,
        string gitRef,
        string relativePath,
        CancellationToken ct
    );
}
