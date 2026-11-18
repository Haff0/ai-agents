namespace Hrm.Contracts.WorkRequests;

/// <summary>
/// Hằng số hợp đồng HTTP giữa API và client (CLI <c>aitask</c>, sau này là web dashboard).
/// Client gửi <see cref="VersionHeader"/> để server có thể phát hiện client cũ khi hợp đồng đổi.
/// </summary>
public static class ApiContract
{
    /// <summary>Phiên bản hợp đồng DTO/endpoint mà client này hiểu. Tăng khi có thay đổi không tương thích.</summary>
    public const string Version = "1";

    public const string VersionHeader = "X-Hrm-Contract-Version";
    public const string ApiKeyHeader = "X-Api-Key";
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>Đường dẫn tương đối (không có dấu / đầu) của tài nguyên WorkRequest.</summary>
    public const string WorkRequestsPath = "api/v1/work-requests";
    public const string LegacyWorkRequestsPath = "api/work-requests";
}

/// <summary>Giá trị hợp lệ của trường <c>mode</c> khi tạo WorkRequest.</summary>
public static class WorkRequestModeNames
{
    public const string Implement = "implement";
    public const string Analyze = "analyze";

    public static readonly IReadOnlyList<string> All = new[] { Implement, Analyze };
}

/// <summary>Giá trị tham số <c>mode</c> của <c>POST {id}/retry</c>.</summary>
public static class RetryModeNames
{
    /// <summary>Chạy lại ngay trên WorkRequest cũ (thêm AgentRun mới).</summary>
    public const string Requeue = "Requeue";

    /// <summary>Tạo WorkRequest mới từ nội dung của request cũ.</summary>
    public const string NewRequest = "NewRequest";
}
