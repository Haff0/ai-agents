namespace Hrm.Application.Abstractions.Laya;

/// <summary>
/// HTTP client cho Laya decision model server (laya-mcp serve).
/// Tất cả method trả null / false khi Laya không available — không bao giờ throw.
/// </summary>
public interface ILayaClient
{
    Task<LayaAskResponse?> AskAsync(LayaAskRequest request, CancellationToken ct);
    Task<bool> IsHealthyAsync(CancellationToken ct);
}
