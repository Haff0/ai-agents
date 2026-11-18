using Hrm.Cli.Client;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli;

/// <summary>Mã thoát chuẩn của <c>aitask</c> (xem README).</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int Error = 1;
    public const int Usage = 2;
    public const int Failed = 3;
    public const int Cancelled = 4;
    public const int Network = 5;

    /// <summary>Mã thoát tương ứng với trạng thái cuối của request; <see cref="Error"/> nếu chưa kết thúc.</summary>
    public static int ForState(WorkRequestState state) =>
        state switch
        {
            WorkRequestState.Completed => Ok,
            WorkRequestState.Failed => Failed,
            WorkRequestState.Cancelled => Cancelled,
            _ => Error,
        };

    public static int ForError(ApiError error) =>
        error.Kind switch
        {
            ApiErrorKind.Unauthorized
            or ApiErrorKind.Network
            or ApiErrorKind.RateLimited
            or ApiErrorKind.Server => Network,
            ApiErrorKind.BadRequest => Usage,
            _ => Error,
        };
}
