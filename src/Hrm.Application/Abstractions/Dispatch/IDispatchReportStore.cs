using Hrm.Application.Features.Dispatch;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Application.Abstractions.Dispatch;

/// <summary>
/// Lưu và đọc báo cáo dispatch theo anchor WorkRequest (plan 009, DAG trên dashboard). Ghi trong ngữ cảnh tenant của
/// người chạy dispatch; đọc theo tenant của người gọi API (query filter + RLS).
/// </summary>
public interface IDispatchReportStore
{
    /// <summary>Tạo anchor WorkRequest nếu chưa có (dispatch không gọi CLI nào), rồi ghi đè báo cáo của request đó.</summary>
    Task SaveAsync(Guid workRequestId, string status, DispatchReport report, CancellationToken ct);

    Task<DispatchReportInfo?> GetAsync(Guid workRequestId, CancellationToken ct);
}
