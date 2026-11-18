using System.Text;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Chat;

/// <summary>
/// Every text Haff sends to a user, one function per situation (plan 065).
/// Each message says what happened, why when that is safe to say, and what the user can do next.
/// None of them print internal ids, machine paths or technical error codes.
/// </summary>
public static class ChatMessages
{
    public const string AskWhatYouNeed =
        "Bạn cần mình hỗ trợ gì? Cứ nhắn câu hỏi sau “Hey Haff” nhé.";

    public const string SecretsHidden = "[Nội dung đã được ẩn vì phát hiện dữ liệu bí mật.]";

    public const string QuotaBudget =
        "Hôm nay Haff đã dùng hết ngân sách cho phép. Bạn thử lại vào ngày mai, hoặc nhờ quản trị xem lại ngân sách.";

    public const string CostBrake =
        "Haff tạm dừng nhận việc mới từ chat cho project này vì chi phí tăng bất thường. Quản trị đang xem lại; bạn thử lại sau nhé.";

    public const string GenerationUnknown =
        "Mình chưa trả lời được câu này vì hệ thống AI đang gặp sự cố. Thread này tạm dừng để tránh trả lời trùng — bạn mở thread mới và hỏi lại, hoặc nhờ quản trị kiểm tra.";

    public const string WorkOff =
        "Tác vụ code chưa được bật trên hệ thống này. Bạn vẫn hỏi mình bình thường được nhé.";

    public const string WorkNoProject =
        "Phòng này chưa gắn với project nào nên mình chưa tạo được tác vụ code. Nhờ quản trị gắn project cho phòng.";

    public const string WorkNoPermission =
        "Bạn chưa có quyền tạo tác vụ code trong project này (cần là Maintainer trở lên và được cấp quyền tạo tác vụ trong Haff). Bạn nhờ chủ project cấp quyền nhé.";

    public const string WorkNoRepo =
        "Project này chưa khai báo repository nên mình chưa đề xuất tác vụ code được. Nhờ quản trị thêm repository cho project.";

    public const string WorkUsage =
        "Bạn ghi thêm mô tả việc cần làm sau /work nhé. Ví dụ: Hey Haff /work sửa lỗi chính tả trong README.";

    public const string ConfirmBadCode =
        "Mã xác nhận chưa đúng. Mã gồm 8 ký tự và nằm trong tin đề xuất của mình.";

    public const string ConfirmNotFound =
        "Mình không thấy đề xuất nào khớp mã này trong thread này của bạn. Chỉ người đã đề xuất mới xác nhận được, và phải ở cùng thread. Bạn có thể đề xuất lại bằng /work.";

    public const string ConfirmChanged =
        "Repository hoặc nhánh của project đã thay đổi kể từ lúc đề xuất. Để đúng phạm vi, bạn đề xuất lại bằng /work.";

    public const string BlockedReset =
        "Cuộc trò chuyện vừa được làm mới nên mình bỏ qua câu hỏi trước. Bạn hỏi lại giúp mình nhé.";

    public const string BlockedBusy =
        "Mình đang xử lý nhiều yêu cầu cùng lúc. Bạn thử lại sau ít phút nhé.";

    public const string BlockedAudience =
        "Phòng này đang có thành viên chưa được cấp quyền xem dữ liệu project, nên mình tạm không trả lời nội dung liên quan project ở đây. Nhờ quản trị kiểm tra danh sách thành viên.";

    public static string BlockedTooLong(int maxChars) =>
        $"Câu hỏi dài quá {maxChars} ký tự nên mình chưa đọc được. Bạn rút gọn rồi gửi lại nhé.";

    public static string Part(int index, int count, string text) =>
        $"{ChatText.Identity} · {index + 1}/{count}\n{text}";

    public static string QuotaRate(int windowMinutes) =>
        $"Bạn vừa hỏi khá nhiều lần trong thời gian ngắn nên mình tạm nghỉ. Bạn thử lại sau khoảng {windowMinutes} phút nhé.";

    public static string Proposal(
        string projectName,
        string repoUrl,
        string branch,
        string description,
        string code,
        int lifetimeMinutes
    )
    {
        var text = new StringBuilder();
        text.Append($"Mình đề xuất tạo tác vụ code cho project “{projectName}”:\n");
        text.Append($"• Việc cần làm: {description}\n");
        text.Append(
            RepoLabel(repoUrl) is { } repo
                ? $"• Repository: {repo} (nhánh {branch})\n"
                : $"• Nhánh: {branch}\n"
        );
        text.Append(
            $"Chưa có gì được tạo. Nếu đúng ý, chính bạn gõ trong thread này, trong {lifetimeMinutes} phút: Hey Haff /confirm {code}"
        );
        return text.ToString();
    }

    public static string ConfirmExpired(int lifetimeMinutes) =>
        $"Đề xuất này đã quá {lifetimeMinutes} phút nên hết hiệu lực. Bạn gõ lại /work để đề xuất mới.";

    public static string WorkCreated(string summary, string? link) =>
        $"Đã tạo tác vụ code “{summary}”. Tác vụ đi theo quy trình duyệt hiện có và mình sẽ báo khi có kết quả quan trọng. {ViewHint(link)}";

    /// <summary>
    /// The message for a work request that reached a state the user needs to know about; null for the
    /// in-between states (queued, running, cancelling). The failure reason is deliberately not included: it is
    /// raw run output, so the user is sent to the page that shows it.
    /// </summary>
    public static string? WorkStatusChanged(
        WorkRequestStatus status,
        string title,
        string? pullRequestUrl,
        string? link
    )
    {
        var name = title.StartsWith(TitlePrefix, StringComparison.Ordinal)
            ? title[TitlePrefix.Length..]
            : title;
        return status switch
        {
            WorkRequestStatus.AwaitingApproval =>
                $"Tác vụ “{name}” đang chờ duyệt. Người có quyền duyệt xem tại: {LinkOrHint(link)}",
            WorkRequestStatus.Completed when !string.IsNullOrWhiteSpace(pullRequestUrl) =>
                $"Tác vụ “{name}” đã hoàn tất. Pull request: {pullRequestUrl}",
            WorkRequestStatus.Completed =>
                $"Tác vụ “{name}” đã hoàn tất. Xem kết quả: {LinkOrHint(link)}",
            WorkRequestStatus.Failed =>
                $"Tác vụ “{name}” không hoàn thành được. Xem chi tiết và thử lại tại: {LinkOrHint(link)}",
            WorkRequestStatus.Cancelled => $"Tác vụ “{name}” đã bị hủy.",
            _ => null,
        };
    }

    /// <summary>Work requests created from chat carry this prefix in their title (see the confirm step).</summary>
    public const string TitlePrefix = "Haff: ";

    private static string LinkOrHint(string? link) => link ?? "HRM, mục Requests";

    private static string ViewHint(string? link) =>
        link is null ? "Xem chi tiết trong HRM, mục Requests." : $"Xem chi tiết: {link}";

    /// <summary>"owner/repo" for an http(s) repository URL; null for anything else (local paths, ssh, no path).</summary>
    private static string? RepoLabel(string repoUrl)
    {
        if (
            !Uri.TryCreate(repoUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http")
        )
            return null;
        var path = uri.AbsolutePath.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            path = path[..^4];
        return path.Length == 0 ? null : path;
    }
}
