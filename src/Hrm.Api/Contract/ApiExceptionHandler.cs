using Hrm.Contracts.Api;
using Microsoft.AspNetCore.Diagnostics;

namespace Hrm.Api.Contract;

/// <summary>Never exposes exception messages, credentials or stacks in a public error body.</summary>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context,
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
            return false;
        if (context.Response.HasStarted)
            return false;
        if (context.RequestAborted.IsCancellationRequested)
        {
            context.Abort();
            return true;
        }
        var status =
            exception is CursorRequestException ? 400
            : exception is BadHttpRequestException bad ? bad.StatusCode
            : 500;
        // Exception text is deliberately excluded, including from structured application logs.
        logger.LogError(
            "API request failed with {ExceptionType}; trace {TraceId}.",
            exception.GetType().Name,
            context.TraceIdentifier
        );
        await ProblemContract.WriteAsync(
            context,
            status,
            exception is CursorRequestException cursor ? cursor.ErrorCode
                : status >= 500 ? ErrorCodes.InternalError
                : null
        );
        return true;
    }
}
